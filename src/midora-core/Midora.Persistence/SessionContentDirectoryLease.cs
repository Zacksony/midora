using Midora.Common.Coordination;
using Midora.Common;
using Midora.Domain;

namespace Midora.Persistence;

internal sealed class SessionContentDirectoryLease : IDisposable
{
    private readonly OwnedWorkDirectory _owner;

    private SessionContentDirectoryLease(string rootPath)
    {
        string root = NormalizeRoot(rootPath);
        _ = OwnedWorkDirectory.Clear(root, WorkArea.Content);
        _owner = OwnedWorkDirectory.Create(root, WorkArea.Content);
    }

    public string DirectoryPath => _owner.DirectoryPath;

    public static SessionContentDirectoryLease Create(MidoraProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        SessionContentDirectoryLease lease = new(DefaultRootPath());
        try
        {
            project.RegisterRuntimeResource(lease);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal static SessionContentDirectoryLease CreateForTests(
        MidoraProject project,
        string rootPath)
    {
        ArgumentNullException.ThrowIfNull(project);
        SessionContentDirectoryLease lease = new(rootPath);
        try
        {
            project.RegisterRuntimeResource(lease);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal static int ClearInactiveDirectories(string rootPath) =>
        OwnedWorkDirectory.Clear(NormalizeRoot(rootPath), WorkArea.Content);

    internal static int ClearDefaultInactiveDirectories() => ClearInactiveDirectories(DefaultRootPath());

    public void Dispose() => _owner.Dispose();

    private static string DefaultRootPath() =>
        MidoraProgramData.Current.SessionContentDirectory;

    private static string NormalizeRoot(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
    }

}
