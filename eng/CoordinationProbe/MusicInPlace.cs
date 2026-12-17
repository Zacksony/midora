using System.Collections.Frozen;
using Midora.Application;
using Midora.Application.MusicClipboard;
using Midora.Domain;
using Kind = Midora.Application.ProjectObjectClipboardKind;

namespace Midora.CoordinationProbe;

internal static class MusicInPlace
{
    internal static string Check(MusicSlot slot, ProjectDocumentSession document, MusicEndpoint source,
        IEnumerable<MidoraId> selection, MusicEndpoint? destination = null)
    {
        var ids = selection.ToFrozenSet();
        var target = destination ?? source;
        const long tick = 300;
        int before = document.History.Count;
        long revision = document.PublicationRevision;
        if (MusicTimelinePolicy.Copy(document, source, ids.Count, cutting: true, playing: true).Allowed ||
            MusicTimelinePolicy.Copy(document, source, 0).Allowed)
            throw new InvalidDataException("Unexpected edit permission.");

        using var receipt = new MusicCopyRequest(document, source, ids, playing: true).Publish(slot);
        var result = receipt.Complete(document);
        var current = slot.Query();
        if (result.Outcome != MusicOutcome.Copied || result.Change != current.Change || !current.IsLocal(document) ||
            document.PublicationRevision != revision || document.History.Count != before ||
            MusicTimelinePolicy.Paste(document, target, current, tick, playing: true).Allowed)
            throw new InvalidDataException("Unexpected local publication.");

        MusicPasteRequest Request() => new(document, target, current, tick);
        var stale = Request();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            using var cancelled = Request().Prepare(slot, cancel.Token);
            throw new InvalidDataException("Ignored cancellation.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        if (document.PublicationRevision != revision || document.History.Count != before)
            throw new InvalidDataException("Cancellation changed the document.");

        using var paste = Request().Prepare(slot, chooseParameter: q => q.Options.Single().Id,
            confirmArrangement: _ => true, confirmStructure: _ => true);
        var roots = paste.ResultIds.ToArray();
        if (roots.Length == 0 || roots.Distinct().Count() != roots.Length ||
            !paste.Commit(document).Changed || document.History.Count != before + 1)
            throw new InvalidDataException("Invalid survivor set or history.");

        try
        {
            using var outdated = stale.Prepare(slot);
            throw new InvalidDataException("Stale destination was accepted.");
        }
        catch (InvalidOperationException) { }
        if (!slot.Clear(current)) throw new InvalidDataException("Clear failed.");
        document.Undo();
        document.Redo();
        if (!slot.Query().Empty || document.History.Count != before + 1)
            throw new InvalidDataException("Redo depended on the old generation.");
        return "Local";
    }
}
