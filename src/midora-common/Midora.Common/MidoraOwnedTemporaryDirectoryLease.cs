using Midora.Common.Coordination;

namespace Midora.Common;

/// <summary>
/// Owns one versioned direct child of a Midora temporary-data root. Creation
/// touches only the root and the newly owned child; it never scans siblings.
/// Startup/session recovery explicitly calls <see cref="ClearInactiveDirectories"/>.
/// Unknown, unmanifested, active, or reparse-point children are never deleted.
/// </summary>
public sealed class MidoraOwnedTemporaryDirectoryLease : IDisposable
{
    private readonly OwnedWorkDirectory _owner;
    public string DirectoryPath => _owner.DirectoryPath;

    private MidoraOwnedTemporaryDirectoryLease(string rootPath, string purpose)
    {
        ValidatePurpose(purpose);
        _owner = OwnedWorkDirectory.Create(NormalizeRoot(rootPath), WorkArea.Temporary, purpose);
    }

    public static MidoraOwnedTemporaryDirectoryLease Create(string rootPath, string purpose) => new(rootPath, purpose);

    public static int ClearInactiveDirectories(string rootPath) =>
        OwnedWorkDirectory.Clear(NormalizeRoot(rootPath), WorkArea.Temporary);

    public void Dispose() => _owner.Dispose();

    private static string NormalizeRoot(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        if (!Path.IsPathFullyQualified(rootPath))
        {
            throw new ArgumentException(
                "A Midora temporary-data root must be fully qualified.",
                nameof(rootPath));
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
    }

    private static void ValidatePurpose(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        if (!IsValidPurpose(purpose))
        {
            throw new ArgumentException(
                "A temporary-directory purpose must contain 1-48 lower-case ASCII letters, digits, or hyphens.",
                nameof(purpose));
        }
    }

    private static bool IsValidPurpose(string purpose) =>
        purpose.Length is >= 1 and <= 48
        && purpose.All(value => value is >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '-');
}
