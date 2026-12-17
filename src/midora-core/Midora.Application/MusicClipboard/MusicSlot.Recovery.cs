using System.Buffers.Binary;
using System.Security.Cryptography;
using Midora.Common.Coordination;

namespace Midora.Application.MusicClipboard;

internal enum RecoveryStage { Preserved, Isolated, Switched }

// Never authorize by path, exception message or a prior "damaged" flag. Bind the
// confirmation to both file identities and exactly the bytes we could identify.
internal sealed record MusicDamage(StorageIdentity Index, string IndexHash, Guid Generation,
    StorageIdentity? Body, string? HeaderHash, long BodyLength);

internal sealed partial class MusicSlot
{
    internal Action<RecoveryStage>? RecoveryCheckpoint { get; init; }

    private sealed class DamageCheck : IDisposable
    {
        private readonly FileStream _index;
        private readonly byte[] _original = new byte[MusicCodec.IndexBytes];
        private CoordinationLease? _writer;
        private bool _alreadyIsolated;
        private FileStream? _body;
        internal MusicDamage Damage { get; private set; } = null!;

        internal DamageCheck(MusicSlotFiles files, bool fixture)
        {
            _index = files.Open(files.Index, reclaim: true);
            try
            {
                if (_index.Length != _original.Length) throw Unproven();
                _index.ReadExactly(_original);
                // Accept only the complete canonical known layout, with at most
                // an invalid checksum. Neither reader nor writer accepts these repairs.
                byte[] candidate = (byte[])_original.Clone();
                bool badIndex = Checksum(candidate);
                var version = MusicCodec.ReadIndex(new MemoryStream(candidate), files.Scope);
                Guid id = version.Generation;
                bool damaged = badIndex;
                string? headerHash = null;
                if (!version.Empty)
                {
                    _writer = Writer(files, id);
                    try { _body = files.Open(files.Snapshot(id), reclaim: true); }
                    catch (FileNotFoundException)
                    {
                        try
                        {
                            // A previous confirmed reset may have stopped after
                            // isolating the body but before publishing the empty index.
                            _body = files.Open(files.Isolated(id), reclaim: true);
                            using var prior = files.Open(files.Evidence(Convert.ToHexString(SHA256.HashData(_original))));
                            VerifyEvidence(prior);
                            _alreadyIsolated = true;
                        }
                        catch (FileNotFoundException) when (_body is null && !badIndex) { }
                        damaged = true;
                    }
                    if (_body != null)
                    {
                        byte[] header = new byte[MusicLimits.Header];
                        if (_body.Length < header.Length || _body.Length > MusicLimits.Snapshot)
                            throw Unproven();
                        _body.ReadExactly(header);
                        headerHash = Convert.ToHexString(SHA256.HashData(header));
                        bool badHeader = Checksum(header);
                        long length = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(264));
                        if (length != version.Length) throw Unproven();
                        MusicCodec.ReadManifest(new HeaderView(header, length), files.Scope, id, out _, out var digest, fixture);
                        if (badIndex && (badHeader || !digest.AsSpan().SequenceEqual(version.Digest)))
                            throw Unproven();
                        damaged |= badHeader || length != _body.Length || !digest.AsSpan().SequenceEqual(version.Digest);
                    }
                }
                if (!damaged) throw new InvalidOperationException("The music clipboard is no longer damaged. Reopen Edit.");
                Damage = new(WindowsStorageIdentity.Read(_index.SafeFileHandle), Convert.ToHexString(SHA256.HashData(_original)),
                    id, _body == null ? null : WindowsStorageIdentity.Read(_body.SafeFileHandle), headerHash, _body?.Length ?? 0);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private sealed class HeaderView(byte[] header, long length) : MemoryStream(header, writable: false)
        {
            public override long Length => length;
        }

        private static bool Checksum(byte[] bytes)
        {
            var correct = SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32));
            var field = bytes.AsSpan(^32);
            bool damaged = !correct.AsSpan().SequenceEqual(field);
            correct.CopyTo(field);
            return damaged;
        }

