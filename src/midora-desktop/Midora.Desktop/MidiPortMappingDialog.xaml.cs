using System.Windows;
using System.Windows.Input;
using Midora.Application;
using Midora.Desktop.Presentation.Interaction;

namespace Midora.Desktop;

internal sealed class MidiPortReview : ObservableObject
{
    public MidiPortReview(MidiImportPortMappingRequiredException review)
    {
        var routes = review.Routes.ToLookup(r => r.Port);
        Ports = review.SourcePorts.Select(port =>
            new PortChoice(port, routes[port].ToArray(), Changed, review.SourcePorts.Count <= 16)).ToArray();
        Selected = Ports.First(p => p.Port > 15);
    }

    public PortChoice[] Ports { get; }
    public PortChoice Selected { get; }
    public bool HasCapacity => Ports.Length <= 16;
    public string Reason => HasCapacity
        ? "The file uses ports outside 1–16. Map each source port to a different Midora port. Channels stay unchanged."
        : $"The file needs {Ports.Length} different MIDI ports. Only 16 can be mapped. No tracks will be imported.";
    public string Status => !HasCapacity ? "Too many source ports."
        : Ports.Any(p => p.TargetIndex < 0) ? "Select a destination for every port."
        : Ports.DistinctBy(p => p.TargetIndex).Count() != Ports.Length ? "Two source ports cannot share a destination."
        : "All ports are mapped.";
    public bool CanApply => HasCapacity && Ports.All(p => p.TargetIndex is >= 0 and < 16)
        && Ports.DistinctBy(p => p.TargetIndex).Count() == Ports.Length;
    public Dictionary<byte, byte>? Confirm() => CanApply
        ? Ports.ToDictionary(p => p.Port, p => checked((byte)p.TargetIndex)) : null;

    private void Changed()
    {
        Raise(nameof(Status));
        Raise(nameof(CanApply));
    }

    internal sealed class PortChoice(byte port, MidiImportRoute[] tracks, Action changed, bool hasRoom) : ObservableObject
    {
        private int _target = port <= 15 ? port : -1;
        public byte Port => port;
        public bool CanChoose => hasRoom;
        public string Label => $"Port {port + 1}  →  " + (TargetIndex < 0 ? "Unmapped" : $"Port {TargetIndex + 1}");
        public string TrackCount => $"{tracks.Length:N0} track(s)";
        public string[] Destinations { get; } = Enumerable.Range(1, 16).Select(i => $"Port {i}").ToArray();
        public int TargetIndex
        {
            get => _target;
            set
            {
                if (!Set(ref _target, value)) return;
                Raise(nameof(Label));
                Raise(nameof(TargetLabel));
                changed();
            }
        }

        public string TargetLabel => TargetIndex < 0 ? "Unmapped" : $"Port {TargetIndex + 1}";
        public IReadOnlyList<MidiImportRoute> Routes => tracks;
    }
}

public partial class MidiPortMappingDialog : Window
{
    private readonly MidiPortReview _review;

    internal MidiPortMappingDialog(MidiImportPortMappingRequiredException review)
    {
        InitializeComponent();
        _review = new(review);
        DataContext = _review;
        ScrollViewerWheelRouter.SetUseSingleItemWheel(SourceList, true);
        ScrollViewerWheelRouter.SetUseSingleItemWheel(TrackList, true);
        SourceList.ScrollIntoView(_review.Selected);
    }

    internal IReadOnlyDictionary<byte, byte>? Result { get; private set; }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        Result = _review.Confirm();
        if (Result is not null) DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
    private void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
