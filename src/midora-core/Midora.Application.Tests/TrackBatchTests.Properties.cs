using Midora.Domain;
using Midora.Playback;
using static Midora.Application.ProjectDomainEditCommands;

namespace Midora.Application.Tests;

public sealed partial class TrackBatchTests
{
    private static MidoraProject Routes()
    {
        var p = new MidoraProject(480);
        void Add(string name, int port, int channel) =>
            CreatePureMidiTrackWithNewRoot(name, MidiChannelRootRoutingMode.Fixed, port, channel).Prepare(p).Apply(p);
        Add("X1", 1, 3);
        Add("Y", 2, 3);
        CreatePureMidiTrack(p.MidiChannelRoots[0].Id, "X2").Prepare(p).Apply(p);
        Add("Z", 4, 5);
        return p;
    }

    [Fact]
    public void MixedScopesRestoreOnlyDirectDisplayFieldsAndPreservePartialSubgroups()
    {
        var p = Groups();
        var original = TrackRow.Read(p);
        var target = EventInstrumentLibrary.Create(p, "Piano");
        var edit = Choose(p, 5, 1, 3, 2);
        var request = new TrackPropertyDraft(new(TrackNameStyle.Numbered, "P"),
            new(TrackColorStyle.RandomGroup, Seed: 461), new(target.Id));
        var scopes = edit.Scopes(request);
        Assert.Equal(2, scopes.Count);
        Assert.Throws<InvalidOperationException>(() => edit.Properties(request));
        long next = p.NextStableId;
        var plan = edit.Properties(request, new Dictionary<MidoraId, bool>
        {
            [scopes[0].Group] = false, [scopes[1].Group] = true
        });
        Assert.Equal(next, p.NextStableId);
        using var compilation = new ProjectCompilationSession(p);
        var doc = new ProjectDocumentSession(compilation, ProjectDocumentOrigin.Persisted);
        doc.Execute(plan);
        var rows = TrackRow.Read(p);
        Assert.Equal("A1 P01 P02 P03 C1 P04 D", Order(p));
        Assert.Single(rows.Where(t => plan.Direct.Contains(t.Id)).Select(t => t.Color).Distinct());
        Assert.Null(rows[4].Color);
        Assert.Equal(target.Id, rows[4].Definition);
        Assert.Equal(rows[1].Group, rows[2].Group);
        Assert.NotEqual(rows[0].Group, rows[1].Group);
        Assert.NotEqual(rows[1].Group, rows[3].Group);
        Assert.Equal(rows[3].Definition, rows[1].Definition);
        Assert.Equal(original[4].Group, rows[4].Group);
        Assert.Contains(original[0].Group!.Value, plan.RetiringGroups.Keys);
        doc.Undo();
        Assert.Equal(original, TrackRow.Read(p));
        doc.Redo();
        Assert.Equal(rows, TrackRow.Read(p));
    }

    [Fact]
    public void RebindPreservesBrokenParametersAndUnbindRejectsEvenEmptySegments()
    {
        var p = Groups();
        var first = p.Tracks[0];
        var original = p.EventInstruments[0];
        LogicalParameterDefinition parameter = new(p) { Name = "Filter" };
        original.LogicalParameters.Add(parameter);
        var segment = new Segment(p) { LengthTicks = 480 };
        first.Segments.Add(segment);
        var lane = new LogicalParameterLane(p) { ParameterId = parameter.Id };
        segment.ParameterLanes.Add(lane);
        var target = EventInstrumentLibrary.Create(p, "Piano");
        target.LogicalParameters.Add(new(p) { Name = "Filter" });
        var unbind = new TrackPropertyDraft(Binding: new(null));
        Assert.Throws<InvalidOperationException>(() => Choose(p, 1, 0).Properties(unbind));
        var detach = Choose(p, 1);
        Assert.False(Assert.Single(detach.Scopes(unbind)).AllowWhole);
        var unbound = detach.Properties(unbind);
        Assert.Null(unbound.Result.Single(t => t.Name == "A2").Group);
        Assert.Equal("A1 A3 A2 B C1 C2 D", string.Join(" ", unbound.Result.Select(t => t.Name)));
        var plan = Choose(p, 0, 1, 2).Properties(new(Binding: new(target.Id)));
        Assert.Contains(plan.Warnings, s => s.Contains("Filter (0 points)", StringComparison.Ordinal));
        using var compilation = new ProjectCompilationSession(p);
        var doc = new ProjectDocumentSession(compilation, ProjectDocumentOrigin.Persisted);
        doc.Execute(plan);
        Assert.Same(lane, segment.ParameterLanes.Single());
        Assert.Equal(parameter.Id, lane.ParameterId);
        Assert.Contains(compilation.LastAttempt.Diagnostics, d => d.Code == "MIDORA1314");
        doc.Undo();
        Assert.DoesNotContain(compilation.LastAttempt.Diagnostics, d => d.Code == "MIDORA1314");
    }

