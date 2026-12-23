using System.Windows.Input;
using Midora.Desktop.Presentation.Rendering;
using Midora.Domain;
using Xunit;

namespace Midora.Desktop.Tests;

public sealed class TrackOperationSelectionTests
{
    private static TrackHeaderRows Rows(params int[] ids) =>
        new([], [], [], [], ids.Select((id, index) => new ArrangementLaneDescriptor(index,
            id == 0 ? ArrangementLaneKind.Conductor : id < 0 ? ArrangementLaneKind.DamagedLogicalTrack :
            id % 2 == 1 ? ArrangementLaneKind.LogicalTrack : ArrangementLaneKind.PureMidiTrack,
            id == 0 ? null : new MidoraId(Math.Abs(id)), null, 0, true, false, id > 0)).ToArray());

    [Fact]
    public void RangeFollowsGlobalOrderAndPreservesAnchorOnContextClick()
    {
        var header = new TrackHeaderState { Rows = Rows(0, 4, 1, 3, -6, 2, 5) };
        void Click(int lane, ModifierKeys keys = ModifierKeys.None, bool context = false) =>
            header.Click(header.Rows!.ArrangementLanes[lane], keys, context);

        Click(6);
        Click(2, ModifierKeys.Control);
        var before = header.SelectionVersion;
        Click(6, context: true);
        Assert.Equal(before, header.SelectionVersion);
        Assert.Equal(new MidoraId(1), header.SelectedTrackId);
        Click(5, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(header.SelectedIds.SetEquals([new(1), new(3), new(2), new(5)]));
        Click(1, ModifierKeys.Shift);
        Assert.True(header.SelectedIds.SetEquals([new(1), new(4)]));
        Click(2);
        Assert.Equal(new MidoraId(1), Assert.Single(header.SelectedIds));
        Click(2);
        Assert.Empty(header.SelectedIds);
        Click(4);
        Click(3, ModifierKeys.Control);
        Assert.Equal(new MidoraId(3), Assert.Single(header.SelectedIds));
        Click(0, ModifierKeys.Shift);
        Assert.True(header.ConductorSelected);
        Assert.Empty(header.SelectedIds);
        header.SelectAll();
        Assert.False(header.ConductorSelected);
        Assert.Equal(5, header.SelectedIds.Count);
        Click(3, ModifierKeys.Control);
        Assert.DoesNotContain(new MidoraId(3), header.SelectedIds);
        Click(3, context: true);
        Assert.Equal(new MidoraId(3), Assert.Single(header.SelectedIds));
    }

    [Fact]
    public void ReprojectionDropsOnlyRemovedTracksAndKeepsFrozenHistory()
    {
        var header = new TrackHeaderState { Rows = Rows(0, 1, 2, 3) };
        header.SelectAll();
        var frozen = header.Selection;
        header.Rows = Rows(0, 3, 2);
        Assert.Equal(new MidoraId(3), header.SelectedTrackId);
        Assert.Equal(2, header.SelectedIds.Count);
        header.Rows = Rows(0);
        Assert.Empty(header.SelectedIds);
        header.Restore(frozen);
        header.Rows = Rows(0, 1, 2, 3);
        Assert.Equal(3, header.SelectedIds.Count);
        Assert.Equal(new MidoraId(1), header.Selection.Anchor);
    }
}
