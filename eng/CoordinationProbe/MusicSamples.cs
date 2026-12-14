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
