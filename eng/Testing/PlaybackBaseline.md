# 播放与音频验证包 · VI-0 / VI-a1 / VI-a2 / VI-b1 / VI-b2 / VI-c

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
