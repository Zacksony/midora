using System.Reflection;
using Midora.Application;
using Midora.Domain;
using Midora.Persistence;
using Lane = Midora.Persistence.ProjectPresentationLaneKeyV4;
using Owner = Midora.Persistence.ProjectPresentationWorkspaceOwnerV4;
using Tab = Midora.Persistence.ProjectPresentationNavigationKeyV4;

namespace Midora.CoordinationProbe;

/// <summary>Small, disposable projects for UAT-EP-05/06. Does not open a desktop or a shared slot.</summary>
internal sealed class BatchIIISamples(MidoraProject project)
{
    private readonly List<Tab> _tabs = [new(ProjectPresentationNavigationKindV4.Arrangement)];
    private readonly List<ProjectPresentationNavigationViewV4> _views = [];
    private readonly List<ProjectPresentationEditorProfileV4> _profiles = [];
    private readonly List<ProjectPresentationEditorLocalViewV4> _locals = [];
    private readonly List<ProjectPresentationLaneMemoryV4> _lanes = [];
    private static Lane CC(int number) => new(3, null, (int)DirectMidiChannelEventKind.ControlChange, number);
    private static Lane VoiceCC(int number) => new(5, null, (int)MidiValueKind.ControlChange, number);
    private static Lane Program => new(3, null, (int)DirectMidiChannelEventKind.ProgramChange, 0);
    private static Lane Bend => new(3, null, (int)DirectMidiChannelEventKind.PitchBend, 0);

    private void TabState(Owner profile, Owner local, Lane[] keys, bool list = true,
        int span = 192, int left = 0, bool newTab = true)
    {
        var voice = local.InstrumentId is not null;
        ProjectPresentationEditorSettingsV4 settings = new(new(1, 16, "1/16"), false, true, 24, 90);
        _profiles.Add(new(profile, settings, settings, span, 12, 0, 0, true, 190, list, 390));
        _locals.Add(new(local, left, 55, 0));
        _lanes.Add(new(local, keys[0], keys.Select(k => new ProjectPresentationLaneTargetV4(k, false, 0, 1)).ToArray(),
            keys.Where(k => k.Type == 3).ToArray()));
        if (!newTab) return;
        Tab tab = voice ? new(ProjectPresentationNavigationKindV4.EventInstrumentEditor, local.InstrumentId)
            : new(ProjectPresentationNavigationKindV4.SegmentEditor, local.Id);
        _tabs.Add(tab);
        _views.Add(new(tab, Page: voice ? 1 : null, SecondaryId: voice ? local.Id : null,
            PrimaryFilter: voice ? 2 : null, StartTick: left, TickSpan: span, FirstLane: 55,
            LowerEditorVisible: true, LowerEditorHeight: 190));
    }

    private void Apply(IProjectEditCommand command) => command.Prepare(project).Apply(project);

    private MidiSegment Midi(string name, Lane[] lanes, bool list = true, int span = 192)
    {
        Apply(ProjectDomainEditCommands.CreatePureMidiTrackWithNewRoot(name));
        var track = project.PureMidiTracks[^1];
        Apply(ProjectDomainEditCommands.CreateMidiSegment(track.Id, 0, 1920));
        var segment = track.Segments.Single();
        TabState(new(ProjectPresentationWorkspaceOwnerKindV4.Track, track.Id),
            new(ProjectPresentationWorkspaceOwnerKindV4.Segment, segment.Id), lanes, list, span);
        return segment;
    }

    private void Control(MidiSegment segment, int tick, int cc, int value) =>
        Apply(ProjectDomainEditCommands.CreateDirectMidiChannelEvent(segment.Id, tick,
            DirectMidiChannelEventKind.ControlChange, cc, value));

    private void Note(MidiSegment segment, int tick, int key, int gate, int velocity) =>
        Apply(ProjectDomainEditCommands.CreateDirectMidiNote(segment.Id, tick, gate, key, velocity));

