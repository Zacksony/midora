using System.IO;
using System.Windows.Input;
using Midora.Desktop.Presentation.Interaction;
using Midora.Application;
using Midora.Common;
using Midora.Compiler;
using Midora.Domain;
using Midora.Desktop.Presentation.Controls;
using Midora.Persistence;
using Xunit;
using Xunit.Abstractions;
using static Midora.Domain.ProjectGraphConstruction;

namespace Midora.Desktop.Tests;

[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class TrackAcceptanceSampleTests(ITestOutputHelper output)
{
    // Write only disposable copies to a fresh directory when explicitly requested.
    // Normal test runs exercise the same writer and desktop cold-open path in isolation.
    [Fact]
    public async Task FirstTrackAcceptanceSampleRoundTripsAndActivatesCroppedLogicalSegment()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(dir.FullName, "TRACK-b.midora");
            using var p = new MidoraProject(384);
            static EventInstrument Instrument(MidoraProject p, string name, MidoraColor color)
            {
                var i = EventInstrumentLibrary.Create(p, name);
                i.RootNote = 60;
                i.TemplateLengthTicks = 384;
                i.Color = color;
                i.SubVoices.Single().Events.Add(TemplateEvent.Note(p, 0, 384, 60, 100));
                return i;
            }
            var primary = Instrument(p, "Piano", new(112, 160, 212));
            var other = Instrument(p, "Contrast", new(208, 137, 79));
            var expression = new LogicalParameterDefinition(p)
            {
                Name = "Expression", Type = LogicalParameterType.Integer, Maximum = 127, DisplayMaximum = 127, DefaultValue = 100
            };
            primary.LogicalParameters.Add(expression);
            primary.ParameterMappings.Add(new(p)
            {
                ParameterId = expression.Id, SubVoiceId = primary.SubVoices[0].Id,
                Target = MidiValueTarget.ControlChange(11)
            });

            LogicalTrack Logical(string name, EventInstrument instrument)
            {
                var track = new LogicalTrack(p) { Name = name };
                AddIndependentLogicalTrack(p, track, instrument.Id);
                return track;
            }
            Segment Part(LogicalTrack owner, long from, long until, int key, long crop = 0)
            {
                var s = new Segment(p) { ProjectStartTick = from, LengthTicks = until - from, ContentOffsetTick = crop };
                owner.Segments.Add(s);
                if (crop > 0) s.Notes.Add(new(p) { StartTick = 0, LengthTicks = 48, Note = 56, Velocity = 96 });
                s.Notes.Add(new(p) { StartTick = crop, LengthTicks = 72, Note = key, Velocity = 102 });
                s.Notes.Add(new(p) { StartTick = crop + 192, LengthTicks = 72, Note = key + 3, Velocity = 94 });
                return s;
            }
            PureMidiTrack Midi(string name, MidiChannelRoot? shared = null, bool fixedRoute = false)
            {
                var track = new PureMidiTrack(p) { Name = name,
                    Color = new(82, (byte)(117 + p.PureMidiTracks.Count * 14), 148) };
                AddPureMidiTrack(p, shared ?? new(p)
                {
                    Name = name, RoutingMode = fixedRoute ? MidiChannelRootRoutingMode.Fixed : MidiChannelRootRoutingMode.Auto
                }, track, addRoot: shared == null);
                return track;
            }
            MidiSegment Phrase(PureMidiTrack track, long start, int key, int length = 384)
            {
                var s = new MidiSegment(p) { ProjectStartTick = start, LengthTicks = length };
                track.Segments.Add(s);
                s.Notes.Add(new(p) { StartTick = 48, Key = key, LengthTicks = 144, NoteOnVelocity = 96 });
                s.Notes.Add(new(p) { StartTick = 240, Key = key + 2, LengthTicks = 96, NoteOnVelocity = 96 });
                return s;
            }

            Part(Logical("P", other), 768, 1536, 55);
            var l = Logical("L", primary);
            var a = Part(l, 768, 1536, 60, 96);
            a.Notes.Add(new(p) { StartTick = 576, LengthTicks = 96, Note = 65, Velocity = 101 });
            a.Notes.Add(new(p) { StartTick = 816, LengthTicks = 48, Note = 62, Velocity = 96 });
            Part(l, 1546, 2304, 67);
            var c = Part(l, 2304, 3072, 64);
            var lane = new LogicalParameterLane(p) { ParameterId = expression.Id };
            lane.Points.Add(new(p, 48, 80, CurveInterpolation.Step));
            c.ParameterLanes.Add(lane);
            Part(l, 3264, 3648, 62);
            Part(l, 7680, 8064, 56);
            var m = Midi("M");
            var m1 = Phrase(m, 768, 66);
            m1.ChannelEvents.Add(new(p) { Tick = 96, Kind = DirectMidiChannelEventKind.ControlChange, Data1 = 11, Data2 = 96 });
            Phrase(m, 1344, 70, 768);
            Phrase(Midi("X"), 768, 72);
            var y = Logical("Y", other);
            Part(y, 768, 1536, 48);
            AddUnboundLogicalTrack(p, new(p) { Name = "No Segments" });
            Midi("Empty Segment").Segments.Add(new(p) { ProjectStartTick = 768, LengthTicks = 768 });
            var group = Logical("Shared L1", primary);
            var member = new LogicalTrack(p) { Name = "Shared L2" };
            AddLogicalTrack(p, member, p.EventInstrumentUsages.Single(u => group.EventInstrumentUsageId == u.Id));
            Part(group, 768, 1152, 64);
            Part(member, 1152, 1536, 65);
            var auto = Midi("Auto 1");
            Phrase(auto, 768, 62);
            Phrase(Midi("Auto 2", p.MidiChannelRoots.Single(r => r.Id == auto.MidiChannelRootId)), 1152, 69);
            var fixedTrack = Midi("Fixed 1", fixedRoute: true);
            Phrase(fixedTrack, 768, 70);
            var practice = Logical("Delete Practice", other);
            Part(practice, 768, 1152, 50);
            Part(practice, 1344, 1728, 57);
            Phrase(Midi("Fixed 2", p.MidiChannelRoots.Single(r => r.Id == fixedTrack.MidiChannelRootId)), 1152, 65);

            var set = ProjectDomainEditCommands.SetMidiInstrumentChange(m1.Id, 0, new(0, 0, 0)).Prepare(p);
            try { set.Apply(p); }
            finally { (set as IDisposable)?.Dispose(); }
            var settings = new ProjectPresentationEditorSettingsV4(new(1, 16, "1/16"), true, true, 49, 100);
            var profiles = p.ArrangementTracks.Select(row => new ProjectPresentationEditorProfileV4(
                new(ProjectPresentationWorkspaceOwnerKindV4.Track, row.TrackId),
                settings, settings, 960, 16, 0, 0, true, 180, false, 280)).ToArray();
            ProjectPresentationNavigationKeyV4 arr = new(ProjectPresentationNavigationKindV4.Arrangement);
            ProjectPresentationNavigationKeyV4 tab = new(ProjectPresentationNavigationKindV4.SegmentEditor, a.Id);
            var presentation = ProjectPresentationStateV3.Empty with
            {
                WorkspaceState = new(profiles, [new(new(ProjectPresentationWorkspaceOwnerKindV4.Segment, a.Id), 0, 48, 0)],
                    [], ProjectPresentationMonitoringV4.Empty),
                Navigation = new([arr, tab], tab, [new(arr, StartTick: 0, TickSpan: 4224),
                    new(tab, StartTick: 0, TickSpan: 960, FirstLane: 48)])
            };
            var packages = new MidoraProjectPackageV1(MidoraSoftwareVersion.InformationalVersion);
            var saved = await packages.SaveCopyAsync(p, presentation, file);
            Assert.False(saved.OmittedPresentationSections?.Count > 0);
            await using (var session = new DesktopSessionController())
            {
                await session.OpenProjectAsync(file);
                var opened = session.Project!;
                var editor = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
                Assert.Equal(a.Id, editor.ObjectId);
                Assert.True(editor.ShowTracks);
                Assert.False(editor.ObjectList.IsVisible);
                Assert.Equal(49, editor.EditorSettings.DefaultLengthTicks);
                Assert.Equal(96, editor.OperationStepTicks);
                Assert.Equal(192, session.ArrangementEditorSettings.EffectiveOperationStepTicks);
                Assert.Equal(384, session.ArrangementEditorSettings.DefaultLengthTicks);
                Assert.Equal(14, opened.ArrangementTracks.Count);
                Assert.Equal(96, opened.Tracks[1].Segments[0].ContentOffsetTick);
                Assert.Equal(1, opened.PureMidiTracks[0].Segments[0].InstrumentChanges.Count);
                editor.EditCursorTick = 288;
                var midi = session.NavigateFromTracks(editor, m.Id)!;
                Assert.Equal(m1.Id, midi.ObjectId);
                Assert.Equal(192, midi.EditCursorTick);
                session.OpenSegment(a.Id);
                editor.EditCursorTick = 576;
                Assert.Same(midi, session.NavigateFromTracks(editor, m.Id));
                using var compiler = new MidoraCompiler();
                var result = compiler.CompileFull(opened);
                Assert.True(result.IsConsumable, string.Join("; ", result.Diagnostics.Take(5).Select(d => d.Message)));
                output.WriteLine($"TRACK sample: {result.TotalNoteOnEventCount} NoteOns, {result.Diagnostics.Count} diagnostics.");
                Assert.Equal(38, result.TotalNoteOnEventCount);
                Assert.Empty(result.Diagnostics);

                // Exercise the actual project after cold-open, without ever saving changes into the fixture.
                var arrangement = session.OpenArrangement();
                Assert.Same(editor, session.OpenSegment(a.Id));
                var note = a.Notes.Single(n => n.StartTick == 288).Id;
                session.SelectWorkspaceObject(editor, note);
                Assert.False(editor.Strip.Expanded);
                Assert.Same(editor, session.OpenSegment(a.Id));
                var strip = editor.Strip;
                Assert.Equal(864, strip.Editing!.Owner.LocalEnd);
                Assert.Equal(1546, strip.Editing.Owner.NextStart);
                strip.Expanded = true;
                void CheckStarts(params int[] ticks)
                {
                    var density = new int[10000];
                    strip.Snapshot!.AccumulateOverviewDensity(density.Length, density);
                    Assert.Equal(ticks.Length, density.Sum());
                    foreach (int tick in ticks) Assert.Equal(1, density[tick]);
                }
                CheckStarts(768, 1546, 2304, 3264, 7680);
                var grid = new SegmentEditGrid(editor.OperationStepTicks, false, null);
                var left = opened.Tracks[1].Segments[1].Id;
                strip.Select(left, ModifierKeys.None);
                strip.Select(c.Id, ModifierKeys.Shift);
                void Edit(SegmentStripEditCommand command)
                {
                    Assert.True(session.ExecutePreservingWorkspaceSelection(command, editor).Changed);
                    Assert.Same(editor, session.ActiveWorkspace);
                    Assert.Equal(note, Assert.Single(editor.Selection.Ids));
                    Assert.Equal(49, editor.EditorSettings.DefaultLengthTicks);
                }
                Edit(new(new SegmentDragPlan(strip.Editing!, grid), 15));
                Assert.Equal(874, editor.RangeEndTick);
                Assert.True(strip.Selection.IdSet.SetEquals([left, c.Id]));
                await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
                session.Undo();
                Assert.Equal(864, editor.RangeEndTick);
                var copy = SegmentDragPlan.ForStrip(strip.Editing!, grid, strip.Snapshot!, strip.SelectionSnapshot,
                    left, TimelineItemEditKind.Move, true)!;
                Edit(new(copy, 2304));
                var copies = opened.Tracks[1].Segments.Where(s => s.ProjectStartTick is 3850 or 4608).ToArray();
                Assert.Equal(2, copies.Length);
                CheckStarts(768, 1546, 2304, 3264, 3850, 4608, 7680);
                Assert.True(strip.Selection.IdSet.SetEquals(copies.Select(s => s.Id)));
                Assert.Equal(80, copies[1].ParameterLanes.Single().Points.Single().Value);
                await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
                session.Undo();
                Assert.True(strip.Selection.IdSet.SetEquals([left, c.Id]));
                CheckStarts(768, 1546, 2304, 3264, 7680);
                foreach (var (start, length) in new[] { (3072, 192), (3840, 384) })
                {
                    Edit(SegmentStripEditCommand.Create(strip.Editing!, strip.Snapshot!, strip.Selection.Revision,
                        start, strip.ArrangementSettings!.DefaultLengthTicks)!);
                    Assert.Equal(length, opened.Tracks[1].Segments.Single(s => s.ProjectStartTick == start).LengthTicks);
                    session.Undo();
                }
                strip.Expanded = false;
                await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
                arrangement.SelectedArrangementTrackId = y.Id;
                int Row(MidoraId id) => opened.ArrangementTracks.FindIndex(t => t.TrackId == id) + 1;
                var drop = new TimelineLaneHeaderReorderEventArgs(Row(y.Id), Row(group.Id), true,
                    false, false, false) { Rows = editor.TrackHeaders.Rows };
                int confirmations = 0;
                var move = session.PlanTrackDrop(editor, drop, _ => { confirmations++; return true; });
                Assert.Equal(1, confirmations);
                Assert.NotNull(move);
                session.ExecutePreservingWorkspaceSelection(new SequentialProjectEditCommand(move.Name, [_ => move]), editor);
                async Task CheckRebind(bool moved)
                {
                    Assert.Same(editor, session.ActiveWorkspace);
                    Assert.Equal(l.Id, editor.TracksOwnerId);
                    Assert.Equal(y.Id, editor.TrackHeaders.SelectedTrackId);
                    Assert.Equal(note, Assert.Single(editor.Selection.Ids));
                    var row = editor.TrackHeaders.Rows!.ArrangementLanes[Row(y.Id)];
                    Assert.Equal(moved ? primary.Id : other.Id, row.ParentId);
                    Assert.Equal(moved ? 3 : 1, row.SharedGroupMemberCount);
                    if (moved) Assert.Equal(Row(member.Id) + 1, Row(y.Id));
                    else Assert.Equal(5, Row(y.Id));
                    await SegmentTrackCommandsTests.AssertCanonicalMatchesFull(session);
                }
                await CheckRebind(true);
                session.Undo();
                await CheckRebind(false);
                session.Redo();
                await CheckRebind(true);
                session.Undo();
                await CheckRebind(false);
                await session.CloseProjectAsync();
            }
            WriteCopies("MIDORA_TRACK_UAT_DIRECTORY", "TRACK-b");
            WriteCopies("MIDORA_TRACK_STRIP_UAT_DIRECTORY", "TRACK-d");
            if (Environment.GetEnvironmentVariable("MIDORA_TRACK_FINAL_UAT_DIRECTORY") is { Length: > 0 } finalRoot)
            {
                WriteCopies("MIDORA_TRACK_FINAL_UAT_DIRECTORY", "TRACK-g");
                using var source = new MidoraProject(768);
                var incoming = new PureMidiTrack(source) { Name = "Source 768" };
                AddPureMidiTrack(source, new(source) { Name = "Source", RoutingMode = MidiChannelRootRoutingMode.Auto },
                    incoming, addRoot: true);
                var phrase = new MidiSegment(source) { ProjectStartTick = 0, LengthTicks = 768 };
                incoming.Segments.Add(phrase);
                phrase.Notes.Add(new(source) { StartTick = 48, Key = 69, LengthTicks = 144, NoteOnVelocity = 96 });
                var sourcePath = Path.Combine(finalRoot, "TRACK-g-source-768.midora");
                await packages.SaveCopyAsync(source, sourcePath);
                using var checkSource = await packages.OpenAsync(sourcePath);
                Assert.Empty(checkSource.Diagnostics);
                Assert.Equal(768, checkSource.Project.TicksPerQuarterNote);
                Assert.Equal(768, Assert.Single(Assert.Single(checkSource.Project.PureMidiTracks).Segments).LengthTicks);
            }
            if (Environment.GetEnvironmentVariable("MIDORA_TRACK_RICH_UAT_DIRECTORY") is { Length: > 0 } directory)
            {
                if (!Path.IsPathFullyQualified(directory) || Directory.Exists(directory))
                    throw new IOException("Choose a fresh, absolute TRACK verification directory.");
                Directory.CreateDirectory(directory);
                int schema = PersistenceContractV4.ProjectPresentationSchemaVersion;
                string name = $"TRACK-{schema}-Views";
                var b = new ProjectPresentationNavigationKeyV4(ProjectPresentationNavigationKindV4.SegmentEditor, l.Segments[1].Id);
                var mTab = new ProjectPresentationNavigationKeyV4(ProjectPresentationNavigationKindV4.SegmentEditor, m1.Id);
                var rich = presentation with
                {
                    TrackOnionPresets = [new(l.Id, true, .33, [m.Id])],
                    WorkspaceState = presentation.WorkspaceState! with
                    {
                        Monitoring = new([practice.Id], [], [], []),
                        TrackSidebars = [new(l.Id, true, 342), new(m.Id, false, 280)],
                        SegmentStrips = [new(a.Id, true, 147, 405, 4032, 2688),
                            new(l.Segments[1].Id, false, 133, 600, 1728, 0)],
                        Profiles = profiles.Select(row => row.Owner.Id != m.Id ? row : row with
                            { ListVisible = true, ListWidth = 320, LanesVisible = false }).ToArray()
                    },
                    Navigation = new([arr, tab, b, mTab], tab, [.. presentation.Navigation!.Views,
                        new(b, StartTick: 120, TickSpan: 960, FirstLane: 39),
                        new(mTab, StartTick: 100, TickSpan: 960, FirstLane: 52)])
                };
                var richPath = Path.Combine(directory, name + ".midora");
                var result = await packages.SaveCopyAsync(p, rich, richPath);
                Assert.Empty(result.OmittedPresentationSections ?? []);
                using var check = await packages.OpenAsync(richPath);
                Assert.Empty(check.Diagnostics);
                Assert.Equal(4, check.Presentation.Navigation!.Tabs.Count);
                Assert.Single(check.Presentation.TrackOnionPresets);
                Assert.Single(check.Presentation.WorkspaceState!.Monitoring.MutedTrackIds);
                Assert.Equal(2, check.Presentation.WorkspaceState.TrackSidebars.Count);
                Assert.Equal(2, check.Presentation.WorkspaceState.SegmentStrips.Count);
                File.Copy(richPath, Path.Combine(directory, name + "-clean.midora"));
            }

            void WriteCopies(string variable, string name)
            {
                if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } folder) return;
                if (!Path.IsPathFullyQualified(folder) || Directory.Exists(folder))
                    throw new IOException("Choose a fresh, absolute TRACK verification directory.");
                Directory.CreateDirectory(folder);
                File.Copy(file, Path.Combine(folder, name + ".midora"));
                File.Copy(file, Path.Combine(folder, name + "-clean.midora"));
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    // Compile this verification entry with the unmodified schema-4 reader
    // before updating it, then reuse those binaries on a schema-5 fixture.
    [Fact]
    public async Task OptInReadTrackCrossVersionSample()
    {
        if (Environment.GetEnvironmentVariable("MIDORA_TRACK_VERSION_PROBE") is not { Length: > 0 } file) return;
        var packages = new MidoraProjectPackageV1(MidoraSoftwareVersion.InformationalVersion);
        using var opened = await packages.OpenAsync(file);
        Assert.False(opened.IsModified || opened.RequiresFormatUpgrade);
        Assert.Equal(4, opened.SourceFileFormatVersion);
        Assert.Equal(14, opened.Project.ArrangementTracks.Count);
        using var compiler = new MidoraCompiler();
        var result = compiler.CompileFull(opened.Project);
        Assert.True(result.IsConsumable);
        Assert.Equal(38, result.TotalNoteOnEventCount);
        Assert.Empty(result.Diagnostics);
        int reader = PersistenceContractV4.ProjectPresentationSchemaVersion;
        using var archive = System.IO.Compression.ZipFile.OpenRead(file);
        using var metadata = archive.GetEntry("settings/project-presentation.json")!.Open();
        using var json = System.Text.Json.JsonDocument.Parse(metadata);
        int schema = json.RootElement.GetProperty("schemaVersion").GetInt32();
        bool fallback = reader < schema;
        Assert.Equal(fallback, opened.IsPresentationModified);
        if (fallback)
        {
            Assert.Equal("MIDORA-PERSIST-PRESENTATION-RECOVERED", Assert.Single(opened.Diagnostics).Code);
            Assert.Empty(opened.Presentation.TrackOnionPresets);
            Assert.Equal(ProjectPresentationNavigationKindV4.Arrangement, Assert.Single(opened.Presentation.Navigation!.Tabs).Kind);
        }
        else
        {
            Assert.Empty(opened.Diagnostics);
            Assert.Single(opened.Presentation.TrackOnionPresets);
            Assert.Equal(4, opened.Presentation.Navigation!.Tabs.Count);
            Assert.Single(opened.Presentation.WorkspaceState!.Monitoring.MutedTrackIds);
            var temp = Directory.CreateTempSubdirectory();
            try
            {
                byte[] original = await File.ReadAllBytesAsync(file);
                string local = Path.Combine(temp.FullName, "original.midora");
                string copy = Path.Combine(temp.FullName, "copy.midora");
                await File.WriteAllBytesAsync(local, original);
                await using var session = new DesktopSessionController();
                await session.OpenProjectAsync(local);
                var active = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
                var current = session.Project!;
                var l = current.Tracks.Single(track => track.Name == "L");
                var m = current.PureMidiTracks.Single(track => track.Name == "M");
                Assert.Equal(l.Segments[0].Id, active.ObjectId);
                Assert.True(session.IsTrackMuted(current.Tracks.Single(track => track.Name == "Delete Practice").Id));
                Assert.Equal(2, session.Workspaces.OfType<LazyWorkspaceViewModel>().Count());
                Assert.True(active.ShowTracks);
                if (schema == 4)
                {
                    Assert.Equal(TimelineSurface.ArrangementLaneHeaderWidth, active.TracksWidth);
                    Assert.False(active.Strip.Expanded);
                    Assert.Null(active.Strip.View);
                    active.TracksWidth = 342;
                    active.Strip.Expanded = true;
                    active.Strip.EditCursorTick = 2688;
                }
                else
                {
                    Assert.Equal(342, active.TracksWidth);
                    Assert.True(active.Strip.IsPresented);
                    Assert.Equal(new SegmentStripView(true, 147, 405, 4032, 2688), active.Strip.View);
                }
                var changed = active.Strip.View;
                var midi = session.OpenSegment(m.Segments[0].Id);
                Assert.True(midi.ObjectList.IsVisible);
                Assert.False(midi.IsLowerEditorVisible);
                Assert.Equal(schema == 4, midi.ShowTracks);
                session.OpenSegment(l.Segments[0].Id);
                var saved = await session.SaveCopyAsync(copy, false);
                Assert.Empty(saved.OmittedPresentationSections ?? []);
                await session.CloseProjectAsync();
                Assert.Equal(original, await File.ReadAllBytesAsync(local));
                await session.OpenProjectAsync(copy);
                active = Assert.IsType<TimelineWorkspaceViewModel>(session.ActiveWorkspace);
                Assert.Equal(342, active.TracksWidth);
                Assert.Equal(changed, active.Strip.View);
                Assert.Equal(4, session.Workspaces.Count);
                Assert.False(session.Document!.IsModified);
                Assert.Equal(38, (await session.Document.Compilation.EnsureCurrentCompilationAsync()).TotalNoteOnEventCount);
                await session.CloseProjectAsync();
            }
            finally { temp.Delete(recursive: true); }
        }
        output.WriteLine($"reader={reader}, schema={schema}, source={Path.GetFileName(file)}, notes={result.TotalNoteOnEventCount}, " +
            $"recovered={opened.IsPresentationModified}, tabs={opened.Presentation.Navigation?.Tabs.Count ?? 0}");
    }
}