    [Fact]
    public void GatherPrecedesNumberingAndAutomaticGroupsStayDistinct()
    {
        var p = Routes();
        var edit = Choose(p, 2, 1, 0);
        var plan = edit.Properties(new(new(TrackNameStyle.Numbered, "M"),
            new(TrackColorStyle.RandomGroup), Routing: new(TrackRouting.Auto, null, null, null)));
        Assert.Equal("X1 Y X2 Z", Order(p));
        Assert.True(plan.Reordered);
        Assert.Equal(TrackRow.Read(p)[2].Id, plan.Result[1].Id);
        Assert.Equal("M02", plan.Result[1].Name);
        Assert.Equal(plan.Result[0].Group, plan.Result[1].Group);
        Assert.NotEqual(plan.Result[2].Group, plan.Result[1].Group);
        Assert.Equal(plan.Result[0].Color, plan.Result[1].Color);
        plan.Prepare(p).Apply(p);
        Assert.Equal("M01 M02 M03 Z", Order(p));
        Assert.Throws<InvalidOperationException>(() => Choose(p, 0, 3).Properties(
            new(Routing: new(TrackRouting.Preserve, 2, null, null))));
    }

    [Fact]
    public void FixedMergeUsesExistingDestinationOrFreshIdentityAndConfirmsMode()
    {
        var p = Routes();
        var selection = Choose(p, 0, 1, 2);
        var request = new TrackPropertyDraft(Routing: new(TrackRouting.Preserve, 4, null, null));
        var plan = selection.Properties(request);
        Assert.Contains(plan.Warnings, s => s.Contains("P4.Ch3", StringComparison.Ordinal));
        Assert.Single(plan.Result.Take(3).Select(t => t.Group).Distinct());
        Assert.DoesNotContain(plan.Result[0].Group, p.MidiChannelRoots.Select(t => (MidoraId?)t.Id));
        var merge = selection.Properties(new(Routing: new(TrackRouting.Fixed, 4, 5, MidiChannelMode.Percussion)));
        Assert.All(merge.Result, t => Assert.Equal(p.PureMidiTracks[3].MidiChannelRootId, t.Group));
        Assert.All(merge.Result, t => Assert.Equal(MidiChannelMode.Melodic, t.Route!.Value.Mode));
        Assert.Contains(merge.Warnings, s => s.Contains("Accept the destination", StringComparison.Ordinal));
        var modeOnly = Choose(p, 0).Properties(new(Routing: new(TrackRouting.Preserve, null, null, MidiChannelMode.Percussion)));
        Assert.Equal(modeOnly.Result[0].Route, modeOnly.Result[2].Route);
        Assert.Equal(MidiChannelMode.Percussion, modeOnly.Result[2].Route!.Value.Mode);
        modeOnly.Prepare(p).Apply(p);
        Assert.Throws<InvalidOperationException>(() => Choose(p, 0, 1, 2).Properties(request));
        Assert.Throws<InvalidOperationException>(() => plan.Prepare(p));
    }

    [Fact]
    public void ConsecutiveAllocationCountsGroupsRejectsPartialOccupancyAndSupportsSwaps()
    {
        var p = Routes();
        var batch = Choose(p, 2, 0, 1, 3);
        TrackPropertyDraft At(int port, int channel) => new(Routing: new(TrackRouting.Consecutive, port, channel, null));
        var plan = batch.Properties(At(1, 16));
        Assert.Equal([16, 1, 16, 2], plan.Result.Select(t => t.Route!.Value.Channel));
        Assert.Equal([1, 2, 1, 2], plan.Result.Select(t => t.Route!.Value.Port));
        Assert.Throws<InvalidOperationException>(() => batch.Properties(At(16, 15)));
        Assert.Throws<InvalidOperationException>(() => Choose(p, 0, 1).Properties(At(1, 3),
            new Dictionary<MidoraId, bool> { [p.MidiChannelRoots[0].Id] = false }));
        Assert.Throws<InvalidOperationException>(() => Choose(p, 0, 2).Properties(At(4, 5)));
        var root = p.MidiChannelRoots[1];
        root.FixedZeroBasedPort = 0;
        root.FixedZeroBasedChannel = 1;
        var swap = Choose(p, 0, 1, 2).Properties(At(1, 2));
        Assert.Equal([2, 3, 2, 5], swap.Result.Select(t => t.Route!.Value.Channel));
        Assert.Equal(TrackRow.Read(p).Select(t => t.Group), swap.Result.Select(t => t.Group));
    }

