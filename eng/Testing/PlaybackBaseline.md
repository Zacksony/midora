# 播放与音频验证包 · VI-0

[测试总入口](README.md) · [基线实测和已知失败](../../misc/Midora-Editing-and-Playback-2026-12-21/21-Batch-VI-Baseline.md) · [复测协议](../../misc/Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md)

这是一组独立的测量程序和校验器，不是播放功能开关。程序通过原有测试友元访问生产程序集，**不会**把探针编入主端或音频 Worker。产品目标、故障注入、连续供帧实验各自分组。只有明确授权才能开真实窗口或使用真实设备。无系统输入注入、录音或系统音量调整。测量不要并行运行。

## 按问题复测

若只想读已有结果，直接用 [§5](#review) 的 `-Check` 和 `-Table`，不需要本地 BASS、音色库或设备。**检查证据是否完整**与**判定结果是否达标**是两件事；已知错误也必须能被复查。第一次改动建议先做权限检查与 S 组，再按改动选择实机组。不能拿不相关的健康样本代替必测场景。

| 目的 | 归档名（不含 .json.gz） | 授权 | 本机约 min | 先看什么 |
|---|---|---|---:|---|
| 投影基线 | `projection` `boundary` | S | 1.5 | 同一布局有序来源、跨布局消息、同帧及零帧反例 |
| 停止·目录 | `index` `journal` | S | 3.3 | 独立索引与真实 PCM 扫描 |
| 停止·主窗 | `windowend` `windowcontrol` | W+A | 14.5 | 主窗、末次回执至可响应、主动停与安静尾 |
| 停止·时长 | `end` | A | 86.5 | 固定密度/固定音符数、完整与尾段播放 |
| 尾帧与循环 | `loops` `simulated` `endpoint` `prototype` `restart` `interrupt` `windowloop` | S、A、W+A | 11.2 | 端点、恢复和现有循环/实验两臂（分组比较） |
| Tooltip | `screen` `tooltip` | W+A | 3.6 | 先确认实际屏幕和缩放，再看提示与后端位置 |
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
- `journal`：第 0 轮为真实 PCM journal 的 4 档 × 5 种参数 × 3 遍，1、2 轮分别重写大文件后先 B / 先 A。比较文件序号、块号、大小和偏移；另跑未改的正式接收。会在测试目录写入数 GiB 并产生大量逻辑读取，非日常快速测试。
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
