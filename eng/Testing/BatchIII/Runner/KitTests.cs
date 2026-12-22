using System.IO;
using System.Text.Json;

namespace Midora.UAT;

// Invoked only via "dotnet Midora.UAT.dll --verify-kit" by the packager.
// No window is shown, no process is launched, no desktop clipboard is used.
internal static class KitTests
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidDataException("Expected failure: " + typeof(T).Name);
    }

    public static int Run(string root, Kit kit)
    {
        // Unique workspace: never read from, write to or erase a real acceptance run.
        var scratch = Directory.CreateTempSubdirectory("Midora-UAT-");
        try
        {
            var first = kit.Cards[0];
            var store = Path.Combine(scratch.FullName, "demo");
            Check(!File.ReadAllText(Path.Combine(root, "Queue.json")).Contains("\"expect\""), "answer leak");
            Check(kit.Cards.Count(Kit.HasTarget) == 11, "paired copies");
            foreach (var (sample, _) in kit.Samples)
            {
                Directory.CreateDirectory(Path.Combine(store, "Samples"));
                File.Copy(Path.Combine(root, "Samples", sample + ".midora"), Path.Combine(store, "Samples", sample + ".midora"));
            }
            Check(kit.Prepare(store, first) != kit.Prepare(store, first), "distinct attempts");
            string results = Path.Combine(store, "Results");
            string json = Path.Combine(results, "Batch-III.json");
            using (var draft = new RunLog(kit, results))
            {
                Check(draft.CanImport && draft.Index == 0, "clean");
                Reject<IOException>(() => new RunLog(kit, results));
                Reject<InvalidOperationException>(() => draft.Record(first.Id, RunLog.Review, "  "));
                draft.Record(first.Id, RunLog.Pending, "未提交的草稿");
                Check(!draft.CanImport && draft.Index == 0, "pending");
            }
            var before = File.ReadAllBytes(json);
            using (var faulty = new RunLog(kit, results, (_, _, _) => throw new IOException("write error")))
            {
                Reject<IOException>(() => faulty.Record(first.Id, RunLog.Issue, "extra"));
                Check(faulty.Index == 0 && before.SequenceEqual(File.ReadAllBytes(json)), "write failure");
            }
            for (int i = 0; i < kit.Cards.Length; i++)
            {
                using var run = new RunLog(kit, results);
                var card = kit.Cards[i];
                Check(run.Index == i && run.Current == card, "resume " + card.Id);
                if (i == 0) Check(run.State.Rows[0].Evidence == "未提交的草稿", "draft restored");
                var dir = kit.Prepare(store, card);
                Check(File.Exists(Path.Combine(dir, Kit.Target + ".midora")) == Kit.HasTarget(card), "target");
                string outcome = i % 3 == 0 ? RunLog.Blocked : i % 3 == 1 ? RunLog.Review : RunLog.Issue;
                run.Record(card.Id, outcome, "模拟 " + card.Id);
                Reject<InvalidOperationException>(() => run.Record(card.Id, outcome, "repeat"));
                Check(run.State.Rows[i].Submitted.HasValue && run.State.Rows[i].Status == outcome, "stamp");
            }
            using (var done = new RunLog(kit, results))
            {
                Check(done.Current == null && File.Exists(json + ".bak"), "finished");
                Reject<InvalidOperationException>(() => done.Import(json));
                using var other = new RunLog(kit, Path.Combine(store, "copy"));
                other.Import(json);
                Check(other.Current == null && done.State.Rows.SequenceEqual(other.State.Rows), "import");
                using var bak = new RunLog(kit, Path.Combine(store, "previous"));
                bak.Import(json + ".bak");
                Check(bak.Index == kit.Cards.Length - 1, "previous checkpoint");
            }
            string old = Path.Combine(store, "legacy.json");
            using var legacy = new RunLog(kit, Path.Combine(store, "legacy"));
            var previous = new
            {
                schema = 1, build = kit.Build, updated = DateTimeOffset.UtcNow,
                rows = kit.Cards.Select((c, i) => new { c.Id, c.Title, status = i == 0 ? "通过" : "待核", evidence = i == 0 ? "a" : "" })
            };
            File.WriteAllText(old, JsonSerializer.Serialize(previous with { build = "wrong" }, Kit.Json));
            Reject<InvalidDataException>(() => legacy.Import(old));
            File.WriteAllText(old, JsonSerializer.Serialize(previous, Kit.Json));
            legacy.Import(old);
            Check(legacy.Index == 1 && legacy.State.Rows[0].Status == "通过", "legacy results");
            File.WriteAllText(json, "{");
            Reject<JsonException>(() => new RunLog(kit, results));
            Check(File.ReadAllText(json) == "{", "corrupt report preserved");
            CheckDesk(store, kit);
            Console.WriteLine("OK: 44 resumes, paired projects, drafts, lock, atomicity, imports, recovery, completion.");
            return 0;
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static void CheckDesk(string root, Kit kit)
    {
        using var session = new RunLog(kit, Path.Combine(root, "layout"));
        var first = kit.Cards.First();
        session.Record(first.Id, RunLog.Pending, "中断草稿");
        // Load the actual BAML, but never Show(), Focus(), invoke a clipboard action or launch a sample.
        var desk = new Desk(root, kit, session);
        try
        {
            Check(!desk.IsVisible && desk.Evidence.Text == "中断草稿" && desk.Heading.Text == first.Title, "restored UI");
            Check(desk.Block.IsEnabled && !desk.Submit.IsEnabled && !desk.Abnormal.IsEnabled, "launch gate");
            foreach (var card in kit.Cards)
            {
                Check(desk.CardId.Text.Contains(card.Id) && !desk.Instructions.Text.Contains('{'), "active UI card");
                Check(desk.CopyTarget.Visibility == (Kit.HasTarget(card) ? System.Windows.Visibility.Visible
                    : System.Windows.Visibility.Collapsed), "target visibility");
                desk.Evidence.Text = "模拟受阻：" + card.Id;
                desk.Block.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(desk.Evidence.Text == "" && !desk.Block.IsEnabled || session.Current == null, "double submit");
            }
            Check(desk.Heading.Text == "队列已结束" && desk.Progress.Value == kit.Cards.Length, "finish UI");
        }
        finally { desk.Close(); }
    }
}
