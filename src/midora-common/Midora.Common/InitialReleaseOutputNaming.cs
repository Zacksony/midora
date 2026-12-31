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
                "whole-project-midi",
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

    public static OutputFileNamePlan PlanPortMidi(
        IEnumerable<int> originalOneBasedPorts,
        bool includeReadme)
    {
        ArgumentNullException.ThrowIfNull(originalOneBasedPorts);

        List<OutputFileNameCandidate> candidates = [];
        foreach (int port in originalOneBasedPorts)
        {
            ValidatePort(port);
            candidates.Add(new(
                string.Create(CultureInfo.InvariantCulture, $"port:{port:D2}"),
                port,
                string.Create(CultureInfo.InvariantCulture, $"Port {port:D2}"),
                ".mid"));
        }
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
