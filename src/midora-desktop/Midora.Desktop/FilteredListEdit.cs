using System.Windows;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;
using Midora.Domain;

namespace Midora.Desktop;

// Runs inside PrepareEdit's detached planning scope. Only removed identities
// outside the requested edit are relevant. No second edit or live selection
// mutation is needed; the original ordinal directory remains authoritative.
internal sealed class FilteredListEdit(TimelineObjectListSource.Projection view,
    CompressedMidoraIdSet participating, CompressedMidoraIdSet retained) : TimelineRemovalCapture
{
    private CompressedMidoraIdSet.Builder? _extra;
    internal CompressedMidoraIdSet Remaining { get; private set; } = retained;
    internal int HiddenReplacements { get; private set; }
    internal void Validate()
    {
        if (!view.Current) throw new InvalidOperationException("The List filter or editor changed. Try again.");
    }

    protected override void Record(MidoraId id)
    {
        if (participating.Contains(id)) return;
        _extra ??= CompressedMidoraIdSet.CreateBuilder();
        _extra.Add(id);
        if (_extra.PageCount > 16384)
            throw new InvalidOperationException("The List replacement review exceeds its memory budget. Edit fewer objects.");
    }

    internal override void Prepare(CancellationToken token)
    {
        Validate();
        if (_extra is not { Count: > 0 }) return;
        var removed = _extra.Build();
        _extra = null;
        Remaining = Remaining.Except(removed);
        HiddenReplacements = view.CountHidden(removed, token);
    }

    internal void Review(Window owner, DesktopTaskViewModel task)
    {
        Validate();
        if (HiddenReplacements > 0)
        {
            using var suspended = task.SuspendForConfirmation();
            if (MessageDialog.Show(owner,
                $"This edit will replace {HiddenReplacements:N0} existing event(s) hidden by the List filter. Continue?",
                "Hidden Events", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                task.RequestCancel();
            task.CancellationToken.ThrowIfCancellationRequested();
            Validate();
        }
    }

    // Only the revision-gated result projection is published.
    internal override void Publish() { }
}
