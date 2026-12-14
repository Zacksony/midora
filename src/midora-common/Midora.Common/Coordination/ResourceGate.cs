using System.ComponentModel;

namespace Midora.Common.Coordination;

/// <summary>Short synchronous transactions only. Always reread the resource after entering,
/// including when a previous owner died inside its transaction. Never hold across await.</summary>
internal sealed class ResourceGate : IDisposable
{
    private readonly Mutex _mutex;

    internal static ResourceGate ForFile(string path)
    {
        string parent = Path.GetDirectoryName(path) ?? throw new IOException("Missing data directory.");
        Directory.CreateDirectory(parent);
        return Enter(parent, "file:" + Path.GetFileName(path).ToUpperInvariant());
    }

    internal static ResourceGate Enter(string directory, string resource)
    {
        try
        {
            return new ResourceGate(Key(directory, resource));
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or Win32Exception)
        {
            throw new IOException("Cannot coordinate access to shared Midora data.", ex);
        }
    }

    internal static CoordinationKey Key(string directory, string resource)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Shared storage cannot be a reparse point.");
        try { return CoordinationKey.Resource(WindowsStorageIdentity.DirectoryId(directory), resource); }
        catch (Win32Exception ex) { throw new IOException("Cannot identify shared storage.", ex); }
    }

    private ResourceGate(CoordinationKey key)
    {
        _mutex = new Mutex(false, @"Global\Midora.Transaction." + key.Digest);
        try
        {
            if (!_mutex.WaitOne(500))
                throw new IOException("Another instance is updating this resource. Please retry.");
        }
        catch (AbandonedMutexException) { } // Ownership was transferred to this thread.
        catch
        {
            _mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
