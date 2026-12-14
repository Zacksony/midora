using Midora.Application;
using Midora.Persistence;
using Midora.Playback;

namespace Midora.CoordinationProbe;

// Exercise the shipping candidate, document and writer. The barrier belongs only
// to the test harness: no product switch can suspend a publication.
internal sealed class ProjectParticipant(Fixtures files) : IMidoraPackageFaultInjectorV1, IDisposable
{
    private ProjectOpenCandidate? _active;
    private NewProjectCreationResult? _created;
    private ProjectCompilationSession? _compilation;
    private ProjectDocumentSession? _document;
    private ProjectPersistenceCoordinator? _saver;
    private bool _pause;
    private volatile bool _busy;

    public void ThrowIfRequested(MidoraPackageFaultPointV1 point, string path)
    {
        if (!_pause || point is not (MidoraPackageFaultPointV1.BeforePublish or
            MidoraPackageFaultPointV1.BeforeAtomicReplace or MidoraPackageFaultPointV1.AfterPublish)) return;
        Console.WriteLine(point);
        if (Console.ReadLine() != "resume") throw new IOException("Probe disconnected.");
    }

    internal async Task<string> ExecuteAsync(string command, CancellationToken token)
    {
        var packages = new MidoraProjectPackageV1("1.0.0", TimeProvider.System, this);
        try
        {
            switch (command)
            {
                case "open": return await OpenAsync(packages, files.P, token);
                case "alias": return await OpenAsync(packages, files.Alias, token);
                case "short": return await OpenAsync(packages, files.ShortAlias()!, token);
                case "copy-alias":
                    try { await _saver!.SaveCopyAsync(files.Alias, true, token); }
                    catch (InvalidOperationException) { return "Rejected"; }
                    return "Copied";
                case "q": return await OpenAsync(packages, files.Q, token);
                case "busy": _busy = true; return "OK";
                case "ready": _busy = false; return "OK";
                case "close": Dispose(); return "OK";
                case "create":
                    _created = await new ProjectCreationCoordinator(packages).CreateAsync(new()
                    {
                        PersistenceMode = NewProjectPersistenceMode.CreateAndSave,
                        TargetPath = files.Created
                    }, token);
                    return "Created";
                case "copy":
                    await _saver!.SaveCopyAsync(files.Copy, cancellationToken: token);
                    return "Copied";
                case "copy-p":
                    await _saver!.SaveCopyAsync(files.P, true, token,
                        await ProjectSaveTarget.InspectAsync(files.P, token));
                    return "Copied";
                case "publish":
                    _pause = true;
                    try { await _saver!.SaveProjectAsync(cancellationToken: token); }
                    finally { _pause = false; }
                    return "Published";
                default: throw new InvalidDataException("Unknown editor command.");
            }
        }
        catch (ProjectInUseException e)
        {
            return e.Located ? "Located" : "InUse";
        }
        catch (MidoraPackageExceptionV1 e) when (e.Stage == MidoraPackageStageV1.Preflight)
        {
            return "Rejected";
        }
    }

    private async Task<string> OpenAsync(MidoraProjectPackageV1 packages, string path, CancellationToken token)
    {
        if (_saver?.OwnsFile(path) == true) return "Current";
        var candidate = await new ProjectOpenCoordinator(packages).OpenAsync(path, cancellationToken: token);
        Dispose();
        _active = candidate;
        _compilation = new ProjectCompilationSession(candidate.Project);
        _document = candidate.CreateDocumentSession(_compilation);
        _saver = candidate.CreatePersistenceCoordinator(_document);
        _saver.EnableLocation(() => !_busy);
        return "Opened";
    }

    public void Dispose()
    {
        _saver = null;
        _document?.Dispose();
        _document = null;
        _compilation?.Dispose();
        _compilation = null;
        _active?.Dispose();
        _active = null;
        _created?.Dispose();
        _created = null;
        _busy = false;
    }
}
