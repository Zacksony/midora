using System.IO;
using System.Runtime.ExceptionServices;
using Midora.Application;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed class FilePickerTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
        ".tmp", "picker-" + Guid.NewGuid().ToString("N"))).FullName;
    private FilePickerDirectories Store => new(new(Path.Combine(_root, "prefs.json")));
    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    [Fact]
    public void ShellConfigurationAndSubscriptionsWorkWithoutOpeningAnyDialog()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var kind in Enum.GetValues<PickerKind>())
                {
                    FilePicker picker = new(FilePickerPurpose.OpenProject, kind)
                    {
                        Title = "Configuration test", SuggestedName = "未命名.midora", DefaultExt = ".midora",
                        Filter = kind != PickerKind.Folder ? "Project|*.midora;*.zip|All files|*.*" : null,
                        Multiselect = kind == PickerKind.Open
                    };
                    Assert.Equal(_root, NativeFilePicker.ConfigureWithoutShowing(picker, _root), ignoreCase: true);
                }
            }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void InitialHighlightDuplicateCallbackAndVirtualFoldersDoNotCountAsNavigation()
    {
        var picker = new FilePicker(FilePickerPurpose.OpenProject, PickerKind.Open) { Title = "Open" };
        Assert.False(picker.Run(Store, (_, nav) =>
        {
            nav.FolderChanged(_root);
            nav.FolderChanged(_root);
            nav.FolderChanged(null);
            return null;
        }));
        Assert.Null(Store.Begin(picker.Purpose).Directory);
        string last = Folder("最後");
        Assert.False(picker.Run(Store, (_, nav) =>
        {
            nav.FolderChanged(_root);
            nav.FolderChanged(Folder("first"));
            nav.FolderChanged(last);
            nav.FolderChanged(null);
            return null;
        }));
        Assert.Empty(picker.FileNames);
        Assert.Equal(last, Store.Begin(picker.Purpose).Directory);
        Assert.Throws<IOException>(() => picker.Run(Store, (initial, nav) =>
        {
            Assert.Equal(last, initial);
            nav.FolderChanged(initial);
            nav.FolderChanged(_root);
            throw new IOException("shell failure");
        }));
        Assert.Equal(last, Store.Begin(picker.Purpose).Directory);
    }

    [Fact]
    public void CancellationRecoversTheLastStillAccessibleFolderWithoutCommittingTheDraft()
    {
        var picker = new FilePicker(FilePickerPurpose.ImportCatalog, PickerKind.Open) { Title = "Import" };
        string prior = Folder("still-present");
        string gone = Folder("disappeared");
        Assert.False(picker.Run(Store, (initial, nav) =>
        {
            nav.FolderChanged(initial);
            nav.FolderChanged(prior);
            nav.FolderChanged(gone);
            Directory.Delete(gone);
            nav.FolderChanged(null);
            return null;
        }));
        Assert.Empty(picker.FileNames);
        Assert.Equal(prior, Store.Begin(picker.Purpose).Directory);
    }

    [Fact]
    public void ConfirmationWinsOverNavigationAndDoesNotWaitForImport()
    {
        var picker = new FilePicker(FilePickerPurpose.AudioRender, PickerKind.Save) { Title = "Audio" };
        var dir = Folder("result");
        var file = Path.Combine(dir, "track.wav");
        Assert.True(picker.Run(Store, (_, nav) =>
        {
            nav.FolderChanged(_root);
            nav.FolderChanged(Folder("other"));
            return [file];
        }));
        Assert.Equal(file, picker.FileName);
        var folder = new FilePicker(picker.Purpose, PickerKind.Folder) { Title = "Audio" };
        Assert.True(folder.Run(Store, (initial, _) =>
        {
            Assert.Equal(dir, initial);
            return [_root];
        }));
        Assert.Equal(_root, Store.Begin(picker.Purpose).Directory);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
