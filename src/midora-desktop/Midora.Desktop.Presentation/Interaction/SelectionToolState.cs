using System.ComponentModel;
using Midora.Desktop.Presentation.Controls;

namespace Midora.Desktop.Presentation.Interaction;

// One per editing workspace, never part of a saved tool profile. Targets are
// opaque tokens, not controls: a background tab must not keep its visual tree.
public sealed class SelectionToolState : INotifyPropertyChanged
{
    private object? _target;
    private bool _hiddenInSelect;
    private bool _manualOnly;
    private bool _temporary;
    private TimelineToolMode _mode = TimelineToolMode.Select;

    public bool CanToggle { get; private set; }
    public bool IsActive => CanToggle && (AutoMode ? !_hiddenInSelect : _temporary);
    private bool AutoMode => !_manualOnly && _mode == TimelineToolMode.Select;
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool ShouldShow(TimelineToolMode mode, object target, bool dragging, bool manualOnly = false) =>
        !dragging && (mode == TimelineToolMode.Select && !manualOnly
            ? !_hiddenInSelect
            : _temporary && mode == _mode && ReferenceEquals(_target, target));

    public void ChangeMode(TimelineToolMode mode)
    {
        if (mode == _mode) return;
        _mode = mode;
        _hiddenInSelect = _temporary = false;
        NotifyDisplay();
    }

    public void Activate(object? target, bool available, bool manualOnly = false)
    {
        if (!ReferenceEquals(_target, target)) EndTemporary();
        _manualOnly = manualOnly;
        _target = target;
        SetAvailable(target != null && available);
    }

    public void Refresh(object target, bool available)
    {
        if (ReferenceEquals(_target, target)) SetAvailable(available);
    }

    private void SetAvailable(bool available)
    {
        if (CanToggle == available) return;
        if (!available && _manualOnly) EndTemporary();
        CanToggle = available;
        PropertyChanged?.Invoke(this, new(nameof(CanToggle)));
        PropertyChanged?.Invoke(this, new(nameof(IsActive)));
    }

    public bool Toggle(object target)
    {
        if (!CanToggle || !ReferenceEquals(_target, target)) return false;
        if (AutoMode) _hiddenInSelect = !_hiddenInSelect;
        else _temporary = !_temporary;
        NotifyDisplay();
        return true;
    }

    public void EndTemporary()
    {
        if (!_temporary) return;
        _temporary = false;
        NotifyDisplay();
    }

    // An eligibility refresh alone must not cause another layout / index read.
    private void NotifyDisplay() => PropertyChanged?.Invoke(this, new(string.Empty));
}

public interface ISelectionToolWorkspace
{
    SelectionToolState SelectionTools { get; }
}

public interface ISelectionToolTarget
{
    object SelectionToolToken { get; }
    bool HasSelectionToolTarget { get; }
}
