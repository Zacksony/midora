using System.Windows;
using System.Windows.Controls;
using Midora.Desktop.Presentation.Controls;

namespace Midora.Desktop;

/// <summary>The three content kinds share a single selected ContentPresenter.
/// Actual target tabs live in the header, not in one control per event target.</summary>
public sealed class LaneTabHost : TabControl
{
    internal LaneTabHeader? Header { get; private set; }

    // Only search the selected content. The tab strip owns a ListBox and Inst.
    // also contains a non-interactive TimelineSurface just for its grid.
    internal FrameworkElement? ActiveEditor => SelectedContent is InstrumentChangeLane lane
        ? lane
        : LaneTabHeader.Find<TimelineSurface>(SelectedContent as DependencyObject,
            surface => surface.IsHitTestVisible && surface.Visibility == Visibility.Visible);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        Header = GetTemplateChild("PART_LaneHeader") as LaneTabHeader;
        if (Header is not null) Header.Owner = this;
    }
    internal void ShowCurrentEventTarget() => Header?.ShowCurrentEventTarget();
    internal void ShowInstrumentTarget() => Header?.ShowInstrumentTarget();
}
