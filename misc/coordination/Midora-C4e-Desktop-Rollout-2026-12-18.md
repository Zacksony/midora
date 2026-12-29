# C4e｜普通桌面入口切换与验收

2026-12-18 · 基线 `c5539e0` + 本轮工作树 · [任务与签收表](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4) · [工程验证](#engineering) · [UAT-C4-01 操作](#uat)

**2026-12-19：普通版 UAT-C4-01.a～d 全部验收通过。** 未发布、未进入 OPEN。原 VM 结果 11 项通过（含 12 修复后的复测）。[用户补充决定](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#d-mi12-vm07)只把 VM-07 调整为**未测、非阻塞**；它不是通过，也不证明跨登录会话行为。将来具备同一 Windows 账户同时登录两个不同会话的条件时，仍须按 [06h §5.3](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm) 补测并记录会话标识、程序根和实际结果。

## 1. 变更和边界

追踪：[协调 ADR §22](Midora-C1-Coordination-ADR-2026-12-14.md)、D-MI12、SRS §3.3、16.17/22/34、19.2、20.6、INV-019/093/095/096/125～129。仅对齐授权的两处仓库产品约束；不改变静默测试或发布规则。

| 入口 | 普通入口切换前 | 本轮普通入口与工程对照宿主 |
|---|---|---|
| 无参数、File → New Window | 普通启动使用单例转发 | 每次新开进程，空窗口不重放上次参数；每窗口至多一个活动项目。 |
| 单个已有 .midora 参数、窗口内 Open | 普通入口经单例接收 | 按调用方工作目录解析；启动先检查占用、尝试定位，实际打开时再次取得独占写权。跨根也不能同时写一个文件；Windows 拒绝前台、忙、无权不强抢。窗口内切换仍处理未保存修改。 |
| 设置、会话、资源 | 候选已验证的协调链 | 同根共享设置、最近项目和额度，活动工程、运行目录、Worker 和关闭清理由各进程独立负责。正常关闭等待清理；异常退出后按原租约和回收规则恢复。 |
| 复制、剪切、粘贴 | 普通窗口本地音乐对象与系统摘要，候选走持久槽 | 同一物理程序根、同一用户只认一个持久音乐槽。切窗、全部退出后仍可用；异根隔离。槽代变化、损坏或发布未确认时不退回旧内容。清槽不清目标 Undo/Redo。 |
| 宿主 | 候选有专用分支 | 切换时 `C2Candidate` 已仅转调普通 `App.Main()`；此后独立宿主已移除。使用同一目录的 `Midora.exe` 验证跨窗粘贴，不混用不同程序根。 |

入口复查：[启动](../../src/midora-desktop/Midora.Desktop/App.xaml.cs)、[进程及参数](../../src/midora-desktop/Midora.Desktop/DesktopWindowLaunch.cs)、[主窗口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 与 [音乐命令](../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs)。覆盖 Edit、快捷键、区域菜单、浮动工具、事件列表、三类钢琴卷帘及 Lane/Inst.、Conductor、Arrangement、轨道头和事件乐器栏。清空与损坏时重置分开；文本框和显式诊断文本复制仍使用系统剪贴板。Duplicate、拖放和领域内深拷贝不是持久槽交换。删除普通 App 单例转发及本地音乐读写路径，不删除历史协议测试或对象转换器。项目格式、B3 恢复规则、音乐语义、音频 ABI 和配额不变。

<a id="engineering"></a>

## 2. 切换后工程验证（E16）

### 2.1 两份干净目录，复跑同一批用例

[New-C4eVerification.ps1](../../eng/Testing/New-C4eVerification.ps1) 用同一工作树和锁定依赖生成两个隔离的普通入口根（`Ordinary`、`Control`）、Native AOT Worker 和三个可丢弃的样本；不拷贝任何已有 Data 或 .tmp。重建需 PowerShell 7.2+、仓库 SDK、win-x64 Native AOT 工具链和通过固定清单验证的三份原生库。在仓库根运行：

```powershell
pwsh -NoProfile -NonInteractive -File eng/Testing/New-C4eVerification.ps1 -BassNativeDirectory 'D:\path\to\verified-bass-win-x64'
```

以下为原始验收记录，保留当时的目录名。该次 `outputs/C4e-50bf48da/{Ordinary,Candidate,Projects}`，测试工作区 `.tmp/C4e-50bf48da`。每次使用新目录，以脚本输出的 UAT 路径为准。**两边 21 个 Midora DLL 逐一与对侧及测试构建校验相同**，Worker 相同，原生库分别通过固定清单；验证后两个待验收程序根均无 Data 和 .tmp。本次构建指纹：

| 文件 | SHA-256 |
|---|---|
| Midora.dll | `486CD9686D5651A8C31391D615D7FE4571ABC6F4D996A1F59366D08B64F64BF6` |
| Midora.Audio.Bass.Worker.exe | `6E25B65C4FE009FB2998D5863529CD65EA64E842AE9645345DCB960AC0828B45` |
| Q.midora | `CB6132C3E28681B1BEA137C742DF2B6D9487C73490A4CC60CEBFB575C1DB48B8` |

P 和 P′ 指纹见 01.c。重建后指纹以当次输出为准，勿把其他构建的指纹直接套用。

| 对照 | 本轮实际结果 | 证据范围 |
|---|---|---|
| Ordinary | 70 通过，0 失败，0 跳过 | 把此根部署程序集装入独立测试目录，不污染人工验收根。 |
| Candidate | 70 通过，0 失败，0 跳过 | 重复同一筛选、不同工作目录；不是另 70 种测试。 |
| 入口、路由、B3、迁移 | 两者一致 | 参数与新进程命令行、预检不抢占和最终写权；切根隔离、关干净后重新读取、清槽后目标历史；菜单与焦点、陈旧代、事件包装、导航恢复/损坏回退、旧格式保存。 |
| 真实窗口、前台定位和实时声卡 | 自动化未运行 | 上述是加载部署 DLL 的静默测试，不是启动两对 WPF 窗口。WindowProbe 已改为检查两个独立空窗口，仅构建。普通版实窗接线由用户按 [01.a～d](#uat) 验收通过，不含实时声卡；以前实测及音频复测见 [06h §5.3](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)，不代签本次。 |

### 2.2 回归

Release、win-x64。按测试程序集去重，**4,513 通过，23 跳过，1 项既有失败**。两套入口对照、定向重跑、不同解决方案引用同一测试集均不重复累计。

| 测试集 | 通过 | 跳过 | 失败 |
|---|---:|---:|---:|
| Common / Application / AudioRender / Compiler | 81 / 1,700 / 37 / 576 | 0 | 0 |
| MIDI Export / Persistence / Playback / MIDI | 88 / 285 / 159 / 54 | 0 | 0 |
| Audio.Bass / AudioDevice.BassWasapi | 268 / 38 | 13 / 0 | 0 |
| Desktop / Desktop.Presentation | 635 / 592 | 4 / 6 | 0 / 1 |

- 命令：对 `src/<name>/<name>.slnx` 分别执行 `dotnet test <slnx> -c Release --no-restore -m:1 -nr:false -p:NuGetAudit=false -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。name 为 midora-core、midora-midi、midora-audio、midora-audio-device、midora-desktop。音频组另外指定已验证的 MIDORA_BASS_NATIVE_DIR、MIDORA_TEST_NATIVE_AOT_FILE_WORKER、MIDORA_TEST_SOUNDFONT_PATH（Platinum Grand III.sf2）、MIDORA_TEST_SECOND_SOUNDFONT_PATH（sc55-piano.sf2）；只用离线路径。受长路径修复影响的核心、MIDI、桌面和双入口对照在修复后复跑。
- `eng/Testing/Test-FrozenJsonSchemas.ps1`：源、两份 Release 输出、两种 autocrlf 检出均一致，39 条、15 个不同原始 SHA-256。CoordinationProbe、C2Candidate、WindowProbe、MemoryStage6WpfProbe 和 EditCorrectnessProbe 均构建；不运行实窗探针。
- 未通过：`TimelineTemplateMarkerRenderingTests.CapCacheIsBoundedAndReplacesDpiSizeAndBrushWithoutRetainingListeners`，10,000 次命中上限 1,024 B，最终全套 22,112 B。当前和独立检出 `c5539e0` 单测各 22,136 B。只在诊断时禁用分层编译可通过，不据此判断根因、不替代默认结果。未改表现层缓存、阈值或运行条件。这是另行跟踪的分配问题，不能记成全绿。

<a id="marker-cap-allocation"></a>

**2026-12-19 复核：手柄缓存分配断言已修复。** 保留上面的原始统计。本项只量度 SubVoice 模板手柄位图的热读（SRS §18.4.4、INV-113），不改产品缓存、手柄命中或绘制、音乐数据、运行时设置及延后处理的逻辑参数模型。

- 在 `0e6993d`、.NET 10.0.16、Release win-x64 上，逐次记录计数器，10,000 次 `cache.Get` 内合计 0 B，22,136 B 全在第 9,969 次调用前出现。移除循环内缓存读取仍得到同一结果。JIT 跟踪显示计数区间内测试循环的补丁点（IL 0x113）触发了栈上替换（Tier1-OSR）；仅对照进程关闭 OSR 后为 0 B。此前量到了测试循环自身的运行时开销。
- [修正测试](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineTemplateMarkerRenderingTests.cs) 将两个计数器和完整循环放在单独、禁止内联且首次调用即优化的方法中。仍比较每一次返回的位图引用，连续计量 10,000 次、上限 1,024 B；不扣除基线、不丢弃样本。隔离副本在该轮故意额外分配一次 `byte[1025]`，实测 1,056 B、原断言正确失败；撤销注入后 0 B。
- 默认运行时下手柄测试独立进程复测通过。两轮 `dotnet test src/midora-desktop/Midora.Desktop.Presentation.Tests -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0` 均为 593 通过、6 跳过、0 失败，第二轮 TRX 记录 10,000 次热读 0 B。未重跑其他解决方案或实窗测试。

### 2.3 多进程与故障复测

运行 `dotnet run --project eng/CoordinationProbe -c Release --no-build --no-restore -- --<场景>`。以下为修复长路径后结果；各负载单独起树，仅使用探针自己的程序根、模拟项目和进程。资源数字来自进程树同步采样，不是单窗口使用预算。

| 场景 | 观察结果 |
|---|---|
| project-owners | 种子 125，四方同步争用 100 轮，胜次 26/29/21/24；文件别名、占用、取消切换和进程死亡后释放通过。定位为进程协议检查，不代表 Windows 前台激活。 |
| resources | 两根隔离与同根设置；种子 126，100 轮 600+300+300 争用 1000 通过。四进程清理保留读者，释放后可回收，额度 1000→500→0、活动/物理 900→0。 |
| music、music-baseline、music-released | 四进程 100 轮（17501）、全部退出后独立读取、5 种关闭对照通过。终止到最后句柄释放有间隔，期间不误判可回收。 |
| timeline、transactions、music-faults | 分别 5、44、27 项通过。含来源退出、读写期间中断、竞争、保全与重置；另跑 `--music-faults reset` 三个中断点。 |
| music-guard、music-matrix、music-smoke | 先确认守卫确实停止登记进程。1/2/4 进程矩阵 81 轮，工作集/私有峰值 540,020,736 / 232,927,232 B。连续 300 轮（12401～12403），峰值 548,257,792 / 249,020,416 B，系统可用最低 18,997,719,040 B；无声卡 Worker。 |

**实测发现并修复：** 原 apphost 在 `music-faults` 前 24 项通过，重置的 Preserved 阶段失败。受损正文路径 233 字符可打开，保全索引路径达 273 字符；探针原先只转发 5664，补充 Win32 错误和方法后定位为 `Preserve → Open` 错误 3。同目录用 dotnet 托管入口、缩短根或具备长路径能力的宿主不一定复现，不能推断普通桌面必现。

[WindowsStorageIdentity](../../src/midora-common/Midora.Common/Coordination/WindowsStorageIdentity.cs) 和 [MusicSlotFiles](../../src/midora-core/Midora.Application/MusicClipboard/MusicSlotFiles.cs) 在原生 API 边界处理可信本地盘长路径，保持物理身份、防重解析、不可覆盖、配额与校验不变。[恢复用例](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Recovery.cs) 比较两类长根的原始证据字节；故障复测使用原来失败的 apphost 位置。未修改系统长路径策略。

本轮不是重做 [C4d 全量规模和长稳](Midora-C4d-Clipboard-Verification-2026-12-17.md)、跨账户、重启或实声验证。没有把独立进程探针算作双实窗验证。

<a id="uat"></a>

## 3. UAT-C4-01｜普通版验收通过（2026-12-19）

**入口：** `D:\Programing\midora\outputs\C4e-50bf48da\Ordinary\Midora.exe`。不要用 Candidate、旧发布包或混用不同目录下的 Midora。无需设置音色库、播放、改系统剪贴板或重复虚拟机整套测试。

**项目：** 同级 `Projects` 下的 P、Q、P-external 都是可丢弃样本。P 和 Q 为 480 TPQN、1920 Tick 的 MIDI Segment，重开应恢复钢琴卷帘和 CC11。P（C2 – A）音符在 24、72，Q（C2 – B）音符在 480。P-external 是另一份包含 Orbit 的有效工程。**不要在创作原件上做外部替换。**

### 01.a 启动、定位、保护未保存的另一窗口

1. 无参启动普通版，打开 P。File → New Window 应另开空窗，打开 Q。给 Q 多写一个音符，先不保存。
2. 在 PowerShell 单独执行下列命令；不要在 Q 内用 Open 替换 Q。

```powershell
& 'D:\Programing\midora\outputs\C4e-50bf48da\Ordinary\Midora.exe' 'D:\Programing\midora\outputs\C4e-50bf48da\Projects\P.midora'
```

3. 应找到原 P，在 Windows 拒绝前台时明确提示如何切换。不能再有第二个可写 P。Q 的改动还在；在 Q 撤销刚写的音符，仅保留原来的一条。

### 01.b 粘贴、全部退出、重开、清空

1. 在 P 的**上方钢琴卷帘**只框选两条音符，Ctrl+C。到 Q 的钢琴卷帘把蓝色编辑线放在空位（如 Tick 960），Ctrl+V。Q 应共三条，新增两条间隔 48 Tick；若在 960 粘贴，三条起点是 480、960、1008。CC11 不应被一起复制。
2. 关闭全部窗口，不保存修改。从**同一个 Ordinary 目录**重新打开 Q，再用 New Window 打开 P。不要重新复制，Q 在相同空位仍能贴出同样两条。
3. 在 P 执行 Edit → Clear Music Clipboard。两窗均不能再贴出旧内容；回到 Q 钢琴卷帘 Ctrl+Z、Ctrl+Y，音符数应为 1 → 3，重做不能把旧剪贴板恢复。再撤销一次，使 Q 留一条。保持 P、Q 打开。

### 01.c 外改、取消与另存副本

1. 在 P 的空位新建一条容易辨认的音符，**保持未保存**。下面只针对本次输出的未变更样本，先检查目录、文件、哈希和目标名，再在同目录替换并保留 P-original。若提示不匹配，停止，别绕过保护；重建时应改用新目录、新样本对应的校验值。

```powershell
& {
    $ErrorActionPreference = 'Stop'
    $dir = 'D:\Programing\midora\outputs\C4e-50bf48da\Projects'
    $p = Join-Path $dir 'P.midora'
    $ext = Join-Path $dir 'P-external.midora'
    $stage = Join-Path $dir 'P-incoming.tmp'
    $backup = Join-Path $dir 'P-original.midora'
    foreach ($item in $dir, $p, $ext) {
        if ((Get-Item -LiteralPath $item).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected reparse point: $item"
        }
    }
    foreach ($target in $stage, $backup, (Join-Path $dir 'P-mine.midora')) {
        if (Test-Path -LiteralPath $target) { throw "Already exists: $target" }
    }
    $oldHash = 'DD6D13F6231C200D74948F7EDC10E7FE5FCDA4A2A97986A32B8BDF9BD8764DC1'
    $newHash = '4D13FD0F931462A5E2BA98A5A640D6F2A15BEBE5985F3E9773A80782E1786DBE'
    if ((Get-FileHash -LiteralPath $p).Hash -ne $oldHash) { throw 'Not the untouched sample P' }
    if ((Get-FileHash -LiteralPath $ext).Hash -ne $newHash) { throw 'Not the external sample' }
    [IO.File]::Copy($ext, $stage)
    [IO.File]::Replace($stage, $p, $backup)
    if ((Get-FileHash -LiteralPath $backup).Hash -ne $oldHash -or
        (Get-FileHash -LiteralPath $p).Hash -ne $newHash) { throw 'Check P and P-original' }
    'OK: external P installed, original P retained as P-original.midora'
}
```

2. 在原 P 窗口 Ctrl+S。应出现 **Project File Changed**，先 Cancel，内存修改不丢。再 Ctrl+S，选择 **Save Copy...** 到未占用的 `P-mine.midora`。不要选覆盖。另存副本不应把当前 P 当作已保存。
3. 确认副本已写好，关闭原 P 时放弃内存修改。重新打开磁盘上的 P，应见外部 Orbit 工程。再打开 P-mine，应见自己的新增音符。原始两音符版仍在 P-original，若想重测可从它复制到一个新文件名。无需覆盖恢复任何真实项目。

### 01.d 两窗隔离与关闭

P-mine 和 Q 各做一次可分辨的编辑，分别撤销，只影响各自窗口。关掉 P-mine 后，在 Q 添加音符、保存、关闭再打开，确认 Q 仅含 Q 的改动。若希望保留原 Q，可先在资源管理器将原文件复制到另一个空闲文件名。

**验收结果（2026-12-19）：** 用户确认 01.a 启动与定位、01.b 跨窗口粘贴及重开与清空、01.c 外改冲突处理、01.d 关闭与隔离全部通过。[签收表与原反馈](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4)。本次人工验收不改变 §2 的工程结果，VM-07 仍需单独补测。
