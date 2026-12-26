// Isolated generated layouts and probes shared by the VI-d0 suites.
using Midora.Application;
using Midora.Desktop;
using Midora.Desktop.Presentation.Controls;
using System.Windows.Threading;
using static Sample;

static partial class StartupCases
{
    static void AddLogical(MidoraProject p, int duration = 1500, bool bind = true)
    {
        var instrument = new EventInstrument(p) { Name = "Startup", TemplateLengthTicks = 1200 };
        var voice = new SubVoice(p);
        voice.Events.Add(TemplateEvent.Note(p, 0, 1200, 60, 80));
        instrument.SubVoices.Add(voice);
        p.EventInstruments.Add(instrument);
        if (!bind) return; // PW requires a Definition, not a seventeenth track.
        var tr = new LogicalTrack(p) { Name = "Preview" };
        ProjectGraphConstruction.AddIndependentLogicalTrack(p, tr, instrument.Id);
        var seg = new Segment(p) { LengthTicks = duration };
        seg.Notes.Add(new(p) { LengthTicks = 640, Note = 60, Velocity = 80 });
        tr.Segments.Add(seg);
    }

    static MidiProjectImportResult LayoutResult(string shape)
    {
        MidoraProject p;
        switch (shape)
        {
            case "logical":
                p = new(1000);
                AddLogical(p, 8000);
                break;
            case "auto":
                p = Project(4, 16, 100);
                foreach (var root in p.MidiChannelRoots) root.RoutingMode = MidiChannelRootRoutingMode.Auto;
                break;
            case "combined":
                p = Project(4, 16, 100);
                p.MidiChannelRoots[0].RoutingMode = MidiChannelRootRoutingMode.Auto;
                p.Conductor.Tempos.Clear();
                p.Conductor.Tempos.Add(new TempoChange(p, 0, 120m));
                p.Conductor.Tempos.Add(new TempoChange(p, 2250, 160m));
                p.Conductor.Tempos.Add(new TempoChange(p, 5900, 82.5m));
                AddLogical(p, 8000);
                break;
            case "lead":
            case "silent":
                p = Project(4, 16, 0);
                var seg = p.PureMidiTracks[0].Segments[0];
                if (shape == "lead")
                    seg.Notes.Add(new(p) { StartTick = 4000, LengthTicks = 1000,
                        Key = 60, NoteOnVelocity = 80, NoteOffVelocity = 64, NoteOnOrder = 0, NoteOffOrder = 1 });
                else
                    seg.Notes.Add(new(p) { StartTick = 0, LengthTicks = 1000,
                        Key = 64, NoteOnVelocity = 60, NoteOffVelocity = 64, NoteOnOrder = 0, NoteOffOrder = 1 });
                break;
            default: throw new ArgumentException(shape);
        }
        return (MidiProjectImportResult)typeof(MidiProjectImportResult)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
            .Invoke([p, Array.Empty<MidiProjectImportDiagnostic>(), null]);
    }

    static async Task KeyboardInputs(Page page, MainWindow w, DesktopSessionController s, int uiPid, int workerPid, Func<int> next)
    {
        Require(TestBank is null && typeof(BassMidiRenderer).Assembly.GetType("Midora.Audio.Bass.PitchAuditionSource") != null,
            "Never exercise unprotected P1");
        var p = s.Project!;
        foreach (string area in new[] { "Midi", "Logical", "Template" })
        {
            object target = area switch
            {
                "Midi" => s.OpenSegment(p.PureMidiTracks[0].Segments[0].Id),
                "Logical" => s.OpenSegment(p.Tracks[0].Segments[0].Id),
                _ => s.OpenInstrument(p.EventInstruments[0].Id)
            };
            var source = new TimelineSurface { Tag = area == "Template" ? "SubVoiceNotes" : "Notes", DataContext = target };
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            void Send(string method, EventArgs e) => typeof(MainWindow)
                .GetMethod("OnTimeline" + method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, [source, e]);
            foreach (var action in new[] { "key", "pitch", "create" })
            {
                int serial = next();
                long initial = s.Document!.PublicationRevision;
                page.Set(1, serial);
                long at = page.Count;
                long down = Stopwatch.GetTimestamp();
                if (action == "key") Send("LanePreviewPressed", new TimelineLanePreviewEventArgs(60,60,80));
                if (action == "pitch") Send("PitchPreviewRequested", new TimelinePitchPreviewEventArgs(60,80));
                if (action == "create") Send("NotePlacementStarted", new TimelineNotePlacementEventArgs(0,100,60,80));
                long returned = Stopwatch.GetTimestamp();
                double until = Now + 10000;
                while (!page.Has(at,62))
                {
                    Require(Now < until, area + " " + action + " no pitch");
                    await Task.Delay(4);
                }
                long release = Stopwatch.GetTimestamp();
                if (action == "key") Send("LanePreviewReleased", new TimelineLanePreviewEventArgs(60,60,80));
                if (action == "pitch") Send("PitchPreviewReleased", EventArgs.Empty);
                if (action == "create") Send("NotePlacementCancelled", EventArgs.Empty);
                while (!page.Has(at,63))
                {
                    Require(Now < until, area + " " + action + " not stopped");
                    await Task.Delay(4);
                }
                var marks = page.Rows(at);
                Require(marks.Count(x=>x[3]==61 && x[4]==60 && x[5]==80)==1 &&
                    marks.Count(x=>x[3]==62)==1 && marks.Count(x=>x[3]==63)==1 &&
                    initial == s.Document.PublicationRevision && s.CanPlayback, "wrong pitch or mutation");
                Log(new { test="pitch", area, action, serial, down, returned, release, quick=false, marks, uiPid, workerPid });
            }
        }
    }
}
