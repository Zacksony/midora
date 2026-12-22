using System.IO;
using System.Runtime.InteropServices;
using Midora.Application;

namespace Midora.Desktop;

// WPF CommonItemDialog seals the native creation path and does not publish folder
// changes on cancellation. Keep WPF CommonDialog's modal owner and use the Windows
// SDK IFileDialog contract directly. All shell calls are on the window's STA.
internal static class NativeFilePicker
{
    private static readonly Guid OpenClass = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid SaveClass = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");
    private const int Cancelled = unchecked((int)0x800704C7);

    internal static string[]? Show(nint owner, FilePicker picker, string initial, PickerNavigation navigation) =>
        WithDialog(picker, initial, navigation, dialog =>
        {
            int hr = dialog.Show(owner);
            if (hr == Cancelled) return null;
            Marshal.ThrowExceptionForHR(hr);
            if (!picker.Multiselect)
            {
                dialog.GetResult(out var result);
                return [FileSystemPath(result)];
            }

            ((IOpenResults)dialog).GetResults(out var items);
            try
            {
                items.GetCount(out uint count);
                var paths = new string[count];
                for (uint i = 0; i < count; i++)
                {
                    items.GetItemAt(i, out var item);
                    paths[i] = FileSystemPath(item);
                }
                return paths;
            }
            finally { Marshal.ReleaseComObject(items); }
        });

    // Used by the silent interop smoke test. No Show, activation, or shell selection.
    internal static string ConfigureWithoutShowing(FilePicker picker, string initial)
    {
        string? path = null;
        WithDialog(picker, initial, new(), dialog =>
        {
            if (picker.Multiselect) _ = (IOpenResults)dialog;
            dialog.GetOptions(out var options);
            if (!options.HasFlag(Options.NoChangeDir))
                throw new InvalidOperationException("Missing NOCHANGEDIR.");
            dialog.GetFolder(out var item);
            path = FileSystemPath(item);
            return null;
        });
        return path!;
    }

    private static string[]? WithDialog(FilePicker picker, string initial, PickerNavigation navigation,
        Func<IDialog, string[]?> action)
    {
        var type = Type.GetTypeFromCLSID(picker.Kind == PickerKind.Save ? SaveClass : OpenClass, throwOnError: true);
        var dialog = (IDialog)Activator.CreateInstance(type!)!;
        try
        {
            Guid client = new(0x5A472854, 0x55A0, 0x4DA0, 0xB2, 0xAA, 0x0A, 0x75, 0x31, 0xB1, 0xC0, (byte)picker.Purpose);
            dialog.SetClientGuid(in client);
            dialog.SetTitle(picker.Title);
            var options = Options.NoChangeDir | Options.ForceFileSystem | Options.PathMustExist;
            if (picker.Kind == PickerKind.Save)
            {
                options |= Options.NoReadOnlyReturn;
                if (picker.OverwritePrompt) options |= Options.OverwritePrompt;
                if (picker.DefaultExt is not null) dialog.SetDefaultExtension(picker.DefaultExt.TrimStart('.'));
                if (picker.SuggestedName.Length > 0) dialog.SetFileName(picker.SuggestedName);
            }
            else options |= picker.Kind == PickerKind.Folder ? Options.PickFolders : Options.FileMustExist;
            if (picker.Multiselect) options |= Options.AllowMultiSelect;
            dialog.SetOptions(options);
            if (picker.Filter is { } filter)
            {
                var entries = filter.Split('|');
                var pairs = new FilterSpec[entries.Length / 2];
                for (int i = 0; i < pairs.Length; i++)
                    pairs[i] = new() { Name = entries[2 * i], Pattern = entries[2 * i + 1] };
                dialog.SetFileTypes((uint)pairs.Length, pairs);
            }
            if (!TrySetFolder(dialog, initial)) TrySetFolder(dialog, AppContext.BaseDirectory);

            var sink = new FolderEvents(dialog, navigation);
            dialog.Advise(sink, out uint cookie);
            try { return action(dialog); }
            finally
            {
                dialog.Unadvise(cookie);
                GC.KeepAlive(sink);
            }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    private static bool TrySetFolder(IDialog dialog, string path)
    {
        var iid = typeof(IItem).GUID;
        if (SHCreateItemFromParsingName(path, 0, in iid, out var item) < 0) return false;
        try { return dialog.SetFolder(item) >= 0; }
        finally { Marshal.ReleaseComObject(item); }
    }

    private static string FileSystemPath(IItem item)
    {
        try
        {
            item.GetDisplayName(0x80058000, out var path); // SIGDN_FILESYSPATH
            return path ?? throw new IOException("A file system location is required.");
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    private sealed class FolderEvents(IDialog dialog, PickerNavigation navigation) : IEvents
    {
        public int OnFolderChange(nint sender)
        {
            try
            {
                dialog.GetFolder(out var item);
                navigation.FolderChanged(FileSystemPath(item));
            }
            catch (Exception)
            {
                // Virtual shell locations need not have paths. Never propagate
                // a managed exception through the shell's notification callback.
                navigation.FolderChanged(null);
            }
            return 0;
        }

        public int OnFileOk(nint sender) => 0;
        public int OnFolderChanging(nint sender, nint item) => 0;
        public int OnSelectionChange(nint sender) => 0;
        public int OnShareViolation(nint sender, nint item, out uint response) => (int)(response = 0);
        public int OnTypeChange(nint sender) => 0;
        public int OnOverwrite(nint sender, nint item, out uint response) => (int)(response = 0);
    }

    [Flags]
    private enum Options : uint
    {
        OverwritePrompt = 2, NoChangeDir = 8, PickFolders = 0x20, ForceFileSystem = 0x40,
        AllowMultiSelect = 0x200, PathMustExist = 0x800, FileMustExist = 0x1000, NoReadOnlyReturn = 0x8000
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string Pattern;
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bind, in Guid id, out IItem item);

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDialog
    {
        [PreserveSig] int Show(nint hwnd);
        void SetFileTypes(uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] FilterSpec[] filters);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IEvents events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(Options options);
        void GetOptions(out Options options);
        void SetDefaultFolder(IItem item);
        [PreserveSig] int SetFolder(IItem item);
        void GetFolder(out IItem item);
        void GetCurrentSelection(out IItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName(out nint name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IItem result);
        void AddPlace(IItem item, uint location);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
        void Close(int result);
        void SetClientGuid(in Guid id);
    }

    [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOpenResults
    {
        void _VtblGap1_24(); // IModalWindow::Show through IFileDialog::SetFilter
        void GetResults(out IItems results);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IItem
    {
        void _VtblGap1_2();
        void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IItems
    {
        void _VtblGap1_4();
        void GetCount(out uint count);
        void GetItemAt(uint index, out IItem item);
    }

    [ComImport, Guid("973510DB-7D7F-452B-8975-74A85828D354"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEvents
    {
        [PreserveSig] int OnFileOk(nint dialog);
        [PreserveSig] int OnFolderChanging(nint dialog, nint item);
        [PreserveSig] int OnFolderChange(nint dialog);
        [PreserveSig] int OnSelectionChange(nint dialog);
        [PreserveSig] int OnShareViolation(nint dialog, nint item, out uint response);
        [PreserveSig] int OnTypeChange(nint dialog);
        [PreserveSig] int OnOverwrite(nint dialog, nint item, out uint response);
    }
}
