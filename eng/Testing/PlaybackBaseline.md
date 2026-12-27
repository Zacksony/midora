# 播放与音频验证包 · VI-0 / VI-a1 / VI-a2 / VI-b1 / VI-b2 / VI-c / VI-d0 / VI-d

[测试总入口](README.md) · [基线实测和已知失败](../../misc/Midora-Editing-and-Playback-2026-12-21/21-Batch-VI-Baseline.md) · [复测协议](../../misc/Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md)

这是一组独立的测量程序和校验器，不是播放功能开关。程序通过原有测试友元访问生产程序集，**正式配对不会**把探针编入主端或音频 Worker；为归因另编译的插桩副本须单列。产品目标、故障注入、连续供帧实验各自分组。只有明确授权才能开真实窗口或使用真实设备。无系统输入注入、录音或系统音量调整。测量不要并行运行。

## 按问题复测

若只想读已有结果，直接用 [§5](#review) 的 `-Check` 和 `-Table`，不需要本地 BASS、音色库或设备。**检查证据是否完整**与**判定结果是否达标**是两件事；已知错误也必须能被复查。第一次改动建议先做权限检查与 S 组，再按改动选择实机组。不能拿不相关的健康样本代替必测场景。

| 目的 | 归档名（不含 .json.gz） | 授权 | 本机约 min | 先看什么 |
|---|---|---|---:|---|
| 投影基线 | `projection` `boundary` | S | 1.5 | 同一布局有序来源、跨布局消息、同帧及零帧反例 |
| 主播放／整圈／试听无帧 | `screen -FrameBoundary` | W+A | 另计 | [§9](#frames) 真实任务通知、进程握手、位置、解锁及正常冷热对照 |
| 停止·目录 | `index` `journal` | S | 3.3 | 独立索引与真实 PCM 扫描 |
| 停止·主窗 | `windowend` `windowcontrol` | W+A | 14.5 | 主窗、末次回执至可响应、主动停与安静尾 |
| 停止·时长 | `end` | A | 86.5 | 固定密度/固定音符数、完整与尾段播放 |
| 尾帧与循环 | `loops` `simulated` `endpoint` `prototype` `restart` `interrupt` `windowloop` | S、A、W+A | 11.2 | 端点、恢复和现有循环/实验两臂（分组比较） |
| Tooltip | `screen` `tooltip` | W+A | 3.6 | 先确认实际屏幕和缩放，再看提示与后端位置；[VI-c](#window-tips) 另加生命周期，不计入历史耗时 |
| 冷播 | `projection` `query` `slices` `prefetch` | S、A | 12.9 | 事件、来源、需求查询和预取对照 |
| [VI-d](#12-vi-d冷播滚动读者m0-交错矩阵及首批供给) | `rolling`、`matrix`、`startup` | S、A、W+A | 分开运行 | 查完整事件、首批、全程分配及独立停止时钟 |
| 冷热主矩阵 | `matrix` `solo` | A | 36.4 | 控制器 96 次及独立重放 16 次 |
| 热播 | `cache` `block` | S、A | 6.8 | 真实租约及不替代正式 Worker 的实验副本 |
| 实窗与监听 | `window` `monitor` `restore` | W+A | 24.5 | 主端视图、超限回滚、恢复播放 |
| 编译定因 | `range` `range-jit` `restore-jit` | S、W+A | 6.2 | 正式范围与独立 JIT/编译计时 |
| 配置 | `buffers-min` `buffers-ahead-min` `buffers-request-min` `buffers-default` `buffers-max` `buffers-sf2` | A | 3.8 | 预渲染和设备请求单因素对照，大库需另行确认 |
| 采集成本 | `smoke` `calibrate` `overhead` | A | 7.4 | 先行试播、交错对照、观察器干扰 |

`S` 为静默；`A` 为当次获准的真实设备输出；`W+A` 还需当次允许实窗。表中是**归档名**，实际 `-Suite`、轮次、实验构建和参数见下文；例如 `buffers-*` 都是 `-Suite buffers`。按本次正式测量的组内墙钟估算，构建、归档、试跑与中断重跑另计，不能用于设超时。不同目的可能复用同一组，按名去重。

## 1. 固定待测版本

在仓库根目录的 x64 PowerShell 7.2+ 中执行。要求当前仓库锁定的 SDK、原生 AOT 构建工具和已供给的 win-x64 BASS 三库；脚本默认从已有 Desktop Release 的 audio-worker 只取原生库，也可通过 -BassNativeDirectory 提供本机目录。不会下载或替换第三方库。

```powershell
$pair = & ./eng/Testing/New-PlaybackBaseline.ps1
$pair
```

先检查产品源的 Git 状态，默认拒绝未提交的产品修改。确有本地候选时显式加 `-AllowProductChanges` 并检查清单中列出的差异。独立目录内 locked restore 后重建 Release Desktop 与同版本 Native AOT Worker；版本清单放在 `.tmp/VI-Pair-*/subject/subject.json`。不会发布 dist。只使用自己构建的可信目录，清单用于排错，不是可信签名；不要把从外部获得的目录当成程序运行。

**同一测量工具、不同产品。** 若候选和基线使用不同输出目录或程序集，建议两次都传 `-ProbeReference $original`（同一份本机构建的基线 subject 目录），`-Subject` 分别传旧版和候选。例如：

```powershell
$measure = './eng/Testing/Test-PlaybackBaseline.ps1'
& $measure -Suite projection -Subject $original -ProbeReference $original -Repeat 3
& $measure -Suite projection -Subject $candidate -ProbeReference $original -Repeat 3
```

其中 `-ProbeReference` 只决定编译两份测试程序集时的引用，运行时产品 DLL 和 Worker 始终来自各自的 `-Subject`；两处均检查清单。默认两者相同。若正式接口或协议变化导致同一探针无法调用两端，须先做观测兼容并重新测两端，不能跳过摘要检查。实验 Worker 只接受同类实验引用，不能当正式基线。

## 2. 静默入口（默认）

```powershell
# 无需构建、不启动探针：逐项检查权限开关与不适用的参数是否被入口拒绝。
& ./eng/Testing/Test-PlaybackBaselineAccess.ps1
$test = './eng/Testing/Test-PlaybackBaseline.ps1'
& $test -Subject $pair -Suite projection -Repeat 3  # 默认单轮，冻结时使用三轮
& $test -Subject $pair -Suite boundary         # 修复前有反例，采集后会明确返回失败
& $test -Subject $pair -Suite loops -Repeat 3  # 离线 BASS，不打开输出设备
& $test -Subject $pair -Suite query -Repeat 3
& $test -Subject $pair -Suite cache -Repeat 3
& $test -Subject $pair -Suite index
& $test -Subject $pair -Suite journal -Repeat 3
```

- `projection`：SMF 正式导入，18 s、1,600/16,000 NoteOn/s、16 个 Channel、8 种布局。逐条独立核对通道消息、帧和数量，再比较跨布局音乐摘要和同布局含来源的有序摘要。
- `boundary`：不启设备的正 Tick 零帧/短段、局部裁剪、共享组、真实间隙、文件计划、同帧分页与需求过滤反例。金值为有理数帧换算和 canonical Tick 序列；失败应保留原值，不能固化为正确行为。不是文件落盘、生产回调或已修复的证明。
- `loops`：8 个单圈、两种离线块长逐字节比对、14 组短缓存/重新预备的流式实验、1,024 次模拟切代及主动欠载。实验准备允许分配，记录但不计作产品热路径；没有实际产品跨圈实现。
- `query`：3 s、16 种布局，依次以 512、2,400、12,000 帧分窗，三轮交错，逐条比较，单列查询线程分配。只在 24 帧/Tick 的此样本用整读辅助核对，不用相互有同一错误的两份分页数据作金值。
- `cache`：16 个租约读取流，部分尾块；同一读法逐片读和实验每流保留一个已校验块，按种子 19～34 逐字节校验。与真实播放的 Worker 读取量分开。
- `journal`：第 0 轮为真实 PCM journal 的 4 档 × 5 种参数 × 3 遍，1、2 轮分别重写大文件后先 B / 先 A。比较文件序号、块号、大小和偏移；另跑各自版本的正式接收。会在测试目录写入数 GiB 并产生大量逻辑读取，非日常快速测试。
- `index`：仅合成目录实验，1 / 16 路 × 1 / 10 / 30 分钟，逐项对照，6 遍，每档 5 类故障。没有用它替换生产读写器，不能用它的时间作为 Stop 耗时。

## 3. 真实输出 A、实窗 W+A

**必须重新取得本轮授权**，不可因上次同意、环境变量或此次仅要求“跑全套”就启用。A 使用默认 WASAPI 设备，测试曲为 −90 dB，可能短暂发声；W 还会打开主窗、改变窗口与焦点、打开提示。未知设备或采样率不符应单列缺测，**不要改系统音量、设备、采样率或 DPI 来凑样本**。本组历史口径为 48 kHz。W 不捕获桌面，不模拟键鼠；用程序内操作、WPF 渲染事件与 Dispatcher 输入排队。

```powershell
# 以下各行均为独立 opt-in；只运行本轮已有具体授权的命令。
& $test -Subject $pair -Suite smoke -AllowRealtimeAudio
& $test -Subject $pair -Suite calibrate -Repeat 3 -AllowRealtimeAudio
& $test -Subject $pair -Suite overhead -Repeat 4 -AllowRealtimeAudio
& $test -Subject $pair -Suite matrix -Repeat 3 -AllowRealtimeAudio
& $test -Subject $pair -Suite end -Repeat 6 -AllowRealtimeAudio
& $test -Subject $pair -Suite restart -Repeat 3 -AllowRealtimeAudio
& $test -Subject $pair -Suite interrupt -Repeat 3 -AllowRealtimeAudio
# 可选：另跑同探针的原版 / 新版，保留总计时并拆开最后一次关闭。仅有 A 授权时运行。
& $test -Subject $pair -ProbeReference $original -Suite interrupt -Repeat 6 -InterruptTimings -AllowRealtimeAudio
& $test -Subject $pair -Suite endpoint -Repeat 3 -AllowRealtimeAudio
& $test -Subject $pair -Suite prototype -Repeat 3 -AllowRealtimeAudio
& $test -Subject $pair -Suite buffers -Repeat 3 -Ahead 20 -Request 5 -AllowRealtimeAudio
# 两个单变量对照：实际设备请求与软件预渲染不能混为一个参数。
& $test -Subject $pair -Suite buffers -Repeat 3 -Ahead 20 -Request 50 -AllowRealtimeAudio
& $test -Subject $pair -Suite buffers -Repeat 3 -Ahead 100 -Request 5 -AllowRealtimeAudio
& $test -Subject $pair -Suite buffers -Repeat 3 -AllowRealtimeAudio
& $test -Subject $pair -Suite buffers -Repeat 3 -Ahead 2000 -Request 200 -AllowRealtimeAudio
# 额外扩展组仅在已获当次指定真实库的授权后执行，$sf2 须指向那个本地文件。
& $test -Subject $pair -Suite buffers -Repeat 3 -AllowRealtimeAudio -SoundFont $sf2
& $test -Subject $pair -Suite screen -AllowWindow -AllowRealtimeAudio
& $test -Subject $pair -Suite windowend -AllowWindow -AllowRealtimeAudio
& $test -Subject $pair -Suite windowcontrol -AllowWindow -AllowRealtimeAudio
& $test -Subject $pair -Suite tooltip -Repeat 3 -AllowWindow -AllowRealtimeAudio
& $test -Subject $pair -Suite window -Repeat 3 -AllowWindow -AllowRealtimeAudio
& $test -Subject $pair -Suite windowloop -Repeat 3 -AllowWindow -AllowRealtimeAudio
& $test -Subject $pair -Suite monitor -Repeat 3 -AllowWindow -AllowRealtimeAudio
& $test -Subject $pair -Suite restore -Repeat 2 -AllowWindow -AllowRealtimeAudio
```

- `smoke` 先验冷热，`calibrate` / `overhead` 分别为 4 s 低密度、18 s 高密度 400 轨，轮换是否加独立观察器。两臂都保留正式后端、控制器 Update 和基本计时/资源采样，不能据此声称测得软件完全无采集的开销。
- `matrix` 每轮 16 会话 × 冷热两次，每次 18 秒；单任务轮换顺序。热必须确认实际缓存来源。 `end` 轮次 0～5，单路 1 / 10 / 30 分钟固定密度及倒序固定总音符数，另从各自最后 10 s 冷热、提前停止；合计约 86 分钟。 `buffers` 单列 20 / 100 / 2000 ms 预渲染与 5 / 50 / 200 ms 请求，另可为该组加 `-SoundFont <本地 .sf2 路径>`，不复制、不解析、不校验库内容，只用路径摘要、长度和修改时间标记样本；不是文件身份认证。
- `restart` 正式控制器＋Worker 现状，另记两个零帧任务和恢复；`interrupt` 覆盖切监听、Seek、改范围、一次回绕、退出循环、取消预热、显式停止、模拟设备丢失通知和重选、自然停止、重播和退出；不真的拔设备。`endpoint` 同一底层的接口估计排队，比较立即停止和延时对照；80 ms 只作实验。`prototype` 独立供帧实验，含 1 次刻意制造欠载。后两组不经过正式 Worker，**都不能证明扬声器实际已播完**。

## 4. 细项与隔离对照

```powershell
& $test -Subject $pair -Suite simulated -Repeat 3
& $test -Subject $pair -Suite range -Repeat 3
& $test -Subject $pair -Suite slices -Repeat 3
# 以下三组真实输出，需 A 授权
& $test -Subject $pair -Suite solo -AllowRealtimeAudio
& $test -Subject $pair -Suite prefetch -Repeat 3 -AllowRealtimeAudio
$lab = & ./eng/Testing/New-PlaybackBaseline.ps1 -BlockExperiment
& $test -Subject $lab -Suite block -AllowRealtimeAudio
```

- `simulated`：6 种采样率（8,000、44,100、48,000、48,001、96,000、192,000 Hz）× 7 种帧序列 × 6 个块长（1、257、480、960、2,400、4,096）× 正常/尾块前强制欠载。通过生产环形缓冲验证有效样本不重不漏、末端补零、Buffering 时钟、保护区与拉取分配。实际 BASS 离线生成三种序列，另四种是人工样本；不是设备驱动验证。
- `range`：16/400 轨、10 s、每秒 16,000 NoteOn，背景不读或按 512/12,000 帧读取；3 种顺序，每组先 3 次预热，后 40 对新范围和同范围。只计正式 `CompileForPlayback` 调用外墙钟与当前线程分配/JIT、进程 GC 暂停时间。与早期在编译器内部插入的计时不同，JIT 和 GC 不叠加到总耗时上。
- `solo` 对部分矩阵另起控制器复验，不是 Solo 独奏；`slices` 是静默预取负例，覆盖 60 段跳读/监听变更、容量仅 7 条时回退、取消后续读。`prefetch` 只在测试宿主包装已完成的计划，比较直读、12,000 帧、8,192 条上限两臂，真实传输另对比计数和有序摘要。**不**对任意大样本或其他语义作等价承诺。
- `block` 临时在工作目录生成两份源码实验副本，编译性替换限定在该副本的 Worker；匹配点消失、脚本或版本不符时中止。仅在同一实验副本内比较冷写 C → 原样 H → 保留每路一个块 X/Y → 原样 K。不把实验计数器、内存和时间混为主矩阵。严禁用实验副本替换真实安装。
- `windowend` 10 分钟同窗跟随至自然结束，再从最后 10 秒冷/热与主动停；`windowcontrol` 长短、主动停和安静尾部。`window` 实窗 8 种顺序项 × 2 轨数 × 2 密度；`restore` 400 轨每进程 1 次冷播再各听 6 次的 M/S 操作；`monitor` 批次 V 正常切换和超出命令容量被拒后检查回滚及下一次有效请求。`tooltip` 每轮 5 组各 7 个；`screen` 同时检查实际显示环境；`windowloop` 按应用现有机制观察 UI 自动重播，勿与离线循环比较吞吐。

### 增量编译的补充计时

历史表 6 还需要在同次 UI 命令内看增量编译。**仅在独立实验主端**临时替换编译会话文件的构建输入，不改工作树产品或产品 Worker 源码；此副本不能替代未插桩主端。用自己的构建与目录：

```powershell
$diag = & ./eng/Testing/New-PlaybackBaseline.ps1 -RangeExperiment
& $test -Subject $diag -Suite range -RangeExperiment -Repeat 3
# 仅获本次 W+A 授权时才能指定后一组。
& $test -Subject $diag -Suite restore -RangeExperiment -Repeat 2 -AllowWindow -AllowRealtimeAudio
```

每个会话为新起点调用预留 256 个记录，超额中止，不在播放中写文件。会话释放后读取 `Runs[].Compiles[]`。按单调时钟，把 Start、End 乘 1,000 再除以 frequency 得到毫秒，匹配相应的 `switch.at` 与该次 `switch` 行时间戳；`JitTicks` 是当前线程 JIT 用时的 100 ns 单位，非 MIDI Tick。一次动作没有增量调用时记 NA。静默 `range` 样本还按每次调用的 Tick 和先后次序交叉核验。实验和未插桩结果必须分开比较。

<a id="review"></a>

## 5. 核对与比较

每次会先打印 `Run:`。在 `.tmp/VI-<suite>-*/` 下有 `results.json`（每轮落盘）、独立运行的子目录及守护日志。每轮执行前重验清单、独立主端及缓存根、默认关闭两项授权；8 GiB Job 硬上限，同步检查进程树私有内存/工作集和系统余量 2 GiB。保留至少 8 GiB 磁盘余量。单轮未结束不标记 Complete；抛异常、缺证据、端点变化或守护中止应查相应 `child.stderr.log` 和 `guard.jsonl`。已完成但发现欠载等失败会先收齐整组再给非零退出，不可自动重跑到绿为止。可按 `-First` 复查某轮；不能拼接不同设置的报告冒充完整轮次。

每个独立轮次都复制清单内的二进制以隔离运行目录，测试结束仍保留日志和部署。完整重跑前应另预留所有轮次的副本空间；8 GiB 是运行前的剩余空间检查，不是整个验证包的存储上限。归档通过后可按本轮输出的路径移除可重建副本，保留故障证据和配对主端。不要清空整个 `.tmp`。

```powershell
$base = './eng/Testing/Baselines/Playback-VI0'
# 先把完整性和已知失败分开看。不传 -Allow*，不启动 Worker 或任何窗口。
$inventory = & ./eng/Testing/Export-PlaybackBaseline.ps1 -Check $base
$inventory | Where-Object { $_.Violations -or $_.Missing } | Format-Table
$inventory | Measure-Object Runs, Rows, Violations, Missing -Sum | Select-Object Property, Sum
# 仅适用于完整历史设计；逐项核对 10 张表的输入、执行顺序，不比较历史耗时。
$ledger = './eng/Testing/Test-PlaybackBaselineLedger.ps1'
& $ledger -Directory $base
# 读取指定表的原值，按旧列名显示；例如只看矩阵中 400 轨的正式版。
& $ledger -Directory $base -Table 4 | Where-Object { $_.set -eq 'baseline' -and $_.tracks -eq 400 }
# 表 6 主测不改编译器，最后三项为 NA；单独查看插桩实验，不能按行与主测拼接。
& $ledger -Directory $base -Table 6 -RangeExperiment
# 只篡改报告的临时副本，不重开窗口/设备；快速验证可仅保留 Projection、Boundary。
$controls = @{
    Projection="$base/projection.json.gz"; Boundary="$base/boundary.json.gz"
    WindowEnd="$base/windowend.json.gz"; Tooltip="$base/tooltip.json.gz"
    WindowLoop="$base/windowloop.json.gz"
    Buffers="$base/buffers-min.json.gz"; Restart="$base/restart.json.gz"
    Prototype="$base/prototype.json.gz"; End="$base/end.json.gz"
    Interrupt="$base/interrupt.json.gz"; IndexReport="$base/index.json.gz"; RestoreTrace="$base/restore-jit.json.gz"
    Simulated="$base/simulated.json.gz"; Offline="$base/loops.json.gz"
}
& ./eng/Testing/Test-PlaybackBaselineComparison.ps1 @controls
$cmp = './eng/Testing/Compare-PlaybackBaseline.ps1'
# 查看已知失败；只读取文件，不启用窗口或音频。
& $cmp -Candidate "$base/boundary.json.gz" -SummaryOnly
# 同口径新结果：先检查基线是否适配，再看告警和逐项分布。
& $cmp -Candidate $newReport -Baseline "$base/projection.json.gz" -FailOnRegression
# 需归档时显式给出运行清单和不存在的新目录；不覆盖已冻结数据。
& ./eng/Testing/Export-PlaybackBaseline.ps1 -Reports @{ projection=$newReport } -Destination $newDirectory
```

- `-Table 1..10` 指定[原始逐次附录](../../misc/Midora-Editing-and-Playback-2026-12-21/16-Batch-VI-Observations.md)中的表号，返回 PowerShell 对象，可继续筛选或传给 `ConvertTo-Csv -NoTypeInformation`。表 7、8 取第 1 轮匹配旧设计，其余轮仍保存在原报告。空测量用 `NA`，不替换为 0。表 4 的 `solo` 表示独立重放，`pre` 为预读实验，`block` 使用独立的实验 Worker。
- `Export -Check` 校验完整性、摘要、输入和行数，**不是**宣告产品通过。归档是逐次原始 JSON 的 gzip（每份包含配对文件摘要、配置与失败行），无反序列化代码、绝对路径、录音或二进制安装包。只处理本工具生成的可信文件；摘要不能替代可信来源。检查失败请保留原始文件，不要修结果。
- `Test-PlaybackBaselineComparison` 通过离线篡改结果副本复核校验器。包括缺行、重复、错误版本/时钟/部署、设备读数未覆盖播放前后、缺失或复用回执、仿真尾块位置与补零错误、错误终点与工作锁、漏分配、同一会话错误归因、跨圈串代、错误恢复帧、伪造冷热命中、把已知反例标成通过、残留文件和人工增加的耗时。不会启动产品或替代重新采样。
- `Compare` 未指定严格门时输出 JSON，数据自身不可靠仍会抛错。先看 Passed / Failures、Missing 和两次版本；每个指标显示样本数、中位、最坏，N ≥20 列 p95、N ≥100 列 p99（最近秩）。同一播放的总 CPU 先分别除以各进程墙钟，再相加，单位单核 ms/s。每次内容、冷热、主端和 Worker 见原始行。`first` / `firstRender` 是主端开始观察以后首次看见正提交位置 / 正生成位置的相对时间，`renderToSubmit` 为末次有效提交与末次生成的观察差，均非扬声器测量。程序返回值、匿名设备、显示设置、轮次与观测方法都须配对，不能在不同版本的测量工具间硬算收益。工具必须改动时在同一工具下重新生成前后两组；不同实验不是同一对照。
- `-FailOnRegression` 要求提供基线。缺测、失败或筛查超线都会返回非零；无变化的历史失败也不自动豁免。N ≥3 个值且中位增加 >10% 与绝对差 >0.1（原单位）并存时，选定的 CPU/时间、读量、分配与查询等指标进入 Investigate。接近零和仅有一轮的长样本看逐次值；其他关键路径由[复测协议 §2](../../misc/Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#evidence)另验。**这不是自动放行标准**。先查同条件 A/A 噪声，再用另一独立轮次复验。不能为了平滑而移除首次慢调用或出错行。

<a id="journal-receive"></a>

## 6. 直接缓存的接收与等待 · VI-a1

[改动、计时及局限](../../misc/Midora-Editing-and-Playback-2026-12-21/22-Batch-VI-a1.md)。仍在仓库根目录以 PowerShell 7.2+ 串行运行。原版和候选均须用同源配对的 Release，不要混用各自 Worker、读清单或目录。不要向已冻结的 VI-0 目录写文件。

**离线 S。** 以下 `$pair` 是正常候选，`$original` 为同机可信基线构建目录，按 §1 生成。只验单版可去掉 `-ProbeReference`，但不能跨不同探针摘要比较。校验器不会因为产品有变化就接受探针差异。

```powershell
& ./eng/Testing/Test-PlaybackJournal.ps1 -Subject $pair
& ./eng/Testing/Test-PlaybackJournal.ps1 -Subject $pair -Coordination
& ./eng/Testing/Test-PlaybackJournal.ps1 -Subject $pair -VolumeFault
& ./eng/Testing/Test-PlaybackStem.ps1 -Subject $pair
# 可选：只有本轮允许使用指定本地 SF2 时才传此参数
& ./eng/Testing/Test-PlaybackStem.ps1 -Subject $pair -SoundFont $sf2
$measure = './eng/Testing/Test-PlaybackBaseline.ps1'
& $measure -Subject $pair -ProbeReference $original -Suite journal -Repeat 3
& $measure -Subject $original -ProbeReference $original -Suite cache -Repeat 3
& $measure -Subject $pair -ProbeReference $original -Suite cache -Repeat 3
```

- `Test-PlaybackJournal` 使用独立的[六档离线程序](../PlaybackJournalProbe/Program.cs)。只跑已实现新目录的正式配对。按档检查可用空间，最大档需约 20 GB 剩余空间；每次总计约 16 GB 实体写入与逐块读回。受 8 GiB 进程树内存门和 2 GiB 系统保留门约束。会话目录随档释放，测试日志、进程树和 `results.json` 在控制台列出的 `.tmp/VI-dual-*`。核对六档计数、真实字节、三十次故障拒绝、实际分卷、配额与清理。这是独立的 `paired-journal` 结果，不是 `Compare` 的播放报告。
- `journal` 的 `real` 行才是正式接收，`read` 行始终是历史读法实验，不能从其时间推断候选仍走该扫描。VI-a1 的 `cache` 测试需要按私有读取器构造签名提供隔离损坏报告路径；仅该组在临时目录内构建兼容输入，新旧两侧都需要重跑，不能把新探针与 VI-0 原 `cache` 直接算比值。用 `-Candidate`、`-Baseline` 指向这两份新结果。

- [实际合成逐帧检查](../PlaybackStemProbe/Program.cs) 通过 BASSMIDI decode 而非 WASAPI，使用两路 48 kHz 输出和真实的 Segment 暂存、租约、目录与接收器。默认现场合成短音色，长样本 2,896 s + 1,433 帧，首次封存跨两卷；可选用户指定本地 SF2 时只跑 7 s + 1,433 帧。五遍为旁路参考、首次写入、全命中、后一路失效重建、再次全命中，比较每个字节和实际合成量，参考流随句柄关闭删除。建议至少 12 GiB 剩余空间。不是实窗、设备输出或性能对照。

- 仅对双读专用进程的 `parse` 与 `adopt`，除了核对整份目录的读量下限，还检查读取次数和字节上限，防止重新逐块读头或改成整卷顺读。两段分别最多 `2 × ceil(目录字节 / 49,152) + 2 × 卷数 + 32` 次、`2 × 目录字节 + 64 KiB`。给整页重读、卷头和进程采样留量，最小档 177 块仍能排除每块一次的跳读。此处是测试进程的逻辑 I/O，不是 SSD 的物理 I/O；若同进程有额外文件活动，应重新隔离采集，不以放宽门槛代替调查。
- `-Coordination` 独立启动受限子进程，48 轮同键竞争校验单次计费，再让持租约和已封存暂存文件的测试子进程按约定的 73 退出，重新检查孤儿回收。此组不写大样本、不接触产品数据和输出设备。
- `-VolumeFault` [跨卷失败](../PlaybackJournalProbe/VolumeRollback.cs)另需至少 9 GiB 剩余空间。在第二卷目标位置创建冲突目录，核对两个新键均不发布、旧租约保持、共享预留清零、物理空间如实计费，释放租约后压实、清理。以上四组各有结构与硬门，不输入通用比较器。

分别将双读、进程竞争、实际合成与跨卷失败日志中的 `Result:` 路径作为 `$dualReport`、`$raceReport`、`$stemReport` 和 `$faultReport`。以下命令只读文件；[损坏反例](Test-PlaybackJournalEvidence.ps1)在内存中修改副本，验证缺轮、缺探针摘要、字节数、卷数、残留、重复胜者等异常不能获得通过。进程异常退出、磁盘实体损坏和 PCM 相等性由上面的探针直接检查。归档时可把它们与普通报告一起传给 `Export-PlaybackBaseline.ps1 -Reports`；`-Check` 复验目录内的摘要和各自的结构。

```powershell
& ./eng/Testing/Test-PlaybackJournalEvidence.ps1 -Dual $dualReport -Coordination $raceReport -Stem $stemReport -VolumeFault $faultReport
# .json 和 .json.gz 均支持
$a1 = './eng/Testing/Baselines/Playback-VIa1'
& ./eng/Testing/Export-PlaybackBaseline.ps1 -Check $a1
& ./eng/Testing/Test-PlaybackJournalEvidence.ps1 -Dual "$a1/dual.json.gz" -Coordination "$a1/coordination.json.gz" -Stem "$a1/stem-long.json.gz" -VolumeFault "$a1/volume-fault.json.gz"
```

**定位、回绕、重播中关闭 A。** 可选 `-InterruptTimings` 只编译独立探针。对定位、改范围、回绕、解除循环，分别记录发起至后端 Stop、Stop、Stop 返回至后端 Start、Start、之后至返回五段。第三段是两次后端调用之间的全部工作，不等于纯编译。对第 8 次播放主动退出，记录 Dispose 发起至后端 Stop、Stop 调用、之后至 Dispose 返回、返回后等待 Worker 退出，以及实际发起停止的帧。后两段不能等同于停止接收。每项核对分段之和及未改动的启停与错误断言。两侧需用同版本探针：`shutdown-1` 仅退出（D/E），`restart-2` 另含前述四次重启（F/G，`-Repeat 5`）；普通 `interrupt` 与 VI-0 相同。给 `Test-PlaybackBaselineComparison.ps1` 的 `-Interrupt` 传对应报告可追加 5 或 10 个反例。

**停止分段 W+A。** 仅当本次同时获实窗、实时音频授权时才运行下列含两项 opt-in 的命令。各自保存路径；`windowend` 含完整 10 分钟，`windowcontrol` 另含两次从长曲末尾开始的短播放。对照正式结果时使用相同的正式探针，诊断组不作正式耗时。窗口探针现在将 Stop 行为保存到每次隔离测试的偏好，显式走真实窗口同步路径，避免 Follow 导致的偏好刷新覆盖测试。保留原停止 Tick 和所有帧数断言。**窗口组两侧都要重跑**，不要把新探针与旧窗口报告直接比较。除专门的分段探针、`-MatrixReview`、`cache` 和窗口组外，其他组不改变 VI-0 探针程序集。

```powershell
& $measure -Subject $original -ProbeReference $original -Suite windowend -AllowWindow -AllowRealtimeAudio
& $measure -Subject $original -ProbeReference $original -Suite windowcontrol -AllowWindow -AllowRealtimeAudio
& $measure -Subject $pair -ProbeReference $original -Suite windowend -AllowWindow -AllowRealtimeAudio
& $measure -Subject $pair -ProbeReference $original -Suite windowcontrol -AllowWindow -AllowRealtimeAudio
# 构建不访问设备。未提交的本地产品改动需另核对并加 -AllowProductChanges。
$timed = & ./eng/Testing/New-PlaybackBaseline.ps1 -StopExperiment
& $measure -Subject $timed -Suite windowend -StopExperiment -AllowWindow -AllowRealtimeAudio
& $measure -Subject $timed -Suite windowcontrol -StopExperiment -AllowWindow -AllowRealtimeAudio
```

[计时注入](New-PlaybackStopExperiment.ps1)只修改 `.tmp` 内的构建输入，锚点、脚本摘要、计时记录和产品标志须吻合。Worker、主端计时数组各 32 项，按同主机单调时钟、命令代次和每次窗口测量区间匹配，线程结束后落日志。计时副本会产生额外文件 I/O 和分配；不可将同一行的包含区间直接相加。总分卷刷盘含播放中换卷，`LastVolumeAfterDrain` 标明末卷刷盘是否在排空后；`CaptureMs` 包含排空和封存，`PublishMs` 包含 `StageMs`，后者又包含索引 checkpoint。等待计数表示尝试次数，不是毫秒。缺失/不适用的区间留空。

```powershell
# 只读本机已有的 JSON 或 JSON.gz。$stopReport 是计时副本的结果文件。
& ./eng/Testing/Read-PlaybackStopTimings.ps1 -Path $stopReport | Format-List
# §5 的反例可增加 StopTrace；不启用窗口或音频。
& ./eng/Testing/Test-PlaybackBaselineComparison.ps1 @controls -StopTrace $stopReport
```

**定位收尾（独立计时副本，A）。** 完整 `interrupt` 仍走普通探针；加 `-InterruptTimings` 可分辨停止和准备。进一步定位时只对 `journal-timing-1` 配对加下列命令。复用上面的 `$timed` 和 `$measure`，不启动窗口。每轮两条主机生命周期，各 8 次正式启停；只展开每个项目的首个中途定位，不将后续改范围、回绕、模拟设备丢失或退出混在一起。计时本身含观测开销，不能和正式候选比较绝对时间。

```powershell
& $measure -Subject $timed -Suite interrupt -Repeat 6 -InterruptTimings -StopExperiment -AllowRealtimeAudio
& ./eng/Testing/Read-PlaybackStopTimings.ps1 -Path "$a1/trace-interrupt.json.gz"
```

`UntilDeviceMs` 从探针进入 Stop 计到 Worker 开始停设备，含主端发指令前、跨进程响应和被占用的 Worker 控制线程；`ResponseMs` 是 Worker 完成到主端开始发布前，含写探针 CSV、回复及主端接收；`AfterPublishMs` 还含会话释放。传 `-SeekTrace` 可验证缺命令、时钟和代次错配反例。

### 发布后释放与指定布局复测

若 Seek 期间 `AfterPublishMs` 很长，改用[释放计时副本](New-PlaybackReleaseExperiment.ps1)（`journal-release-1`）。它仍使用上面的停止计时锚点；为跟踪发布后的区间，把主端 CSV 写出移至释放完成后，不会用于正式候选或原来的分段对照。主端 0～10 记录释放边界、15 为命令代次；每组 16 条 Stop 都验证次序与代次，Seek 的末标记还须在外层 Stop 时间之内。`ProducerReleaseMs` 含取消、等待、关闭和清理，不能把它与子项再相加。

```powershell
# 构建不占设备；产品有未提交更改时须独立核对后加 -AllowProductChanges。
$releaseTrace = & ./eng/Testing/New-PlaybackBaseline.ps1 -StopExperiment -ReleaseTimings
# 以下均需当次实时音频授权，不需要实窗；不要并发运行。
& $measure -Subject $releaseTrace -Suite interrupt -Repeat 6 -InterruptTimings -StopExperiment -AllowRealtimeAudio
& ./eng/Testing/Read-PlaybackStopTimings.ps1 -Path "$a1/trace-release.json.gz"

& $measure -Subject $pair -ProbeReference $original -Suite matrix -MatrixReview -Repeat 3 -AllowRealtimeAudio
& $measure -Subject $original -ProbeReference $original -Suite matrix -MatrixReview -Repeat 3 -AllowRealtimeAudio
```

`-MatrixReview` 只复核两次完整矩阵共同提示的五格：1,600 音符/s 的 16 active、400 empty、400 segments，16,000 音符/s 的 32 active、400 segments。保留每段 18 秒、冷后热和原顺序的子序列；每轮 5 个输入、10 段实播。探针只在临时目录增加过滤条件，报告须标记 `stop-review-1`，只能和同一分组比较。它改变了相邻用例及进程预热历史，**不能**替代完整的 16 输入、32 段矩阵。

计时数组使用从 0 开始的下标（CSV 原始行还在数组前有代次和时钟频率两列）。主端第 11 项为本次是否有分页事件生产任务（1 有、−1 无）；12、13 分别为请求取消前和生产任务进入取消处理时所在的阶段，14、16 是进入处理和退出任务体的计数器值。阶段：1 循环头、2 检查回退、3 等请求或检查完成、4 取需求和准备查询、5 枚举及其循环体、6 枚举后检查和提交。它们标识区段，不提供行级归因。没有生产任务时不把缺席填成 0 ms。

`CancellationObservedMs` 从取消前到进入异常处理；`JoinMs` 从取消并唤醒后到任务等待返回。**两段时间重叠，不能相加。** `HandlerMs` 和 `UntilJoinedMs` 在有生产任务时分别看异常处理到 finally、finally 到等待返回。插桩副本只用于定位，不能当成正式延迟样本。

## VI-a1 冻结归档：只读复算

在仓库根目录用 PowerShell 7.2+ 执行以下各块，无需设备或实窗授权。归档包括两套对照、首版、最终候选和独立计时副本，不是每个文件都应为绿色。先按名称核对失败与缺测，再读报告；不得用过滤后的数值冒充全量。若复测新版本，下面写死的旧版缺测位置**不可**直接用作新样本豁免。

```powershell
$inv=& ./eng/Testing/Export-PlaybackBaseline.ps1 -Check ./eng/Testing/Baselines/Playback-VIa1
$inv | Measure-Object Runs, Rows, Violations, Missing, Bytes -Sum | Select-Object Property, Sum
$inv | Where-Object { $_.Violations -or $_.Missing } | Format-Table
# 复算 16 路、10 分钟、全长首播。输入排队取停止观察窗 end，不取播放区间 during。
# 比较器先检查同探针、输入、冷热、版本、命令、计时、帧和回执完整性。
$vi = './eng/Testing/Baselines/Playback-VIa1'
$cmp = './eng/Testing/Compare-PlaybackBaseline.ps1'
$main = '600-16-160-normal-0-arrfollow'
foreach ($suffix in '', '-b', '-c') {
    $x = (& $cmp -Candidate "$vi/windowend$suffix.json.gz" -Baseline "$vi/windowend-old$suffix.json.gz") | ConvertFrom-Json -AsHashtable
    $known=switch($suffix) { '' {'windowend-0-1/end/audio','windowend-0-3/end/audio'} '-b' {'windowend-0-1/end/audio'} }
    if (!$x.Passed -or !$x.Baseline.Passed -or $x.Missing.Count -or
        ($x.Baseline.Missing -join ',') -cne ($known -join ',')) { throw "Review $suffix before using values" }
    if ($known) { Write-Warning "Unmeasured end-of-playback audio interval in control: $known" }
    foreach ($metric in 'ack', 'postAck', 'input', 'end/input', 'mainReadMiB') {
        $m = $x.Metrics["$main/$metric"]
        if (!$m -or $m.Candidate.N -ne 1 -or $m.Baseline.N -ne 1) { throw "Wrong cell: $main/$metric" }
        [pscustomobject]@{ Round="A1$suffix"; Metric=$metric; Old=$m.Baseline.Median; New=$m.Candidate.Median }
    }
}
```

连同 VI-0 的反例一起跑；以下样本只用于检查证据完整性。

```powershell
$base='eng/Testing/Baselines/Playback-VI0'
$controls = @{
    Projection="$base/projection.json.gz"; Boundary="$base/boundary.json.gz"
    WindowEnd="$base/windowend.json.gz"; Tooltip="$base/tooltip.json.gz"
    WindowLoop="$base/windowloop.json.gz"
    Buffers="$base/buffers-min.json.gz"; Restart="$base/restart.json.gz"
    Prototype="$base/prototype.json.gz"; End="$base/end.json.gz"
    Interrupt="$base/interrupt.json.gz"; IndexReport="$base/index.json.gz"; RestoreTrace="$base/restore-jit.json.gz"
    Simulated="$base/simulated.json.gz"; Offline="$base/loops.json.gz"
}
$controls.StopTrace='eng/Testing/Baselines/Playback-VIa1/trace-end.json.gz'
$controls.Interrupt='eng/Testing/Baselines/Playback-VIa1/interrupt-f.json.gz'
$controls.SeekTrace='eng/Testing/Baselines/Playback-VIa1/trace-interrupt.json.gz'
$controls.ReleaseTrace='eng/Testing/Baselines/Playback-VIa1/trace-release.json.gz'
$controls.MatrixReview='eng/Testing/Baselines/Playback-VIa1/review-c.json.gz'
& ./eng/Testing/Test-PlaybackBaselineComparison.ps1 @controls
& ./eng/Testing/Test-PlaybackJournalEvidence.ps1 -Dual eng/Testing/Baselines/Playback-VIa1/dual-c.json.gz -Coordination eng/Testing/Baselines/Playback-VIa1/coordination-c.json.gz -Stem eng/Testing/Baselines/Playback-VIa1/stem-long.json.gz -VolumeFault eng/Testing/Baselines/Playback-VIa1/volume-fault.json.gz
```

[VI-a1 结果和限制](../../misc/Midora-Editing-and-Playback-2026-12-21/22-Batch-VI-a1.md)另列；以上脚本不运行任何新播放。

<a id="stop-async"></a>

## 7. VI-a2：停止请求、界面响应与同代回执

使用 [VI-a2 复测记录](../../misc/Midora-Editing-and-Playback-2026-12-21/23-Batch-VI-a2.md)。默认静默；**只有当次分别获准实窗与真实端点时**才运行下面的 W+A 命令，包括所有子进程。它们使用隔离的工程、偏好和现有低电平测试夹具，会显示窗口、改变焦点、使用默认端点；不发送系统按键，不录音。先用第 1 节的方法分别建出未改动 a1 和候选，保留两个 subject 路径；避免并行测时。以下 `$old` 为未改动 a1，`$pair` 为待测正式二进制。

```powershell
$measure='./eng/Testing/Test-PlaybackBaseline.ps1'
# 真实的手动 Stop 走相同主窗处理器。两边都使用 a1 引用；不用同步控制台 Stop 冒充窗口。
foreach ($round in 0,1,2) {
    foreach ($subject in $old,$pair) {
        & $measure -Subject $subject -ProbeReference $old -Suite windowend -WindowTransport -First $round -AllowWindow -AllowRealtimeAudio
    }
}
foreach ($subject in $old,$pair) {
    foreach ($suite in 'screen','windowcontrol','windowloop') {
        & $measure -Subject $subject -ProbeReference $old -Suite $suite -WindowTransport -Repeat 3 -AllowWindow -AllowRealtimeAudio
    }
}
# 以下是验证路径，不参与正式时间差。仅编译到隔离的探针宿主。
& $measure -Subject $pair -Suite screen -StopCommands -Repeat 3 -AllowWindow -AllowRealtimeAudio
$gates = & ./eng/Testing/New-PlaybackBaseline.ps1 -StopBarriers
& $measure -Subject $gates -Suite screen -StopCommands -StopBarriers -Repeat 3 -AllowWindow -AllowRealtimeAudio
$clock = & ./eng/Testing/New-PlaybackBaseline.ps1 -StopExperiment
& $measure -Subject $clock -Suite windowend -WindowTransport -StopExperiment -AllowWindow -AllowRealtimeAudio
```

- `-WindowTransport` 仅替换窗口夹具的两处手动停止入口。等回绕完成后再主动停止；没有绕过产品的 Stopping 拒绝逻辑。以原始 `Stopping`、`Reply`、`Stopped`、`Unlocked`、`FirstInput`、`end.input.max` 区分停止、回执、解锁后首个 Input 优先级任务和停止窗口最坏输入排队。4 ms 是观察线程名义间隔，不是时间戳精度保证；回执观察和 Dispatcher 事件可能被抢占，不把两点差值直接当成缓存接收。
- `-StopCommands` 运行 [前置命令和预览归属](PlaybackStopCommands.cs)；执行真实窗口处理器、工程切换、取消、保存、重置、关闭与退出。额外的 `-StopBarriers` 只接受[匹配实验副本](New-PlaybackBarrierExperiment.ps1)，在准备已受理、设备释放、回执、强制落盘、主端接收处分别留置；`stop-barriers-2` 另在首轮启动状态读取前留置启动方、让真实 Worker 走设备丢失出口，再取消启动，核实同一代的失效状态跨交接保留、必须重新选择且位置不丢。这是实验副本模拟分支，不变更真实端点。另验证异常退出、丢失/越代回执与重建。同根双窗口子进程只在独立测试 Job 内启动，要求同一宿主、相同交互许可、父进程的一次性标记和已核验音量；仅延迟一个 Worker 的回执。阻塞点不在音频回调，不靠增加产品超时通过。
- `-StopExperiment -WindowTransport` 启用 [Dispatcher 观察](PlaybackStopDispatch.cs) 与既有 Stop 分段。只观测 Stopping 到首个输入，按 Stopped 分界；截断或嵌套需单列，首尾恰处执行中、原生输入、排队空隙等不一定能归到某项操作。不拿该探针的时间替代无计时插桩的正式结果。

分页工程跳转用 [PlaybackPagedSeek](PlaybackPagedSeek.cs) 单独做 A/B，沿用 `interrupt` 的 4 s / 64 轨导入、循环、四次静音/独奏和第一次 Seek。通过 WPF 时间尺处理器进入；同一份探针以旧版为编译引用。用前置 Input 观察是否阻塞，同代编辑锁、响应、设备探测后的重启请求、实际推进、原锚点和音频指标也要核实。不用处理器返回时间代替声音跳转耗时。

```powershell
# 同样需要当次明确授权 W 和 A。
foreach ($subject in $old,$pair) {
    & $measure -Subject $subject -ProbeReference $old -Suite screen -PagedSeek -Repeat 3 -AllowWindow -AllowRealtimeAudio
}
```

### 7.1 已有证据离线复算（不启动桌面或音频）

```powershell
$a2='eng/Testing/Baselines/Playback-VIa2'
$all = & ./eng/Testing/Export-PlaybackBaseline.ps1 -Check $a2
$all | Where-Object { $_.Violations -or $_.Missing } | Format-Table
$rows = & ./eng/Testing/Read-PlaybackStopPairs.ps1 -Directory $a2 -RequireTargets
$rows | Format-Table Arm,Round,AfterReplyMs,MaxInputQueueMs,StopToInputMs,Underruns,InTarget
$rows | Where-Object { $_.Missing -or $_.Failures } | Format-List Arm,Round,Missing,Failures
# 先运行第 6 节创建 $controls 的代码块。沿用 VI-0、a1 的基础负例。
& ./eng/Testing/Test-PlaybackBaselineComparison.ps1 @controls -StopCommands "$a2/commands.json.gz" -StopBarriers "$a2/barriers.json.gz" -DispatchTrace "$a2/trace-end.json.gz" -PagedSeek "$a2/paged.json.gz" -StopPairDirectory $a2
```

[长曲配对汇总](Read-PlaybackStopPairs.ps1)也接受 `-Before $oldFiles -After $newFiles` 两个等长路径数组。要求每边固定一套构建、每轮只测一次、各轮条件一致并以相同轮号配对，比较时先执行完整的单报告结构与对照校验。目标按候选冷播首段逐次判定：回执至首个已解锁输入 ≤250 ms（按原始时间戳之差），停止邻域输入排队最大值 ≤100 ms（沿用探针输出精度 0.001 ms）。不按汇总表展示精度判定。时间窗口按 [Timing](../PlaybackProbe/Timing.cs) 的 Stopping 前 30 ms 到首个已解锁输入后 40 ms，含与之相交的等待。串行输入观察，排队时不重复投递。

`-RequireTargets` 还拒绝候选独立播放失败；不代替全面复核。任何缺测计数单独显示（例如停止邻域已无两个不同的音频位置可供计算间隔）；不填 0、不计算缺失项收益、不改变 `-FailOnRegression` 行为。其他对照仍用第 6 节的 Compare 方法，例如 `control-paged.json.gz` 对 `paged.json.gz`。主端 GiB 为整段累计分配量，不是常驻内存。

### 7.2 逐对检查完整 VI-a2 归档（静默）

`control-*` 是 a1，去掉该前缀就是同条件候选。`reverse` 是独立的第 3 号长曲反向顺序复核；`recheck-*` 不覆盖首组。脚本校验配对条件，列出双方失败与缺测，以及候选需分析的中位数变化。它是调查清单，不是失败豁免。一次早停、未生成完整报告的对照[原始行](Baselines/Playback-VIa2-InterruptedControl.json)不在归档索引或配对分母内。另有 [400 轨监听越界的原始行](Baselines/Playback-VIa2-MonitorOverrun.json)：进程已结束，但实测消费位置超长 960 帧。不能进入通过结构校验的归档，也不能把复跑当成消除此反例。比较器分开拒绝消费或渲染越界、命令数或终态错误。仅有同版实验或开发目录冒烟的报告仍需 §7.1 全量校验。

```powershell
$a2='eng/Testing/Baselines/Playback-VIa2'
$cmp='./eng/Testing/Compare-PlaybackBaseline.ps1'
$pairRows=& ./eng/Testing/Read-PlaybackStopPairs.ps1 -Before "$a2/control-reverse.json.gz" -After "$a2/reverse.json.gz" -RequireTargets
$pairRows | Format-Table Arm,Round,AfterReplyMs,MaxInputQueueMs,StopToInputMs,Underruns,InTarget
$catalog=Get-Content -LiteralPath "$a2/index.json" -Raw | ConvertFrom-Json -AsHashtable
$recheck=foreach ($prior in $catalog.Reports.Keys | Where-Object { $_ -clike 'control-*' } | Sort-Object) {
    $newName=$prior.Substring(8)
    if (!$catalog.Reports.Contains($newName)) { throw "Missing peer $newName" }
    $pair=(& $cmp -Baseline "$a2/$prior.json.gz" -Candidate "$a2/$newName.json.gz") | ConvertFrom-Json -AsHashtable
    [pscustomobject]@{ Name=$newName; OldFailures=$pair.Baseline.Failures.Count; NewFailures=$pair.Failures.Count
        OldMissing=$pair.Baseline.Missing.Count; NewMissing=$pair.Missing.Count
        Review=$pair.Investigate.Count; Keys=($pair.Investigate -join ';') }
}
$recheck | Format-Table Name, OldFailures, NewFailures, OldMissing, NewMissing, Review
$recheck | Where-Object Review | Format-List Name,Keys
& ./eng/Testing/Test-PlaybackJournalEvidence.ps1 -Dual "$a2/dual.json.gz" -Coordination "$a2/coordination.json.gz" -Stem "$a2/stem.json.gz" -VolumeFault "$a2/rollback.json.gz"
```

重跑时先确认当前提交、未提交源码范围和权限。负例、索引校验与离线比较都不要求重跑真实设备。仅在重跑已核对的未提交构建时给 `New-PlaybackBaseline.ps1` 显式添加 `-AllowProductChanges`；基准与候选不要共用同一份变动中的安装目录。

### 7.3 停止以外的额外观测（静默读取）

先按 §7.1 校验整包，再运行：

```powershell
$rows = & ./eng/Testing/Read-PlaybackStopDiagnostics.ps1
$rows | Where-Object { $_.Case -like '60-*-0-arr' } |
    Format-Table Pair,Arm,Round,Case,Queries,Suppressed,Records,AllocMiB,MiBPerQuery,WaitP50,Above12,Gen2,PauseMs
$rows | Where-Object { $_.Case -like '*-endmanual' } |
    Format-Table Pair,Arm,Round,DuringMaxMs,Over20,Over30,BusyAtMax,PauseAtMax,PostAtMax,Nested,EndMaxMs
$rows | Where-Object { $_.Region -eq 'Live' -or $_.Case -like '*-vbatch' } |
    Format-Table Pair,Arm,Round,Case,MainCpuMsSec,MainCyclesSec,WorkerCpuMsSec,WorkerCyclesSec,Queries,Underrun,ReportPassed
```

也可用 `-Pair diag-wake-x,diag-wake-y` 筛选。脚本读取索引、校验摘要，按 `control-` 找同探针对照并执行 Compare。每行是一次播放，`ReportPassed / Missing` 属于整份报告，并非该行独立判定。保留已知欠载与缺测。UI 的 Window 覆盖观测器启动至结束；非 UI 缓冲 Live 为已有稳态采样段，缺失留空，不用总 CPU 补。查询计数是整次生产，不把稳态分配除以全程查询数。代码样例只读归档，不启动设备或任何测量宿主。诊断仅供归因，**不要用附加采样覆盖 §7 正式计时**。

复建这些一次性的观测需在独立探针宿主内按下面口径加仪器；不能直接拿普通 `screen` 的输出替代。没有改待测主程序、Worker、Sleep 周期或音频线程。所有实窗/实时重测仍分别需要当次授权。

- `diag-w-x/y`、`diag-mem7`、`diag-sf/min50/multi`：分别是 windowcontrol、带额外独立分配抽样的 windowcontrol、buffers 指定真实 SF2、buffers 20/50、monitor。在 [Snapshot](../PlaybackProbe/ProcessSnapshot.cs) 原区间端点取各进程 `QueryProcessCycleTime`；本进程附 `GC.GetTotalPauseDuration()` 与 `JitInfo.GetCompilationTime()` 的毫秒差。UI 在 Stop 后、Report 前从本轮已退出的生产者对象读查询、全抑制、抑制来源与输出条数，不能再访问已释放的映射。缓冲用已有 ProducerAtStop。周期数不是定频秒；JIT 可能多线程累加。
- `diag-wake-x/y`：窗口版另在 [Timing.Watch](../PlaybackProbe/Timing.cs) 原有共享状态读数后记同一时间戳，预分配 50,000 个槽，观测结束后再排序。统计相邻间隔的 p50、p95、p99、最大、<8 和 >12 ms 个数；是独立观察线程被调度的间隔，非 WASAPI 采样周期。
- `diag-input-x/y`（screen、实际 Stop 入口）及 `diag-input-monitor`（monitor，含静置、批量监听和整批拒绝）：记录输入到达、`BeginInvoke` 返回和 Input 委托时间、GC 暂停累计差、Dispatcher 操作首尾。仅在播放开始 350 ms 后到 Stopping 前 180 ms 的 during 窗口取最长六次，记录等待区间内已观察到的操作重叠长度与最大段优先级。未覆盖时间不自动算成空闲、阻塞、设备或系统耗时；存在嵌套时不能以重叠和做精确分摊。

### 7.4 单独复核两次帧数异常和监听重建（静默）

以下是**已有失败或追加实验**的离线读数，不是把异常当成通过的基线。前者无完整对照报告，后者被帧数校验拒绝，两者都不加入配对中位数。原始数据链接和计时解释见[对照提前完成](../../misc/Midora-Editing-and-Playback-2026-12-21/23-Batch-VI-a2.md#early-completion)及[候选越界](../../misc/Midora-Editing-and-Playback-2026-12-21/23-Batch-VI-a2.md#monitor-overrun)。

```powershell
$prefix='eng/Testing/Baselines/Playback-VIa2'
$early=(Get-Content -Raw -LiteralPath "$prefix-InterruptedControl.json" | ConvertFrom-Json).data
$late=(Get-Content -Raw -LiteralPath "$prefix-MonitorOverrun.json" | ConvertFrom-Json).Rows.data
$ui=@($late | Where-Object test -eq 'ui')
if ($ui.Count -ne 1 -or @($late | Where-Object test -eq 'violation').Count -ne 1) { throw 'Expected one rejected playback' }
[pscustomobject]@{
    ControlAtStopMinusTotal=$early.LastFrame-$early.total
    ControlFullObservedAfterCompletedMs=[math]::Round($early.endPlay-$early.complete,3)
    CandidateMaxMinusTotal=$ui[0].MaxFrame-$ui[0].Total
    CandidateMaxRenderMinusTotal=$ui[0].MaxRender-$ui[0].Total
} | Format-List
```

应分别得到 −480 帧、111.815 ms、+960 帧、0 帧。两项帧数是 Stop 前读数与整场最大读数，不能混用，时间差也不是音频长度。

下列 [CSV](Baselines/Playback-VIa2-MonitorTrace.csv) 是**追加插桩副本**的 20 场（5 进程，每进程 4 场）。按轮、场景顺序检查；每次重建 1～6 共六行，0、7、8 为整次播放的边界。这里验证暂停后没有额外回调、重置回到同一个点以及终点值；未插桩的那条失败不能凭此消除。

```powershell
$trace=Import-Csv -LiteralPath "$prefix-MonitorTrace.csv"
$cases=@($trace | Group-Object round,case)
if ($trace.Count -ne 420 -or $cases.Count -ne 20) { throw 'Unexpected trace size' }
$starts=foreach ($case in $cases) {
    $r=$case.Group
    if ($r[0].stage -ne '0' -or $r[-2].stage -ne '7' -or $r[-1].stage -ne '8') { throw $case.Name }
    foreach ($end in $r[-2],$r[-1]) {
        foreach ($key in 'consumed','ringRead','ringWrite','rendered','reference') {
            if ([long]$end.$key -ne 480000) { throw $case.Name }
        }
    }
    for ($i=1; $i -lt $r.Count-2; $i+=6) {
        $s=$r[$i..($i+5)]
        if (($s.stage -join '') -ne '123456' -or @($s[1..4].callbackCount | Select-Object -Unique).Count -ne 1) {
            throw $case.Name
        }
        $anchor=[long]$s[1].reference
        foreach ($key in 'consumed','ringRead','ringWrite','rendered') {
            if ([long]$s[3].$key -ne $anchor) { throw $case.Name }
        }
        if ([long]$s[4].consumed -ne $anchor -or $s[5].consumed -ne $s[5].ringRead) { throw $case.Name }
        [pscustomobject]@{ Rewind=[long]$s[1].ringRead-$anchor; FirstAdvance=[long]$s[5].consumed-$anchor }
    }
}
$starts | Measure-Object Rewind -Minimum -Maximum | Format-List Count,Minimum,Maximum
$starts | Group-Object FirstAdvance | Select-Object Count,Name
```

### 7.5 9KX2 同机配对（不替代历史基线）

[同环境摘要](Baselines/Playback-VIa2-PostEdit.json) 用于离线查阅。每个指标保留两个三轮中位数，顺序为 a1、a2；`SharedChecks` 仅收录两份完整报告经原比较器逐项核对一致的结果。[原自检及正式比较](PostEditPerformance.md)仍是验收门。下面只复算相对性能提示，并把与 R1～R5 的输出差异拆为画面和其他项；不能以摘要证明历史像素相同或完整重复硬门。

```powershell
$post=Get-Content -Raw -LiteralPath 'eng/Testing/Baselines/Playback-VIa2-PostEdit.json' | ConvertFrom-Json -AsHashtable
$ref=Get-Content -Raw -LiteralPath 'eng/Testing/Baselines/PostEdit-R1-R5.json' | ConvertFrom-Json -AsHashtable
if ($post.Suite -cne 'PostEdit-VIa2-Pair' -or $post.Schema -ne 1 -or $post.RepeatsPerArm -ne 3 -or
    ($post.Order -join '/') -cne 'Control/Candidate' -or $post.Fixture -cne $ref.Fixture -or
    $post.Measures.Count -ne 236 -or $post.SharedChecks.Count -ne 89) { throw 'Invalid PostEdit pair' }
$changed=@($ref.Checks.Keys | Where-Object { $post.SharedChecks[$_] -cne $ref.Checks[$_] })
$alerts=foreach ($key in $ref.Measures.Keys) {
    $v=$post.Measures[$key]
    if ($v.Count -ne 2 -or $v[0] -lt 0 -or $v[1] -lt 0) {throw $key}
    $floor=if ($key.EndsWith('.MiB')) {96} else {100}
    if ($v[1] -gt ($v[0] * 1.3) -and $v[1] -gt ($v[0] + $floor)) { $key }
}
[pscustomobject]@{
    HistoricalPixelChanges=@($changed|Where-Object { $_.EndsWith('.pixels') }).Count
    OtherChanges=@($changed|Where-Object { !$_.EndsWith('.pixels') }).Count
    RelativeSignals=@($alerts).Count
    Signals=($alerts -join ',')
}
```

<a id="endpoint-drain"></a>

## 8. VI-b1：最后有效帧、监听换代与主动打断

[结果与限制](../../misc/Midora-Editing-and-Playback-2026-12-21/25-Batch-VI-b1.md) · [设备侧单元测试](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi.Tests/OutputDrainTests.cs) · [逐代检查器](Test-PlaybackDrainTrace.ps1)。沿用 §1 的冻结方式；不要在同一输出设备上并发运行。只收计数和时间，不录音。

### 8.1 重跑时的权限与配对

```powershell
# 静默。产品源有未提交修改时先核对，再给下面两次冻结分别加 -AllowProductChanges。
$plain = & ./eng/Testing/New-PlaybackBaseline.ps1
$trace = & ./eng/Testing/New-PlaybackBaseline.ps1 -DrainExperiment
$m = './eng/Testing/Test-PlaybackBaseline.ps1'
& $m -Subject $plain -Suite simulated -Repeat 3
& $m -Subject $plain -Suite loops -Repeat 3

# 以下均需当次授权 A。用相同正式探针引用对比时，正式组另加 -ProbeReference $original。
& $m -Subject $plain -Suite endpoint -Repeat 3 -AllowRealtimeAudio
& $m -Subject $plain -Suite endpoint -Drain -TailRebuild -Repeat 3 -AllowRealtimeAudio
& $m -Subject $trace -Suite endpoint -Drain -DrainExperiment -TailRebuild -Repeat 3 -AllowRealtimeAudio
& $m -Subject $trace -Suite endpoint -Drain -DrainExperiment -DrainFaults -Repeat 3 -AllowRealtimeAudio
# 设备请求下限、缓冲上限、双下限（末组须保留真实失败，不能重写为通过）
foreach ($v in @(@(100,5),@(2000,200),@(20,5))) {
    & $m -Subject $trace -Suite endpoint -Drain -DrainExperiment -Ahead $v[0] -Request $v[1] -Repeat 3 -AllowRealtimeAudio
}

# 以下还需当次实窗许可 W。正式版与诊断版读数分组。
& $m -Subject $plain -Suite monitor -First 9 -Repeat 3 -AllowWindow -AllowRealtimeAudio
& $m -Subject $trace -Suite monitor -First 9 -Repeat 3 -DrainExperiment -AllowWindow -AllowRealtimeAudio
& $m -Subject $plain -Suite windowend -WindowTransport -AllowWindow -AllowRealtimeAudio
```

- 原 `endpoint` 保持 VI-0 的立即中断 / 等 80 ms 实验，不能推断自然停止结果。`-Drain` 才切到[短尾控制器入口](PlaybackDrainCases.cs)，每轮 4 种长度各 4 次，核首个终态与末次回执；1/24 帧可能在 Start 返回时已过端点，选择在 Completed 后 Stop。7,925/21,432 帧另试填零期间主动打断。实际设备不是 48 kHz 或没碰到规定窗口则不能算通过。
- `-TailRebuild` 只用于默认缓冲，在 2 种较长输入上增加末次提交前静音、末次提交后静音再解除，每轮合计 20 次。校验回退前沿、代次、换代首块和终点。不要拿缩短后未命中时窗的结果代替。
- `-DrainExperiment` 只配对隔离 Native AOT 实验副本，要求[注入脚本](New-PlaybackDrainExperiment.ps1)及[记录器](PlaybackDrainTrace.cs)摘要匹配。仅在此副本中可注入 `-DrainFaults`，限默认缓冲、不与换代叠加。坏字节对齐、进度冻结、移除通知、冻结时 Stop、Stop 调用中失去设备 逐个隔离并重播；不拔设备，不用这些耗时代表正式版。短测控制/回调记录预分配上限分别为 4,096 / 8,192 条，超限整次无效，诊断构建不能拿来记 10 分钟全曲。

- 同步 Seek 另按 §7 的 `-StopExperiment -InterruptTimings` 做分段诊断，不能与 `-DrainExperiment` 合并。自 b1 起，只有这个独立计时副本在等改范围后的终点时对新欠载调用控制器更新，驱动恢复；意外欠载仍判失败，10 s 超时不变。失败时保留当时的播放、进度和恢复状态；此前仅有 [ring not drained 异常](Baselines/Playback-VIb1-InterruptedControl.json)，不补猜原因。

### 8.2 已有证据复核（S，纯读，不需设备）

```powershell
$root = 'eng/Testing/Baselines/Playback-VIb1'
& ./eng/Testing/Export-PlaybackBaseline.ps1 -Check $root
& ./eng/Testing/Export-PlaybackBaseline.ps1 -Check "$root-Stems"
. ./eng/Testing/PlaybackReport.ps1
$r = Read-PlaybackReport "$root/drain-trace.json.gz"
$r.Runs | ForEach-Object {
    & ./eng/Testing/Test-PlaybackDrainTrace.ps1 -Run $_ -Summary
} | Format-Table name, frames, stop, generations, firstRequest, waits, pending, drainMs, stopMs
(Read-PlaybackReport "$root/monitor-trace.json.gz").Runs | ForEach-Object {
    & ./eng/Testing/Test-PlaybackDrainTrace.ps1 -Run $_ -Monitor -Rewinds
} | Format-Table name, epoch, buffer, queued, valid, origin, commands, lagMs, upper, margin
& ./eng/Testing/Test-PlaybackBaselineComparison.ps1 -Projection eng/Testing/Baselines/Playback-VI0/projection.json.gz -Boundary eng/Testing/Baselines/Playback-VI0/boundary.json.gz -TailTrace "$root/drain-trace.json.gz" -DrainFaults "$root/drain-faults.json.gz"
```

每行依次为请求代、QPC、设备代、阶段、5 个计数。阶段 0 为回调，1 为起动，2～4 为切换前、撤回后、生产重置，5 为锁内只读快照，6 为首次完成发布前，7～9 为 Stop 前、Stop 后、释放后。两路各自追加，按同进程 QPC 合并；按有效前缀独立复算，不能直接相信记录内的布尔值。监听报告另传 `-Monitor`。上表 pending 是最终代首次读数中未过端点的帧数（-1 表示此次被打断前没有该观测），drainMs 是该代最后有效提交到首次可证排尽，不是请求耗时；stopMs 只量原生 Stop 区间。没有证明的打断行不填排尽耗时，不能补成零。

`-Monitor -Rewinds` 每次设备重建输出一行。queued 为设备队列，valid 为交付位置，origin 为逐回调复算且与实际重建核对后的绝对内容位置。400 轨另以相邻重置之间写完的 batch 日志分组，列出操作序号和最后一条日志到本次队列读数的间隔。在上层记录时间之前已交付的最大内容位置上，再纳入其后第一块回调（位置先发布、再写实验时间戳），记作 upper。margin = origin − max(0, upper − buffer)；负数表示本组证据不足以排除流起点过晚，需再查发布日志，并非已证实漏事件。它不是精确的命令消费/合并记录；没有对应 batch 日志时不填推测值。

### 8.3 只复核两次独立诊断，不纳入通过数

第一份缺少尾部状态，保留原超时与前三次 Stop 记录。第二份在正式 Worker 外延迟第一次控制器更新，便于观察 Buffering 保持多久；不能把它当作第一份的现场。下列命令只读这两份记录，不运行音频或重放暂停。看“暂停前后位置都是 0、交还控制器后能到末尾”和“8 次欠载仍判为失败”两件事。

```powershell
$root = 'eng/Testing/Baselines/Playback-VIb1'
$failed = Get-Content -Raw -LiteralPath "$root-InterruptedControl.json" | ConvertFrom-Json -AsHashtable
if ($failed.completed -ne $false -or $failed.'guard-result.json'.exitCode -ne 1 -or
    $failed.'child.stderr.log'[0] -notmatch 'ring not drained' -or
    ($failed.'worker-stop.csv').Count -ne 3 -or ($failed.'main-stop.csv').Count -ne 3) {
    throw 'Wrong or incomplete interruption evidence'
}
$held = Get-Content -Raw -LiteralPath "$root-HeldRecovery.json" | ConvertFrom-Json -AsHashtable
$d = $held.rows.data
$hz = $d[0].frequency
$tails = @($d | Where-Object test -eq tail)
$recoveries = @($tails | Where-Object UnderrunCount -eq 1)
if (!$held.diagnosticOnly -or $hz -le 0 -or $tails.Count -ne 16 -or $recoveries.Count -ne 8 -or
    $d[-1].failures -ne 8 -or @($d | Where-Object test -eq violation).Count -ne 8) {
    throw 'Missing failed cases'
}
foreach ($v in $recoveries) {
    $ms = 1000.0 * ($v.resume - $v.wait) / $hz
    if ($ms -lt $v.target -or $v.before -ne 0 -or $v.after -ne 0 -or !$v.released -or
        $v.finalPos -ne $v.total -or $v.finalRender -ne $v.total -or $v.FaultCode -ne 0) {
        throw 'Held recovery counters changed'
    }
    if ($v.target -gt 0) {
        [pscustomobject]@{ Name=$v.Tag; Index=$v.i; Samples=$v.samples; HoldMs=[math]::Round($ms,3); Frames=$v.total }
    }
}
```

### 8.4 只读复核编辑结果相对变化

[9KX2 新候选摘要](Baselines/Playback-VIb1-PostEdit.json)为本次完整 27 个进程的无路径记录，三轮中位由原比较器的 `-AsBaseline` 选项导出。不是 R1～R5 的新参考。与 §7.5 第二列（a2 产品）及更早历史指纹分开核对。原探针执行、完整数据门与绝对目标仍按 [PostEdit](PostEditPerformance.md)，以下仅从摘要复算输出差异和相对提示。

```powershell
$a2 = Get-Content -Raw eng/Testing/Baselines/Playback-VIa2-PostEdit.json | ConvertFrom-Json -AsHashtable
$b1 = Get-Content -Raw eng/Testing/Baselines/Playback-VIb1-PostEdit.json | ConvertFrom-Json -AsHashtable
$old = Get-Content -Raw eng/Testing/Baselines/PostEdit-R1-R5.json | ConvertFrom-Json -AsHashtable
if ($a2.Suite -cne 'PostEdit-VIa2-Pair' -or $b1.Suite -cne 'PostEdit-Median' -or
    $a2.Order[1] -cne 'Candidate' -or $b1.Repeats -ne 3 -or $a2.RepeatsPerArm -ne 3 -or
    $b1.Fixture -cne $old.Fixture -or $a2.Fixture -cne $old.Fixture -or
    $b1.Checks.Count -ne 89 -or $b1.Measures.Count -ne 236) { throw 'Incompatible PostEdit runs' }
$diff=@($b1.Checks.Keys | Where-Object { $b1.Checks[$_] -cne $a2.SharedChecks[$_] })
$prev=@($b1.Checks.Keys | Where-Object { $b1.Checks[$_] -cne $old.Checks[$_] })
$alerts=foreach ($key in $b1.Measures.Keys) {
    $a=$a2.Measures[$key][1]
    $b=$b1.Measures[$key]
    if ($null -eq $a -or $null -eq $b -or $a -lt 0 -or $b -lt 0) { throw $key }
    $floor=if ($key.EndsWith('.MiB')) {96} else {100}
    if ($b -gt ($a * 1.3) -and $b -gt ($a + $floor)) { $key }
}
[pscustomobject]@{ VersusA2=$diff.Count; HistoricalPixels=@($prev | Where-Object { $_.EndsWith('.pixels') }).Count
    OtherChanges=@($prev | Where-Object { !$_.EndsWith('.pixels') }).Count; RelativeSignals=$alerts -join ',' }
```

<a id="frames"></a>

## 9. VI-b2：零帧任务、同帧生命周期和分窗

[实施和复测](../../misc/Midora-Editing-and-Playback-2026-12-21/26-Batch-VI-b2.md) · [Z1～Z6](../../misc/Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#zero-cases)

- S：以同一探针引用对照新旧 `boundary`、`projection`、`query`。前者使用有理数帧数及 canonical 事件参考，不能把旧版漏事件当金值；后两者的普通整帧输入应逐项一致。保留原失败清单及反向顺序的耗时。另跑 `simulated`、`loops`、`cache`，分别验证真实 ring 上的模拟回调、离线单圈和缓存读取，不代表设备播放。
- S：[播放入口](../../src/midora-core/Midora.Playback.Tests/FrameBoundaryTests.cs)、[逻辑 / MIDI 分窗](../../src/midora-core/Midora.Playback.Tests/SampleLifecycleTests.Windows.cs)、[流协议](../../src/midora-audio/Midora.Audio.Bass.Tests/MidiRenderEventStreamProtocolTests.cs)、[分组 PCM 和真实文件](../../src/midora-audio/Midora.Audio.Bass.Tests/BassMidiRendererIntegrationTests.Boundaries.cs)、[导出事务](../../src/midora-core/Midora.AudioRender.Tests/AudioRenderTaskRunnerTests.cs)。普通测试设置 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。文件用例给 `MIDORA_TEST_NATIVE_AOT_FILE_WORKER` 才是配套 Native AOT；没给只跑托管测试 Worker。不要用过期 Worker 解读新 MDAP 和尾部记录。
- W+A：必须本轮同时获准实窗和真实音频，且实际设备为 48 kHz。[隔离实窗](PlaybackFrameBoundary.cs)共七项：普通零帧、含可播前导的零帧整圈、定长零帧预览、1 帧、首段零帧而整圈 9 帧、17,579 帧冷/热。核对正式播放代次、首次范围、实交/渲染帧、光标、选区、Loop 来源、提示次数与锁。不向设备录音；帧计数和 PCM 逐字节比较是不同证据。旧 `restart` 的 “no exception” 不能代替这个用例。

```powershell
# $before 和 $after 均为按 §1 冻结的普通产品。每条串行运行，保留 results.json。
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
foreach ($case in 'boundary','projection','query') {
    & $run -Subject $after -ProbeReference $before -Suite $case -Repeat 3
}
# 下面一条需要当次 W+A；仅新候选，不能和 -ProbeReference 或其他 screen 变体混跑。
& $run -Subject $after -Suite screen -FrameBoundary -AllowWindow -AllowRealtimeAudio -Repeat 3
```

**协议变化与重放。** [本步报告](../../misc/Midora-Editing-and-Playback-2026-12-21/26-Batch-VI-b2.md)和[归档](Baselines/Playback-VIb2/index.json)。首次做前后对比须分别重建产品，用**同一份新探针**签名复跑两端，而不是拼接不同时期的摘要。普通矩阵场景共 16 个发声 Root；协议 4 冷播为 `2 × notes + 16` 条，协议 5 再加 16 条清理。探针在停止计时后复核清理的 Port、通道、生成源、分组序号、标志和 CC120 内容；任一通道缺少或重复不能通过。热播 16 组命中时两版均须发出 0 条。其他输入不能照搬这个固定计数。追加的 `QueryCost` 分窗时长只统计查询调用，不当作实际回调耗时。

**回放门。** 按前缀挑选报告，口径见[构建表](../../misc/Midora-Editing-and-Playback-2026-12-21/26-Batch-VI-b2.md#versions)。`Compare-PlaybackBaseline.ps1` 直接读归档的 `.json.gz`。在 `buffers` 和 `solo` 的整段、活动轨、未用 span 的固定样本中，v5 冷播应逐窗查询，所有段命中的热播应逐窗跳过，不能只校对事件总数；[反向变造](Test-PlaybackBaselineComparison.ps1)分别改冷 / 热各一个窗口，比较器应拒绝。其他布局、部分命中或一般工程不套用此假设。测试口径中的 `Missing` 不能当作零用量。

**按住试听专项。** S：`HeldReleaseWithoutContinuationNoteOffReachesItsClosingUnit` 在真实解码流上检查按键数，覆盖有无现成关音、有无前瞻。A：取得本轮设备许可后，用 `MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER` 指向同批重建的 Worker，运行 `Device=RealtimeAudio&FullyQualifiedName~HeldPreviewCanReleaseAtThePausedFrontierWithAndWithoutLookahead`，配置、设备标志和测试音色同本包其他设备测试。后者核对暂停、换代、实交终点及复用，不代替前者的原生按键断言。

**零帧循环的重播证据。** `restart` 的 `zero` 与 `zeroEmpty` 单独核对命令前后 Worker 代次、启动计数、停止计数、Loop 状态和编辑锁。须自行回到 Stopped；不能由测试调用 Stop 后再当作零帧成功。老探针未报错但缺这些计数时计入 `Missing`，不可用于证明从未启动；`release-restart` 是补测。运行 `Test-PlaybackBaselineComparison.ps1` 时，`-Restart` 传新报告可覆盖这五个反例。

```powershell
# 以下只读归档，不开窗口、不用声音；失败和缺测也属于证据。
$root = 'eng/Testing/Baselines/Playback-VIb2'
./eng/Testing/Export-PlaybackBaseline.ps1 -Check $root
./eng/Testing/Compare-PlaybackBaseline.ps1 -Baseline "$root/before-solo.json.gz" -Candidate "$root/candidate-solo.json.gz" -SummaryOnly
```

<a id="window-tips"></a>

## 10. VI-c：主窗文字提示与原生回退

[T1 定义](../../misc/Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#stop) · [实施与 ① 组验收](../../misc/Midora-Editing-and-Playback-2026-12-21/27-Batch-VI-c.md) · [归档](Baselines/Playback-VIc/index.json)

- S：按仓库静默约定执行桌面 `WindowTip` 与 `EmbeddedFontResourceTests`，核对命中、工作区、边界、完整文字、主题和可访问文本。负坐标及 100/125/150/200% 是几何模拟，不能替代实屏。
- W+A：每臂单独冻结主端和 Worker；两臂传同一个 `-ProbeReference`。确认能独占测试窗口操作、没有按住鼠标或拖动；不要同时构建、跑另一组测试或改变显示设置。实窗使用低音量合成样本，切换焦点、打开弹窗和菜单，尝试切屏。仅在隔离的测试进程中路由 WPF 事件及调用框架提示服务，不移动系统指针、不注入系统输入、不录音；对照 Popup 不进入产品。
- `tooltip`：每轮在 45 s 播放中交错五种方式各 7 次，固定 Project Settings。只有 `auto` 是实际产品；`none` 为同轮静置，`inside`、`exact`、`warm` 是归因对照。测试宿主用 [观察器](PlaybackWindowTips.cs) 核对返回时已显示、根布局有效、实际载体唯一、文字和命中、关闭后无残留。仅对 `tooltip` 和普通 `screen` 增加该观察器，不改 VI-0 原始时序及非窗口签名。旧报告缺少载体证据，不能套用 T1 通过判定。
- `screen -TipLifecycle`：[另一个实窗组](PlaybackTipLifecycle.cs)。用真实 WPF 首显计时以及停止、键盘试听、播放各 6 次重复或跨控件的显示 / 关闭，验证任务归属、位置、分配与释放。新产品另测取消、快速换目标、延迟请求、禁用项、弹窗和键盘等。与普通 `screen`、`-StopCommands`、`-WindowTransport`、`-FrameBoundary`、`-PagedSeek` 分开；不要在实测中混入诊断副本。

```powershell
# 下组全部命令只在当次明确同时授权 W+A 后执行，串行。$before、$after 见 §1。
# $before = §1 的 $original，$after = $candidate；均为冻结的 subject 绝对或仓库相对路径。
$before=$original
$after=$candidate
$test='./eng/Testing/Test-PlaybackBaseline.ps1'
foreach ($subject in $before,$after) {
    $options=@{Subject=$subject; ProbeReference=$before; Repeat=3; AllowWindow=$true; AllowRealtimeAudio=$true}
    & $test @options -Suite tooltip
    & $test @options -Suite screen -TipLifecycle
    & $test @options -Suite screen
}
# 逆序复测；短 screen 组同时覆盖停止交接。
foreach ($subject in $after,$before) {
    & $test -Subject $subject -ProbeReference $before -Repeat 3 -AllowWindow -AllowRealtimeAudio -Suite tooltip
    & $test -Subject $subject -ProbeReference $before -Repeat 3 -AllowWindow -AllowRealtimeAudio -Suite screen
}
& $test -Subject $after -Repeat 3 -AllowWindow -AllowRealtimeAudio -Suite screen -FrameBoundary
& $test -Subject $after -Repeat 3 -AllowWindow -AllowRealtimeAudio -Suite screen -StopCommands
```

### 10.1 离线复核（无需 W/A）

```powershell
$archive='eng/Testing/Baselines/Playback-VIc'
$vi0='eng/Testing/Baselines/Playback-VI0'
./eng/Testing/Export-PlaybackBaseline.ps1 -Check $archive
foreach ($i in 1,2) {
    ./eng/Testing/Read-PlaybackTipPairs.ps1 -Before "$archive/before-tooltip-$i.json.gz" -After "$archive/after-tooltip-$i.json.gz" -RequireTargets
}
foreach ($case in 'lifecycle','screen','screen-2') {
    ./eng/Testing/Compare-PlaybackBaseline.ps1 -Baseline "$archive/before-$case.json.gz" -Candidate "$archive/after-$case.json.gz" -SummaryOnly
}
$checks=@{
    Projection="$vi0/projection.json.gz"
    Boundary="$vi0/boundary.json.gz"
    Tooltip="$archive/after-tooltip-1.json.gz"
    TipLifecycle="$archive/after-lifecycle.json.gz"
}
./eng/Testing/Test-PlaybackBaselineComparison.ps1 @checks
```

`tooltip` 每组至少 3 轮、每轮固定 35 个槽位。窗口测量按 [Timing](../PlaybackProbe/Timing.cs) / [Tips](../PlaybackProbe/Tips.cs)：显示前 −420～−100 ms、显示 −25～同步返回后 135 ms、关闭 −10～120 ms。光标按实际绘制时 Tick 有变化的间隔，不是音频采样精度。输入为单个在途的 Input 优先级派发，不是系统物理键盘延迟。音频为位置采样，不是回录。

[配对读取器](Read-PlaybackTipPairs.ps1)先核对工况、真实载体、轮次、输入次序、进入时根布局、打开期的观察覆盖及关闭期的输入排队。候选的同步打开中位数及加上 Enter 的中位数均须 ≤5 ms；开窗期逐次最大光标间隔的中位数与同组静置之差取绝对值，不超过静置帧间隔 p50 的中位数。不把 250 ms 策略等待算入打开耗时。比较器中的 `Missing` 及 `Investigate` 仍需分别复查；首显、关闭、最坏排队不能只看中位数。只有一块屏时，奇数轮第 2 块屏缺测不等于通过；`-FailOnRegression` 继续严格拒绝缺测，专门的负例自检可读取已明确标出的单屏结果。新旧探针不拼接。验证包中的阴性案例只改临时副本。

<a id="playback-09-samples"></a>

### 10.2 重建 ① 组项目（静默）

```powershell
# 在仓库根目录，指定一个尚不存在的目录。不会开窗口或音频设备。
dotnet run --project eng/CoordinationProbe -c Release -- --playback-samples .tmp/uat/EP-09-recheck
```

[生成器](../CoordinationProbe/PlaybackSamples.cs)只写技术测试脉冲；每个包保存后重开并编译，检查 End Tick 和 5 种采样率的帧数。工程里不带音色库。播放这些文件属于另外的人工操作；重新生成不可指向现有项目。

<a id="audition-fixture"></a>

**批② · 09.g/h 的独立试听工程（生成 S，实际播放由用户操作）。** 旧版 `09b-OneTick` / `09c-Short` 是采样边界测试，短音符不是判断轻点反馈的合适参考。请使用正常时长的 `09gh-Audition.midora`，示例写到一个不存在的目录：

```powershell
dotnet run --project eng/CoordinationProbe -c Release -- --playback-audition-sample .tmp/uat/EP-09gh-recheck
```

120 BPM、480 TPQN、4 秒；Key 60、力度 40。0 秒是 MIDI，2 秒是逻辑，都是从零起的 Segment；进入 `Keyboard - change template key` 后可试底部键盘，编辑唯一 SubVoice 中的模板音高（如 60 → 72），按同一键比较。需有支持默认预设且起音明确的可用音色库，建议先调低主音量；不必保存改动。生成器会重开并检查正式编译和整乐器 / 单 SubVoice 按下、松开的结果，不尝试发声。

<a id="startup"></a>

<a id="11-vi-d0"></a>

## 11. VI-d0：主播放起播、辨音和正式试听

[需求、固定计时和取舍](../../misc/Midora-Editing-and-Playback-2026-12-21/24-Batch-VI-d0-Startup.md) · [运行结果](../../misc/Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md)。这里使用独立的 `startup-qpc-1` 观察器；不改旧组探针。新旧配对请用同一份探针脚本。脚本向隔离构建注入打点，锚点不唯一或签名变化应先审核、更新；不能使用原产品或旧探针冒充测量版。每份报告保留实际源版本、变化、二进制及观察器摘要。测量版不是发布包。

### 11.1 先做离线验证（S）

```powershell
# 仓库根目录，PowerShell 7。按原基线要求提供已固定三库目录。
./eng/Testing/New-PlaybackBaseline.ps1 -StartupExperiment
# 有经核实的 src/ 等工作树更改才追加 -AllowProductChanges。
$pair='<上一步本轮生成的 subject 路径>'
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $pair -Suite startlevel
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $pair -Suite startwarm
```

`startlevel` 在设备前核对合成脉冲及三种卷帘共用的 P1 输出。老实现的 `-LegacyPitch` 仅限原无探针配对构建、只离线调用旧流；严禁把未保护的旧辨音当作硬件基准。单独使用本轮获准的本地音色库需先对同一文件跑 `startlevel -SoundFont <路径>`，只在电平和映射合适时再做 quick。不要把电平设置数值当作已经验证的输出。`startwarm` 只对生成的有界工程做身份、拒绝、逐条对照和撤销；不可中断加载用替身做反例，不发出实际推测读取。

`startwarm -Repeat 3` 同时运行 edit-only：只编辑、不播放，在 5 种模式下各执行 9 轮，每轮连续 8 个意图。记录每轮同步编辑、线程建立、提交/冻结、撤销清理（QPC），另计快照及合计托管分配（byte）和执行线程 CPU（100 ns），不只计命中项。Original 保留实验线程框架但不受理请求。每次按派发前、派发中、完成后轮换；未命中不得发布到前台，Worker 预载实作不参与。previews / compete 共用同一 16 条 MIDI 轨的小工程，额外的 Definition 不绑定轨道；实际总轨数单独断言。旧扩展实验多一条逻辑轨，仅供参考。

`startwarm` 的附加 `HeldWaveProof=1` 在上面纯数据试验结束后才加载本机固定 BASS / BASSMIDI，不初始化输出设备，只使用隔离目录生成的单音 SFZ。对完整乐器与单独 SubVoice，分别取 PW1 捕获上下文和 PW2 确认精确命中的 Gate Open；与当场编译逐事件比较，再在同一限幅链真正分块渲染、在生产前沿替换未来并分块读至尾。固定输入 100 Tick，44.1 / 48 kHz、已交付 512 / 3840 帧，两侧各自核对生成前沿和映射。每轮共 16 对，要求波形含非零、全有限、帧数相同、二进制逐采样相同；只归档计数与摘要，不存音频。此前仅验证事件的历史 `startwarm` 不能冒充逐帧验证。

### 11.2 本轮同时取得 W、A 两项授权后才可执行

每次一次测试程序和一套隔离工作目录，显示真实主窗，通过程序自身命令、控件事件和 Dispatcher 调度，不注入系统鼠标键盘，不录系统声音。每次 `-Repeat` 另开进程。普通对照不并行，避免构建、游戏、其他音频负载干扰，慢例保留。双实例实验例外，注明并行。不改用户的默认设备、音量或音色列表。

```powershell
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
# 同版开销校准。不授权勿执行以下命令，-Allow* 只用于本次命令。
& $run -Subject $pair -Suite startup -StartupCase quick -First 0 -Repeat 3 -MinimalStartup -AllowWindow -AllowRealtimeAudio
& $run -Subject $pair -Suite startup -StartupCase quick -First 0 -Repeat 3 -AllowWindow -AllowRealtimeAudio
# 在前后两版以相同的 First 运行，交错顺序。偶数轮先 16/1600，奇数轮反转。
& $run -Subject $pair -Suite startup -StartupCase cross -First 0 -AllowWindow -AllowRealtimeAudio
& $run -Subject $pair -Suite startup -StartupCase handoff -StartupDevice DX2 -First 1 -AllowWindow -AllowRealtimeAudio
& $run -Subject $pair -Suite startup -StartupCase landing -Preparation Both -First 1 -AllowWindow -AllowRealtimeAudio
& $run -Subject $pair -Suite startup -StartupCase previews -Preparation PW2 -First 1 -AllowWindow -AllowRealtimeAudio
```

专门复查 VI-0 曾出现的热读等待时，另建一对，不进入正常延迟组。只在具有 W、A 两项授权且已用同源产品离线核对电平时执行最后一行：

```powershell
$slotPair = ./eng/Testing/New-PlaybackBaseline.ps1 -StartupExperiment -StartupSlots -AllowProductChanges
& $run -Subject $slotPair -Suite startup -StartupCase slots -Repeat 3 -AllowWindow -AllowRealtimeAudio
```

- 只用 D1、A、固定合成库、完整时钟。槽探针构建与普通构建双向隔离，脚本标识及主端和 Worker 文件都校验。16 轨、16,000 NoteOn/s、18 s，依次冷播到底、热读受阻时取消、解除阻塞后正常播放、再次全热播放。取消不计起播耗时。
- [隔离构建注入点](New-PlaybackStartupSlotExperiment.ps1)：77 表示有效首片段已有读请求但未交付，78 / 79 是首次发起读 / 正帧数发布。77 期间读线程继续处理正常退出，不占回调；至少 100 ms，验证 t33 后未越过 t34。80 是 Worker 消费 Stop，81 / 82 是同代最终成功响应发布前的屏障与放行；即使已停止也须保持编辑锁直到回执。检查取消时 t25 已覆盖 2 s、零交付、未提前解锁，重试有 16/16 命中，无额外事件传输。
- 这只模拟持续背压和延迟确认，不等价于真实磁盘 I/O 永不返回，也不能凭它确定旧超时的根因。

| Case | 区分场景与注意事项 |
|---|---|
| quick / cross / main / long | 4 s 的首播+同位重播 / 18 s M0 四组合 / 增加手停与立即重播 / 600 s 自然结束再短播。仅 quick 接受可选外部 SF2。小缓冲与大缓冲用 `-Ahead 20 -Request 5`、`-Ahead 2000 -Request 200` 另跑，提交用真实格式 |
| long-clock | 与 long 同一 600 s 输入；另启独立计时线程。每个命令分别计 1 重绘、2 输入排队、3 线程唤醒、4 延时到线程池、5 线程池到 UI 续行的最大间隔与 >50 ms 次数，原始慢记录保留前 256 条；pauseEnd − pauseOrigin 为整个观察期累计托管暂停（100 ns）。不用重绘计数代替输入或端点。|
| clock | 同四格次序，但分拆 17 ms 定时唤醒、线程池续接和 Dispatcher 回队；另有独立线程定时投递 Input，最多一项等待。每条命令单列 slow（50 ms 以上，至多 256 条：1 Render、2 Input、3 独立线程、4 线程池、5 续接回窗；附 QPC 起止、累计 GC 暂停 TimeSpan Tick、线程池待处理量与线程数）。仅诊断，不能与常规计时组混算 |
| seek / edit / fresh / quota | 中途未访问与原位再播、换位和近尾；立即编辑或等编译、Undo；无额外 650 ms 稳定等待；0 配额、局部命中、完全命中 |
| change | 18 s 工程先完整播放，再分别插入 CC11、移动一轨的 1,000 音符；立即播与等编译均测并各自 Undo 后重播。固定 Tick 18000 依次切换 20000、22000、撤销回 20000 的终点；按实际格式核对 1 / 2 / 1 s |
| auto / logical / combined / lead / silent | Auto、逻辑、混合变速/切监听、曲首先静音、静音主轨。不得用非零振幅作起播条件 |
| cancel / fault / barrier | 首个 250 ms 已发布而 PCM 足够时分别取消、注入生产失败或仅放到 2 s；48 kHz。旧版不足以证明事件已就绪时的数据只用于复现。用提交见证核对输出前缀，不靠 sleep |
| pitch / ui-pitch | P1 后端换音、快放、与主任务互斥；实窗从 MIDI、逻辑、SubVoice 卷帘触发琴键、移调和创建取消，不能使用旧版或外部测试库 |
| preview / gestures | P2/P3/P4 按实际入口与任务计时；松开、换键、失焦、切页、关闭、撤回、停止。测试队列的控件事件不等于实际鼠标测量 |
| auditions | 去掉不保证旧版交付的 P2、P4 短按，在同顺序中配对 P2 整体、再按、指定 SubVoice，P3 整体、单声部与 Segment，P4 自动与手按，最后回主播放。按下前验证活动声部；两端都要有匹配的 keyboardSub。旧 before-preview 的 P2-sub 标签没有切换，不可拿来配对。|
| settings | 在隔离 ProgramRoot 写入新的音频缓存配额，按键命令接收变更后、替代 Worker 到位前松键或撤销。核验两次旧 PID 退出、Gate 时长、新 Worker 主播放与释放；不改系统设备 |
| handoff / delayed / interleave | 主播放、各试听、回主播放和 P1；延长 2 / 30 / 120 s 等待；控制组和插入各试听的等时比较（3.5 s，不能截短尾音） |
| retention / idle / invalid | 自然结束和手停、0.2 / 2 / 4.6 / 5 / 5.3 s、30 / 120 s、重验失败回退和格式冻结后失败。仅限实验版，不改系统默认设备 |
| landing | 分别 `-Preparation Original`、`A`、`Landing`、`Both`。开关打开后的默认起点计划调度和另一个非零稳定落点；不把「关闭打开后调度」称作回退其它所有改动 |
| previews / compete | 前者 PW0 / PW1 / PW2 对比（实际初按、短停、切页、换力度、跨续窗）；后者 A / Landing / PW2 / Both，比较单槽后台被新意图代替、正式试听后再播 |
| primed | 与 compete 相同，唯一变化是同一个进程先完整按下并释放一枚 P2-short。保留首次代价，但不与后面三次交错混算。若首次完整编译即超预算，compete 失败必须保留，不用 primed 结果替代。 |

设备策略 `-StartupDevice`：正式 D1（旧配对沿用旧实现）；实验 D2 / D3（仅在主播放间保留已停流清空的设备，分别 5 s / 工程期），DX2 / DX3（再纳入正式试听），DH（仅为拆分完整枚举耗时的端点索引提示反证）。这些额外状态无法由正式可执行文件打开；旧测量版没有该能力时不得因标签相同而当作已执行。P1 不是 DX 覆盖对象。

### 11.3 回读与复验（S）

```powershell
$read = './eng/Testing/Compare-PlaybackStartup.ps1'
& $read -Candidate <候选/results.json> -Baseline <同条件/results.json>
$rows = & $read -Candidate <单个归档.json.gz> -AsData
./eng/Testing/Test-PlaybackStartupComparison.ps1 -Quick <完整quick> -Gesture <gestures> -Pitch <pitch> -Cancel <cancel> -Preview <preview> -Settings <settings> -Edit <edit> -Seek <seek> -Quota <quota> -Previews <previews> -Change <change> -Protected <norm-level> -Held <held-wave> -Slots <sslots> -Auditions <aud0dv6> -LongClock <lt0dv6>
./eng/Testing/Export-PlaybackBaseline.ps1 -Check <指定归档目录>
```

[多轮回读](Read-PlaybackStartupPairs.ps1)不启动程序。例如（在仓库根目录执行，交叉组按首个负载拆奇偶轮，不将命令次序不同的样本混算）：

```powershell
$e = 'eng/Testing/Baselines/Playback-VId0'
$a = 0,2,4 | ForEach-Object { "$e/m0${_}ds0.json.gz" }
$b = 0,2,4 | ForEach-Object { "$e/m0${_}dv5.json.gz" }
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $a -After $b -Measure Submit,InputMs,OpenToSubmitMs,FirstCpuMs,WorkerCpuRate,PrivateMiB
```

每臂要求相同程序、Worker、探针与策略；至少 3 对独立、不重号的进程轮次，同一文件、不同压缩格式但复用同一主进程 PID 和首个初始化时钟的记录均拒绝。每对按日程、内容、位置、PCM 命中、格式和设备身份匹配。不对失败、漏交付、条件错位或缺少的事件补零。`Delta` 是各轮差的分布；`Unavailable` 单列无该计时的轮号。时间为 ms；`InputToGateMs`、`InputToDeliveryMs` 从处理松键到实际 Gate End 和跨过其首个生效帧的回调；续段的早期事件不能代替最终松键。`FirstCpuMs` 和 `FirstAllocMiB` 是命令到主窗发现 Playing/Buffering 的两进程 CPU 和桌面托管分配（不是回调分配）；`*CpuRate` 是命令至收尾的进程 CPU ms/s；`PrivateMiB`、`WorkingSetMiB` 是整轮进程树峰值，多条命令共享这一读数。

`-AsData` 给出正式播放/试听的逐任务行：时间均为相对本次输入的 ms，`Before` 是本次打开至输入；`Submit` 是第一次复制了至少一帧本代任务数据（即使是静音）的回调内见证，不是 API 返回。若有端点见证，`PresentedAfter` 至 `t42` 是首次越过前置静音偏移的观测区间，不是扬声器实测。仅匹配各轮、入口、范围、命中状态、样本、音色描述和端点参数的两份可用 `-Baseline`，`Delta` 为候选减参考。故意改变条件的组要分组读。P1、撤回、失败、落点及预算等不混入正常播放分布，检查原始记录。

首窗供给另有 `FirstPublishMs`（提出首窗需求 24→首次发布 25）、`NextPublishMs`（首次发布→完整前缀）、`FirstVisibleMs`（24→Worker 首次观察可用前沿 27）、`PrefixMs`（24→完整前缀）、`PrefixToStartMs`（完整前缀→37）。时间单位 ms；发布标记紧跟在正式发布之后，不用作线程之间的同步信号。前三段不能全相加：Worker 可能一次看到多批，前缀也可在设备其余准备期间交付。全命中时仍需发布无记录的前沿，不能算作传输了音符。若计划没有滚动供给或未打点，这些值缺省，不作 0。

`startwarm` 在合成音色上额外运行离线 [Gate End 与保护链对照](PlaybackStartupPcm.cs)：`held-pcm` 以相同输入和前沿比未准备参考的原始 float 字节；`pitch-cost` 两个流均预热后交替测相同按键的预填和回调取帧，固定 48 kHz、500 voices、−90 dB、100 ms、2,400 帧请求，唯一开关是 Limiter，耗时单位 **微秒**。原始时间、峰值、短读和分配计数单列。这只是在无设备条件下比较成本，不是首键到出声的响应。`Export-PlaybackBaseline.ps1 -Inspect <results.json 或归档.json.gz>` 可只读验证单份记录。

长曲组另可选 `CacheStageMs`（21→22，桌面准备缓存、取得读取租约和清单等，不等于物理 I/O）、`RendererMs`（31→32，含创建期工作）、`DesktopAllocMiB`（桌面命令到结束累计分配）、`TotalCpuMs`（同段两进程 CPU 时间相加）及 `ToReadyMs`（53→主窗恢复，限自然结束；不等于 VI-a2 的回执→首次排队输入测量）。适合分清全热无需传输事件和全热重新开流的差异。对同一长曲仅首次播满，热重播在约 2 s 手动停止；**不可把两段的整程总额直接对比**。

可选 `-Measure PollMaxMs,FrameMaxMs,QueueMaxMs,WakeMaxMs,TimerMaxMs,DispatchMaxMs,PauseMs`。分别为播放轮询最大间隔、两次 WPF 绘制通知的最大间隔、独立线程发起到 Input 优先级调度的最大延迟、独立线程唤醒最长间隔、请求 17 ms 延时到线程池完成最长间隔、线程池完成到 Dispatcher 续行最长延迟、观察段全进程托管暂停总量。均为毫秒。除首项外需要 clock / long-clock；旧报告没有暂停字段时列为不可用。起点是确认起播后的观察段，不是输入到第一个回调。各列峰值未必同时发生，暂停是累计时间，不能相加解释某一帧。

另可选 `-Measure QueryWindows,SuppressedWindows,EmittedRecords,DesktopKiBPerWindow`：主播放最后观察到的事件生产窗口数、其中完全抑制数、输出记录数、主进程累计托管分配除以窗口数（KiB/窗）。该快照取自 Stop / 结束前的观测，不含之后未观测的尾段；终止查询不加窗口数。计数按字段读取，不是同一时刻的事务快照。完全抑制不等于从未经过窗口调度，窗口数也不是磁盘读次数。分配含 UI、编译等，不是查询函数的独占成本。无生产者或试听不填这四列；分母为零时比值为空。

`marks` 数组：槽号、绝对 QPC、PID、代码、三个载荷和手势/任务序号。单位用该轮 `frequency`；不要跨轮减绝对 QPC，未出现的标记不是耗时 0。含义以 [注入脚本](New-PlaybackStartupExperiment.ps1) 和 [场景](PlaybackStartupCases.cs) 为准。常用：2 进入主播放；18/19 设备准备，25 已提交的事件前沿，29 后端接单，34 预填准入，35/36 任务输出准备后段，37 开启输出前，40 首次内容，42 端点观测，52 分配与欠载、53 末态，55 PCM 足够而事件仍待提交，56/57/58 仅实验的停放/取回/放弃，60～64 P1，65～71 P2/P3 与实际 Gate，72～75 P1/P4 入口和队列，76 端点提示实验。不要把重叠窗口的持续时间直接相加。

回读先验严格日程、签名、终态、门槛、世代及异常记录，再读时间。已故障、未交付和仅部分完成的运行保留为反证，不作合格样本。归档用 `Export-PlaybackBaseline.ps1 -Destination <新目录> -Reports @{name='<.../results.json>'}`，原始结果只保存在运行机，导出后复核全部 gzip。

### 11.4 反例、掉电或中断后的状态（S）

`startup` 的每轮采集先以未完成状态落盘。全部结束后，先在同一目录校验 `results.new`，确认时钟、代际、事件前缀、PCM、回调和终态符合要求，再替换 `results.json`。采集正常退出而交叉校验失败，写 `Complete=true, Passed=false, EvidenceRejected=true`，保留逐轮记录与原有的 `Violations`；前者表示已经采全，不表示正确。采集中断不重标为完整报告。**即使旧文件自称 Passed，仍须按上节回读。** 旧版 16 轨高密度排第一时可在前缀之前起播，且没有欠载，无法通过进程退出码发现。

下面单独保存可复核的反例。输入只接受一次独立尝试的工作目录，含结果、该轮 Job 和标准输出记录；只收录明确能识别的失败类型。压缩包内 `Suite=startup-rejected, Passed=false`，不能作为性能配对。核查结果为正表示复现证据存在，**不是被测程序通过**。未完成实验的终止行只证明截至该处发生的事；不能用来计算后续时延。

```powershell
# 例：单次采集目录是 .tmp/VI-startup-…，不是其中的 0/ 或单一 results.json。
./eng/Testing/Export-PlaybackStartupRejections.ps1 -Destination <新目录> -Reports @{'rejected-prefix'='<单次目录>'}
./eng/Testing/Export-PlaybackStartupRejections.ps1 -Check eng/Testing/Baselines/Playback-VId0-Rejected
```

### 11.5 从 VI-d0 留档重放分析（S）

**不需要**设备、已安装音色库、原工程或运行测试窗口。以下从仓库根目录以 PowerShell 7 运行。三个目录按通过样本、已知反例、其余回归分开；不要把反例删掉再计算性能，也不要将回归的 Missing 当作已有证据。

```powershell
$base = 'eng/Testing/Baselines/Playback-VId0'
./eng/Testing/Export-PlaybackBaseline.ps1 -Check $base
./eng/Testing/Export-PlaybackStartupRejections.ps1 -Check "$base-Rejected"
./eng/Testing/Export-PlaybackBaseline.ps1 -Check "$base-Regression"

# §5.9：同输入，同顺序标签，三对独立进程；保留每对各自的原始数值与差。
$before = 6,8,10 | ForEach-Object { "$base/mt${_}ds0.json.gz" }
$after = 6,8,10 | ForEach-Object { "$base/mt${_}dv6.json.gz" }
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $before -After $after -Measure Submit,FirstPublishMs,NextPublishMs,FirstVisibleMs,PrefixMs,PrefixToStartMs,FirstCpuMs,InputMs,TotalCpuRate,PresentedAfter,PrivateMiB

# §5.11：冷播整曲与热播首段分开，观察器时钟与 GC 累计暂停不计入音频欠载。
$before = 0..2 | ForEach-Object { "$base/lt${_}ds0.json.gz" }
$after = 0..2 | ForEach-Object { "$base/lt${_}dv6.json.gz" }
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $before -After $after -Measure PollMaxMs,FrameMaxMs,QueueMaxMs,WakeMaxMs,TimerMaxMs,DispatchMaxMs,PauseMs

# §7.1：整曲 Lold / Flong，实际事件计数和进程累计分配；冷/热各三轮。
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before "$base/lold.json.gz" -After "$base/flong.json.gz" -Measure QueryWindows,SuppressedWindows,EmittedRecords,DesktopAllocMiB,DesktopKiBPerWindow
```

核查「能否拒绝坏结果」且不污染留档，在隔离临时目录使用留档合格样本的副本，分别破坏规则。脚本的正对照也必须通过。调用方不要用捕获所有异常的方式把缺文件或解析错当成验证成功。

```powershell
$base = 'eng/Testing/Baselines/Playback-VId0'
./eng/Testing/Test-PlaybackStartupComparison.ps1 `
  -Quick "$base/fq.json.gz" `
  -Gesture "$base/fgesture.json.gz" `
  -Pitch "$base/fp1.json.gz" `
  -Cancel "$base/fcan.json.gz" `
  -Preview "$base/fpreview.json.gz" `
  -Settings "$base/fset.json.gz" `
  -Edit "$base/fpedit0dv5.json.gz" `
  -Seek "$base/fpseek0dv5.json.gz" `
  -Quota "$base/fsquota.json.gz" `
  -Previews "$base/safep1pw2.json.gz" `
  -Change "$base/ch0dv6.json.gz" `
  -Protected "$base/norm-level.json.gz" `
  -Held "$base/held-wave.json.gz" `
  -Slots "$base/sslots.json.gz" `
  -Auditions "$base/aud0dv6.json.gz" `
  -LongClock "$base/lt0dv6.json.gz"
```

其他组的样本选择：`mo{1,3,5}ds1` **只补正旧版门槛**，用于 16 轨高密度先运行组，不代表未经修改的原版；`ch{0,1,2}ds0` 为编辑后再播；`aud{0,1,2}ds0` 为试听。三者对应的正式候选均用同前缀、同编号、`dv6` 后缀。各组只在组内配对。未插桩的正常构建与带计时标记的实验构建分开复验；强制阻塞、模拟断供、非正式设备留用和猜测性准备的测量不计入产品速度。每一组的适用边界和读数见[实施与复测](../../misc/Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md)。

独立重放停止 / 试听交接、采样边界与 Tooltip 反例（S）。新键盘组要求按轮次保留 1 / 100 / 1 Tick 的实际抬起、正常交接与紧接编辑的观测标记；同一报告不能混入没有手势测量的旧轮。只含旧轮的报告仍可单独校验。

```powershell
$reg = 'eng/Testing/Baselines/Playback-VId0-Regression'
./eng/Testing/Test-PlaybackBaselineComparison.ps1 `
  -Projection "$reg/projection.json.gz" -Boundary "$reg/bound.json.gz" `
  -StopCommands "$reg/stop.json.gz" -StopBarriers "$reg/gate.json.gz" `
  -FrameBoundary "$reg/frame.json.gz" -TipLifecycle "$reg/tipl.json.gz"
```

同一台机器、同一次开机、同一实际端点、同一构建的并发检查（**回读 S**）。先独立检查两份证据，然后要求四个进程身份各不相同，时钟频率、端点和输入相符；窗口 B 等待首窗时取消、再播并停下，必须完整落在 A 某次自然播放的首块交付至终态内。时间戳是同机 QPC，不能用来跨机器或跨重启比较。

```powershell
$base = 'eng/Testing/Baselines/Playback-VId0'
./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Main "$base/du7.json.gz" -Cancel "$base/du8.json.gz"
# 反例：B 单次有效，但并未并发；预期提示 no uninterrupted playback。
./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Main "$base/du7.json.gz" -Cancel "$base/du9.json.gz"
```

若重新采集，同轮须明确授权 W 和 A，两边都用通过离线电平检查的同一个 `-StartupExperiment` 构建（D1、合成样本）。两个终端分别运行 §11.2 的 `-StartupCase main` 和 `-StartupCase cancel`，各一轮。在 A 尚未自然结束时启动 B，需留出探针构建及打开的时间；本机命令相隔约 7.5 s。**是否确实交叠只认回读**，不认启动间隔。其他性能对照不并发。

<a id="rolling"></a>

## 12. VI-d：冷播滚动读者、M0 交错矩阵及首批供给

[实施与限制](../../misc/Midora-Editing-and-Playback-2026-12-21/29-Batch-VI-d.md) · [M-start / M0 / M1](../../misc/Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#tracks)

### 12.1 先做逐条复测（S）

按 §1 固定普通 `$before`、`$after`，全部串行，同一版探针均用 `-ProbeReference $before`，旧产品也显式指定自身。探针引用是编译时参照；每次主程序与 Worker 仍从**本次待测目录**校验并复制。避免和其它性能包并跑。

```powershell
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
foreach ($case in 'slices','projection','query','boundary') {
    foreach ($pair in $before,$after) {
        & $run -Subject $pair -ProbeReference $before -Suite $case -Repeat 3
    }
}
& $run -Subject $after -ProbeReference $before -Suite rolling -Repeat 3
```

- `query` 仅比较同一直接读取接口。每轮先作一次非筛选宽窗参考，严格逐字段核对需求版本，不拿记录数或校验和代替。窗口依轮序正 / 反。另在 `rolling` 中统一计算有效来源，额外比较同构建的 direct、adaptive（最多四个窗且 ≤250 ms）、fixed（≤250 ms）、seven（强制最多 7 个位置）；四种顺序随轮次反向，不混算两个套件的数字。记录线程累计分配、QPC、JIT、GC、Pack 实际请求及慢窗；工作区租用与峰值为进程累积，不当成单窗驻留。
- 检查 [样本生命周期与游标](../../src/midora-core/Midora.Playback.Tests/SampleLifecycleTests.Rolling.cs)、[协议](../../src/midora-audio/Midora.Audio.Bass.Tests/MidiRenderEventStreamProtocolTests.cs)、[排序](../../src/midora-core/Midora.Compiler.Tests/CanonicalReadBufferTests.cs)、[内容包](../../src/midora-core/Midora.Application.Tests/PureMidiContentPackTests.cs)、[编辑端点](../../src/midora-core/Midora.Application.Tests/MidiOverlayEndpointWindowTests.cs) 及 §9。运行共享编译、MIDI 导出、文件、桌面回归；9KX2 查询和 PostEdit 使用独立只读输入，不在测时时抓日志/启动其它负载。

### 12.2 同条件播放（A）及回读（S）

先做 §11 离线电平保护检查。只在当轮获许可后运行真实两进程，合成输入、1 Port 16 Channels、Limiter 开、−90 dB、设备实际 48 kHz、请求 50 ms、预渲染 100 ms。先用 `-Suite overhead` 校准；默认 `matrix` 不加 `-MatrixReview`。16 / 32 / 50 / 100 / 200 / 400 活跃和补 384 空轨 / 空段两种控制，每档 1,600 和 16,000 NoteOn/s，各 18 s 冷播再同位全热。每次调用是新进程，按顺 / 逆 / 固定乱序执行三对。保留每次输出路径，以第一次先旧、第二次先新、第三次先旧的方式采样。

```powershell
# A。每条命令结束后收集 Result，dm00 / dm30 / dm31 / dm01 / dm02 / dm32。
foreach ($i in 0,1,2) {
    $pairs = @($before,$after)
    if ($i -eq 1) { [array]::Reverse($pairs) }
    foreach ($pair in $pairs) {
        & $run -Subject $pair -ProbeReference $before -Suite matrix -First $i -AllowRealtimeAudio
    }
}

# S。可用上面的 results.json 或归档中的 .json.gz。入参按轮次对应，不按进程启动次序。
$root = './eng/Testing/Baselines/Playback-VId'
$a = @(0..2 | ForEach-Object { "$root/dm0$_.json.gz" })
$b = @(0..2 | ForEach-Object { "$root/dm3$_.json.gz" })
$r = ./eng/Testing/Compare-PlaybackRolling.ps1 -Baseline $a -Candidate $b -FailOnRegression | ConvertFrom-Json -AsHashtable
$r.Metrics[$r.Target] | ConvertTo-Json -Depth 6
$r.Review
./eng/Testing/Test-PlaybackRolling.ps1 -Archive $root
```

`TargetMet` 只判断高密冷播的三项指标，`Review` 用于非目标复核，不代替 A/A 及实际量级判断。原始记录按进程分别算 CPU ms/s，相加后再计算中位。每次 Pack 请求均是解码缓存访问，并非磁盘 I/O；`packMisses` 另计。全热不得查询。M0 每个活跃轨有 On / Off 两个端点索引；双页交界按实际访问两页计，最后的终止查询另算，不能拿 `QueriedWindowCount` 代替。M0 先校验输入，不能拿这里的解码命中率推断实际第一次打开工程的起播成本。

### 12.3 首批瓶颈分解（W+A，另需静默准入）

以 §11 的 D1、A、`-StartupCase cross` 为主比较。另编诊断副本，加 `-StartupSupply`，基线和候选必须使用相同的 [注入脚本](New-PlaybackStartupSupply.ps1)，启动实验和供给实验不能混算。每次仍先跑同一配对的 `startlevel`。每个进程内依次 16 稀 / 400 密 / 400 稀 / 16 密，奇数轮逆序，每项冷播再热播。控制首项的进程冷启动。命令示例：

```powershell
# 对两个独立源码目录分别运行（旧目录也用本版 New-PlaybackBaseline 与供给脚本）。
$s = ./eng/Testing/New-PlaybackBaseline.ps1 -StartupExperiment -StartupSupply -AllowProductChanges
# $s0 为旧产品的供给副本。
& $run -Subject $s -ProbeReference $s0 -Suite startlevel -StartupSupply
# 获本轮 W+A 且离线检查通过后再执行：
& $run -Subject $s -ProbeReference $s0 -Suite startup -StartupCase cross -StartupSupply -First 0 -AllowWindow -AllowRealtimeAudio
# 只读回放，不接设备：
./eng/Testing/Read-PlaybackSupply.ps1 -Report "$root/sx30.json.gz" | Where-Object Window -eq 0
```

- 首 96,000 帧逐 12,000 帧窗口：t24 请求，83 进入，84 串行页访问与未命中，85 汇集/排序结束时间和排序条数，86 串行未命中耗时和生产线程自身分配，88 并行请求、未命中及整批墙钟耗时，87 枚举与写入暂存完成，25 发布。页访问时间含等待、读、校验与解码，**已计入汇集**；`PackMs` = 串行耗时 + 并行整批耗时，`SerialMissMs` 是串行耗时的子集；不能把并行多个工作线程的时间相加。`Bytes` 不含协作者的分配，跨线程总量以 M0 进程读数为准。时间差包含线程调度、GC、JIT，未区分 CPU 指令。插桩不进入正式发布，供给副本不作普通起播与逐窗分配的绝对基准。
- 两端都要保留进程顺序与命令次序，故障轮单列。逐轮的进程及 Worker 绑定、成功回执、设备、来源、首个有效帧与交付仍按 §11 检查；只改变对照对象，不变更原阈值或窗口。

### 12.4 停止分段与反向进程顺序对照

`StopMs` 是最后一次控制器调用至返回，包含设备处理、等待、主端接收等；`ReplyMs`、`PostReplyMs` 分别为进入设备 Stop 到观察回执、观察回执到离开设备 Stop，`ReturnMs` 为此后至返回。它们不能直接解释为纯计算或设备排队长度。`BeforeStopMs` 是就绪到最后一次调用，`ReadyToStopMs` 为就绪至停止完成，**每次**为 `BeforeStopMs + StopMs`，不能直接相加两列中位。普通探针在轮询间隙约等待 15 ms，设备完成落点不同会移动这个分界。先同时看整次、前后分段与 CPU，不在相减后丢弃慢例。`LateSplit=1` 表示轮询后才观察到结束，用设备 Stop 入口采样进程计数；时间仍从最后一次控制器调用起算。只用于 M0 完整观测，不以极简臂代替缺失数据。

对于正常结束的 M0，多看一组独立时钟。`ReadyToCompletionMs` 为就绪至[独立观察器](../PlaybackProbe/Measure.cs)首次读到 Worker Completed；`PollMs` 为[控制器](../PlaybackProbe/Tap.cs)首次读到完成减去观察器读到完成。`CompletionToCallMs / CompletionToReplyMs / CompletionToReturnMs` 同样从观察器读到完成计时，终点分别是最后一次控制器调用起始、观察器读到响应、控制器返回。用同次 `wall - complete` 得到第三项，再分别扣 `stopMs` 或 `postReply + returnMs` 推得前两项；都是观察时间，不是驱动执行时间。两个线程观测先后无保证，保留负差，不取绝对值，不从多个中位数相减。

若需复核，按 §12.2 同样的前置条件和授权，另跑 3～5 轮。轨道布局依旧正、反、固定乱序，先跑的程序与 0～2 相反。**不替换原来的主判据**。
```powershell
# A。仍同一组程序、参考与 18 s 工程。
foreach ($i in 3..5) {
    $pairs = @($after,$before)
    if ($i -eq 4) { [array]::Reverse($pairs) }
    foreach ($pair in $pairs) {
        & $run -Subject $pair -ProbeReference $before -Suite matrix -First $i -AllowRealtimeAudio
    }
}

# S。将原始路径按 3,4,5 分别填入两侧，或从本轮归档回读。
$a = @(3..5 | ForEach-Object { "$root/dm0$_.json.gz" })
$b = @(3..5 | ForEach-Object { "$root/dm3$_.json.gz" })
$check = ./eng/Testing/Compare-PlaybackRolling.ps1 -Baseline $a -Candidate $b -Counterbalance -FailOnRegression | ConvertFrom-Json -AsHashtable
$check.Metrics['1600-32-active-full-C'] | ConvertTo-Json -Depth 6
```

### 12.5 本轮数据索引与复验（S）

以下 `$root` 指 [Playback-VId](Baselines/Playback-VId/index.json)。这里只读结果，不运行应用、打开窗口或占用设备。名称中的 0/1/2/3 分别代表改前、d1、d1+d2、d1+d2+d3；两位数字的第一位代表版本，后一位是零基轮次。不是文件格式或运行时选择开关。

| 名称 | 处理方式 |
|---|---|
| `dl`、`dn` | 普通版电平与开销校准。0～3 逐步比；不是完整交付测量 |
| `dq`、`dr`、`dpj` | query、rolling、projection；前缀 d 改 r 为反序再跑，rolling 仅比较 2 和 3 |
| `ppj`、`tmpj`、`tmrw` | 额外的 `-ProjectionTimings`、关闭分层编译的投影 / 滚动对照；不替代默认发布结果 |
| `ds`、`dz`、`dsim`、`dloo`、`drcc` | 切片、边界、仿真、离线循环对照、缓存。各自独立；循环组不代表已支持连续播放 |
| `dm` | 普通矩阵。§12.2 使用 0～2，§12.4 使用 3～5 |
| `levelq`、`levelsf`、`supply` | 启动、指定音色、额外供给插桩副本的离线检查 |
| `pmini`、`pquick`、`qx`、`qlo` | 起播极简及完整校准、实窗交付（正反序分开）、长曲 |
| `sx`、`dzpr` | 供给诊断，默认运行时。sx 取 0/1 轮，dzpr 取另一进程中高密 16 轨作为首项的轮号 3 |
| `dzpbase`、`dzpcand`、`dzp0`、`dzp3` | 后两项是与 `dzpr` 同轮号、使用前两项电平检查的诊断。这四项、`tmpj*`、`tmrw*`、下面 §12.6 的 `wo*`、`wr*` 在独立进程内用 `DOTNET_TieredCompilation=0`，不更改产品或系统级设置 |
| `p<场景>` | 旧版后缀 0、d3 后缀 3。seek、edit、fresh、change、logical、auto、combined、quota、invalid、cancel、fault、barrier、preview、gestures、pitch、ui-pitch（文件名去掉连字符）、settings、auditions、main、lead、silent、handoff，见 §11 的同名 `-StartupCase` |
| `y<场景>` | 对 `p` 组的 seek、edit、fresh、change、logical、auto、combined、quota、pitch、ui-pitch、auditions、main、handoff 交换两版进程先后，`-First 3 -Repeat 3`。这是独立样本，不能把 y 的第 3～5 轮与 p 的第 0～2 轮逐项相减。以相同轮号作新旧配对，再核对两个顺序的方向是否一致 |
| `qsfquick`、`qsmquick`、`qlgquick` | 独立大音色库（需另获许可并通过离线电平检查）、最小和最大缓冲。不是三种库 |
| `awarm0q`、`awarm3q`、`amin`、`amax`、`amid` | QPC 构建的静默预热核对与普通构建的三档 buffers |
| `aintr`、`amon`、`azero`、`apage`、`arest` | 中断、监听、实窗帧边界、实窗分页跳转、恢复 |
| `umain`、`ucancel` | 同机两个独立进程和设备，按重叠区间重新验明，不拿来测单进程耗时 |
| `bmin`、`bmid`、`bmax`、`bpage`、`bmon`、`brest` | 与 a 同轮次的另一组对照，调换版本执行顺序。实窗尺寸或设备不一致不得配对，重新收集两侧。没有播放进度变化的采样区间应保留 Missing，不能记作 0 ms |
| `xsfquick`、`xsmquick`、`xlgquick`、`xmidquick` | `-StartupCase quick -First 3 -Repeat 3`，候选先行，前三组同 q 的配置，mid 是默认缓冲 |
| `ymidquick`、`zsmquick` | 前者默认缓冲旧版先行，后者只在独立诊断进程关闭分层编译，使用 wolevel，D1、A，`-Ahead 20 -Request 5`，无 WorkProbe；均为 `-StartupCase quick -First 6 -Repeat 3` |
| `jm`、`om`、`omlevel` | 批次监听额外诊断，见 §12.9；其中 omlevel 为关闭分层编译时另做的电平检查 |

```powershell
$root = './eng/Testing/Baselines/Playback-VId'
./eng/Testing/Export-PlaybackBaseline.ps1 -Check $root
./eng/Testing/Compare-PlaybackBaseline.ps1 -Baseline "$root/dr2.json.gz" -Candidate "$root/dr3.json.gz" -SummaryOnly
foreach ($rounds in @((0,2,4),(1,3,5))) {
    $a = @($rounds | ForEach-Object { "$root/qx0$_.json.gz" })
    $b = @($rounds | ForEach-Object { "$root/qx3$_.json.gz" })
    ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $a -After $b -Measure Submit,OpenToSubmitMs,FirstPublishMs,NextPublishMs,PrefixMs,PrefixToStartMs,TotalCpuRate,DesktopAllocMiB,WorkerReadMiB,PrivateMiB
}
$old = @(0..2 | ForEach-Object { "$root/qlo0$_.json.gz" })
$new = @(0..2 | ForEach-Object { "$root/qlo3$_.json.gz" })
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $old -After $new -Measure Submit,QueryWindows,EmittedRecords,DesktopKiBPerWindow,DesktopAllocMiB,TotalCpuRate
foreach ($series in @('p','y')) {
    ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before "$root/${series}change0.json.gz" -After "$root/${series}change3.json.gz" -Measure Submit,InputMs,TotalCpuRate
}
./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Main "$root/umain.json.gz" -Cancel "$root/ucancel.json.gz"
./eng/Testing/Test-PlaybackRolling.ps1 -Archive $root
```

### 12.6 短命令 CPU 归因和长曲时钟尖峰（再采集 W+A；回读 S）

`-StartupWork` 只编入隔离的 WPF 客户端，不改正式主程序、Worker 或默认起播探针。参照 §11 和 §12.3 建立普通 D1、A 的一对 QPC 副本，实际设备与两侧的合成音色、电平、配置保持一致。不能和供给、极简、自定义音色及非默认缓冲组合。每个结果都只与同一工作模式、同一轮次、同一探针的另一侧比。

```powershell
# $q0/$q3 是安装目录（-StartupExperiment，不加 -StartupSupply）。先 S，再有条件 W+A。
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
foreach ($subject in $q3,$q0) {
    & $run -Subject $subject -ProbeReference $q0 -Suite startlevel
}
# 仅在两侧均通过电平检查、获本次实窗和实时音频许可后执行。按下列顺序交换先后。
$i = 0
foreach ($scene in 'auto','handoff','combined','change','main','ui-pitch','quota','edit') {
    $order = @($q0,$q3)
    if ($i++ % 2) { [array]::Reverse($order) }
    foreach ($subject in $order) {
        & $run -Subject $subject -ProbeReference $q0 -Suite startup -StartupWork -StartupCase $scene -First 6 -Repeat 3 -AllowWindow -AllowRealtimeAudio
    }
}
```

- `w` 是上面这组。另在**独立的临时 PowerShell 进程内**仅为诊断设 `$env:DOTNET_TieredCompilation='0'`，从电平检查开始复跑前四项，改用 `-First 9 -Repeat 3`，为 `wo` 组。不要写入系统、启动脚本或测试常驻环境。WorkTier 是本轮受控启动环境的标记；不把关闭分层编译当作正式配置或与默认样本合并统计。
- `wr` 用同样的仅子进程关闭分层编译、重新检查电平，从第 12 轮起另做 3 次配对。依次为 auto（新→旧）、edit（旧→新）、quota（新→旧）、handoff（旧→新）。`wr` 和 `wo` 只在两边均与主测相同的输入、设置和同一测量客户端下对比；不把两个不同组的轮次冒充同一对。
- `wd` 是 `w` 中两个短热播组的默认运行时交叉复核。同一客户端与已验电平，`-StartupWork -First 15 -Repeat 6`，auto 先新后旧，handoff 先旧后新。保持真实回调，分别核对首交付、完整主播放 CPU 和单条命令的 CPU。
- `wc` 是相同插桩、默认运行时的 `-StartupCase long-clock -First 6 -Repeat 1`（新→旧）。时钟仍保存前 256 次 >50 ms 的观测；另为五个通道独立保存各自最大值的类型、起止 QPC、当时累计 GC 暂停 ticks、线程池待处理数和线程数。第二通道的第 7 个数是投递前的累计 GC 暂停 ticks，与执行时的第 4 个数作差可检查采样区间有没有暂停，不足以作因果判定。统计区间、计数及最大值均校验。1～5 依次为相邻 Rendering、独立线程投递到 Input、独立线程唤醒间隔、Delay 到线程池续体、续体到 Dispatcher。**不是**物理输入、合成器逐帧实际显示时间或音频回调耗时。
- 仅对 `startup` 行采样。UntilInput 是命令前至 Input 优先级回执，Pre 至主窗首次观察 Playing/Buffering，Post 从该观察到本次结束采样；前两段可重叠。UI/进程 CPU 为内核和用户累计时间差，Worker 用原有前后快照。JIT 是累计编译耗时，可能并行、等待或与别的计数重叠，不能当作 CPU 相抵或直接相加；Methods 是编译计数，不保证方法唯一。Pause 为主进程 GC 暂停，Tasks 为线程池完成项数。观察本身有成本，计时门仍看无此插桩的结果。
```powershell
# S。默认回读一对，不需访问窗口、设备或样本。
$root = './eng/Testing/Baselines/Playback-VId'
foreach ($name in 'wauto','woauto','whandoff','wcombined','wchange','wrauto','wredit','wrquota','wrhandoff','wdauto','wdhandoff') {
    ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before "$root/${name}0.json.gz" -After "$root/${name}3.json.gz" -Measure Submit,InputMs,PreJit,PostDesktopCpu,PostWorkerCpu,PostUiCpu,PostJit,PostUiJit,PostMethods,PostPause
}
# wc 只有一轮/端，不能求三轮统计。按序号 6 配对看原值。
./eng/Testing/Compare-PlaybackStartup.ps1 -Baseline "$root/wclongclock0.json.gz" -Candidate "$root/wclongclock3.json.gz"

```

### 12.7 下一次输入与恢复编辑的分界（再采集 W+A；回读 S）

仅对 `change / main / edit / quota` 的 D1、A 工作诊断副本追加 `-StartupRelease`；不改正式线程调度。按 §12.6 先检查电平，沿用同一组授权和默认设置。依次 `change` 旧→新、`main` 新→旧、`edit` 旧→新、`quota` 新→旧。用相同冒烟和反例读取，不把不同探针结果凑成三轮。

```powershell
# W+A，需分别获得本轮许可，仅建临时副本
$i = 0
foreach ($scene in 'change','main','edit','quota') {
    $order = @($q0,$q3)
    if ($i++ % 2) { [array]::Reverse($order) }
    foreach ($subject in $order) {
        & $run -Subject $subject -ProbeReference $q0 -Suite startup -StartupWork -StartupRelease -StartupCase $scene -First 9 -Repeat 3 -AllowWindow -AllowRealtimeAudio
    }
}
# 回读 S
foreach ($name in 'wschange','wsmain','wsedit','wsquota') {
    ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before "$root/${name}0.json.gz" -After "$root/${name}3.json.gz" -Measure Returned,InputMs,DispatchCount,DispatchBusyMs,DispatchRenderMs,DispatchNormalMs,DispatchRestMs,DispatchIdleMs,ToRetireMs,RetireMs,ToReleaseMs,ReleasePollMs,ToReadyMs
}
```

- `Returned` 与 `InputMs` 从真实主窗 Play 入口算；Input 是操作返回时排队的同优先级探针，不是外设输入。`DispatchBusyMs` 是这两点之间记录到的已开始且完整执行的 Dispatcher 任务用时，按启动时优先级拆成 Render (7)、Normal (9)、其他。优先级不是方法名，Render 时间不等于显卡耗时。`DispatchIdleMs` 为区间扣去上述任务的残差（含框架、调度、挂起和探针本身），不是 CPU 空闲时间。最多留 512 个任务，不接受嵌套、丢失输入见证、越界或重叠。
- 自然结束参照点为 Worker 最终记录 t53（不是更早的第一个 Completed 状态），手动停止参照点为调用 Stop 前。控制器 Stopping 通知相对参照点的**有符号偏差**为 `ToRetireMs`，自然结束时可能为负：第一次 Completed 先发布，设备关闭及缓存收尾仍可与主端进入 Stopping 重叠。该通知到已释放编辑锁的 Stopped 通知为 `RetireMs`，参照点至解锁为 `ToReleaseMs`，随后至原有探针发现为 `ReleasePollMs`。自然停止的 `ToReadyMs` 包含最后这个等待，不能拿它直接指代 UI 被锁时长。各列中位不能相加；复核同一次的原始值。默认 `Test-PlaybackStartupComparison.ps1` 参数之外，使用 `-WorkProbe "$root/wclongclock3.json.gz" -ReleaseProbe "$root/wschange3.json.gz"` 可补验工作量、时钟、命令归属与结束顺序损坏。

<a id="repeated-auto"></a>

### 12.8 同一会话反复播放 Auto（再采集 W+A；回读 S）

只在 `-StartupCase auto-repeat -StartupWork` 组合下，由 [New-PlaybackStartupProbe](New-PlaybackStartupProbe.ps1) 在临时工作目录扩展 Auto case。保持原来的 Auto、主程序和 §12.6 客户端不变。先按 §12.6 核对两份 D1、A 的电平和来源，实窗与音频需单独获准。轮号只是试次标签，不是要重播的次数。

```powershell
# W+A
foreach ($first in 21,24) {
    $order = @($q3,$q0)
    if ($first -eq 24) { [array]::Reverse($order) }
    foreach ($subject in $order) {
        & $run -Subject $subject -ProbeReference $q0 -Suite startup -StartupWork -StartupCase auto-repeat -First $first -Repeat 3 -AllowWindow -AllowRealtimeAudio
    }
}
# 回读 S
foreach ($name in 'wtautorepeat','wpautorepeat') {
    ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before "$root/${name}0.json.gz" -After "$root/${name}3.json.gz" -Measure Submit,FirstCpuMs,TotalCpuMs,PostDesktopCpu,PostWorkerCpu,PostUiCpu,PostJit
}
```

每一进程一个 16 轨、400 NoteOn/s、4 秒内存 Auto 工程和同一 Worker，按顺序执行一次全程冷播、八次从 0 起的手动短播、一次全程热播。每轮均核对起点、修订、顺序、完整场景、第一遍 0/16、其余 16/16、无分页生产者；八个短播用 400 ms 控制停止，不把它当作固定帧数，最后必须完整到达终点。不要将进程内的八次当成八个独立样本。§12.7 的损坏检查可再加 `-AutoRepeatProbe "$root/wtautorepeat3.json.gz"`。

<a id="monitor-cost"></a>

### 12.9 监听重置耗时分解（再采集 W+A；回读 S）

普通 `-Suite monitor` 中最后一次重置可触发与上一步方向相反的耗时变化。只在测试客户端加 `-MonitorTimings`，另采同一批次每次调用的 `took`（ms）、`jit`（调用线程编译 ms）、`methods`（同线程编译数）、`alloc`（同线程分配 B）和 `gc`（进程暂停增量 ms）。保持原 400 / 1,056 轨、9 次命令、拒绝后继续、计时不含 Verify 的约定。JIT、GC 不是互斥区段，不能从墙钟强行扣掉。使用 `jm` 的默认运行时，另以 `om` 仅诊断分层编译；不要在全局或产品中修改此开关。相同探针、相同分层模式才可配对。两组各自三个独立进程，不与常规 `amon` / `bmon` 混用。

```powershell
# 先按 §12.2 对两侧普通构建完成 startlevel 检查。以下复采要求当轮 W+A。
foreach ($subject in $before,$after) {
    & $run -Subject $subject -ProbeReference $before -Suite monitor -MonitorTimings -Repeat 3 -AllowWindow -AllowRealtimeAudio
}
# om 在独立的 PowerShell 进程运行，只给这次测试的进程树设置。交换版本顺序。
# 重新落实 $run、$before、$after 后：
$priorTier = $env:DOTNET_TieredCompilation
try {
    $env:DOTNET_TieredCompilation='0'
    foreach ($subject in $after,$before) {
        & $run -Subject $subject -ProbeReference $before -Suite startlevel
        & $run -Subject $subject -ProbeReference $before -Suite monitor -MonitorTimings -Repeat 3 -AllowWindow -AllowRealtimeAudio
    }
} finally { $env:DOTNET_TieredCompilation = $priorTier }

# 以下回读 S，不启动进程或设备。
foreach ($name in 'jm','om') {
    $report = & ./eng/Testing/Compare-PlaybackBaseline.ps1 -Baseline "$root/${name}0.json.gz" -Candidate "$root/${name}3.json.gz" | ConvertFrom-Json -AsHashtable
    $report.Metrics.GetEnumerator() | Where-Object Key -match '^batch/[478]/' | ForEach-Object {
        [pscustomobject]@{Group=$name;Key=$_.Key;Before=$_.Value.Baseline.Median;After=$_.Value.Candidate.Median}
    }
}
```

回读 `Test-PlaybackRolling.ps1` 也核对监听标志、计数和缺项的拒绝。对无进度变化的终点观察窗，`end/audio` 是缺测，不改写为零。解读见[复测 §9.4～9.5](../../misc/Midora-Editing-and-Playback-2026-12-21/29-Batch-VI-d.md#monitor-review)。

<a id="postedit-d"></a>

### 12.10 编辑回归与数据口径（S）

- [上述播放档案](Baselines/Playback-VId/index.json)不包含私人 MIDI、SF2、录音、运行时缓存或安装目录。清单用 `Export-PlaybackBaseline.ps1 -Check` 校验。对监听 / 切换样本，终点观察区间内若进度不再变化，`end/audio` 缺测不能代替真实设备排尽，详见[监听项目](../../misc/Midora-Editing-and-Playback-2026-12-21/29-Batch-VI-d.md#monitor-review)。
- [PostEdit](PostEditPerformance.md) 的 [d0](Baselines/Playback-VId0-PostEdit.json) 和 [d](Baselines/Playback-VId-PostEdit.json) 各为同一外部输入、9 场景 × 3 次的无路径摘要。只读重核不需要原 MIDI。以下只对照摘要的有效性、89 个输出与 236 个三轮中位，不能还原逐轮波动或替代带原始文件的性能门。

```powershell
$root = './eng/Testing/Baselines'
$before = Get-Content -LiteralPath "$root/Playback-VId0-PostEdit.json" -Raw | ConvertFrom-Json -AsHashtable
$after = Get-Content -LiteralPath "$root/Playback-VId-PostEdit.json" -Raw | ConvertFrom-Json -AsHashtable
foreach ($suite in $before,$after) {
    if ($suite.Suite -cne 'PostEdit-Median' -or $suite.Schema -ne 1 -or $suite.Repeats -ne 3 -or
        $suite.Fixture -cne $before.Fixture -or $suite.Cpu -cne $before.Cpu -or
        $suite.Checks.Count -ne 89 -or $suite.Measures.Count -ne 236) { throw 'Incompatible PostEdit summary' }
}
foreach ($q in $before.Checks.Keys) {
    if (!$after.Checks.Contains($q) -or $before.Checks[$q] -cne $after.Checks[$q]) { throw "Changed: $q" }
}
foreach ($q in $before.Measures.Keys) {
    $v0 = $before.Measures[$q]
    $v1 = $after.Measures[$q]
    foreach ($v in $v0,$v1) {
        if ($null -eq $v -or $v -is [string] -or $v -is [bool] -or
            ![double]::IsFinite($v) -or $v -lt 0) { throw "Invalid: $q" }
    }
    [pscustomobject]@{ Metric=$q; Before=$v0; After=$v1; Delta=$v1-$v0 }
}
```

再测时使用自己的完整工作区和当轮获准的该份 MIDI（只读）；各组单独运行，停掉其他性能任务。首条命令只用标准合成样本。最后一条用**新生成的原始** `results.json`，不能把 `*-PostEdit.json` 中位摘要当作 Candidate；参考保留 R1～R5，不重定基线。

同源对照用上面的 VI-d0 摘要。另用 `PostEdit-R1-R5.json` 做历史对照时，已知 32 项旧像素指纹与 VI-a2 至 VI-d 不符，严格检查应给出首个差异。保留这次拒绝，不覆盖原指纹、不更改门槛；如另报时间 / 内存比较，必须说明它不能替代输出一致性门。详见[实测记录](../../misc/Midora-Editing-and-Playback-2026-12-21/29-Batch-VI-d.md#postedit-check)。

```powershell
./eng/Testing/Test-BulkEditPerformance.ps1 -Suite Quick -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-Quick-P3-P5.json -FailOnRegression
./eng/Testing/Test-BulkEditPerformance.ps1 -Suite PostEdit -Repeat 3 -Midi $midi -Baseline eng/Testing/Baselines/Playback-VId0-PostEdit.json -FailOnRegression
./eng/Testing/Compare-PostEditPerformance.ps1 -Candidate $raw -Baseline eng/Testing/Baselines/Playback-VId-PostEdit.json -FailOnRegression
```

<a id="logical-check"></a>

### 12.11 共享编译路径（S）

使用[逻辑编译探针](../LogicalCompiledMemoryProbe/README.md)，不是设备或 UI 测试。将改前、改后普通 Release 的完整托管依赖分别冻结到不同目录，传给 `dotnet build` 的 `-p:MemoryProbeReferenceDirectory=<绝对路径>`，同一版探针分别输出到不同目录。每个运行独立输出，在单一机器上**串行**执行 `guard <结果目录>-guard 8192 2048 <dotnet.exe绝对路径> <探针dll> run <结果目录> <参数>`，再用 [Compare-Results.ps1](../LogicalCompiledMemoryProbe/Compare-Results.ps1) 对每个前后配对检查。每组 3 轮，轮号和组号从 0 算起，两者之和偶数先改前、奇数先改后。再把每一对的顺序反转，另做 3 轮；先后两组数据分别报告，不能事后挑出有利的一组。

| 组 | 参数 | 补充检查 |
|---|---|---|
| 0 | `mixed 32` | Logical + Pure、范围、消费者摘要 |
| 1 | `complex 128` | Loop、Pre-Roll、映射、范围 |
| 2 / 4 | `shared 10000` / `shared 100000` | 多 Track 共享 Usage |
| 3 / 5 | `expansion 32 256 8 4` / `expansion 128 256 8 4` | 多声部和循环展开 |

对 4、5 另起进程把 `run` 换成 `cold`，第 4 组先改后、第 5 组先改前，后一轮反向，各 3 轮。该模式仅编译一次，单列正式指纹和计数一致性、进程树私有峰值、清编译缓存前后和关闭后受控回收的读数。它不具备 `run` 的全量摘要，不要向比较器输入 `cold` 的结果或把其低峰值替代完整测试。两种模式都检查守护退出、关闭后存活数为零；对读窗只报墙钟和分配，不报告未采集的 CPU。结果见[§10.3](../../misc/Midora-Editing-and-Playback-2026-12-21/29-Batch-VI-d.md#logical-recheck)。

如小夹具的 CPU 出现跳变，另测第 0 组：固定改前对改前、改后对改后、改前对改后三组，各 6 对。每组首对先跑右侧，逐对交换顺序；对每一对仍检查 `run` 的完整摘要。记录增量阶段两侧中位数及每对右减左的中位数、最小值和最大值。用同版本的差值估计运行波动，不用其代替跨版本原始结果。

<a id="d-controls"></a>

### 12.12 校验反例与原生测试输入（S）

按 §12.5 先核对完整索引并执行 `Test-PlaybackRolling.ps1`（滚动矩阵、第一批、监听的 33 个损坏反例），再用下列同仓库输入分别核对旧、新普通报告。首条只测访问保护，不会开启实窗或音频。各端应拒绝 58 项；不能用捕获任意错误的方式代替脚本自身的正、反向检查。

```powershell
$root = './eng/Testing/Baselines/Playback-VId'
./eng/Testing/Test-PlaybackBaselineAccess.ps1
foreach ($v in 0,3) {
    ./eng/Testing/Test-PlaybackBaselineComparison.ps1 `
        -Projection "$root/dpj$v.json.gz" -Boundary "$root/dz$v.json.gz" `
        -Interrupt "$root/aintr$v.json.gz" -Simulated "$root/dsim$v.json.gz" `
        -PagedSeek "$root/apage$v.json.gz" -Buffers "$root/amid$v.json.gz" `
        -FrameBoundary "$root/azero$v.json.gz"
}
```

起播的旧版输入沿用 §11.5 最后一段 `Test-PlaybackStartupComparison.ps1` 的完整命令，在 `-LongClock "$base/lt0dv6.json.gz"` 后**同一命令**追加 `-WorkProbe "$root/wclongclock3.json.gz" -ReleaseProbe "$root/wschange3.json.gz" -AutoRepeatProbe "$root/wtautorepeat3.json.gz"`，其中 `$base` 指向 VI-d0，`$root` 指向本节 VI-d。合计验证 133 项拒绝。

完整静默回归另依照[测试分组](README.md)。原生项目需要配对的 `MIDORA_BASS_NATIVE_DIR`、`MIDORA_TEST_NATIVE_AOT_FILE_WORKER`、`MIDORA_TEST_SOUNDFONT_PATH`；多库优先级还要 **`MIDORA_TEST_SECOND_SOUNDFONT_PATH`** 指向不同可辨的第二份 SF2。可用合成测试库；只传第一份时本机运行器会把动态 Skip 计为失败，不是多库比较已通过。不得把不存在的外部 MIDI 输入算入样本覆盖。静默测试仍显式传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`；另外三条只含空播放或控制器的 WASAPI 复测仍是设备测试，须单独获准。

<a id="firstslice"></a>

### 12.13 首窗取消修正的独立对照（S）

`rolling` 直接构造查询读者以切换位置数和复用时间，**不会**启动首次并行解码。要测这条路径，用 [firstslice](PlaybackFirstSlice.cs)；测试脚本只在临时目录为这个套件加入入口，既有套件仍使用原探针。两侧都必须提供 VI-d 正式读者接口。**旧 D1 不可作为被测端**，本次只用它作相同的编译参照 `$before`。例：`$a` 为已有 d1～d3、未补取消的普通冻结目录，`$b` 为补取消后的普通冻结目录。今后的回归可用当前稳定版和新候选替代；新旧探针、运行时、核心数、样本和顺序必须对应。

```powershell
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
foreach ($pair in $b,$a,$a,$b) {
    & $run -Subject $pair -ProbeReference $before -Suite rolling -Repeat 3
}
foreach ($arm in @(@($a,0),@($b,0),@($b,3),@($a,3))) {
    & $run -Subject $arm[0] -ProbeReference $before -Suite firstslice -First $arm[1] -Repeat 3
}
```

- 不依赖用户媒体、音频设备或实窗。16/400 轨 × 合计 1,600/16,000 NoteOn/s，固定 16 Channels 和 48 kHz。低密用 6 秒、高密 18 秒的合成工程，分别落在首次批量解码 2 MiB 门槛两侧。两者都只读前 2 秒。每轮反转布局顺序，每种布局分别新建冷、热读者。冷指移除本测试项目已解码的分页，不是清 Windows 缓存或重启机器。
- 从正式 `OpenReader` 入口连续取 8 个 12,000 帧窗，逐条核对与非滚动宽窗完全相同，额外检查每窗范围、记录数、读页次数、缓存缺页及并行预算。`ms` 是第一个 250 ms 窗，`rest/ms` 是其余七窗合计，`totalMs` 为八窗之和。含计算需求和枚举写入预分配数组，不含构造样本、导入、编译、参考查询、最终比较或 PCM 合成。不是从 Play 到首个有效帧的时间。首个布局可能包含代码热身；每组比较同 `First` 的两端，不混用轮次。
- 低核数只做分支检查。要复测，**须先在父进程设置再启动全新 PowerShell**，如下面的单独命令；不要只在运行脚本的现存 PowerShell 中设置变量。报告的父进程 `LogicalCores` 与探针 `cores` 必须相同。首次测试正是父侧仍为 12、探针已按 2 核串行，被检查器拒绝；重测未改写原报告。4 / 5 核上限分别是 2 / 3 路；少于 4 核、低密和全热不启用并行。不是双核硬件速度对比。

```powershell
# 在专用 PowerShell 会话中执行，启动新的子进程，最后还原进程环境。
$oldCount = $env:DOTNET_PROCESSOR_COUNT
try {
    foreach ($n in 2,4,5) {
        $env:DOTNET_PROCESSOR_COUNT = "$n"
        pwsh -NoProfile -NonInteractive -File ./eng/Testing/Test-PlaybackBaseline.ps1 `
            -Subject $b -ProbeReference $before -Suite firstslice -First ($n % 2) -Repeat 1
        if ($LASTEXITCODE) { throw "firstslice / $n failed" }
    }
} finally {
    $env:DOTNET_PROCESSOR_COUNT = $oldCount
}
```

[补充档案](Baselines/Playback-VId-FirstSlice/index.json)与 §12.5 的主矩阵分开。`ra～rd` 为 `rolling`，`fa～fd` 为 `firstslice`；前者依次修正前、修正后、修正前、修正后（实际采集顺序 b→a→c→d），后者依次修正前、修正后、修正后、修正前。`c2/c4/c5` 是修正后的低核数分支，禁止拿它们做性能对照。

```powershell
$supp = './eng/Testing/Baselines/Playback-VId-FirstSlice'
./eng/Testing/Export-PlaybackBaseline.ps1 -Check $supp
./eng/Testing/Test-PlaybackRolling.ps1 -FirstSlice "$supp/fb.json.gz"
foreach ($ab in 'ra rb','rc rd','fa fb','fd fc') {
    $left,$right = $ab.Split(' ')
    $c = ./eng/Testing/Compare-PlaybackBaseline.ps1 `
        -Baseline "$supp/$left.json.gz" -Candidate "$supp/$right.json.gz" |
        ConvertFrom-Json -AsHashtable
    if (!$c.Passed -or !$c.Baseline.Passed -or $c.Missing.Count -or $c.Baseline.Missing.Count) {
        throw "Invalid control: $ab"
    }
    "$ab : $($c.Investigate.Count) timing checks"
    $c.Investigate
}
```

上面是复核入口，不是跳过性能判定：时间或分配超过原筛查线（>10% 且增量 >0.1 个对应单位）逐项列出。对照反向和同版本波动，保留未解释项；自动卡门时继续用 `-FailOnRegression`。常规滚动反例 33 个，追加 `-FirstSlice` 时再查 11 个，含时钟、记录数与冷热标签、读页、并行和父子核数不一致。

<a id="query-pairs"></a>

### 12.14 逐对交错复核（S）

用于甄别 12.13 中同方向的读数，不拿单端偶然的慢轮代替基线。两套普通构建 `$a` 和 `$b`，探针固定参照 `$before`，沿用默认运行时。每次 `-Repeat 1`，先跑完一个进程再开始另一个。8 对的先跑版依次 a b b a a b b a；同一对轮号相同，奇偶布局反向。输入验证请先按 §12.1、§12.13 做，不要将插桩版或关闭分层编译的诊断版混入。

```powershell
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
foreach ($group in 'firstslice','rolling') {
    foreach ($i in 0..7) {
        $arms = if ($i % 4 -in 0,3) { $a,$b } else { $b,$a }
        foreach ($arm in $arms) {
            & $run -Subject $arm -ProbeReference $before -Suite $group -First $i -Repeat 1
        }
    }
}
```

归档前保留各 `results.json` 的版本、轮号与路径。回读档案时，`h` 是首窗、`e` 是原有的四模式滚动查询，之后是一位轮号和版本 a/b。以下调用也接受逐项传入的原始 JSON 路径。

```powershell
$supp = './eng/Testing/Baselines/Playback-VId-FirstSlice'
foreach ($group in 'firstslice','rolling') {
    $prefix = if ($group -eq 'rolling') { 'e' } else { 'h' }
    $left  = @(0..7 | ForEach-Object { "$supp/$prefix$($_)a.json.gz" })
    $right = @(0..7 | ForEach-Object { "$supp/$prefix$($_)b.json.gz" })
    $pair = ./eng/Testing/Compare-PlaybackQueryPairs.ps1 -Suite $group `
        -Baseline $left -Candidate $right -RequireSameAccounting | ConvertFrom-Json -AsHashtable
    "$group : $($pair.Investigate.Count) timing checks"
    $pair.Investigate
    $key = if ($group -eq 'rolling') { 'sum/fixed/totalMs' } else { 'firstslice/400/16000/False/ms' }
    $pair.Metrics[$key]
}
```

[交错比较器](Compare-PlaybackQueryPairs.ps1)先验证原始单次报告、顺序、版本、运行条件、布局、摘要、残留和计数。`-RequireSameAccounting` 额外锁住冷热读、页访问和游标统计，本次只修取消边界必须一致；将来有意改了访问方式时不能把计数变化说成相同。每项列两侧原值、各 8 次中位、右减左的中位数差和 8 个配对差的中位数；`BaselineHalfDelta/CandidateHalfDelta` 是同一版本后四次中位减前四次中位。每半组布局与出场位置平衡。它们反映本轮波动，不是可直接扣除的误差，也不是统计置信区间。总耗时、分配与分模式 CPU 沿用 >10% 且 >0.1 原单位的筛查线，`-FailOnRegression` 在复核项非空时返回失败。

交错报告保存构建、探针、OS、处理器数、运行时版本、起止时间和探针参数。没有把每项进程环境变量写进报告，因此仍需采集者确认分层编译、CPU 限制、电源等外部条件一致。上述总 CPU 是各布局查询区间的进程 CPU 相加，不是两进程播放 CPU。以下为这一组归档的离线负例（包含 §12.13 的 44 项，另加 9 项交错条件）：

```powershell
$supp='./eng/Testing/Baselines/Playback-VId-FirstSlice'
./eng/Testing/Test-PlaybackRolling.ps1 -FirstSlice "$supp/fb.json.gz" -PairArchive $supp
```

**分层编译诊断。** 补充档案中的 `g0a～g7b` 只供归因。与上面的 e 使用同一组脚本、二进制和轮序；每次单独在新的测试 PowerShell 进程中设 `$env:DOTNET_TieredCompilation='0'` 后执行一条相应的 rolling 命令。不要更改系统设置或软件启动方式。只取这一组时把上面采集循环的 `$group` 固定为 `rolling`。比如已解析出单端的 `$arm`、相同的 `$before` 以及轮号 `$i`，在专用会话运行一次：

```powershell
$priorTier = $env:DOTNET_TieredCompilation
try {
    $env:DOTNET_TieredCompilation='0'
    pwsh -NoProfile -NonInteractive -File ./eng/Testing/Test-PlaybackBaseline.ps1 `
        -Suite rolling -Subject $arm -ProbeReference $before -First $i -Repeat 1
    if ($LASTEXITCODE) { throw "rolling diagnosis / $i failed" }
} finally { $env:DOTNET_TieredCompilation = $priorTier }
```

两组不要混用，不能以诊断结果替代默认条件。离线验算：

```powershell
$supp = './eng/Testing/Baselines/Playback-VId-FirstSlice'
$left  = @(0..7 | ForEach-Object { "$supp/g$($_)a.json.gz" })
$right = @(0..7 | ForEach-Object { "$supp/g$($_)b.json.gz" })
$diag = ./eng/Testing/Compare-PlaybackQueryPairs.ps1 -Suite rolling `
    -Baseline $left -Candidate $right -RequireSameAccounting | ConvertFrom-Json -AsHashtable
$diag.Investigate
$diag.Metrics['sum/fixed/totalMs']
```
