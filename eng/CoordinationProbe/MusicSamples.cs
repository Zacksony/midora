using System.Reflection;
using Midora.Application;
using Midora.Domain;
using Midora.Persistence;

namespace Midora.CoordinationProbe;

internal static class MusicSamples
{
    internal static async Task<int> WriteAsync()
    {
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "UAT-C2-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        await CreatePairAsync(directory);
        return 0;
    }

    internal static async Task<int> WriteTrioAsync(bool includeTiming = false)
    {
        var name = (includeTiming ? "UAT-C3h-" : "UAT-C3-") + Guid.NewGuid().ToString("N")[..8];
        string directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, name)).FullName;
        await CreateTrioAsync(directory);
        if (includeTiming) await CreateTimingAsync(directory);
        return 0;
    }

    internal static async Task CreateTimingAsync(string directory)
    {
        var version = typeof(MusicSamples).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var packages = new MidoraProjectPackageV1(version);
        using var project = new MidoraProject(960);
        foreach (var name in new[] { "Clock", "Collapse" })
        {
            var host = EventInstrumentLibrary.Create(project, name);
            host.RequiresChannelIsolation = true;
            var voice = host.SubVoices.Single();
            if (name == "Clock")
            {
                var function = new CSharpMappingFunction(project) { Name = "Clock dynamics", Body = "value + context.TemplateTick / 120" };
                function.DeclaredContextFields.Add("TemplateTick");
                host.MappingFunctions.Add(function);
                var chain = voice.GetOrCreateEventMapping(new(TemplateEventKind.Note, 0, TemplateEventMappingParameter.Value)).Steps;
                chain.Add(new(project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = function.Id });
            }
            else
            {
                host.LoopStartTick = 1;
                host.LoopEndTick = 2;
            }
            voice.Events.Add(TemplateEvent.Note(project, name == "Clock" ? 120 : 0, 120, 60, 90));
            var track = new LogicalTrack(project) { Name = name };
            ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, host.Id);
            Segment segment = new(project) { LengthTicks = 960 };
            track.Segments.Add(segment);
            segment.Notes.Add(new LogicalNote(project) { Note = 60, Velocity = 100, LengthTicks = 480 });
        }
        string path = Path.Combine(directory, "D-960.midora");
        if (File.Exists(path)) throw new IOException("Choose a new, empty sample directory.");
        await packages.SaveCopyAsync(project, ProjectPresentationStateV3.Empty, path);
        await using var reopened = await packages.OpenAsync(path);
        using var compiler = new Midora.Compiler.MidoraCompiler();
        var result = compiler.CompileFull(reopened.Project);
        if (!result.IsConsumable || reopened.Project.EventInstruments[1].LoopEndTick != 2 ||
            reopened.Project.EventInstruments[0].MappingFunctions.Single().DeclaredContextFields.Single() != "TemplateTick")
            throw new InvalidDataException("C3h sample round trip failed.");
        Console.WriteLine("Verified: " + path);
    }

    internal static async Task CreateTrioAsync(string directory)
    {
        var version = typeof(MusicSamples).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var packages = new MidoraProjectPackageV1(version);
        foreach (var name in new[] { "A-480", "B-480", "C-960" })
        {
            bool source = name == "A-480", converted = name == "C-960";
            using var project = new MidoraProject(converted ? 960 : 480);
            var host = EventInstrumentLibrary.Create(project, "Orbit");
            host.RequiresChannelIsolation = true;
            host.LoopStartTick = 120;
            host.LoopEndTick = 360;
            host.RootNote = source ? 60 : 48;
            var voice = host.SubVoices.Single();
            voice.Events.Add(new(project) { Kind = TemplateEventKind.Note, Number = host.RootNote, LengthTicks = 360, Value = 100 });
            var function = new CSharpMappingFunction(project) { Name = "Dynamics", Body = source ? "value * 0.9" : "value * 0.5" };
            host.MappingFunctions.Add(function);
            var parameter = new LogicalParameterDefinition(project) { Name = "Expression", Type = LogicalParameterType.Integer, Maximum = 127 };
            host.LogicalParameters.Add(parameter);
            var route = new LogicalParameterMapping(project) { ParameterId = parameter.Id, SubVoiceId = voice.Id,
                Target = MidiValueTarget.ControlChange(11) };
            host.ParameterMappings.Add(route);
            var chain = voice.GetOrCreateEventMapping(new(TemplateEventKind.Note, 0, TemplateEventMappingParameter.Value)).Steps;
            chain.Add(new(project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = function.Id });
            route.Steps.Add(new(project) { Operation = MappingOperation.CustomCSharp, MappingFunctionId = function.Id });
            var logical = new LogicalTrack(project) { Name = $"{name} Orbit" };
            ProjectGraphConstruction.AddIndependentLogicalTrack(project, logical, host.Id);
            Segment phrase = new(project) { LengthTicks = 1920 };
            logical.Segments.Add(phrase);
            phrase.Notes.Add(new LogicalNote(project) { Note = 60, Velocity = 100, LengthTicks = 720 });
            if (source)
            {
                var lane = new LogicalParameterLane(project) { ParameterId = parameter.Id };
                lane.Points.Add(new(project, 48, 100, CurveInterpolation.Step));
                phrase.ParameterLanes.Add(lane);
            }
            var track = new PureMidiTrack(project) { Name = $"{name} Fixed", Color = source ? new(76, 152, 188) : new(182, 125, 72) };
            ProjectGraphConstruction.AddPureMidiTrack(project, new(project)
                { Name = "Fixed", RoutingMode = MidiChannelRootRoutingMode.Fixed }, track, addRoot: true);
            MidiSegment segment = new(project) { LengthTicks = 3840 };
            track.Segments.Add(segment);
            if (source)
            {
                segment.Notes.Add(new(project) { Key = 60, LengthTicks = 120, NoteOnVelocity = 100 });
                segment.Notes.Add(new(project) { StartTick = 240, Key = 64, LengthTicks = 60, NoteOnVelocity = 80 });
            }
            if (converted)
                segment.Notes.Add(new(project) { StartTick = 1000, Key = 55, LengthTicks = 50, NoteOnVelocity = 40 });
            else ProjectDomainEditCommands.SetMidiInstrumentChange(segment.Id, 600, new(0, 0, 12)).Prepare(project).Apply(project);
            ProjectPresentationWorkspaceOwnerV4 t = new(ProjectPresentationWorkspaceOwnerKindV4.Track, track.Id);
            ProjectPresentationWorkspaceOwnerV4 s = new(ProjectPresentationWorkspaceOwnerKindV4.Segment, segment.Id);
            ProjectPresentationEditorSettingsV4 settings = new(new(1, 16, "1/16"), false, true, 96, 100);
            ProjectPresentationNavigationKeyV4 arr = new(ProjectPresentationNavigationKindV4.Arrangement);
            ProjectPresentationNavigationKeyV4 tab = new(ProjectPresentationNavigationKindV4.SegmentEditor, segment.Id);
            var presentation = ProjectPresentationStateV3.Empty with
            {
                WorkspaceState = new([new(t, settings, settings, 960, 12, 0, 0, true, 180, false, 280)],
                    [new(s, converted ? 880 : 0, 49, 0)], [], ProjectPresentationMonitoringV4.Empty),
                Navigation = new([arr, tab], arr, [new(tab, StartTick: converted ? 880 : 0, TickSpan: 960, FirstLane: 49)])
            };
            string path = Path.Combine(directory, name + ".midora");
            if (File.Exists(path)) throw new IOException("Choose a new, empty sample directory.");
            var result = await packages.SaveCopyAsync(project, presentation, path);
            await using var reopened = await packages.OpenAsync(path);
            var midi = reopened.Project.PureMidiTracks.Single().Segments.Single();
            if (result.OmittedPresentationSections?.Count > 0 || reopened.Presentation.Navigation?.ActiveTab != arr
                || midi.Notes.Count != (source ? 2 : converted ? 1 : 0) || midi.InstrumentChanges.Count != (converted ? 0 : 1))
                throw new InvalidDataException("C3 sample round trip failed.");
            Console.WriteLine("Verified: " + path);
        }
    }

    internal static async Task CreatePairAsync(string directory)
    {
        var version = typeof(MusicSamples).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var packages = new MidoraProjectPackageV1(version);
        foreach (var (name, source) in new[] { ("A", true), ("B", false) })
        {
            using var project = new MidoraProject(480);
            void Apply(IProjectEditCommand command) => command.Prepare(project).Apply(project);
            Apply(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot($"C2 – {name}"));
            var track = project.PureMidiTracks.Single();
            Apply(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 0, 1920));
            var segment = track.Segments.Single();
            void Row(long tick, int key, int gate, int velocity, int value)
            {
                Apply(ProjectDomainEditCommands.CreateDirectMidiNote(segment.Id, tick, gate, key, velocity));
                Apply(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(segment.Id, tick,
                    DirectMidiChannelEventKind.ControlChange, 11, value));
            }
            if (source)
            {
                Row(24, 60, 96, 100, 40);
                Row(72, 64, 48, 80, 90);
            }
            else Row(480, 60, 24, 50, 12);
            ProjectPresentationWorkspaceOwnerV4 t = new(ProjectPresentationWorkspaceOwnerKindV4.Track, track.Id);
            ProjectPresentationWorkspaceOwnerV4 s = new(ProjectPresentationWorkspaceOwnerKindV4.Segment, segment.Id);
            ProjectPresentationEditorSettingsV4 settings = new(new(1, 16, "1/16"), false, true, 96, 100);
            ProjectPresentationLaneKeyV4 cc = new(3, null, (int)DirectMidiChannelEventKind.ControlChange, 11);
            ProjectPresentationNavigationKeyV4 arr = new(ProjectPresentationNavigationKindV4.Arrangement);
            ProjectPresentationNavigationKeyV4 tab = new(ProjectPresentationNavigationKindV4.SegmentEditor, segment.Id);
            var presentation = ProjectPresentationStateV3.Empty with
            {
                WorkspaceState = new([new(t, settings, settings, 1440, 12, 0, 0, true, 180, false, 280)],
                    [new(s, 0, 49, 0)], [new(s, cc, [new(cc, false, 0, 1)], [cc])], ProjectPresentationMonitoringV4.Empty),
                Navigation = new([arr, tab], tab, [new(tab, StartTick: 0, TickSpan: 1440, FirstLane: 49,
                    LowerEditorVisible: true, LowerEditorHeight: 180)])
            };
            string path = Path.Combine(directory, name + ".midora");
            var result = await packages.SaveCopyAsync(project, presentation, path);
            await using var reopened = await packages.OpenAsync(path);
            var midi = reopened.Project.PureMidiTracks.Single().Segments.Single();
            if (result.OmittedPresentationSections?.Count > 0 || reopened.Presentation.Navigation?.ActiveTab != tab
                || reopened.Presentation.WorkspaceState?.Lanes.Single().Active != cc
                || midi.Notes.Count != (source ? 2 : 1) || midi.ChannelEvents.Count != midi.Notes.Count)
                throw new InvalidDataException("C2 sample round trip failed.");
            Console.WriteLine("Verified: " + path);
        }
    }
}