    private EventInstrument Host(string name)
    {
        var host = EventInstrumentLibrary.Create(project, name);
        host.TemplateLengthTicks = 192;
        host.SubVoices.Single().Name = "Voice A";
        return host;
    }

    private SubVoice Voice(string name, Lane[] lanes, int span = 192, int left = 0, bool two = false)
    {
        var host = Host(name);
        var voice = host.SubVoices.Single();
        Owner id = new(ProjectPresentationWorkspaceOwnerKindV4.SubVoice, voice.Id, host.Id);
        TabState(id, id, lanes, true, span, left);
        if (two)
        {
            var second = new SubVoice(project) { Name = "Voice B" };
            host.SubVoices.Add(second);
            second.Events.Add(TemplateEvent.ControlChange(project, 48, 11, 38));
            Owner other = new(ProjectPresentationWorkspaceOwnerKindV4.SubVoice, second.Id, host.Id);
            TabState(other, other, lanes, newTab: false);
        }
        return voice;
    }

    private sealed record Param(string Name, (int Tick, double Value)[] Rows, int Minimum = 0,
        int Maximum = 127, bool Real = false, string? On = null, bool Created = true);

    private void Logical(string name, Param[] parameters, bool list = true)
    {
        var host = Host(name + " instrument");
        var track = new LogicalTrack(project) { Name = name };
        ProjectGraphConstruction.AddIndependentLogicalTrack(project, track, host.Id);
        var segment = new Segment(project) { LengthTicks = 1920 };
        track.Segments.Add(segment);
        List<Lane> keys = [];
        foreach (var param in parameters)
        {
            var def = new LogicalParameterDefinition(project)
            {
                Name = param.Name, Minimum = param.Minimum, DisplayMinimum = param.Minimum,
                Maximum = param.Maximum, DisplayMaximum = param.Maximum,
                Type = param.On is not null ? LogicalParameterType.Enum :
                    param.Real ? LogicalParameterType.Double : LogicalParameterType.Integer
            };
            if (param.On is not null)
            {
                def.EnumItems.Add(new(project) { Name = "Off" });
                def.EnumItems.Add(new(project) { Name = param.On });
            }
            host.LogicalParameters.Add(def);
            if (!param.Created) continue;
            var lane = new LogicalParameterLane(project) { ParameterId = def.Id };
            foreach (var (tick, value) in param.Rows)
                lane.Points.Add(new(project, tick, value, CurveInterpolation.Step));
            segment.ParameterLanes.Add(lane);
            keys.Add(new(2, def.Id, 0, 0));
        }
        TabState(new(ProjectPresentationWorkspaceOwnerKindV4.Track, track.Id),
            new(ProjectPresentationWorkspaceOwnerKindV4.Segment, segment.Id), [.. keys], list);
    }