        private static InvalidDataException Unproven() =>
            new("Cannot safely identify this music clipboard. No reset was performed.");

        internal void Preserve(MusicSlotFiles files, long quota)
        {
            string evidence = files.Evidence(Damage.IndexHash);
            var budget = new MusicStorageBudget(files, quota, fixture: false);
            FileStream? existing;
            try { existing = files.Open(evidence); }
            catch (FileNotFoundException) { existing = null; }
            if (existing != null)
            {
                using (existing)
                {
                    VerifyEvidence(existing);
                    budget.RequireRecoverySpace(false);
                }
                return;
            }
            budget.RequireRecoverySpace(true);
            // Never overwrite an earlier incident or expose a partial backup as a completed one.
            string draft = Path.Combine(files.Work, $"{Guid.NewGuid():N}.evidence");
            using (var stream = files.Create(draft))
            {
                try
                {
                    stream.Write(_original);
                    stream.Flush(true);
                    stream.Position = 0;
                    VerifyEvidence(stream);
                }
                catch
                {
                    MusicSlotFiles.Unlink(stream);
                    throw;
                }
            }
            using var verified = files.Open(draft, moving: true);
            VerifyEvidence(verified);
            File.Move(draft, evidence);
        }

        private void VerifyEvidence(FileStream file)
        {
            Span<byte> data = stackalloc byte[MusicCodec.IndexBytes];
            if (file.Length != data.Length) throw Unproven();
            file.ReadExactly(data);
            if (!data.SequenceEqual(_original)) throw Unproven();
        }

        internal void Isolate(MusicSlotFiles files)
        {
            if (_body is not null && !_alreadyIsolated) files.Isolate(_body, Damage.Generation);
        }

        public void Dispose()
        {
            _body?.Dispose();
            _writer?.Dispose();
            _index.Dispose();
        }
    }

    internal MusicDamage InspectDamage()
    {
        using var transfer = Start();
        using var files = new MusicSlotFiles(_paths);
        using var gate = files.Enter();
        using var check = new DamageCheck(files, _fixture);
        return check.Damage;
    }

    internal void ResetDamage(MusicDamage confirmed)
    {
        using var transfer = Start();
        ResetUnderGate(confirmed);
        TryCollect(); // Reclaim verified proposals left by a previous interrupted reset.
    }

    private void ResetUnderGate(MusicDamage confirmed)
    {
        using var files = new MusicSlotFiles(_paths);
        var empty = MusicVersion.Cleared();
        using var writer = Writer(files, empty.Change);
        using var gate = files.Enter();
        using var check = new DamageCheck(files, _fixture);
        if (check.Damage != confirmed)
            throw new InvalidOperationException("The music clipboard changed. Check it again before resetting.");
        try
        {
            check.Preserve(files, _quota);
            WriteProposal(files, empty.Change, empty);
            VerifyProposal(files, empty.Change, empty);
            RecoveryCheckpoint?.Invoke(RecoveryStage.Preserved);
            check.Isolate(files);
            RecoveryCheckpoint?.Invoke(RecoveryStage.Isolated);
            // Keep the transaction gate until the new pointer has been published.
            check.Dispose();
            File.Move(files.Proposal(empty.Change), files.Index, overwrite: true);
            RecoveryCheckpoint?.Invoke(RecoveryStage.Switched);
        }
        finally
        {
            // A bad current cannot be used to run general collection. Only remove
            // this exact unpublished empty proposal, and only if still identifiable.
            try
            {
                using var orphan = files.Open(files.Proposal(empty.Change), reclaim: true);
                if (MusicCodec.ReadIndex(orphan, files.Scope).Change == empty.Change)
                    MusicSlotFiles.Unlink(orphan);
            }
            catch (Exception ex) when (MusicStorageBudget.Recoverable(ex)) { }
        }
    }
}
