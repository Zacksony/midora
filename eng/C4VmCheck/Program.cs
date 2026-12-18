using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Midora.Common.Coordination;

internal static class Program
{
    static readonly string Root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    static readonly string[] Apps = ["App-A", "App-B", "Swap"];
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly string[] Codes = ["BASE", "TEXT", "ROOT", "USERS", "LOCK", "ACL", "SESSION",
        "LOGOFF", "REBOOT", "VERSION", "REJECT", "AUDIO"];
    static readonly string[] Titles = ["同根复制", "Windows 文本", "异根", "双账户", "项目写锁", "真实权限",
        "同用户双会话", "注销", "重启", "双向换版", "旧版拒绝", "可选音频"];
    static readonly string[] States = ["通过", "失败", "受阻", "未测"];
    sealed record Kit(string Current, string C2, string CurrentZip, string C2Zip, Dictionary<string, string> Samples);
    static Kit kit = null!;

    static void Require(bool value, string error)
    {
        if (!value) throw new InvalidDataException(error);
    }

    static void Plain(string path)
    {
        Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "发现链接或目录联接：" + Path.GetFileName(path));
    }

    static string Existing(string dir, string relative)
    {
        Plain(dir);
        foreach (string component in relative.Split('/'))
        {
            Require(component is not ("" or "." or "..") && component.IndexOfAny(Path.GetInvalidFileNameChars()) < 0,
                "文件名无效。");
            dir = Path.Combine(dir, component);
            Plain(dir);
        }
        return dir;
    }

    static string Hash(Stream s) => Convert.ToHexString(SHA256.HashData(s));
    static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Hash(stream);
    }
    static string Alias(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    static string Archive(string version) => Existing(Root, $"Versions/{version}.zip");
    static Dictionary<string, string> Image(string version)
    {
        string file = Archive(version);
        using var stream = File.OpenRead(file);
        Require(Hash(stream) == (version == "C2" ? kit.C2Zip : kit.CurrentZip), "换版镜像损坏：" + version);
        stream.Position = 0;
        using var zip = new ZipArchive(stream);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            string name = e.FullName.Replace('\\', '/');
            Require(name.Split('/')[0] is not ("Data" or ".tmp"), "无效的换版清单。");
            using var content = e.Open();
            result.Add(name, Hash(content));
        }
        return result;
    }

    static (Dictionary<string,string> current, Dictionary<string,string> old) Images()
    {
        var current = Image("Current");
        var old = Image("C2");
        Require(current.Keys.ToHashSet().SetEquals(old.Keys) && current.ContainsKey("Midora.C2Candidate.exe") &&
            current.ContainsKey("audio-worker/Midora.Audio.Bass.Worker.exe") &&
            current["Midora.dll"] != old["Midora.dll"], "版本文件集不匹配。");
        return (current, old);
    }

    static string Identify(string app, Dictionary<string,string> current, Dictionary<string,string> old)
    {
        var folder = Existing(Root, app);
        bool isCurrent = true, isOld = true;
        foreach (var (key, expected) in current)
        {
            var digest = Hash(Existing(folder, key));
            isCurrent &= digest == expected;
            isOld &= digest == old[key];
            Require(isCurrent || isOld, $"{app} 版本不完整或不一致：{key}。请保留现场，勿继续换版。");
        }
        return isCurrent ? "Current" : "C2";
    }

    static void NoRunningApp()
    {
        foreach (var exe in new[] { "Midora.C2Candidate", "Midora", "Midora.Audio.Bass.Worker" })
        {
            var list = Process.GetProcessesByName(exe);
            foreach (var p in list) p.Dispose();
            Require(list.Length == 0, "仍有 " + exe + " 进程。请检查所有会话并正常退出，稍候重试。");
        }
    }

    static void SwitchTo(string target)
    {
        NoRunningApp();
        var (current, old) = Images();
        string dir = Existing(Root, "Swap");
        var id = WindowsStorageIdentity.DirectoryId(dir);
        string before = Identify("Swap", current, old);
        if (before != target)
        {
            var changes = current.Keys.Where(k => current[k] != old[k]).ToArray();
            var expected = target == "C2" ? old : current;
            var prior = target == "C2" ? current : old;
            using var archive = ZipFile.OpenRead(Archive(target));
            var pending = new List<(string key, string temp)>();
            try
            {
                foreach (string key in changes)
                {
                    string path = Existing(dir, key);
                    Require(!key.StartsWith("Data/", StringComparison.OrdinalIgnoreCase) &&
                        !key.StartsWith(".tmp/", StringComparison.OrdinalIgnoreCase), "禁止修改数据目录。");
                    string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    archive.GetEntry(key)!.ExtractToFile(tmp, false);
                    pending.Add((key, tmp));
                    Require(Hash(tmp) == expected[key], "暂存校验失败。");
                    using var access = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    Require(Hash(access) == prior[key], "可执行文件已变化。");
                }
                NoRunningApp();
                Require(id == WindowsStorageIdentity.DirectoryId(dir), "Swap 目录已改变。");
                foreach (var (key, tmp) in pending)
                    File.Move(tmp, Existing(dir, key), true);
            }
            finally
            {
                foreach (var (_, tmp) in pending) if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        Require(id == WindowsStorageIdentity.DirectoryId(dir) && Identify("Swap", current, old) == target,
            "换版校验失败。请停止并保留现场。");
        Console.WriteLine($"Swap: {before} → {target}，程序文件与目录身份校验通过。");
        Record("SWAP-" + target, "automatic", "");
    }

    static object Inspect(Func<object> test)
    {
        try { return test(); }
        catch (FileNotFoundException) { return "absent"; }
        catch (DirectoryNotFoundException) { return "absent"; }
        catch (Exception ex) { return $"error:{ex.GetType().Name}:{ex.HResult:X8}"; }
    }

    static object Describe(string path)
    {
        Plain(path);
        long size = new FileInfo(path).Length;
        return new { Bytes = size, SHA256 = size <= 64L << 20 ? Hash(path) : "too-large" };
    }

    static object ObserveApp(string app)
    {
        string folder = Existing(Root, app);
        object Sessions(string area) => Inspect(() =>
            Directory.EnumerateDirectories(Existing(folder, ".tmp/" + area), "session-*")
                .Select(Path.GetFileName).Where(n => n != null && Regex.IsMatch(n, "^session-[a-fA-F0-9]{32}$"))
                .Select(n => Alias(n!)).Order().Take(128).ToArray());
        var id = WindowsStorageIdentity.DirectoryId(folder);
        string slot = "Data/SharedClipboard/" + CoordinationKey.MusicSlot(id).Digest;
        var version = FileVersionInfo.GetVersionInfo(Existing(folder, "Midora.dll")).ProductVersion;
        var index = Inspect(() => Describe(Existing(folder, slot + "/current")));
        string label = index is string status ? status : JsonSerializer.SerializeToElement(index)
            .GetProperty("SHA256").GetString()![..10];
        Console.WriteLine($"  {app,-5}  {(version?.Contains(kit.Current) == true ? "Current" : version?.Contains(kit.C2) == true ? "C2" : "?"),-7} 根 {Alias(id.Token)}  自己的索引 {label}");
        return new
        {
            FolderId = Alias(id.Token), Version = version, SlotAlias = Alias(slot), Index = index,
            ContentSessions = Sessions("SessionContent"), CacheSessions = Sessions("AudioCache"),
            Bodies = Inspect(() => Directory.EnumerateFiles(Existing(folder, slot), "*.music")
                .Order().Take(20).Select(Describe).ToArray()),
            Settings = Inspect(() => Describe(Existing(folder, "Data/Preferences/preferences-v2.json")))
        };
    }

    static string Evidence()
    {
        string dir = Path.Combine(Root, "Evidence");
        Directory.CreateDirectory(dir);
        Plain(dir);
        return dir;
    }

    static void Record(string code, string result, string note)
    {
        using var account = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var logon = account.Groups?.OfType<SecurityIdentifier>().FirstOrDefault(x =>
            x.Value.StartsWith("S-1-5-5-", StringComparison.Ordinal))?.Value;
        var now = DateTimeOffset.UtcNow;
        var uid = Alias(account.User!.Value);
        Console.WriteLine($"账户代号 {uid}  会话 {process.SessionId}  {code} {result}");
        var entry = new
        {
            Format = 1, Utc = now, Code = code, Result = result, Note = note,
            UserAlias = uid, LogonAlias = logon is null ? null : Alias(logon), Session = process.SessionId,
            BootEstimate = now.AddMilliseconds(-Environment.TickCount64),
            OS = Environment.OSVersion.Version.ToString(), Framework = RuntimeInformation.FrameworkDescription,
            Desktop = Assembly.Load("PresentationFramework").GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            kit.Current, kit.C2, Kit = Hash(Existing(Root, "kit.json")),
            Installations = Apps.ToDictionary(a => a, a => Inspect(() => ObserveApp(a))),
            LockSample = Inspect(() => Describe(Existing(Root, "Projects/Lock.midora"))),
            RestrictedSample = Inspect(() => Describe(Existing(Root, "Restricted/Denied.midora")))
        };
        string path = Path.Combine(Evidence(), $"C4-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, entry, Json);
        Console.WriteLine("已记录 " + Path.GetFileName(path));
    }

    static void Check()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Root)!);
        Require(drive.DriveType == DriveType.Fixed && drive.DriveFormat == "NTFS" &&
            RuntimeInformation.OSArchitecture == Architecture.X64, "本包需 x64 Windows、本机固定 NTFS 卷。");
        Console.WriteLine($"系统 {Environment.OSVersion.Version}，.NET {Environment.Version}，空间 {drive.AvailableFreeSpace >> 20} MiB");
        var (current, old) = Images();
        var ids = new HashSet<StorageIdentity>();
        foreach (var name in Apps)
        {
            string version = Identify(name, current, old);
            var dir = Existing(Root, name);
            Require(ids.Add(WindowsStorageIdentity.DirectoryId(dir)), "测试目录不可重合。");
            Require(name == "Swap" || version == "Current", name + " 版本不符合预期。");
            string scratch = Path.Combine(dir, ".check-" + Guid.NewGuid().ToString("N"));
            using var f = new FileStream(scratch, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
            f.WriteByte(1);
            f.Flush(true);
            Console.WriteLine($"{name} {version} 文件校验及临时写入通过。");
        }
        foreach (var (file, digest) in kit.Samples)
            Require(Hash(Existing(Root, file)) == digest, "样例或工具已变化：" + file);
        Record("CHECK", "automatic", "");
        Console.WriteLine("初检完成。未测试窗口、账户边界或设备。");
    }

    static void Export()
    {
        var files = Directory.GetFiles(Evidence(), "C4-*.json").Where(p =>
            Regex.IsMatch(Path.GetFileName(p), @"^C4-\d{8}-\d{6}-[0-9a-f]{32}\.json$")).Order().ToArray();
        Require(files.Length > 0, "没有记录。");
        string path = Path.Combine(Root, $"C4-Results-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var file in files)
            {
                Plain(file);
                Require(new FileInfo(file).Length < 256 * 1024, "记录体积异常。");
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                var r = doc.RootElement;
                if (r.GetProperty("Result").GetString() != "automatic")
                    Console.WriteLine($"{r.GetProperty("Code")}  {r.GetProperty("Result")}  {r.GetProperty("Note")}");
                zip.CreateEntryFromFile(file, Path.GetFileName(file));
            }
        }
        Console.WriteLine($"已导出 {files.Length} 条记录到根目录：{Path.GetFileName(path)}。请先确认手写备注没有隐私。");
    }

    static string Input(string prompt)
    {
        Console.Write(prompt + " > ");
        return Console.ReadLine()?.Trim() ?? throw new EndOfStreamException();
    }

    static void Report()
    {
        for (int i = 0; i < Codes.Length; ++i) Console.WriteLine($"{i + 1,2} {Codes[i],-8} {Titles[i]}");
        Require(int.TryParse(Input("输入编号 1～12"), out int item) && item >= 1 && item <= Codes.Length, "无效编号。");
        Require(int.TryParse(Input("1 通过  2 失败  3 受阻  4 未测"), out int s) && s is >= 1 and <= 4, "无效状态。");
        Record(Codes[item - 1], States[s - 1], Input("实际现象/复测说明，可留空。不要输入账号、密码或私人路径"));
    }

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        bool menu = args.Length == 0;
        do
        {
            try
            {
                foreach (var d in Parents(Root)) Plain(d);
                kit = JsonSerializer.Deserialize<Kit>(File.ReadAllText(Existing(Root, "kit.json")))!;
                if (menu)
                {
                    Console.WriteLine("\nC4 虚拟机验证 | 请先阅读 00-START-HERE.txt");
                    Console.WriteLine("1 初检  2 留取快照  3 记录结果  4 Swap 换当前版  5 Swap 换旧版  6 导出记录  0 退出");
                }
                string? choice = menu ? Input("选择") : args.FirstOrDefault();
                switch (choice)
                {
                    case "0": return 0;
                    case "1": case "check": Check(); break;
                    case "2": case "snapshot": Record("SNAP", "automatic", menu ? Input("阶段标签，如 U1-before") : ""); break;
                    case "3": Report(); break;
                    case "4": case "current":
                    case "5": case "old":
                        if (!menu || Input("仅原位更换 Swap 的程序文件。确认所有会话均已关闭 Midora？输入 YES") == "YES")
                            SwitchTo(choice is "4" or "current" ? "Current" : "C2");
                        break;
                    case "6": case "export": Export(); break;
                    default: throw new ArgumentException("无效选项。");
                }
            }
            catch (EndOfStreamException) { return 1; }
            catch (Exception ex)
            {
                Console.WriteLine("未完成：" + ex.Message);
                if (!menu) return 1;
            }
        } while (menu);
        return 0;
    }

    static IEnumerable<string> Parents(string path)
    {
        for (DirectoryInfo? d = new(path); d != null; d = d.Parent) yield return d.FullName;
    }
}