    private void Build(string name)
    {
        switch (name)
        {
            case "05a-Routes":
            {
                var m = Midi("Route", [CC(11), CC(74), new(4, null, 0, 0)]);
                Control(m, 24, 11, 0);
                Control(m, 48, 11, 64);
                Control(m, 72, 11, 127);
                m.OpaqueEvents.Add(new(project) { Tick = 144, Kind = OpaqueMidiEventKind.Meta, MetaType = 1,
                    Payload = [65], Order = 100 });
                Midi("Other", [CC(7)]);
                Logical("NoLane", [new("Dormant", [], Created: false), new("Live", [(120, 31)])]);
                break;
            }
            case "05b-Source":
            case "05b-Target":
            {
                bool source = name.EndsWith("Source", StringComparison.Ordinal);
                var m = Midi("M", [CC(11)]);
                if (source)
                {
                    Control(m, 24, 11, 21);
                    Control(m, 72, 11, 41);
                }
                Logical("L", [new("Amount", source ? [(24, 31), (72, 51)] : [])]);
                var v = Voice("S", [VoiceCC(11)]);
                if (source)
                {
                    v.Events.Add(TemplateEvent.ControlChange(project, 24, 11, 61));
                    v.Events.Add(TemplateEvent.ControlChange(project, 72, 11, 81));
                }
                else v.Events.Add(TemplateEvent.ControlChange(project, 160, 11, 19));
                break;
            }
            case "05b-Edge":
                Control(Midi("One", [CC(11)]), 24, 11, 47);
                Voice("Edge", [VoiceCC(11)], 48, 166).Events.Add(TemplateEvent.ControlChange(project, 176, 11, 85));
                break;
            case "05c-Anchor":
                Logical("Multi", [new("Low", [(0, -5), (48, 160)], -10, 180), new("Mid", [(24, 60)], -10, 180)]);
                Logical("Tie", [new("One", [(24, 58)]), new("Two", [(24, 72)])]);
                Midi("Into", [CC(11)]);
                break;
            case "05c-Dense":
            {
                var m = Midi("Dense", [CC(11), CC(7)]);
                Control(m, 0, 11, 32);
                Control(m, 1, 7, 88);
                break;
            }
            case "05d-Program":
            {
                Control(Midi("Input", [CC(11)]), 24, 11, 77);
                var m = Midi("Wrapped", [Program, CC(0), CC(32)]);
                Apply(ProjectDomainEditCommands.SetMidiInstrumentChange(m.Id, 0, new(1, 2, 12)));
                Voice("Pair", [new(5, null, (int)MidiValueKind.BankMsb, 0),
                    new(5, null, (int)MidiValueKind.BankLsb, 0)]).Events.Add(TemplateEvent.Bank(project, 0, 33, 55));
                Midi("Scalar", [CC(11)]);
                break;
            }
            case "05d-Enum":
                Logical("Enum", [new("Switch", [(24, 0), (72, 1)], 0, 1, On: "On"),
                    new("Match", [], 0, 1, On: "On"), new("Mismatch", [], 0, 1, On: "High")]);
                break;
            case "05e-Values":
                Control(Midi("Tone", [CC(74)]), 24, 74, 64);
                Midi("Output", [CC(11), Bend]);
                Logical("Signed", [new("Signed", [(24, 0)], -8192, 8191)]);
                Logical("Real", [new("Fine", [(24, -0.2), (48, 0.5), (72, 127.2)], -1, 128, true)]);
                break;
            case "06a-Locate":
            {
                var m = Midi("Find", [CC(11), Program, CC(0), CC(32)], false, 960);
                for (int i = 0; i < 80; i++)
                    Note(m, 12 * i, i == 40 ? 60 : 67, 9, 90);
                Control(m, 480, 11, 48);
                Apply(ProjectDomainEditCommands.SetMidiInstrumentChange(m.Id, 480, new(1, 2, 12)));
                Logical("FindL", [new("Amount", [(24, 91), (72, 29)])], false);
                break;
            }
            case "06b-Fields":
            {
                var m = Midi("Fields", [CC(74), CC(11), Program, CC(0), CC(32)]);
                Note(m, 0, 60, 12, 90);
                Note(m, 24, 60, 12, 100);
                Note(m, 48, 64, 24, 100);
                Note(m, 72, 60, 12, 100);
                Note(m, 96, 60, 24, 70);
                Control(m, 24, 74, 64);
                Control(m, 72, 74, 65);
                Control(m, 96, 11, 0);
                Apply(ProjectDomainEditCommands.SetMidiInstrumentChange(m.Id, 120, new(1, 2, 12)));
                Logical("Choices", [new("Switch", [(0, 0), (24, 1), (48, 0)], 0, 1, On: "On")]);
                var v = Voice("Pairs", [new(5, null, (int)MidiValueKind.PitchBendRangeSemitones, 0),
                    new(5, null, (int)MidiValueKind.PitchBendRangeCents, 0)]);
                v.Events.Add(TemplateEvent.Bank(project, 12, 3, 5));
                v.Events.Add(new(project) { Kind = TemplateEventKind.PitchBendRange, Tick = 48, Value = 2, SecondaryValue = 25 });
                v.Events.Add(new(project) { Kind = TemplateEventKind.RegisteredParameter, Number = 1, Tick = 96, Value = 400 });
                break;
            }
            case "06c-State":
            {
                var m = Midi("First", [CC(11)]);
                Note(m, 12, 60, 24, 100);
                Note(m, 84, 64, 24, 80);
                Note(m, 144, 65, 24, 60);
                Control(Midi("Second", [CC(11)]), 12, 11, 42);
                Voice("Two voices", [VoiceCC(11)], two: true).Events.Add(TemplateEvent.ControlChange(project, 24, 11, 37));
                break;
            }
            case "06d-Hundred":
            {
                var m = Midi("Hundred", [CC(11)], span: 1200);
                for (int i = 0; i < 100; i++) Note(m, 12 * i, 60 + i % 8, 8, 90);
                Midi("Empty", [CC(11)], span: 1200);
                break;
            }
            case "06e-Hidden":
            {
                var m = Midi("Replace", [CC(11)]);
                Control(m, 0, 11, 40);
                Control(m, 30, 11, 64);
                Control(m, 90, 11, 112);
                Midi("Empty", [CC(11)]);
                break;
            }
            default: throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    public static async Task<int> WriteAsync(string folder)
    {
        string directory = Path.GetFullPath(folder);
        if (Path.Exists(directory)) throw new IOException("Specify a new, empty destination.");
        Directory.CreateDirectory(directory);
        var packages = new MidoraProjectPackageV1(typeof(BatchIIISamples).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);
        foreach (string name in new[] { "05a-Routes", "05b-Source", "05b-Target", "05b-Edge", "05c-Anchor",
            "05c-Dense", "05d-Program", "05d-Enum", "05e-Values", "06a-Locate", "06b-Fields",
            "06c-State", "06d-Hundred", "06e-Hidden" })
        {
            using var project = new MidoraProject(name switch { "05b-Source" => 960, "05c-Dense" => 1920, _ => 480 });
            project.Metadata.ProjectName = name;
            var kit = new BatchIIISamples(project);
            kit.Build(name);
            var presentation = ProjectPresentationStateV3.Empty with
            {
                WorkspaceState = new(kit._profiles, kit._locals, kit._lanes, ProjectPresentationMonitoringV4.Empty)
                {
                    TrackSidebars = kit._profiles.Where(p => p.Owner.Kind == ProjectPresentationWorkspaceOwnerKindV4.Track)
                        .Select(p => new ProjectPresentationTrackSidebarV5(p.Owner.Id, false, 240)).ToArray()
                },
                Navigation = new(kit._tabs, kit._tabs[1], kit._views)
            };
            string path = Path.Combine(directory, name + ".midora");
            var saved = await packages.SaveCopyAsync(project, presentation, path);
            await using var opened = await packages.OpenAsync(path);
            var state = opened.Presentation;
            if (saved.OmittedPresentationSections?.Count > 0 || state.Navigation?.ActiveTab != kit._tabs[1]
                || !state.Navigation.Tabs.SequenceEqual(kit._tabs)
                || state.WorkspaceState is not { } workspace || workspace.Lanes.Count != kit._lanes.Count
                || kit._lanes.Any(t => workspace.Lanes.Single(l => l.Owner == t.Owner).Active != t.Active))
                throw new InvalidDataException("Presentation did not round trip: " + name);
            using var compiler = new Midora.Compiler.MidoraCompiler();
            var result = compiler.CompileFull(opened.Project);
            if (!result.IsConsumable)
                throw new InvalidDataException(name + ": " + string.Join("; ", result.Diagnostics.Take(5)));
            Console.WriteLine("Verified: " + name);
        }
        return 0;
    }
}
