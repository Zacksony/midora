using System.IO;
using Xunit;

namespace Midora.Desktop.Tests;

// Included only by New-Kit.ps1. Cold-load the exact output, including lazy workspaces.
[Collection(DesktopSharedPresentationStateCollection.Name)]
public sealed class BatchIIIKitCheck
{
    [Fact]
    public async Task ReadGeneratedProjectsThroughTheDesktop()
    {
        var sampleRoot = Environment.GetEnvironmentVariable("MIDORA_UAT_ROOT")!;
        var expected = new Dictionary<string, int[]>
        {
            ["05a-Routes"] = [4, 0, 1], ["05b-Source"] = [2, 2, 2], ["05b-Target"] = [0, 0, 1],
            ["05b-Edge"] = [1, 1], ["05c-Anchor"] = [3, 2, 0], ["05c-Dense"] = [2],
            ["05d-Program"] = [1, 1, 1, 0], ["05d-Enum"] = [2], ["05e-Values"] = [1, 0, 1, 3],
            ["06a-Locate"] = [82, 2], ["06b-Fields"] = [9, 3, 3], ["06c-State"] = [3, 1, 1],
            ["06d-Hundred"] = [100, 0], ["06e-Hidden"] = [3, 0]
        };
        Assert.Equal(expected.Count, Directory.GetFiles(sampleRoot, "*.midora").Length);
        foreach (var (name, counts) in expected)
        {
            await using var session = new DesktopSessionController();
            await session.OpenProjectAsync(Path.Combine(sampleRoot, name + ".midora"));
            Assert.True(session.Workspaces.Count == counts.Length + 1, name + " tabs");
            Assert.Same(session.Workspaces[1], session.ActiveWorkspace);
            Assert.True(session.EditorStates.Freeze().Lanes.Length >= counts.Length, name + " lane memory");
            for (int index = 1; index <= counts.Length; index++)
            {
                session.ActiveWorkspace = session.Workspaces[index];
                var view = session.ActiveWorkspace!;
                var label = name + " / " + view.Header;
                if (view is InstrumentWorkspaceViewModel voice)
                {
                    Assert.True(voice.ActiveSectionIndex == 1 && voice.IsLowerEditorVisible, label + " SubVoice");
                    if (name == "05b-Edge") Assert.Equal(166, voice.TimelineStartTick);
                }
                else Assert.True(Assert.IsType<TimelineWorkspaceViewModel>(view).IsLowerEditorVisible, label + " Lanes");
                var list = view.ObjectList;
                Assert.True(list.IsVisible == (name != "06a-Locate"), label + " List");
                list.IsVisible = true;
                list.SetActive(true);
                var source = list.Source!;
                var rows = await source.ReadRowsAsync(0, source.Count);
                Assert.True(rows.Length == counts[index - 1], label + ": " + rows.Length);
                if (name == "05e-Values" && index == 1)
                    Assert.Equal("0", TimelineObjectListSource.GetValueLabel(Assert.Single(rows)));
                if (name == "05b-Source")
                {
                    Assert.Equal(new long[] { 24, 72 }, rows.Select(r => r.Tick));
                    Assert.Equal(new double[] { 21, 31, 61 }[index - 1], rows[0].DisplayValue);
                    Assert.Equal(rows[0].DisplayValue + 20, rows[1].DisplayValue);
                }
                if (name == "06d-Hundred" && index == 1)
                {
                    list.ApplyFilter(new() { Tick = ListIntervals<long>.Parse("..348", "tick", 0, long.MaxValue) });
                    Assert.Equal(30, (await source.View.IntersectAsync(
                        Presentation.Interaction.CompressedMidoraIdSet.Create(rows.Select(r => r.Id).ToArray()))).Count);
                }
            }
            Assert.Empty(session.Document!.History);
        }
    }
}
