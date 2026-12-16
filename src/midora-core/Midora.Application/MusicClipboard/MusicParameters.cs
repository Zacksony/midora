using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Midora.Domain;

namespace Midora.Application.MusicClipboard;

internal sealed record MusicParameterOption(MidoraId Id, string Name, double Minimum, double Maximum);
internal sealed record MusicParameterQuestion(string SourceName, LogicalParameterType Type,
    double? ActualMinimum, double? ActualMaximum, string DestinationInstrument,
    IReadOnlyList<MusicParameterOption> Options);

internal static class MusicParameters
{
    internal static EventInstrument Definition(MidoraProject project, MidoraId segmentId)
    {
        var track = project.Tracks.Single(t => t.Segments.Any(s => s.Id == segmentId));
        var id = project.ResolveEventInstrumentDefinitionId(track);
        return project.EventInstruments.SingleOrDefault(i => i.Id == id)
            ?? throw new InvalidOperationException("Bind the destination or source track to an Event Instrument first.");
    }

    internal readonly record struct Contract(ProjectDomainEditCommands.LogicalParameterTarget Domain, byte[]? EnumDigest)
    {
        internal bool Accepts(double value) => double.IsFinite(value) && value >= Domain.Minimum
            && value <= Domain.Maximum && (Domain.Type == LogicalParameterType.Double || Math.Truncate(value) == value)
            && (Domain.Type != LogicalParameterType.Enum || value is >= int.MinValue and <= int.MaxValue
                && Array.BinarySearch(Domain.EnumValues!, (int)value) >= 0);
    }

    // A complete, canonically ordered numeric-to-label map, not an ID or display-name match.
    // The wire only needs equality: neither the table nor any source definition is installed.
    internal static Contract Describe(LogicalParameterDefinition parameter, CancellationToken token)
    {
        var domain = ProjectDomainEditCommands.ValidateRebindTarget(parameter);
        return Describe(domain, parameter.UsesExplicitEnumValues, parameter.EnumItems.Count,
            parameter.EnumItems.Select(e => (e.Name, e.Value)), token);
    }

    internal static Contract Describe(LogicalParameterClipboardSnapshot parameter, CancellationToken token)
    {
        var numbers = parameter.EnumItems.Select((e, i) => parameter.UsesExplicitEnumValues ? e.Value : i).Order().ToArray();
        return Describe(new(parameter.Type, parameter.Minimum, parameter.Maximum, numbers),
            parameter.UsesExplicitEnumValues, numbers.Length, parameter.EnumItems.Select(e => (e.Name, e.Value)), token);
    }

    private static Contract Describe(ProjectDomainEditCommands.LogicalParameterTarget domain, bool explicitValues,
        int count, IEnumerable<(string Name, int Value)> items, CancellationToken token)
    {
        if (domain.Type != LogicalParameterType.Enum) return new(domain, null);
        if (domain.EnumValues!.Length != count)
            throw new InvalidOperationException("Enum values must identify unique labels.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> record = stackalloc byte[8 + ProjectTextRules.ShortTextMaximumScalars * 4];
        foreach (var pair in items.Select((e, i) =>
            (Number: explicitValues ? e.Value : i, e.Name)).OrderBy(x => x.Number))
        {
            token.ThrowIfCancellationRequested();
            ProjectTextRules.ValidateShortTextContent(pair.Name, nameof(items));
            BinaryPrimitives.WriteInt32LittleEndian(record, pair.Number);
            int length = Encoding.UTF8.GetBytes(pair.Name, record[8..]);
            BinaryPrimitives.WriteInt32LittleEndian(record[4..], length);
            hash.AppendData(record[..(8 + length)]);
        }
        return new(domain, hash.GetHashAndReset());
    }
}

// One per paste, never shared with the next operation. Repeated lanes of the
// same source parameter in different segments of one definition ask only once.
internal sealed class MusicParameterBindings(bool local, Func<MusicParameterQuestion, MidoraId?>? choose)
{
    private readonly Dictionary<(long Source, MidoraId Definition), MidoraId> _answers = [];
    private readonly HashSet<MidoraId> _used = [];

    internal MidoraId Resolve(MidoraProject project, MusicEndpoint destination, MusicEventStaging data, CancellationToken token)
    {
        var instrument = MusicParameters.Definition(project, destination.Owner);
        var segment = destination.Resolve(project).Logical!;
        return Choose(project, instrument, data.Descriptor.Source, data.ParameterType, data.ParameterName,
            data.Minimum, data.Maximum, data.EnumDigest, token, candidate => data.Descriptor.Type == MusicType.ParameterLane
                ? !segment.ParameterLanes.Any(l => l.ParameterId == candidate.Id)
                : segment.ParameterLanes.Any(l => l.Id == destination.ParameterLane && l.ParameterId == candidate.Id),
            contract => data.CheckEnumPoints(contract, token));
    }

    internal MidoraId Choose(MidoraProject project, EventInstrument instrument, long source, LogicalParameterType type,
        string name, double? minimum, double? maximum, byte[]? digest, CancellationToken token,
        Func<LogicalParameterDefinition, bool>? allowed = null, Action<MusicParameters.Contract>? validateEnum = null)
    {
        var key = (Source: source, instrument.Id);
        bool answered = _answers.TryGetValue(key, out var known);
        using var scope = BulkEditPreparationContext.Enter(token, project: project);
        using var budget = scope.Resources.ReserveWorking(instrument.LogicalParameters.Count * 128L);
        var options = new List<MusicParameterOption>();
        foreach (var candidate in instrument.LogicalParameters)
        {
            token.ThrowIfCancellationRequested();
            if (candidate.Type != type || local && candidate.Id.Value != key.Source
                || (answered ? candidate.Id != known : _used.Contains(candidate.Id))) continue;
            if (allowed != null && !allowed(candidate)) continue;
            using var table = scope.Resources.ReserveWorking(candidate.EnumItems.Count * 128L);
            MusicParameters.Contract contract;
            try { contract = MusicParameters.Describe(candidate, token); }
            catch (InvalidOperationException) { continue; }
            if (minimum is double low && (low < candidate.Minimum || maximum > candidate.Maximum)
                || !contract.EnumDigest.AsSpan().SequenceEqual(digest)) continue;
            // Matching enum digests mean every remaining candidate has the
            // same set of legal values. Extrema alone do not rule out gaps.
            if (contract.EnumDigest != null && options.Count == 0) validateEnum?.Invoke(contract);
            options.Add(new(candidate.Id, candidate.Name, candidate.Minimum, candidate.Maximum));
        }
        if (options.Count == 0)
            throw new InvalidOperationException("No compatible parameter is available. Prepare the target parameter and lane or copy the complete track.");
        MidoraId selected = answered || local ? options.Single().Id :
            (choose ?? throw new InvalidOperationException("Choose a destination parameter explicitly."))(
                new(name, type, minimum, maximum, instrument.Name, options.AsReadOnly()))
                ?? throw new OperationCanceledException("Parameter binding was cancelled.", token);
        token.ThrowIfCancellationRequested();
        if (!options.Any(o => o.Id == selected))
            throw new InvalidOperationException("Invalid or already used destination parameter.");
        if (!answered)
        {
            _used.Add(selected);
            _answers.Add(key, selected);
        }
        return selected;
    }
}
