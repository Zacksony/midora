using System.ComponentModel;
using System.Runtime.InteropServices;
using Midora.Application.Coordination;
using Midora.Common.Coordination;
using Midora.Common;

namespace Midora.CoordinationProbe;

// No path is supplied by a child argument. All fixtures are created under this
// test assembly's output directory, never under a user's installed Midora root.
internal sealed class Fixtures
{
    internal Guid Id { get; }
    internal string Base { get; }
    internal string A => Path.Combine(Base, "A");
    internal string B => Path.Combine(Base, "B");
    internal string P => Path.Combine(Base, "P.midora");
    internal string Q => Path.Combine(Base, "Q.midora");
    internal string Alias => Path.Combine(Base, "alias.midora");
    internal string? ShortAlias()
    {
        var buffer = new char[32768];
        uint size = GetShortPathNameW(P, buffer, (uint)buffer.Length);
        if (size == 0 || size >= buffer.Length) return null;
        string leaf = Path.GetFileName(new string(buffer, 0, (int)size));
        return string.Equals(leaf, Path.GetFileName(P), StringComparison.OrdinalIgnoreCase)
            ? null : Path.Combine(Base, leaf);
    }
    internal string Next => Path.Combine(Base, "next.midora");
    internal string Created => Path.Combine(Base, "created.midora");
    internal string Copy => Path.Combine(Base, "copy.midora");
    internal string Current => Path.Combine(A, "current");
    internal string X => Path.Combine(A, "X");
    internal string Y => Path.Combine(A, "Y");
    internal string Index => Path.Combine(A, "candidate");
    internal string Barrier => @"Local\Midora.Test." + Id.ToString("N");
    private string Marker => Path.Combine(Base, "owner");

    internal Fixtures(Guid id)
    {
        Id = id;
        Base = Path.Combine(AppContext.BaseDirectory, $"c1-{Id:N}");
    }

    internal void Create()
    {
        if (Directory.Exists(Base))
            throw new IOException("Run directory already exists.");
        Directory.CreateDirectory(Base);
        Write(Marker, Id.ToString("N"));
        Directory.CreateDirectory(A);
        Directory.CreateDirectory(B);
        Write(Q, "independent");
        Write(Y, "second");
    }

    internal void PrepareProject()
    {
        Verify();
        Write(P, "original");
        Write(Next, "replacement");
    }

    internal void PrepareIndex()
    {
        Verify();
        Write(X, "first");
        Write(Current, "X");
        Write(Index, "Y");
    }

    internal void Verify()
    {
        foreach (string path in new[] { Base, A, B, Marker })
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Unexpected reparse point.");
        if (File.ReadAllText(Marker) != Id.ToString("N"))
            throw new IOException("Unknown fixture owner.");
    }

    internal void Cleanup()
    {
        Verify();
        foreach (string path in new[] { Alias, P, Q, Next, X, Y, Current, Index, Created, Copy, Path.Combine(B, "first.midora") })
            File.Delete(path);
        Directory.Delete(A);
        Directory.Delete(B);
        File.Delete(Marker);
        Directory.Delete(Base);
    }

    internal void Link()
    {
        if (!CreateHardLinkW(Alias, P, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal string Installation(int role) =>
        MidoraProgramData.Resolve(role % 2 == 0 ? A : B).ProgramRoot;

    private static void Write(string path, string value)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        file.Write(System.Text.Encoding.ASCII.GetBytes(value));
        file.Flush(flushToDisk: true);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetShortPathNameW(string path, [Out] char[] buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string link, string existing, nint attributes);
}
