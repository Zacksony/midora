using System.ComponentModel;
using Midora.Domain;

namespace Midora.Desktop.Presentation.Interaction;

/// <summary>
/// Shared only by the two surfaces of a live Segment editor. Identity changes on
/// publication or suspension. Does not retain the Arrangement or any note source.
/// </summary>
public sealed class SegmentEditContext : INotifyPropertyChanged
{
    internal SegmentEditContext(long publication, MidoraId trackId, bool midi, SegmentEditWindow owner)
    {
        Publication = publication;
        TrackId = trackId;
        Midi = midi;
        Owner = owner;
    }

    internal long Publication { get; }
    internal MidoraId TrackId { get; }
    internal bool Midi { get; }
    internal SegmentEditWindow Owner { get; }

    // Absolute end shared by the strip and piano only while dragging the owner's right edge.
    private long? _previewEnd;
    public long? PreviewEnd
    {
        get => _previewEnd;
        internal set
        {
            if (value == _previewEnd) return;
            _previewEnd = value;
            PropertyChanged?.Invoke(this, new(nameof(PreviewEnd)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
