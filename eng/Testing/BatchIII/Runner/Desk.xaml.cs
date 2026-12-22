using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Midora.UAT;

public partial class Desk : Window
{
    private readonly Kit _kit;
    private readonly RunLog _log;
    private readonly string _root;
    private readonly DispatcherTimer _draft = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private string? _directory;
    private string? _shown;
    private bool _changing;

    [STAThread]
    public static int Main(string[] args)
    {
        string root = AppContext.BaseDirectory;
        bool verify = args is ["--verify-kit"];
        if (args.Length != 0 && !verify) return 2;
        try
        {
            var kit = Kit.Load(root);
            if (verify) return KitTests.Run(root, kit);
            using var log = new RunLog(kit, Path.Combine(root, "Results"));
            return new Application().Run(new Desk(root, kit, log));
        }
        catch (Exception ex)
        {
            if (verify) Console.Error.WriteLine(ex);
            else MessageBox.Show(ex.Message + "\n请确认只有一个验收台、整包已解压且可写。请保留 Results 中的记录。",
                    "无法启动连续验收台", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    internal Desk(string root, Kit kit, RunLog log)
    {
        _root = root;
        _kit = kit;
        _log = log;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .94);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .97);
        _draft.Tick += (_, _) => SaveDraft();
        Evidence.TextChanged += (_, _) =>
        {
            if (_changing) return;
            Saved.Text = "待保存";
            EnableSubmit();
            _draft.Stop();
            _draft.Start();
        };
        Closing += (_, e) =>
        {
            if (!SaveDraft())
                e.Cancel = MessageBox.Show(this, "草稿未保存，仍要退出吗？已提交记录不受影响。",
                    "保存失败", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes;
        };
        RefreshCard();
    }

    private void RefreshCard()
    {
        _draft.Stop();
        _directory = null;
        var rows = _log.State.Rows;
        int remaining = rows.Count(r => r.Status == RunLog.Pending);
        Progress.Maximum = rows.Length;
        Progress.Value = rows.Length - remaining;
        Summary.Text = $"已记录 {rows.Length - remaining} / {rows.Length}　·　剩余 {remaining}　·　" +
            $"异常 {rows.Count(IsIssue)}　·　受阻 {rows.Count(r => r.Status == RunLog.Blocked)}";
        _shown = _log.Current?.Id;
        Notice.Text = "";
        Fallback.Visibility = Visibility.Collapsed;
        Body.ScrollToTop();
        if (_log.Current is not { } card)
        {
            Import.IsEnabled = false;
            LaunchRow.Visibility = Editor.Visibility = Visibility.Collapsed;
            CardId.Text = "已保存全部记录  /  请停止操作";
            Heading.Text = "队列已结束";
            static string List(IEnumerable<Row> items) =>
                string.Join("、", items.Select(r => r.Id).DefaultIfEmpty("无"));
            Instructions.Text = $"异常：{List(rows.Where(IsIssue))}\n受阻：{List(rows.Where(r => r.Status == RunLog.Blocked))}" +
                $"\n\n向用户汇报以上数量和卡号，不上传文件。请用户将下列结果文件交回复核：\n{_log.ResultPath}";
            return;
        }
        CardId.Text = "UAT-EP-" + card.Id + "　/　操作步骤";
        Heading.Text = card.Title;
        Sample.Text = card.File + ".midora";
        Launch.IsEnabled = true;
        CopySource.IsEnabled = CopyTarget.IsEnabled = false;
        CopyTarget.Visibility = Kit.HasTarget(card) ? Visibility.Visible : Visibility.Collapsed;
        Instructions.Text = card.Steps.Replace("{" + Kit.Target + "}", "05b-Target.midora（点验收台「复制目标路径」，在打开框粘贴）");
        _changing = true;
        Evidence.Text = rows[_log.Index].Evidence;
        _changing = false;
        EvidenceLabel.Text = $"{card.Id} 实测记录　·　填写观察到的数值、提示或卡点；只关闭本卡测试窗，不保存";
        Saved.Text = Evidence.Text.Length == 0 ? "" : "已恢复草稿，请重新核实";
        EnableSubmit();

        static bool IsIssue(Row r) => r.Status is RunLog.Issue or "未通过";
    }

    private void EnableSubmit()
    {
        Import.IsEnabled = _log.CanImport && Evidence.Text.Length == 0 && _directory == null;
        Block.IsEnabled = !string.IsNullOrWhiteSpace(Evidence.Text);
        Submit.IsEnabled = Abnormal.IsEnabled = Block.IsEnabled && _directory != null;
    }

    private bool SaveDraft()
    {
        _draft.Stop();
        if (_shown == null || _log.State.Rows[_log.Index].Evidence == Evidence.Text) return true;
        try
        {
            _log.Record(_shown, RunLog.Pending, Evidence.Text);
            Saved.Text = "草稿已保存";
            EnableSubmit();
            return true;
        }
        catch (Exception ex)
        {
            Saved.Text = "保存失败";
            Notice.Text = "请暂停并检查目录或可用空间：" + ex.Message;
            return false;
        }
    }

    private void SubmitCard(string status)
    {
        _draft.Stop();
        if (_shown == null || string.IsNullOrWhiteSpace(Evidence.Text) || status != RunLog.Blocked && _directory == null) return;
        try
        {
            _log.Record(_shown, status, Evidence.Text.Trim());
        }
        catch (Exception ex)
        {
            Notice.Text = "提交失败，未切卡，请暂停：" + ex.Message;
            return;
        }
        string submitted = _shown;
        RefreshCard();
        Notice.Text = $"{submitted} 已写入（{status}）" + (_shown == null ? "" : $"。请继续 {_shown}。");
    }

    private void OnSubmit(object sender, RoutedEventArgs e) => SubmitCard(RunLog.Review);
    private void OnAbnormal(object sender, RoutedEventArgs e) => SubmitCard(RunLog.Issue);
    private void OnBlocked(object sender, RoutedEventArgs e) => SubmitCard(RunLog.Blocked);

    private void OnOpenSample(object sender, RoutedEventArgs e)
    {
        if (_log.Current is not { } card || _directory != null) return;
        try
        {
            string directory = _kit.Prepare(_root, card);
            string app = Path.Combine(_root, "App");
            var info = new ProcessStartInfo(Path.Combine(app, "Midora.exe"))
            {
                UseShellExecute = false, WorkingDirectory = app
            };
            info.ArgumentList.Add(Path.Combine(directory, card.File + ".midora"));
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Midora 启动失败。");
            _directory = directory;
            Launch.IsEnabled = false;
            CopySource.IsEnabled = CopyTarget.IsEnabled = true;
            EnableSubmit();
            Notice.Text = $"已请求打开 {card.File}。如未正常打开，记录具体原因，勿使用之前的数据。";
        }
        catch (Exception ex)
        {
            Notice.Text = "无法打开本卡，请停止并检查包：" + ex.Message;
        }
    }

    private void Copy(string text, string message)
    {
        try
        {
            Clipboard.SetText(text);
            Fallback.Visibility = Visibility.Collapsed;
            Notice.Text = message;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Fallback.Text = text;
            Fallback.Visibility = Visibility.Visible;
            Fallback.Focus();
            Fallback.SelectAll();
            Notice.Text = "剪贴板被占用，请在选中文字上按 Ctrl+C。";
        }
    }

    private void OnCopyPrompt(object sender, RoutedEventArgs e) =>
        Copy(Kit.Prompt, "总指令已复制。请粘贴到 Skydive，保持验收台可见。");

    private void OnCopySource(object sender, RoutedEventArgs e)
    {
        if (_directory != null && _log.Current is { } card)
            Copy(Path.Combine(_directory, card.File + ".midora"), "本卡路径已复制。");
    }

    private void OnCopyTarget(object sender, RoutedEventArgs e)
    {
        if (_directory != null && _log.Current is { } card && Kit.HasTarget(card))
            Copy(Path.Combine(_directory, Kit.Target + ".midora"), "目标路径已复制。");
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog { Filter = "验收结果|*.json;*.json.bak" };
            if (dialog.ShowDialog(this) != true) return;
            _log.Import(dialog.FileName);
            RefreshCard();
            Notice.Text = "记录已导入。请从本卡继续。";
        }
        catch (Exception ex) { Notice.Text = "未导入：" + ex.Message; }
    }
}
