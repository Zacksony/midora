using System.Globalization;

namespace Midora.OutputPlanning;

public static class InitialReleaseOutputNaming
{
    private const string ReadmeStem = "README";
    private const string WholeProjectMidiFallbackStem = "Midora MIDI Export";
    private const string WholeProjectAudioFallbackStem = "Midora Render";

    public const string ConductorTrackName = "Conductor";
    public const string ReadmeFileName = ReadmeStem + ".md";
    public const string WholeProjectMidiFallbackFileName = WholeProjectMidiFallbackStem + ".mid";
    public const string WholeProjectAudioFallbackFileName = WholeProjectAudioFallbackStem + ".wav";

    public static string GetConductorTrackName(string? projectName) =>
        string.IsNullOrWhiteSpace(projectName) ? ConductorTrackName : projectName;

    public const string UnassignedMidiSourceKey = "unassigned";
    public const string WholeProjectMidiSourceKey = "whole-project-midi";
    private const string ReadmeSourceKey = "readme";
    private const long ReadmeSourceOrder = long.MaxValue;

    public static OutputFileNamePlan PlanWholeProjectMidi(
        string? projectName,
        string? currentProjectFileStem,
        bool includeReadme)
    {
        List<OutputFileNameCandidate> candidates =
        [
            new(
                WholeProjectMidiSourceKey,
                0,
                SelectWholeProjectStem(
                    projectName,
                    currentProjectFileStem,
                    WholeProjectMidiFallbackStem),
                ".mid")
        ];
        AddReadmeIfRequested(candidates, includeReadme);
        return WindowsOutputFileNamePlanner.PlanSingleDirectory(candidates);
    }

    public static OutputFileNamePlan PlanWholeProjectAudio(
        string? projectName,
        string? currentProjectFileStem) =>
        WindowsOutputFileNamePlanner.PlanSingleDirectory(
        [
            new(
                "whole-project-audio",
                0,
                SelectWholeProjectStem(projectName, currentProjectFileStem, WholeProjectAudioFallbackStem),
                ".wav")
        ]);

    public static string PortMidiSourceKey(int originalOneBasedPort)
    {
        ValidatePort(originalOneBasedPort);
        return string.Create(CultureInfo.InvariantCulture, $"port:{originalOneBasedPort:D2}");
    }

    public static OutputFileNamePlan PlanPortMidi(
        IEnumerable<int> originalOneBasedPorts,
        bool includeReadme,
        bool hasUnassignedTracks = false)
    {
        ArgumentNullException.ThrowIfNull(originalOneBasedPorts);

        List<OutputFileNameCandidate> candidates = [];
        foreach (int port in originalOneBasedPorts)
        {
            candidates.Add(new(
                PortMidiSourceKey(port),
                port,
                string.Create(CultureInfo.InvariantCulture, $"Port {port:D2}"),
                ".mid"));
        }
        if (candidates.Count == 0 && hasUnassignedTracks)
            candidates.Add(new(UnassignedMidiSourceKey, 0, "Unassigned", ".mid"));
        AddReadmeIfRequested(candidates, includeReadme);
        return WindowsOutputFileNamePlanner.PlanSingleDirectory(candidates);
    }

    public static string GetLogicalTrackDisplayName(
        string? trackName,
        int projectDisplayOrder)
    {
        ValidateProjectDisplayOrder(projectDisplayOrder);
        return WindowsOutputFileNamePlanner.ClassifyCandidateStem(trackName)
            == OutputStemCandidateState.EmptyAfterLegalization
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Logical Track {projectDisplayOrder}")
                : trackName!;
    }

    public static string GetEventTrackName(
        int originalOneBasedPort,
        int oneBasedChannel)
    {
        ValidatePort(originalOneBasedPort);
        ValidateChannel(oneBasedChannel);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Port {originalOneBasedPort} / Channel {oneBasedChannel}");
    }

    private static string SelectWholeProjectStem(
        string? projectName,
        string? currentProjectFileStem,
        string fallbackStem)
    {
        foreach (string? candidate in new[] { projectName, currentProjectFileStem })
        {
            if (WindowsOutputFileNamePlanner.ClassifyCandidateStem(candidate)
                != OutputStemCandidateState.EmptyAfterLegalization)
            {
                return candidate!;
            }
        }
        return fallbackStem;
    }

    private static void AddReadmeIfRequested(
        List<OutputFileNameCandidate> candidates,
        bool includeReadme)
    {
        if (includeReadme)
        {
            candidates.Add(new(ReadmeSourceKey, ReadmeSourceOrder, ReadmeStem, ".md"));
        }
    }

    private static void ValidateProjectDisplayOrder(int projectDisplayOrder) =>
        ArgumentOutOfRangeException.ThrowIfLessThan(projectDisplayOrder, 1);

    private static void ValidatePort(int originalOneBasedPort)
    {
        if (originalOneBasedPort is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(originalOneBasedPort));
        }
    }

    private static void ValidateChannel(int oneBasedChannel)
    {
        if (oneBasedChannel is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(oneBasedChannel));
        }
    }
}
