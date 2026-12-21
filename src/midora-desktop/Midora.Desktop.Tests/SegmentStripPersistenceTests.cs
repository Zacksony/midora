using System.IO;
using System.Windows;
using System.Windows.Input;
using Midora.Application;
using Midora.Compiler;
using Midora.Desktop.Presentation.Controls;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;
using Midora.MidiExport;
using Midora.OutputPlanning;
using Midora.Persistence;
using Xunit;
using Xunit.Abstractions;
using static Midora.Application.ProjectDomainEditCommands;
using static Midora.Desktop.Tests.WorkspaceNavigationRoundTripTests;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class SegmentStripPersistenceTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActiveSiblingAndColdCopyRetainPerTrackAndPerSegmentValues(bool midi)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "siblings.midora");
            string copy = Path.Combine(dir.FullName, "cold-copy.midora");
            await using var session = await CreateSession();
            var project = session.Project!;
            var track = midi ? project.PureMidiTracks.Single().Id : project.Tracks.Single().Id;
            var other = midi ? project.Tracks.Single().Segments.Single().Id : project.PureMidiTracks.Single().Segments.Single().Id;
            var a = midi ? project.PureMidiTracks.Single().Segments.Single().Id : project.Tracks.Single().Segments.Single().Id;
            session.Execute(midi ? CreateMidiSegment(track, 2304, 1536) : CreateSegment(track, 2304, 1536));
            var b = midi ? project.PureMidiTracks.Single().Segments[^1].Id : project.Tracks.Single().Segments[^1].Id;
            var instrument = project.EventInstruments.Single();
            session.Execute(DeleteSubVoice(instrument.Id, instrument.SubVoices[^1].Id, true));
            session.Execute(CreateTemplateNote(instrument.Id, instrument.SubVoices[0].Id, 0, 1, instrument.RootNote, 100));
            session.Execute(CreateLogicalNote(project.Tracks.Single().Segments[0].Id, 0, 480, 60, 100));
            session.Execute(CreateDirectMidiNote(project.PureMidiTracks.Single().Segments[0].Id, 241, 240, 62, 80));
            var originalMidi = Encode(project);
            var first = session.OpenSegment(a);
            first.TracksWidth = 325.5;
            var firstValue = new SegmentStripView(true, 160.5, 1234, 4096, 2688);
            SetStrip(first, firstValue);
            first.Strip.Select(b, ModifierKeys.None);
            first.StartTick = 97;
            first.FirstLane = 40;
            var second = session.OpenSegment(b);
            Assert.Equal(first.TracksWidth, second.TracksWidth);
            var secondValue = new SegmentStripView(false, 98, 2360, 1920, 91);
            SetStrip(second, secondValue);
            var notShared = session.OpenSegment(other);
            notShared.ShowTracks = false;
            notShared.TracksWidth = 291;
            notShared.RevealTracks();
            Assert.True(notShared.ShowTracks);
            Assert.False(notShared.TracksPreferred);
            session.OpenSegment(b);
            session.SetTrackMuted(track, true);
            var saved = await session.SaveProjectAsync(path);
            Assert.Empty(saved.OmittedPresentationSections ?? []);
            Assert.False(session.Document!.IsModified);
            await session.CloseProjectAsync();
            byte[] frozen = await File.ReadAllBytesAsync(path);
            await session.OpenProjectAsync(path);
            var restored = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
            Assert.Equal(b, restored.ObjectId);
            Assert.False(restored.Strip.IsPresented);
            Assert.Null(restored.Strip.Snapshot);
            Assert.Equal(secondValue, restored.Strip.View);
            Assert.Equal(325.5, restored.TracksWidth);
            Assert.True(session.IsTrackMuted(track));
            Assert.Equal(2, session.Workspaces.OfType<LazyWorkspaceViewModel>().Count());
            Assert.Equal(1, session.EditorStates.SubscriberCount);
            Assert.Empty(session.Document!.History);
            Assert.False(session.Document.IsModified);

            // Change the shared profile while A is still cold. Its local strip
            // must survive the copy, and materializing A must not reset B.
            var compiled = await session.Document.Compilation.EnsureCurrentCompilationAsync();
            long revision = session.Document.PublicationRevision;
            restored.TracksWidth = 403;
            restored.ShowTracks = false;
            restored.TickSpan = 723;
            restored.Strip.Expanded = true;
            restored.Strip.EditCursorTick = 0;
            var updated = secondValue with { Expanded = true, EditCursor = 0 };
            Assert.Equal(updated, restored.Strip.View);
            var copyResult = await session.SaveCopyAsync(copy, overwriteAuthorized: false);
            Assert.Empty(copyResult.OmittedPresentationSections ?? []);
            Assert.Same(compiled, await session.Document.Compilation.EnsureCurrentCompilationAsync());
            Assert.Equal(revision, session.Document.PublicationRevision);
            Assert.Empty(session.Document.History);
            Assert.False(session.Document.IsModified);
            await session.CloseProjectAsync();
            Assert.Equal(frozen, await File.ReadAllBytesAsync(path));
            await session.OpenProjectAsync(copy);
            restored = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
            Assert.Equal(b, restored.ObjectId);
            Assert.True(restored.Strip.IsPresented);
            Assert.Equal(updated, restored.Strip.View);
            Assert.False(restored.ShowTracks);
            Assert.Equal(403, restored.TracksWidth);
            Assert.Equal(723, restored.TickSpan);
            Assert.True(session.IsTrackMuted(track));
            var activated = session.OpenSegment(a);
            Assert.True(activated.Strip.IsPresented);
            Assert.Equal(firstValue, activated.Strip.View);
            Assert.Equal(97, activated.StartTick);
            Assert.Equal(40, activated.FirstLane);
            Assert.Empty(activated.Strip.Selection.Ids);
            Assert.False(activated.ShowTracks);
            Assert.Equal(403, activated.TracksWidth);
            Assert.Equal(723, activated.TickSpan);
            Assert.Equal(723, session.OpenSegment(b).TickSpan);
            var independent = session.OpenSegment(other);
            Assert.False(independent.ShowTracks);
            Assert.Equal(291, independent.TracksWidth);
            Assert.Null(independent.Strip.View);
            Assert.False(session.Document!.IsModified);
            Assert.Empty(session.Document.History);
            await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
            Assert.Equal(compiled.Fingerprint, (await session.Document.Compilation.EnsureCurrentCompilationAsync()).Fingerprint);
            Assert.Equal(originalMidi, Encode(session.Project!));
            await session.CloseProjectAsync();
            output.WriteLine($"Original {frozen.Length} bytes; copy {new FileInfo(copy).Length} bytes.");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static byte[] Encode(MidoraProject project)
    {
        using var compiler = new MidoraCompiler();
        var export = new MidiExportCompilationCoordinator(compiler).Compile(new()
        {
            Project = project, Mode = MidiExportMode.WholeProject, Routing = MidiExportRoutingStrategy.Preserve
        });
        Assert.True(export.Succeeded);
        var encoded = CanonicalMidiFileExporter.EncodeWholeProject(new()
        {
            CompiledResult = export.CompiledResult, ConductorTrackName = export.ConductorTrackName,
            LogicalTracks = export.Layouts
        });
        Assert.True(encoded.Succeeded);
        return encoded.FileBytes;
    }

    private static void SetStrip(TimelineWorkspaceViewModel editor, SegmentStripView value)
    {
        var strip = editor.Strip;
        strip.Expanded = true;
        strip.RowHeight = new(value.Height + TimelineOverviewSurface.BarHeight);
        strip.TickSpan = value.TickSpan;
        strip.StartTick = value.StartTick;
        strip.EditCursorTick = value.EditCursor;
        strip.Expanded = value.Expanded;
        Assert.Equal(value, strip.View);
    }

    [Fact]
    public async Task ColdTabDirectoryMaterializesOnlyTheActiveEditorAndRetainsEveryStripOnSaveCopy()
    {
        // One slot is reserved for Arrangement. The larger case exercises the
        // exact navigation limit without opening thousands of visual trees.
        string? mode = Environment.GetEnvironmentVariable("MIDORA_TEST_TRACK_NAVIGATION");
        bool stress = mode is "1" or "adjacent";
        int count = stress ? 4095 : 64;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "tabs.midora");
            using var project = new MidoraProject(384);
            var track = new PureMidiTrack(project) { Name = "many" };
            ProjectGraphConstruction.AddPureMidiTrack(project, new(project) { Name = "r" }, track, addRoot: true);
            for (int i = 0; i < count; i++)
                track.Segments.Add(new(project) { ProjectStartTick = i * (mode == "adjacent" ? 96L : 192L), LengthTicks = 96 });
            var keys = track.Segments.Select(s => new ProjectPresentationNavigationKeyV4(
                ProjectPresentationNavigationKindV4.SegmentEditor, s.Id)).ToArray();
            var strips = track.Segments.Select(s => new ProjectPresentationSegmentStripV5(
                s.Id, true, 135, s.ProjectStartTick, 4096, s.ProjectStartTick + 17)).ToArray();
            var state = ProjectPresentationStateV3.Empty with
            {
                WorkspaceState = ProjectPresentationWorkspaceStateV4.Empty with
                {
                    TrackSidebars = [new(track.Id, false, 371)],
                    SegmentStrips = strips
                },
                Navigation = new([new(ProjectPresentationNavigationKindV4.Arrangement), .. keys], keys[^1],
                    keys.Reverse().Select(key => new ProjectPresentationNavigationViewV4(key,
                        TickSpan: key == keys[^1] ? 1321 : 951, FirstLane: 44)).ToArray())
            };
            var packages = new MidoraProjectPackageV1("1.0.0-dev-test");
            await packages.SaveCopyAsync(project, state, path);
            await using var session = new DesktopSessionController();
            for (int round = 0; round < (stress ? 4 : 1); round++)
            {
                string copy = Path.Combine(dir.FullName, $"copy{round}.midora");
                long before = GC.GetTotalAllocatedBytes();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                await session.OpenProjectAsync(path);
                double open = timer.Elapsed.TotalMilliseconds;
                long opened = GC.GetTotalAllocatedBytes();
                var last = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
                Assert.Equal(strips[^1].SegmentId, last.ObjectId);
                Assert.Equal(strips[^1].EditCursorTick, last.Strip.EditCursorTick);
                Assert.Equal(44, last.FirstLane);
                Assert.Equal(1321, last.TickSpan); // No editor profile: B3 is the zoom fallback.
                Assert.False(last.ShowTracks);
                Assert.Equal(371, last.TracksWidth);
                Assert.Equal(count - 1, session.Workspaces.OfType<LazyWorkspaceViewModel>().Count());
                Assert.Equal(1, session.EditorStates.SubscriberCount);
                Assert.Equal(count + 1, session.EditorStates.EntryCount);
                last.TracksWidth = 397;
                timer.Restart();
                var result = await session.SaveCopyAsync(copy, overwriteAuthorized: false);
                double save = timer.Elapsed.TotalMilliseconds;
                long saved = GC.GetTotalAllocatedBytes();
                Assert.Empty(result.OmittedPresentationSections ?? []);
                Assert.False(session.Document!.IsModified);
                Assert.Equal(count - 1, session.Workspaces.OfType<LazyWorkspaceViewModel>().Count());
                var first = session.OpenSegment(strips[0].SegmentId);
                Assert.Equal(397, first.TracksWidth);
                Assert.Equal(strips[0].EditCursorTick, first.Strip.EditCursorTick);
                Assert.Equal(44, first.FirstLane);
                Assert.Equal(1321, first.TickSpan); // A stale sibling cannot override it.
                await session.CloseProjectAsync();
                await using var reopened = await packages.OpenAsync(copy);
                Assert.Empty(reopened.Diagnostics);
                var restored = reopened.Presentation;
                Assert.Equal(397, Assert.Single(restored.WorkspaceState!.TrackSidebars).Width);
                Assert.Equal(strips, restored.WorkspaceState.SegmentStrips);
                Assert.Equal(state.Navigation.Tabs, restored.Navigation!.Tabs);
                Assert.Equal(keys[^1], restored.Navigation.ActiveTab);
                output.WriteLine($"TRACK-g {count} segments {round}: open={open:F2} ms, copy={save:F2} ms, allocated={opened-before}/{saved-opened} B.");
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task SuspendedSiblingCannotPublishLateSidebarWrites()
    {
        await using var session = await CreateSession();
        var track = session.Project!.Tracks.Single();
        session.Execute(CreateSegment(track.Id, 2304, 768));
        var first = session.OpenSegment(track.Segments[0].Id);
        first.TracksWidth = 318;
        var second = session.OpenSegment(track.Segments[1].Id);
        Assert.True(first.IsPresentationSuspended);
        second.ShowTracks = false;
        second.TracksWidth = 402;
        first.TracksColumnWidth = new(281);
        Assert.False(second.ShowTracks);
        Assert.Equal(402, second.TracksWidth);
        session.ActiveWorkspace = first;
        Assert.False(first.ShowTracks);
        Assert.Equal(402, first.TracksWidth);
        Assert.False(session.EditorStates.Freeze().Profiles.Single().Value.Value.TracksVisible);
    }
}