    [Fact]
    public void ConsecutiveAssignmentsUseFirstParticipatingRowAndCheckOnlyFinalOccupancy()
    {
        using var project = Routes();
        // X1 Y1 X2 Z Y2: both partial-group decisions can change the order
        // in which addresses are assigned. Reverse the click order as well.
        project.MidiChannelRoots[1].FixedZeroBasedPort = 0;
        project.MidiChannelRoots[1].FixedZeroBasedChannel = 1;
        project.MidiChannelRoots[2].FixedZeroBasedPort = 0;
        project.MidiChannelRoots[2].FixedZeroBasedChannel = 0;
        CreatePureMidiTrack(project.MidiChannelRoots[1].Id, "Y2").Prepare(project).Apply(project);
        var original = TrackRow.Read(project);
        var roots = project.MidiChannelRoots.ToArray();
        int attempted = 0, valid = 0;

        for (int mask = 1; mask < 32; mask++)
        {
            var indices = Enumerable.Range(0, 5).Where(i => (mask & (1 << i)) != 0).Reverse().ToArray();
            var direct = indices.Select(i => original[i].Id).ToHashSet();
            var partial = original.GroupBy(t => t.Group!.Value)
                .Where(g => g.Any(t => direct.Contains(t.Id)) && !g.All(t => direct.Contains(t.Id)))
                .Select(g => g.Key).ToArray();
            for (int bits = 0; bits < 1 << partial.Length; bits++)
            {
                var scopes = partial.Select((g, i) => (g, all: (bits & (1 << i)) != 0))
                    .ToDictionary(k => k.g, k => k.all);
                bool Participates(TrackRow row) => direct.Contains(row.Id) || scopes.GetValueOrDefault(row.Group!.Value);
                var units = original.Where(Participates).Select(t => t.Group!.Value).Distinct().ToList();
                var held = original.Where(t => !Participates(t))
                    .Select(t => t.Route!.Value.Channel - 1).ToHashSet();
                foreach (int start in new[] { 0, 1, 2, 15, 254, 255 })
                {
                    attempted++;
                    long next = project.NextStableId;
                    var batch = Choose(project, indices);
                    var draft = new TrackPropertyDraft(new(TrackNameStyle.Affixes, "+"),
                        Routing: new(TrackRouting.Consecutive, start / 16 + 1, start % 16 + 1, null));
                    if (start + units.Count > 256 || Enumerable.Range(start, units.Count).Any(held.Contains))
                    {
                        Assert.Throws<InvalidOperationException>(() => batch.Properties(draft, scopes));
                        Assert.Equal(next, project.NextStableId);
                        Assert.Equal(original, TrackRow.Read(project));
                        continue;
                    }

                    valid++;
                    var plan = batch.Properties(draft, scopes);
                    var edit = plan.Prepare(project);
                    Assert.Equal(next, project.NextStableId);
                    for (int i = 0; i < original.Length; i++)
                    {
                        var row = original[i];
                        var target = plan.Result[i];
                        Assert.Equal(row.Id, target.Id);
                        if (!Participates(row))
                        {
                            Assert.Equal(row, target);
                            continue;
                        }

                        int slot = start + units.IndexOf(row.Group!.Value);
                        Assert.Equal((slot / 16 + 1, slot % 16 + 1),
                            (target.Route!.Value.Port, target.Route.Value.Channel));
                        Assert.Equal(direct.Contains(row.Id) ? "+" + row.Name : row.Name, target.Name);
                        bool whole = !scopes.TryGetValue(row.Group.Value, out bool all) || all;
                        Assert.Equal(whole, row.Group == target.Group);
                    }
                    for (int run = 0; run < 2; run++)
                    {
                        edit.Apply(project);
                        Assert.Equal(plan.Result, TrackRow.Read(project));
                        edit.Undo(project);
                        Assert.Equal(original, TrackRow.Read(project));
                        Assert.Equal(roots, project.MidiChannelRoots);
                    }
                }
            }
        }
        Assert.Equal(426, attempted);
        Assert.Equal(198, valid);
    }

    [Fact]
    public void ColorOnlyDoesNotInvalidateCompilationAndNoChangeStaysEmpty()
    {
        var p = Groups();
        CreatePureMidiTrackWithNewRoot("MIDI").Prepare(p).Apply(p);
        var edit = Choose(p, 0, 7);
        Assert.False(edit.Properties(new()).Changed);
        Assert.Throws<InvalidOperationException>(() => edit.Properties(new(Binding: new(null))));
        var plan = edit.Properties(new(Coloring: new(TrackColorStyle.Set, new(12, 30, 254))));
        var prepared = plan.Prepare(p);
        Assert.False(prepared.Changes.AffectsEverything);
        Assert.Empty(prepared.Changes.TrackIds);
        Assert.Empty(prepared.Changes.PureMidiTrackIds);
        Assert.Equal(2, prepared.Changes.PresentationTrackIds.Count);
        prepared.Apply(p);
        Assert.Equal(p.Tracks[0].ColorOverride, p.PureMidiTracks[0].Color);
        prepared.Undo(p);
        Assert.Null(p.Tracks[0].ColorOverride);
    }
}
