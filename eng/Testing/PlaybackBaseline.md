# 播放与音频验证包 · VI-0 / VI-a1 / VI-a2 / VI-b1 / VI-b2 / VI-c / VI-d0 / VI-d / VI-e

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
| [VI-e](#verified-blocks) 热播 | `cache` `block` `matrix` | S、A | 分开运行 | 真实租约、完整块与读取字节、启动前后、普通版交错和反向复核 |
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
- `block` 临时在工作目录生成两份源码实验副本，替换限定在该副本的 Worker。匹配点消失、脚本或版本不符时中止。VI-0 的 `readblocks-1` 为旧产品与原型；[VI-e 的 `readblocks-2`](#verified-blocks) 为冷写 C → 每片重读 H → 产品读桥 X/Y → 每片重读 K。上面的单轮可检查采集，正式对照需 `-Repeat 3`。不把实验计数器、内存和时间混为主矩阵。严禁用实验副本替换真实安装。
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

**GP6 监听专项**（[规则与实测](../../misc/Midora-Correctness-2026-12-30/06-Live-Monitoring.md#gp6-evidence)）。当前配对为主控 v11、事件流 v6。历史 v10/v5 档不能拿来混装程序。以相同探针分别驱动两组**内部配套**的主程序与 Worker，`monitor -MonitorTimings` 看操作返回与输入排队，`restore` 看高密度来源，`interrupt` 看实际任务、等待、撤销及 Stop。仍须分别取得 W/A 许可，遵守上表。只读已有档或运行离线协议反例无需设备，不得据此声称实际音频通过。

- 正常仍拒绝跨版本比较。专门的 `Compare-PlaybackBaseline.ps1 -Baseline <旧> -Candidate <新> -MonitoringUpgrade -SummaryOnly` 只允许 v10 → v11，须不同 Worker 且探针及其他判据仍一致。事件协议必须与对应 Worker 匹配。完整六组相间 M0 用 `Compare-PlaybackRolling.ps1 -MonitoringUpgrade`，不与 VI-d/e 专项开关合并，也不要求重复取得 VI-d 初次优化的收益；保留每一项资源信号并另查原因。缺少任一实机组合不得补零、拼接或用离线数据代替。
- `interrupt` 的 `waiting` 是观察到的等待轮询数，不是时长，更不是音频缺帧。只在四次监听变更各自窗口内，前后同一播放且 Worker 明示 MonitoringRebuild，才能单列 `rebuilds`。其他等待一律记 `buffering`，两者合计必须覆盖全部等待；v10 的主动重建计数只能为零。缺字段、账不平、真实欠载、非预期等待和未完成任务仍是失败。操作返回不代表端点已经续播，实际切换帧与续播耗时需另外量测。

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

设备策略 `-StartupDevice`：本节历史 VI-d0 的正式实现是 D1；**现在产品固定为 DX2，仪器仍默认 D1**，重测产品路径时必须显式传 `-StartupDevice DX2`。本轮 D1 与 DX2 同源码构建，只在交还时停用短留；旧版实验不能代替新一轮。D2 / D3（只在主播放间保留已停流清空的设备，分别 5 s / 工程期）、DX3（含正式试听、工程期）、DH（端点索引提示反证）不开放给正式程序。P1 不是 DX 覆盖对象。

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

`marks` 数组：槽号、绝对 QPC、PID、代码、三个载荷和手势/任务序号。单位用该轮 `frequency`；不要跨轮减绝对 QPC，未出现的标记不是耗时 0。含义以 [注入脚本](New-PlaybackStartupExperiment.ps1) 和 [场景](PlaybackStartupCases.cs) 为准。常用：2 进入主播放；18/19 设备准备，25 已提交的事件前沿，29 后端接单，34 预填准入，35/36 任务输出准备后段，37 开启输出前，40 首次内容，42 端点观测，52 分配与欠载、53 末态，55 PCM 足够而事件仍待提交，56/57/58 停放/取回/放弃，150 释放完成，151/152 慢收尾边界，153/154 绑定后中断；DX2 追加诊断的 155→156→157→158→60 分别界定 P1 的工厂建立、枚举、Open 与音源建立，159→46 是正式任务重开前的工厂与枚举，160 为按 ID 找回实际索引、161→162 为成功的原生 Init，60～64 P1，65～71 P2/P3 与实际 Gate，72～75 P1/P4 入口和队列，76 端点提示实验。不要把重叠窗口的持续时间直接相加。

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

<a id="stopped-output"></a>

### 11.6 DX2 停流连接短留

[正式复测及边界](../../misc/Midora-Editing-and-Playback-2026-12-21/31-DX2-Stopped-Output.md)。先按 §11.1 用当前源码建同一套隔离的 `-StartupExperiment`，核对 `startlevel`，不复用 VI-d0 的包。按 §11.2 分别显式传 `-StartupDevice D1` 和 `-StartupDevice DX2`，配对号一致。普通组为 retention、idle、handoff；pitch、interleave 和双实例单列。不要并行跑配对速度组。W + A 同轮授权后才运行实机组。

- DX2 专项 `-StartupCase lease`：只在实验副本把归还后的收尾拖到 5.6 s，核对终态之前已释放；另测借出后跨原截止时间的活跃任务和约 4.96 s 后再起播。按实际借用时刻判定，不把等待参数当成命中证据。
- `bound-stop`：复用设备已绑新源、还未 Start 时等真实 Stop，回调数和提交帧都必须为零，下次重新打开。`output-owner`：真实 Reset、缓存偏好变更与工程关闭，旧 Worker 退役前必须完成释放。三组均限 DX2，不能以普通产品构建或替身冒充。
- 同时启动两次 §11.2 的隔离命令，一方 main、另一方 cancel 或 handoff。以同一端点和实测交叠为准；不用于起播时长配对。另见[测试分组](README.md)的双端点专项，后者只发空计划静音帧。
- 对 handoff 和 interleave 另检查 P1 两侧的单次端点提示。只验证稳定端点的这两种完整序列：真实 Free 后重新按 ID 独立 Init；既不转交连接，也不省略实际格式复核。t155～158 在 P1 侧区分工厂、选择与打开，t159 是正式预约开始选择，t160～162 是按 ID 复查及 Init，t163 只表示本次提示复核成功。
- 如需区分回主播放的耗时，再独立建 `-StartupExperiment -PreparationStages`，同样在离线 startlevel 和实机 startup 命令都加 `-PreparationStages`。这里只取 `handoff / interleave`、`D1 / DX2`、默认 100/50 ms、无其他阶段开关。只细分主播放路径；按 §13.17 的定义分别回读每臂，勿把额外观测组混入无细分计时。
- 对短停后到准备入口之间的等待，另建 `-StartupExperiment -PreparationStages -UiStages`，离线和正式命令均传 `-PreparationStages -UiStages`；此处仅限 `retention` 的 D1 / DX2 对照，见 §13.20 对 Dispatcher 排队的定义。按相同等待分组，禁止以完成时刻差反推借出行为。

以下命令是**静默回读**。`$d`、`$x` 各为三个同场景独立报告路径，按配对号对应；`$r`、`$h` 为 DX2 的 retention 和 handoff。不要对缺少 150 标记的历史报告套用新断言。

```powershell
./eng/Testing/Test-PlaybackStoppedOutput.ps1 -Report ($d + $x)
# 只对新版本稳定端点的 handoff / interleave 配对执行：
./eng/Testing/Test-PlaybackStoppedOutput.ps1 -CheckPitchHandoff -Report ($d + $x)
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $d -After $x -Measure Submit,DeviceMs,Stop -IncludePitch
./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Device DX2 -Main $first -Cancel $second
./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Device DX2 -Main $third -Handoff $fourth
```

在 §11.4 的反例命令上另加 `-Lease $slow -BoundStop $stop -OutputOwner $owner -Retention $r -Handoff $h -Interleave $i`（`$i` 为 DX2 的 interleave）。检查缺失释放、计时越界、错 Worker、错代、接管错类型和 P1 越权等损坏副本。不保存端点明文、音色或音频。可用 [DX2 归档](Baselines/Playback-DX2)中的压缩报告复核，例如 `shd7～9` 对 `shx7～9`；`jh` 和 `ji` 按臂分别交给 `Read-PlaybackPreparationStages.ps1 -Reports`。

**从仓库根目录离线复核 DX2**（PowerShell 7.2+，不启动主程序、窗口或音频）。下面选取已归档的两份停流和三份交接样本，复查两对实际同时运行的记录、拒绝损坏副本，最后重算扬声器交接组。§11.4 四份既有输入继续作为历史正例。最后一条命令输出独立配对的原始数值和统计。

```powershell
$ErrorActionPreference='Stop'
$b='eng/Testing/Baselines/Playback-DX2'
$old='eng/Testing/Baselines/Playback-VId0'
./eng/Testing/Export-PlaybackBaseline.ps1 -Check $b
./eng/Testing/Test-PlaybackStoppedOutput.ps1 -Report "$b/widle.json.gz","$b/wretain.json.gz"
./eng/Testing/Test-PlaybackStoppedOutput.ps1 -CheckPitchHandoff -Report "$b/shd7.json.gz","$b/shx7.json.gz","$b/jix10.json.gz"
./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Device DX2 -Main "$b/duoha.json.gz" -Handoff "$b/duohb.json.gz"
./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Device DX2 -Main "$b/duoca.json.gz" -Cancel "$b/duocb.json.gz"
./eng/Testing/Test-PlaybackStartupComparison.ps1 -Quick "$old/fq.json.gz" -Gesture "$old/fgesture.json.gz" `
    -Pitch "$old/fp1.json.gz" -Cancel "$old/fcan.json.gz" -Lease "$b/wlease.json.gz" -BoundStop "$b/boundz.json.gz" `
    -OutputOwner "$b/ownerz.json.gz" -Retention "$b/wretain.json.gz" -Handoff "$b/shx7.json.gz" -Interleave "$b/jix10.json.gz"
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before (7..9 | ForEach-Object { "$b/shd$_.json.gz" }) -After (7..9 | ForEach-Object { "$b/shx$_.json.gz" }) -Measure Submit,DeviceMs,Stop -IncludePitch
```

`wlease / wretain / widle` 是更新收集方式后的专项再验：从空闲前连续取到命令收尾，按请求序号切分，校验释放可横跨两段，但记录不可缺失。交错试听用例的 `control` 与 `end` 均要有独立的 3,500 ms 等待；不接受靠改名或改短两份时长通过。早期、最终、额外分段和副本反证的用途见[分组报告](../../misc/Midora-Editing-and-Playback-2026-12-21/31-DX2-Stopped-Output.md)。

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


<a id="verified-blocks"></a>

## 13. VI-e：复用已验证 PCM 块（M0 / M2）

[需求、实现与验证记录](../../misc/Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md) · [读桥回归](../../src/midora-audio/Midora.Audio.Bass.Tests/VerifiedPackReadTests.cs) · [原生混音与旁路](../../src/midora-audio/Midora.Audio.Bass.Tests/BassMidiRendererIntegrationTests.VerifiedPack.cs)。

### 13.1 版本与执行（构建及离线 S，真实输出 A）

1. 按 §1 分别冻结改前和候选普通 Release 配对为 `$before`、`$after`。两侧都必须包含 VI-d 的滚动读者、协议 5 和相同探针入口。不要对普通版加入实验标记。正在开发时只在确认差异后传 `-AllowProductChanges`。**在同一候选输入上**额外构建 `-BlockExperiment`，记录打印的独立 subject 路径为 `$counted`，不得混用其 Worker 或替代普通版。实验脚本的源码锚点不匹配会明确失败。
2. 先执行静默门；任何真实输出都要有当前任务明确许可并先复核 §11.1 电平，实窗另行许可。下列示例不包括实窗。保持默认真实端点、48 kHz、50 / 100 ms 请求与预渲染、500 voices、Limiter 开、−90 dB、同一合成测试样本。测量期间不要并发编译或另播同组任务。每条命令保存输出的 Result 路径；任何异常先查明，禁止摘除坏轮或把强制缺帧算成成功。

```powershell
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
# S。编译和常规静默测试见 README。原生混音需 §12.12 的 BASS 及测试音色环境。
foreach ($subject in $before,$after) {
    & $run -Subject $subject -Suite startlevel
    & $run -Subject $subject -ProbeReference $before -Suite cache -Repeat 3
}
# A。保留两侧的 overhead 校准。可将实验放在任意两次普通采集之间。
foreach ($subject in $before,$after) {
    & $run -Subject $subject -ProbeReference $before -Suite overhead -Repeat 3 -AllowRealtimeAudio
}
foreach ($i in 0..2) {
    $order = @($before,$after)
    if ($i -eq 1) { [array]::Reverse($order) }
    foreach ($subject in $order) {
        & $run -Subject $subject -ProbeReference $before -Suite matrix -First $i -AllowRealtimeAudio
    }
}
& $run -Subject $counted -Suite block -Repeat 3 -AllowRealtimeAudio
```

- `cache` 是保留历史条件的切片对照：读者适配器每次释放临时槽，是否手工保留整块由原来的基准代码控制。它不是产品的命中率或播放耗时。
- 主判据取 **普通版** M0，三轮顺序 A0 B0 B1 A1 A2 B2。CPU 按每个任务首尾的 Worker 累计 CPU ms 除以自身观察秒数，包含准备和停止；主进程与两端合计另列。文件 API 读取含非 PCM，不等于物理磁盘 I/O。复查第二组时按 §12.4 互换先后，起始轮次 3～5，比较器再加 `-Counterbalance`，不要把两组混为一轮。
- 独立 `readblocks-2` 版本只在临时生成的 Worker 改变读取策略并观测。每轮 1,600 / 16,000 NoteOn/s × 16 / 400 活跃轨，每组同一进程冷填 C，再 H/X/Y/K。H、K 每片重新读验到单一 scratch；X、Y 走实际读桥。不是在普通版切换开关。M2 的 `blocks` 计实际完成校验的完整 Pack 记录，`requests` 计拆到记录内的片段（含复用），不是系统调用数。旧 `readblocks-1` 报告仍可按原规则单读，不能充当当前证据。
- `BlockTrace` 行以同次播放顺序关联，23 列依次为：组内序号（1～5）、复用开关、QPC 频率、Worker 接受 / 首次开始读 / 启动设备前 / 最后完成读的 QPC、启动前已完成的记录数与载荷字节、启动前 / 全任务实际读验累计 QPC ticks、槽数、峰值借用、结束占用、整块直达、切片复用、旧读 / 回退次数、不同 entry 数、完整命中 0～53 的 entry 数、合成帧数、读 / 写等待次数、读者释放统计份数。按读验完成时刻分段，跨越启动点的读取计入后段。该计数在独立线程，累计读取时间不是启动延迟或首个有效帧的交付时间。
- C 无命中，H/X/Y/K 无事件查询、合成、写入，每路都必须覆盖 32 B PCM 头、52 × 131,072 B、尾 96,256 B。X、Y 各为 864 条、110,592,512 B，另加每条记录 96 B 的真实 Pack 头。记录数不能只看开始播放以后的部分。对照关闭与并发清理后无占用、不串代。

### 13.2 使用归档复核（S）

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Export-PlaybackBaseline.ps1 -Check $root
$a = @(0..2 | ForEach-Object { "$root/em0$_.json.gz" })
$b = @(0..2 | ForEach-Object { "$root/em3$_.json.gz" })
$r = ./eng/Testing/Compare-PlaybackRolling.ps1 -Baseline $a -Candidate $b -BlockReport "$root/eb.json.gz" -FailOnRegression | ConvertFrom-Json -AsHashtable
$r.Metrics[$r.Target].WorkerMS
$r.Blocks['16000/400']
$r.Review
./eng/Testing/Test-PlaybackBlockRead.ps1 -Archive $root
# 复核额外六次进程采集后运行。两组三轮分别检验，禁止合并后抵消异常。
$t = ./eng/Testing/Read-PlaybackBlockPairs.ps1 -Archive $root -AsData
$t.Passes
$t.Checks | Where-Object Both
# 复核读桥、松键和首次补环三项合并后的普通版，两组各自过门；不借用前一版的停止复查臂。
$z = ./eng/Testing/Read-PlaybackBlockPairs.ps1 -Archive $root -Cumulative -IncludeStopReview -AsData
$z.Passes
$z.Checks | Where-Object Both
$z.StopReview | Select-Object Diagnostic,Review
# 分别保留两组三轮原阈值。Pairs 只用于诊断：同布局同次序 0↔3、1↔4、2↔5 各版之差的绝对值中位；
# Delta 为六对候选减参考的中位，ReferenceFirst / CandidateFirst 分别取各自三次差值中位。
$z.Checks | Where-Object Both | ForEach-Object { [pscustomobject](@{Case=$_.Case;Metric=$_.Metric} + $_.Pairs) }
```

- 回读 M0 旧、新各三份与 M2 一份（含三轮）。同一轮的两侧比较必须保留来源、样本、频率、设备和测量客户端；M2 候选须与 M0 候选同一产品输入、SDK 及原生三库，但计数 Worker 不能冒充普通版。归档中不含本机素材、私人路径或录音。
- 两个独立门：高密度 400 轨全热 Worker CPU 三轮中位新/旧 ≤0.30，完整读取次数的 `(median(X)+median(Y))/(median(H)+median(K))` ≤0.10。需要逐项复核 Review，不把少量接近零的毫秒读数直接解释为性能退化。无 `-BlockReport` 仍走 §12 的 VI-d 冷播判据。

<a id="block-review"></a>

### 13.3 专项复查结束时间（重采 A，回读 S）

本次两组都需要复核的布局：1,600 事件密度（NoteOn/s）补空轨至 400、16,000 NoteOn/s × 100 实轨。保留每组冷播和热播。仍须按 §13.1 单独完成实机授权与电平检查，先后顺序与对应两组 M0 一致。只在隔离测试程序里缩小循环范围，**不改变产品**。和 VI-d 的 `-MatrixReview` 不同。以交错顺序在整矩阵之后复测，再发起任何后续压力测试。

```powershell
# A。先完成 §13.1、§13.2 全部六对 M0。每份命名 ebr<版><轮>，0 改前，3 改后。
foreach ($i in 0..5) {
    $order=@($before,$after)
    if ($i % 2) { [array]::Reverse($order) }
    foreach ($subject in $order) {
        & $run -Subject $subject -ProbeReference $before -Suite matrix -First $i -BlockReview -AllowRealtimeAudio
    }
}
# S。回读前须按 §5 的归档规则分开保留新旧结果和专项报告。
$t = ./eng/Testing/Read-PlaybackBlockPairs.ps1 -Archive $root -IncludeStopReview -AsData
$t.Repeated
$t.StopReview | ForEach-Object { $_.Metrics['16000-100-active-full-H'].CompletionToReturnMs }
```

- 单组可用 `Compare-PlaybackRolling.ps1 -BlockReview`；第二组加 `-Counterbalance`，不用 `-BlockReport`、`-FailOnRegression`，不产生 TargetMet 字段。按 §12 中的独立观察时钟核对最后一次调用、回执与返回差值、ReadyToStopMs 和最慢样本；时间分布与 CPU 分列。不可替代正常 M0/M2。
- `Test-PlaybackBlockRead.ps1` 的正反例回归需要完整第一组和专项第一组。仅在自建临时目录改坏副本，原始报告不变。

<a id="block-realwindow"></a>

### 13.4 单独复查四种轨道布局的实窗起播和解除编辑锁（重新采集 W+A，回读 S）

保留 §11 的启动见证和 §12.7 的桌面停止通知。两套采集均用相同的 **−90 dB 标准合成输入**，不加入 Supply、设备变种、外部库、额外窗口、输入注入或新的轮询任务。先按 §11.1 核对同一构建电平。启动见证版不能代替 §13.2 的普通产品，解锁见证也不能代替不带该诊断的启动时间。以下命令只在拿到**当前实窗及实时音频两项许可**时执行，分别保存每份结果。

```powershell
# $q0/$q3：-StartupExperiment 的改前、候选 subject。护栏与 §11.1 相同。
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
foreach ($diagnose in $false,$true) {
    foreach ($i in 0..5) {
        $order = @($q0,$q3)
        if ($i % 2) { [array]::Reverse($order) }
        foreach ($subject in $order) {
            & $run -Subject $subject -ProbeReference $q0 -Suite startup -StartupCase cross -First $i `
                -StartupWork:$diagnose -StartupRelease:$diagnose -AllowWindow -AllowRealtimeAudio
        }
    }
}
```

- 两套分别归档为 `xcross<版><轮>`（无工作量诊断）、`uxcross<版><轮>`（含解锁时刻），每套 12 进程 × 8 次完整播放。只在 `cross` 同时要求两个桌面开关，旧的仅工作量、混入 Supply 或错误参数仍拒绝。每个进程的四份工程按布局成对，先冷后热，共 8 条。0/2/4 顺序为低 16、高 400、低 400、高 16；1/3/5 相反。每个布局 18 秒、16 Channel，所有 16 路都要验证，不能把空轨、首启与后一项拼在一起。
- 仍采用 §12.7 的时钟，`ToReadyMs` 是从 Worker 记录终态（t53）到探针发现，不等于用户必须等待的时间；`ToReleaseMs` 是到实际解锁通知，`ReleasePollMs` 是之后的观察差。先对照原值与最慢样本再看中位；`Test-PlaybackStartupComparison.ps1` 可另传 `-ReleaseProbe "$root/uxcross30.json.gz"` 验证缺时钟、错布局、错命中数等反例。

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
foreach ($first in 0,1) {
    $rounds = @($first,($first+2),($first+4))
    foreach ($tag in 'xcross','uxcross') {
        $a = @($rounds | ForEach-Object { "$root/${tag}0$_.json.gz" })
        $b = @($rounds | ForEach-Object { "$root/${tag}3$_.json.gz" })
        $m = @('Submit','PlanToStageMs','PrefixMs','DeviceMs','FirstProducerMs','WorkerReadMiB','WorkerCpuRate','TotalCpuRate','ToReadyMs')
        if ($tag -eq 'uxcross') { $m += 'ToRetireMs','RetireMs','ToReleaseMs','ReleasePollMs' }
        $rows = ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $a -After $b -Measure $m -AsData
        $rows | Where-Object Test -eq 'cross/400/1600/hot' | Select-Object Test,Metric,Before,After
    }
}
```

**固定布局，只交换改前 / 候选先后。** 如果反向布局的停播或输入异常，额外跑 7、9、11；每次都旧版先、候选后，始终启用同一组解锁见证。即上面采集脚本将 `$diagnose` 固定为 `$true`，轮次改为 `7,9,11`，删除随奇数翻转版本顺序的那一行。回放脚本令 `$first = 7`、`$tag = 'uxcross'`。此组不归入普通版，也不混算原来 1/3/5 的中位数。

- `PlanToStageMs` 只对主播放取同一请求标记的 t21 − t14：从计划准备好至缓存准备开始，包括发起、交接和排队，不是读盘耗时。t21～22 用 `CacheStageMs`；设备准备另看 `DeviceMs`。等待可能发生在不同线程，不能把相邻阶段的中位数相加来解释整段中位数。
- 核对反序条件时必须同时记录首项、非首项、冷填和整段热播。以 `Test`、`Rounds` 和单次 `Raw` 对齐；实际解锁与探针观察时间分别判读。首个窗口的设备启动波动、UI 等待、已热的 PCM 读取和收尾不是一个阶段。

<a id="block-more"></a>

### 13.5 短播、切换与硬件扩展的独立样本

[VI-e 留档](Baselines/Playback-VIe/index.json)。**下列回读均离线**。启动报告沿用 §11 的校验、同一设备与 D1。版本 0 是 VI-d 完成后的参考，不是 VI-0 初版；版本 3 是 VI-e 候选。Window 证据均来自含时钟的隔离程序，时长不能替代无插桩版本。缺项、未交付、故障、取消不能算作 0 ms。

| 组 | 命名与回读方式 |
|---|---|
| x | `x<标签>0`、`x<标签>3`，每侧 3 独立进程。标签默认同 `-StartupCase`。mini 为 quick 的 `-MinimalStartup`；ui 为 ui-pitch；qmin、qmax、qs 分别是 quick 的 20/5 ms、2,000/200 ms 和授权大音色库。 |
| y | 同一条件交换版本先后，另取第 3～5 轮。与第 0～2 轮分开报告。不要用相邻但轮号不同的输入凑成一对。 |
| v | 复核短命令的独立进程。seek、edit、fresh 各 6 对，轮号 6～11，每次只跑 1 轮；偶数轮 seek、fresh 先 0，edit 先 3，奇数轮反之。使用同配对、同探针配置，不引入额外 CPU 观察线程。 |
| xlng | 普通 600 s 全程冷播＋原位热 2 s 手停。0、1、2 轮各一对。xlongclock 独立加长时钟采集，不并入此组。 |

回放短命令。先按轮次核对原值，再比较不同顺序；`$t` 保留每个操作的 `Before/After/Delta.Raw`、中位、最坏与不可用轮次。注意 `Measure` 不能用于混合未启用的仪器，例如普通探针没有 `-StartupRelease` 对应的字段。

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
$m = 'Submit','InputMs','PlanToStageMs','CacheStageMs','WorkerReadMiB','WorkerCpuRate',
     'WorkerCpuMs','FirstWorkerCpuMs','RemainingWorkerCpuMs','DesktopCpuMs','TotalCpuMs','Stop','ToReadyMs'
foreach ($tag in 'seek','edit','fresh') {
    foreach ($p in 'x','y','v') {
        $a = @("$root/$p${tag}0.json.gz")
        $b = @("$root/$p${tag}3.json.gz")
        if ($p -eq 'v') {
            $a = @(6..11 | ForEach-Object { "$root/v${tag}0$_.json.gz" })
            $b = @(6..11 | ForEach-Object { "$root/v${tag}3$_.json.gz" })
        }
        $t = ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $a -After $b -Measure $m -AsData
        $t | Where-Object Metric -in 'Submit','WorkerCpuMs' | Select-Object Test,Metric,Rounds,Before,After,Delta
    }
}
```

- 主播放 `WorkerCpuMs` 是本次动作内的 Worker 进程 CPU，`DesktopCpuMs` 含主端和测量代码。首次观察到 Playing / Buffering 后读取进程快照；`FirstWorkerCpuMs` 是到该快照为止，`RemainingWorkerCpuMs` 是在**同轮**用总数减去快照。前者不等于设备首次接到数据，后者也不只包括合成。用同一进程各命令的 CPU 毫秒求和，再跨轮取中位。不要把 ms/s、各自中位数或重叠时间段相加。
- 进程时间来自 [ProcessSnapshot](../PlaybackProbe/ProcessSnapshot.cs)，在本机能看到约 15.625 ms 的读数粒度。校验要求可用的非负数、有效的正观察时长，两个进程的阶段快照都不能超出本次总量。命令缺证据时须查到原记录，不能用另一轮的分段数据补全。 同时校验两个进程的读取、写入字节数和操作次数、桌面托管累计分配的整数、非负和阶段顺序。可用 `-Measure FirstWorkerReadMiB,RemainingWorkerReadMiB,WorkerReadMiB` 取同一次动作首次观察到 Playing / Buffering 后立即取样的 Worker 累计 API 读量、此后至操作结束差量及全量；两段每轮相加等于同轮全量（输出分别四舍五入）。不是设备 Start 时刻或专属 PCM 读数，勿将两个中位数相加。

### 13.6 复核极端缓冲的实际解锁与观察延迟

仅实窗和实时音频都获当次授权时，使用 §13.4 同一组见证版和相同的探针引用。按轮号 6～11 各跑一对，偶数轮先旧后新、奇数轮反过来；另做相反顺序、不传 `-StartupWork -StartupRelease` 的对照。两套对照单独分析。

```powershell
# W+A，举例：旧版第 6 轮。其余轮、候选显式替换 Subject 和 First。
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $q0 -ProbeReference $q0 -Suite startup `
    -StartupCase quick -First 6 -Ahead 2000 -Request 200 -StartupWork -StartupRelease `
    -AllowWindow -AllowRealtimeAudio

# S，已归档的原始结果，不启动设备
$root = './eng/Testing/Baselines/Playback-VIe'
foreach ($tag in 'uqmax','vqmax') {
    $m = @('Submit','ToReadyMs','WorkerCpuRate','PlanToStageMs','CacheStageMs','WorkerReadMiB')
    if ($tag -eq 'uqmax') { $m += 'ToRetireMs','RetireMs','ToReleaseMs','ReleasePollMs' }
    ./eng/Testing/Read-PlaybackStartupPairs.ps1 `
        -Before @(6..11 | ForEach-Object { "$root/${tag}0$_.json.gz" }) `
        -After  @(6..11 | ForEach-Object { "$root/${tag}3$_.json.gz" }) -Measure $m
}
```

- `uqmax` 的 `desktop-release-max-1` 只允许合成 16 轨、1,600 音符/秒、4 s、quick、全范围、2,000/200 ms、标准顺序、全冷→全热，两项开关缺一不可。这个例外不把其他 `desktop-release-1` 或普通 quick 改为最大缓冲。对照 `vqmax` 使用正常采集；不要直接用 `uqmax` 的主窗总延时代替它。
- t53 到 Stopping 是有符号值（通知次序可能相反）。以 `ToReleaseMs` 复核主窗何时真正恢复编辑，再核对 `ReleasePollMs`，不要误将采集间隔算到应用里。损坏验证可将 §11 的 `Test-PlaybackStartupComparison.ps1` 命令中的 `-ReleaseProbe` 换为 `"$root/uqmax36.json.gz"`。

追加 12～29 轮（仅 `uqmax`，12～17 和 24～29 对调先跑版本），合计 24 对；将上例两处范围都改为 `6..29`，只跑 `uqmax`。输出在 ≥20 对时附 p95，≥100 对才列 p99。可再选 `CopyToReleaseMs`（t40 首次复制→解锁）和 `CommandToReleaseMs`（t2 命令→解锁），**均含实际播放，不是终态后的等待**；使用同样长度与停止条件配对。两者和 `ToReleaseMs` 对照，识别终态发生相位的变化。 `CopyToTerminalMs`（t40→t53，含播放）用于分离播放区间，`TerminalAndRetireToReleaseMs` 从 t53 和主窗开始退役两者较晚的一刻计至解锁，用于区分退役开始的早晚和两个条件都具备后的余量。后者需记录主窗两个时点。

### 13.7 试听、换键和取消的单独复核（S）

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
foreach ($tag in 'ui','pitch','handoff','auditions','gestures','settings') {
    $sets = 'x','y'
    if ($tag -in 'ui','auditions','gestures') { $sets += 'v' }
    foreach ($p in $sets) {
        $a = @("$root/$p${tag}0.json.gz")
        $b = @("$root/$p${tag}3.json.gz")
        if ($p -eq 'v') {
            $a = @(6..11 | ForEach-Object { "$root/v${tag}0$_.json.gz" })
            $b = @(6..11 | ForEach-Object { "$root/v${tag}3$_.json.gz" })
        }
        $pitch = $tag -in 'ui','pitch','handoff'
        $m = 'Submit','InputMs','FirstProducerMs','InputToGateMs','InputToDeliveryMs','TotalCpuMs','WorkerCpuMs'
        $data = ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $a -After $b -Measure $m -IncludePitch:$pitch -AsData
        $data | Where-Object Metric -in 'Delivered','CopyMs','Submit','InputToDeliveryMs' |
            Select-Object Test,Metric,N,Rounds,Unavailable,Before,After,Delta
    }
}
```

- `-IncludePitch` 额外读取纯音高（P1），按操作序号区分连续同键。与正式试听（t40）分开。准备 `ReadyMs` 为按下→t61，`CopyMs` 为按下→t62，`EndMs` 为松手→t63。若刻意短按一侧没有复制，配对的 `CopyMs` 在 `Unavailable` 列出轮号；**看同一行程 `Delivered` 的两侧 Raw（0 / 1）**，不能把缺测当成零毫秒，也不能把两边均已交付的子集当作全部按键。未启用此开关仍只输出主播放与正式试听。纯音高不是正式预览。
- `vui`、`vgestures` 偶数轮先新、奇数先旧，`vauditions` 相反，每进程一轮。相应 `-StartupCase` 为 `ui-pitch`、`gestures`、`auditions`。手势/设置中的取消和换键用 `Compare-PlaybackStartup.ps1` 逐次核对，不以最后一次成功接回主播放来代表之前的操作。

### 13.8 取消、跨实例、长曲及恢复

- `x/y` 的 `main`、`fault`、`cancel`、`barrier`、`lead`、`silent` 都跑 0～2 和换序的 3～5 轮。分开记录首帧、实际停止及后续任务。故障和取消没有首帧，使用原始 `interruption` 行核对，不能拿下次成功的 t40 往前补。另开 §11 的专用 StartupSlots 构建，做 3 轮 `slots`。探针刻意延迟首个热读槽，并验证解除阻塞和重试均只播前 2 s 后手停，检验退出和再播，不向用户实际缓存注入错误。这里的阻塞与 Pack 验证槽溢出是不同路径。
- 双实例须同时取得实窗与真实音频许可，并在本机离线核对电平。A、B 分开启动匹配的启动计时版；均为 `-Suite startup -First 0 -Repeat 1 -AllowWindow -AllowRealtimeAudio`，A 加 `-StartupCase main`，B 加 `-StartupCase cancel`。两条命令约隔 6.5 s，另外再隔约 25 s 重做一组，**最终以 QPC 覆盖检查为准**。脚本必须能找到覆盖 B 从取消到重试结束的 A 的完整播放，且是期望的冷或热，不能以并存两个 PID 代替。
- `long` 每轮 600 s 实播至自然结束，再从同一起点热播 2 s 后提前停止。每轮每版重新启动进程，`-First` 依次 0、1、2；第 1 轮调换先后。另做 `long-clock` 各一次，不并入普通样本，不用单次最大间隔推断百分位。额外时钟的意义见 §11。第一次普通版保留前 256 例。按 §12.6 加跑诊断 `wclongclock3`、`wclongclock0`（新→旧）各一次，`-StartupCase long-clock -StartupWork -First 6 -Repeat 1`，其余与本节条件相同。独立保存每个最大值的 QPC，核对 Input 间累计 GC 暂停差。`Compare-PlaybackStartup.ps1 -Baseline "$root/wclongclock0.json.gz" -Candidate "$root/wclongclock3.json.gz"`。

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
foreach ($suffix in '','hot') {
    ./eng/Testing/Test-PlaybackStartupOverlap.ps1 -Main "$root/eumain$suffix.json.gz" -Cancel "$root/eucancel$suffix.json.gz"
}
$a = @(0..2 | ForEach-Object { "$root/xlng0$_.json.gz" })
$b = @(0..2 | ForEach-Object { "$root/xlng3$_.json.gz" })
./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $a -After $b -Measure Submit,OpenToSubmitMs,CacheStageMs,FirstProducerMs,WorkerCpuRate,WorkerReadMiB,TotalCpuRate,ToReadyMs,Stop
foreach ($name in 'xslots3','xlongclock0','xlongclock3') {
    ./eng/Testing/Compare-PlaybackStartup.ps1 -Candidate "$root/$name.json.gz"
}
```

### 13.9 实窗多组复核、复测安排与缺样检查（回读 S）

[Read-PlaybackHotStartup.ps1](Read-PlaybackHotStartup.ps1) 是本轮**配对组**的执行清单和入口，不打开程序或设备。沿用 [Compare-PlaybackStartup](Compare-PlaybackStartup.ps1) 的逐次交付、进程计数、故障与重试核对，[Read-PlaybackStartupPairs](Read-PlaybackStartupPairs.ps1) 的同一行程独立进程测量。另核对跨组探针与程序身份、各轮序号、前后文件起止时间、重复的 PID + 启动时钟、设备设置及样本条件。先跑完整归档的 `-Check`；单独指定 `-Group` 只能验证所选范围。不是签名校验。未配对的专项（两实例重叠、首槽、附加时钟）用 §13.8。

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Test-PlaybackHotStartup.ps1 -Archive $root
# 仅回读常用布局。去掉 -Group 可回读全套，含额外的历史比较。
$t = ./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $root -AsData `
    -Group xquick,xcross-even,xcross-odd,xlng `
    -Measure Submit,InputMs,WorkerReadMiB,FirstWorkerReadMiB,RemainingWorkerReadMiB,WorkerCpuRate,TotalCpuRate,Stop
$t | Select-Object Group,Test,Metric,N,@{n='Old';e={$_.Before.Median}},@{n='New';e={$_.After.Median}}
```

- 组名和报告名：`x` 常规，`y` 重新取样、交换前版与候选先后，`v` 独立进程换序复核，`u` 主窗解锁诊断。组名后接 0（旧）或 3（新）。一次运行三个进程的组不加轮号，每个进程独立执行；单进程组再加 `-First` 整数。例：`xquick0` 对 `xquick3`；`vseek06` 对 `vseek36`。四布局的报告文件名不含 `-even/-odd/-repeat`。读数脚本的 `Register` 指明每组的每一对谁先跑；全组照此顺序，**不同轮号、不同探针的时间不可混合**。
- 除已列的复查，`vseek/vfresh/vquota/vlead/vbarrier/vcancel/vsilent/vfault` 逐场景做第 6～11 轮，偶数轮前版先跑，奇数轮候选先跑。`vedit` 反过来。都用原始 `-StartupCase`，不传 `-StartupWork`。对有主任务的行，`FirstWorkerReadMiB` 截至主窗第一次观察到 Playing/Buffering，`RemainingWorkerReadMiB` 为后续，按同一进程原始字节相减，不是磁盘设备计数，也不是 §13.2 的 PCM 精确预读边界。
- 另做 `d0x`：用冻结的 d0 启动见证版替代旧版，先在该版单独通过 `startlevel`，新旧均以与 x 组相同的 VI-d 启动版作 `-ProbeReference`。按 §13.4 重做六轮四布局；另按 mini、quick、seek、edit、quota、combined、handoff、ui、preview、gestures 的顺序每项一对，各 0～2 轮，首项旧版先、次项新版先，以此交替。不能把 d0→e 的变化全归给 e。

**前段、后 4 s 与终点。** 四布局配对自动加入 `Publish2To6Ms`（2 s 事件前缀发布到 6 s 的间隔）、`Publish6AfterCopyMs`（6 s 水位发布相对 t40）、`PublishEndAfterCopyMs`（终点发布相对 t40）。追加 `CopyToTerminalMs` 查看 t53 确认，不是末次发布。先发后复制返回负数。仅完整 cross 固定样本使用；前段最多记录至第 400,000 帧，另有终点。48 kHz 可核对两个前缀水位和期望事件数。更高采样率落在记录范围外的水位缺测，不冒充 0 或据终点插值。热播需所有查询窗都已抑制、总数和终点正确。反例脚本用 `xquick` 和 `xcross-even`，只改临时副本。

### 13.10 短命令的同版波动（重采 W+A，回读 S）

`jbarrier`、`jcancel`、`jsilent`。按 §13.4 准备、各自离线核准电平后，仍用同一参考和相同的 D1 见证版。按场景依次执行，每个场景 12～19 轮，**每次一个独立进程**。原 `-StartupCase` 去掉 j，`-First` 指定轮次、`-Repeat 1`，两项交互许可与 §13.4 相同。每轮按顺序各跑 4 次：

- 偶数轮：a0、a3、b3、b0。
- 奇数轮：a3、a0、b0、b3。
- a、b 各自是新旧对照，另比较同轮同一构建的 a 与 b，不把两次测量当成两个独立的版本。用相同轮号、相同程序身份、不同 PID + QPC 的两个样本估计短时间内的同版波动。不能将其当作置信区间或从跨版中位差简单扣减。

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
foreach ($tag in 'barrier','cancel','silent') {
    $g = "j${tag}a","j${tag}b"
    $r = ./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $root -Group $g -AsData
    foreach ($v in 0,3) {
        $a = @(12..19 | ForEach-Object { "$root/j${tag}a$v$_.json.gz" })
        $b = @(12..19 | ForEach-Object { "$root/j${tag}b$v$_.json.gz" })
        ./eng/Testing/Read-PlaybackStartupPairs.ps1 -Before $a -After $b -Measure Submit,InputMs,WorkerCpuMs,RemainingWorkerCpuMs,TotalCpuMs,NextPublishMs,Stop
    }
}
```

### 13.11 轮询、输入与 WPF 重绘（重采 W+A，回读 S）

沿用 §13.4 的四份 18 s 工程和电平检查，改为 `-StartupCase clock -StartupWork`，**不**传 `-StartupRelease`，其余保持 D1、A、默认缓冲、独立进程。6～11 轮各一对，参考和候选首发交替，偶数轮旧版先跑。每一轮只传一个 `-First` 和 `-Repeat 1`。`wcclock` + 版本（0/3）+ 轮号。五路时钟计数和最大值见 §12.6。两版都用同一个工作量探针；独立时钟在观察到播放后启动，不能反推首帧前的间隔。

```powershell
$root = './eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $root -Group wcclock-even,wcclock-odd `
    -Measure Submit,InputMs,PollMaxMs,FrameMaxMs,QueueMaxMs,WakeMaxMs,TimerMaxMs,DispatchMaxMs,PauseMs,WorkerCpuRate,TotalCpuRate,ToReadyMs,WorkerReadMiB,PreJit,PostJit,PostUiJit,PostPause
```

另可只读每个观察窗口的五路峰值，不必在多次采集之间手动匹配序号。仍先通过同组同源、独立进程和完整起停校验，不会因切换输出形式跳过比较。仅限上述带工作量计数的两组：

```powershell
$clocks = @(./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $root -ClockDetail -AsData)
if ($clocks.Count -ne 96) { throw 'Expected 2 builds x 6 rounds x 8 commands.' }
$clocks | Where-Object Test -eq '16/1600/hot' | ForEach-Object {
    $command = $_
    $_.Peaks | Select-Object @{n='Round';e={$command.Round}}, @{n='Arm';e={$command.Arm}},
        Source,TotalOver50,Milliseconds,StartFromFirstMs,EndFromRetiredMs,InputPauseMs
}
```

`Arm=0` 是 VI-d 对照；`3` 为本阶段。每个命令的 PollMaxMs 是探针轮询最大间隔，不是某次重绘时长。`Peaks` 五项互相独立：WPF Rendering、独立线程投递至 Input、该线程的唤醒间隔、17 ms 延时至线程池续体、续体返回 Dispatcher。TotalOver50 是该通道全部超过 50 ms 的次数，不是只数最多保留 256 条的慢样本明细。峰值间隔起点相对 t40，终点相对 t53（正值表示晚于 Worker 收尾标记）。InputPauseMs 只对 Input 峰值给出首尾 GC 总暂停计数之差；这不是该延迟的原因分类。

### 13.12 镜像时钟与拒绝组（重采 W+A、回读 S）

- 沿用 §13.11；第 12～17 轮每轮四个独立进程。偶数轮顺序 `jclocka0 / jclocka3 / jclockb3 / jclockb0`，奇数轮交换 0、3；每个文件名再追加轮号。版次随轮换序、工程顺序随轮反转。`-ClockDetail` 不指定组仍只读 §13.11 的 96 条，镜像单独读。将每个布局同轮的 b−a（同版）和按先后互换的两次 3−0（跨版）分开；不能合并成 12 对独立环境。工作量见证探针与普通计时分开。
- 回读遇到真实欠载时仍拒绝计时。VI-e 的 `Playback-VIe-Rejected` 另存一次 VI-d 冷播欠载，保存成功恢复和播放到末帧的事实；不能混在通过样本里。导出到新目录使用 `Export-PlaybackStartupRejections.ps1 -Destination <新目录> -Reports @{'rejected-clock-before-10'='<原始运行目录>'}`，需匹配冷播的失败记录、同一 Worker 的回调短读、之前已可见的事件范围、最终计数和退休位置。不是任意失败都当作这一反例。

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
$rows = @(./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $base -Group jclocka,jclockb -ClockDetail -AsData)
if ($rows.Count -ne 192) { throw 'Expected 6 rounds x 4 arms x 8 commands.' }
./eng/Testing/Export-PlaybackStartupRejections.ps1 -Check "$base-Rejected"
./eng/Testing/Test-PlaybackHotStartup.ps1 -Archive $base -UnderrunArchive "$base-Rejected"
```

### 13.13 VI-e 试听停止重入｜仅正确性

原始拒绝包在 `Playback-VIe-Handoff-Rejected`。它来自关闭 PCM 缓存的事件乐器按键测试，不能从原日志判定停止来源。仅支持保留同一失效见证的未完成序列，取其第一个未完成轮，不把之前完成轮计为成功，也不要求重新出现偶发错误。

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Export-PlaybackStartupRejections.ps1 -Check "$base-Handoff-Rejected"
./eng/Testing/Test-PlaybackHotStartup.ps1 -Archive $base -UnderrunArchive "$base-Rejected" -HandoffArchive "$base-Handoff-Rejected" -ForcedHandoff "$base/holdstop.json.gz"
```

- 受控复现只在隔离副本打点。与普通见证版使用相同合成样本及按键计划；**不**使用 `-ProbeReference`，不进计时配对，不能和预加载实验合用。仅当本轮显式获准实窗和实时音频，且通过离线信号保护后才执行最后一条。固定节奏输入不等同于实测按住墙钟时长。下例需工作树干净，主动检查产品变更后才可显式指定 `-AllowProductChanges`。

```powershell
$p = ./eng/Testing/New-PlaybackBaseline.ps1 -StartupExperiment -HeldHandoff
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $p -Suite startlevel -HeldHandoff
# 先用 Export-PlaybackBaseline.ps1 -Inspect <上一步 results.json> 检查完整性与电平。
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $p -Suite startup -StartupCase preview -HeldHandoff -Repeat 3 -AllowWindow -AllowRealtimeAudio
```

- 在主程序向真实 Worker 成功入队后、调用确认等待前，从当前 STA 直接进入本窗口的失焦处理。t91 记录这次手势冻结值，t92 记录当场状态与可编辑标志；主程序不得在 t71 之前被清理。Stop 进入时间与 Worker 看到请求的先后不固定，不可要求 t47 与 t91 前后顺序。短按、常规、指定声部均应提前停止；`P2-again` 不中断、走到末帧，后续 P3、P4、返回主播放也要通过。无系统输入、无录音。只有受控测量构建附加测试委托，普通版无此钩子。

### 13.14 试听修复普通对照与历史复测（重采 W+A、回读 S）

- **不共用归因。** §13.13 是正确性见证；下列 g 组不含强制中断。0 表示**已使用新读桥、尚未修复松键**，即原 x 组的 3；3 表示**同一新读桥、已修复松键**。计时版沿用 `x` 的启动见证 `-ProbeReference`、D1、A、100/50 ms；不带 Supply、Work、Release 或 HeldHandoff。无见证的普通版、计时版分别先做 `startlevel`（glr、glw）与离线峰值检查，不能用正例替代。测试版本的产品源码、探针、SDK、Worker 与设备参数要逐一核对，独立重建的二进制不要求与前一个构建有相同哈希。
- 先 `gx`，再 `gy`；都按 handoff、ui、preview、gestures、auditions、renew、quick 顺序，每项一个进程组 `-Repeat 3`。ui 对应 `-StartupCase ui-pitch`，renew 对应 `-StartupCase previews -Preparation PW0`，其余直接用标签。gx 从 `-First 0` 起，首对 0→3，第二对 3→0，依次交替。gy 改为 `-First 3`，每对先后对调。文件为前缀+标签+版本，例 `gyrenew0`。不把短按的尾部时长、整键门限、未提交的旧请求当作实际首帧。
- `gcross`：§13.4 无工作量见证的 0～3 四轮四种布局，版本顺序依次 03、30、03、30。四轮共 64 次完整播放，用于检查改动后冷、热供给，不是主矩阵的替代样本。普通最终构建另跑 `gmid3`（普通 `-ProbeReference`、`-Suite buffers -Repeat 3`）。
- `d0y` **与 g 无关**：§13.9 的 d0x 历史复测中，seek、quota、combined 追加换序（各 `-First 3 -Repeat 3`，依次 30、30、03）。仍用冻结的 d0 与修复松键前的 e，对照累计影响，不能把两组的时间合并后直接归因于读块。

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
$groups = foreach ($tag in 'handoff','ui','preview','gestures','auditions','renew','quick') {
    "gx$tag"; "gy$tag"
}
./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $base -Group ($groups+'gcross') -Measure Submit,InputToGateMs,InputToDeliveryMs,ToReadyMs,WorkerReadMiB
./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $base -Group d0yseek,d0yquota,d0ycombined -Measure Submit,PlanToStageMs,CacheStageMs,WorkerCpuMs
```

### 13.15 单列松键替换阶段（不与强制中断混用）

先按 §13.13 用当前源码制作独立 `-StartupExperiment -HeldStages` 构建（不能同时传 `-HeldHandoff`）。`New-PlaybackHeldStages.ps1` 只向临时副本加记号，没有强制 Stop、延时、额外音频、放宽异常检查或修改 Flush 方式。只给此副本传 `-HeldStages`：

```powershell
$subject = './.tmp/VI-Pair-<new>/subject'
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $subject -Suite startlevel -HeldStages
# 先离线查峰值；以下仅在获得实窗、实时音频许可后
foreach ($n in 6,9) {
    ./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $subject -Suite startup -StartupCase preview -First $n -Repeat 3 -HeldStages -AllowWindow -AllowRealtimeAudio
    if ($LASTEXITCODE) { throw 'Do not merge a failed round' }
}
```

保留为 `hslv`、`hs6`、`hs9`，阶段时长取同机计数器差值。t70＝生产已暂停并确定 Gate；t93 编译返回，t94 准备写文件，t95 序列化后开始打开，t96 开始写入，t97 开始 Flush，t98 Flush 返回，t99 退出文件准备入队，t100 Worker 取件，t101 替换前，t47 实际替换后，t71 主进程收到确认。t99/100 要是同一代，t101/47 前沿必须匹配。t48 是设备回调取到越过前沿的音频，不表示实际声学时延。输入至 t70 可能包含等起播，不是缺供时长。以下仅离线读取：

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Read-PlaybackHeldStages.ps1 -Reports "$base/hs6.json.gz","$base/hs9.json.gz"
./eng/Testing/Test-PlaybackHotStartup.ps1 -Archive $base -UnderrunArchive "$base-Rejected" -HandoffArchive "$base-Handoff-Rejected" -ForcedHandoff "$base/holdstop.json.gz" -HeldStages "$base/hs6.json.gz" -GateUnderrunArchive "$base-Gate-Underrun"
```

欠载反例必须是普通计时版 `preview` 结束、只有一轮违规的独立结果，不能用分段诊断代替。用 `Export-PlaybackStartupRejections.ps1 -Reports @{'rejected-gate-shortfall'='<failed directory>'} -Destination <new>`，另以 `-Check <new>` 校对第一个缺帧回调发生在替换窗口内、终态完整、分配与错误不混入。失败不入正例。

### 13.16 短操作换序后的同版重复对照

用 §13.14 的版本、参数和启动见证，不用分段或强制中断版本。按 6～11 逐轮，每轮依次 handoff、ui、auditions、renew、preview。每项用 4 个独立进程、各 `-First <轮号> -Repeat 1`。轮号加场景序号（从 0 计）为偶数则 0330，否则 3003；前两次为 a 对，后两次为 b 对，文件命名 `gj<场景><a或b><版本><轮号>`，例 `gjhandoffa06`。四个时间窗不重叠；a/b 只在同场景同轮号内配对。用同版的 a 与 b 的绝对差评估测量波动，两次异版差分别保留符号，须同时报告两组中位与每次动作的实际差值。某次对照失败保留失败、重新采整个四进程组，不能用另一构建临时补齐缺失的一臂。未用这批数字换算 VI-e 的读量与 CPU 收益。

```powershell
$groups = foreach ($tag in 'handoff','ui','auditions','renew','preview') {
    "gj${tag}a"; "gj${tag}b"
}
./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive ./eng/Testing/Baselines/Playback-VIe -Group $groups -Measure Submit,InputMs,Returned,InputToGateMs,InputToDeliveryMs,ToReadyMs,DeviceMs,WorkerCpuMs,TotalCpuMs,PlanToStageMs
```

### 13.17 主播放交接分段与 VI-d0 的镜像复查

- `-StartupExperiment -PreparationStages` 单独构建。只在复制出的源文件中记时，`Midora.Common` 由本线程创建工作目录时临时接入记录器；不改变持久化、刷新、音频缓冲、读取线程或本机系统参数。先用 `-Suite startlevel -PreparationStages` 离线合成样本查峰值，报告 `prlv`。实窗、音频各获当次允许后，才用该目录按 seek、combined、quota 各跑 `Test-PlaybackBaseline.ps1 -Subject <dir> -Suite startup -StartupCase <tag> -PreparationStages -First 0 -Repeat 3 -AllowWindow -AllowRealtimeAudio`，分别为 `prseek0 / prcombined0 / prquota0`。不使用旧构建的 ProbeReference，不用这一组替代两版性能对照。
- t14 计划返回；102 回到 UI，103 工作线程开始准备恢复存储，104 完成，105 准备申请任务临时目录。106 包含根目录检查，107 获得子路径所有权，108 取得目录身份，109 打开 active 文件，110 打开 manifest，111 写调用已返回，112 Flush(true) 返回；t21 已取得工作目录，开始整段缓存准备。113 即将进入 Segment 缓存准备，114 完成键计算，115 注册完成，116 获得租约，117 暂存文件准备结束，118～119 刷新该文件，120 构建计划完毕，121 读清单准备结束（同时记录 direct 命中总数）。t22 缓存准备返回，t23 计划写入后，t20 发送命令。配额禁用时没有 t114～121，不记成零耗时。差分包含其间控制代码与可能的调度暂停，不等于底层设备时间。
- `d0j` 在 §13.9 的 VI-d0、VI-e（未改松键）两固定镜像，按 §13.16 相同规则跑 seek、quota、combined，`-First 6` 起逐轮至 11；前缀用 d0j 而非 gj。每臂一个新进程，不用分段版。例：第 6 轮 seek 首两次为 d0jseeka06、d0jseeka36；接着 d0jseekb36、d0jseekb06。

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Read-PlaybackPreparationStages.ps1 -Reports "$base/prseek0.json.gz","$base/prcombined0.json.gz","$base/prquota0.json.gz"
$groups = foreach ($tag in 'seek','quota','combined') { "d0j${tag}a"; "d0j${tag}b" }
./eng/Testing/Read-PlaybackHotStartup.ps1 -Archive $base -Group $groups -Measure Submit,InputMs,PlanToStageMs,CacheStageMs,Stop,ToReadyMs,WorkerCpuMs,TotalCpuMs
# §13.15 的离线反例命令可再加 -PreparationStages "$base/prquota0.json.gz"
```

### 13.18 整段缓存与交接的进一步分解

- 在 §13.17 的准备分段构建上可补跑 `cross`，使用相同的实窗和设备权限，保持 D1、A、100/50、18 秒，分别读 16/400 轨、1,600/16,000 NoteOn/s。输出增加 Tracks、Density，不能混合密度。重跑前仍须复核同构建离线样本电平，且不能与 §13.9 的正式时间对照混配。
- 再拆整段时需用**另一份**临时构建：`New-PlaybackBaseline.ps1 -StartupExperiment -PreparationStages -SpanStages`（有在途产品修改时按前文显式允许，指定已校验的 BASS 目录）。先 `Test-PlaybackBaseline.ps1 -Subject <dir> -Suite startlevel -PreparationStages -SpanStages` 核对电平（`splv`）。只在本次获实窗与设备许可后才跑 `-Suite startup -StartupCase combined -PreparationStages -SpanStages -First 3 -Repeat 3 -AllowWindow -AllowRealtimeAudio`（`spcombined3`），不加其他探针。用相同的 Read-PlaybackPreparationStages **单独回读**，不能把两类构建的文件拼作同一来源。
- 122 已通过启用条件检查，123 开始计算整段键，124 开始注册，125 准备暂存，126 取得暂存流，127 尝试复制整段，128 若命中则校验载荷，129 开始落盘，130 刷新返回并记录命中。t123→124 包含求值、分配与调度，不是单独的摘要算法计时。t130 是否命中必须与 Worker 使用的整段选项一致。用 `./eng/Testing/Read-PlaybackPreparationStages.ps1 -Reports "$base/spcombined3.json.gz" -AsData | Format-Table Name,Round,Hits,Handover,Dispatch,Span,SpanKey,SpanCopy,SpanFlush` 检查。§13.15 离线反例再加 `-PreparationStages "$base/prquota0.json.gz" -SpanStages "$base/spcombined3.json.gz"`。

### 13.19 同版波动离线回读（S）

[Read-PlaybackHotMirrors.ps1](Read-PlaybackHotMirrors.ps1) 调用 §13 的逐文件比较和 [Read-PlaybackHotStartup.ps1](Read-PlaybackHotStartup.ps1) 排程检查，不运行被测软件。只用于同一轮有两个独立配对的场景，并核对进程执行的先后时间。输出保留 0、3 两版在 a、b 的逐次读数。以原配对表的小数点后三位为输入：

- 同轮先算 a、b 两次带符号的 **3−0**，并把各自版本 **|b−a|** 当作同版典型波动的观测；`Summary.Delta` 和 `Summary.SameAbs` 分别对这些值取中位，`Positive` 计差值大于零的次数，`N` 是四项都齐全的轮数。相同轮的两个差值并非独立试验。这里没有显著性检验，也不会据此自动判为性能通过。
- 若某一命令客观上没有该指标（如换键抢在首次交付之前），`Missing` 列出对应轮，不能以 0 代替。完整序列与合法缺测的区别仍由原命令协议验证。原始两侧数据见 HotStartup 输出。参数取决于场景，不把毫秒、帧数、次数、容量混在一起。

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
$rows = ./eng/Testing/Read-PlaybackHotMirrors.ps1 -Archive $base -Block jclock -Measure PollMaxMs,QueueMaxMs,FrameMaxMs,PlanToStageMs,Submit -AsData
$rows | Where-Object { $_.Metric -eq 'PollMaxMs' -and $_.Test -eq 'clock/16/1600/hot' } | ConvertTo-Json -Depth 5
./eng/Testing/Read-PlaybackHotMirrors.ps1 -Archive $base -Block jbarrier,jcancel,jsilent -Measure WorkerCpuMs,TotalCpuMs
./eng/Testing/Read-PlaybackHotMirrors.ps1 -Archive $base -Block gjhandoff,gjui,gjauditions,gjrenew,gjpreview -Measure Submit,InputMs,InputToGateMs,InputToDeliveryMs,Stop,ToReadyMs,WorkerCpuMs,InputToFreezeMs,FrozenToAppliedMs,AppliedToAckMs,AppliedToDeliveryMs
./eng/Testing/Read-PlaybackHotMirrors.ps1 -Archive $base -Block d0jseek,d0jquota,d0jcombined -Measure Submit,InputMs,ToReadyMs,PlanToStageMs,CacheStageMs,Stop,CompileCallMs,BuildMapMs,GetPlanMs,PrepareToSubmitMs,RequestToStartMs,PrefixMs,PrefixToStartMs
```

- 上述主播放五个细分值从同一次请求和原计数频率计算，先验证主端 t11～14 和 Worker t37、40 唯一、有序、进程归属正确。有滚动事件生产者时还必须有唯一的主端 t24，位于 t14 与 t37 之间；无生产者时不得包含 t24。`CompileCallMs` = t11→12（包含已有结果的取用，不一定重新编译）；`BuildMapMs` = t12→13（含范围和零帧检查）；`GetPlanMs` = t13→14（取或建计划）；`PrepareToSubmitMs` = t11→40；`RequestToStartMs` = t24→37（首批请求到启动，用于复核 `PrefixMs` 变短但 `PrefixToStartMs` 变长的情况）。只对有主播放标记的已交付命令使用，非主播放不填 0。没有滚动请求的直接计划同样保留前四段，但 `RequestToStartMs` 为不适用，不能当作 0 或用 t14 代替 t24。中位数不可拆加。

### 13.20 分辨 UI 续体与起点先后（离线检查＋W+A）

只在基线临时副本上观察。必须按 §13.17、§13.18 先做离线电平核对；需要本轮实窗与实时设备两项许可，均不得用于默认测试。原标准探针、程序的优先级和缓存方式不改。**分段测试不是版本对比。**

- UI：在 §13.17 构建、startlevel 和实窗命令上都带 `-PreparationStages -UiStages`。与 SpanStages、Held 系列互斥。t3 开始临时观察本窗口 Dispatcher；t14 是后台计划返回，t102 在所属 Dispatcher 上继续之前，t103 已转去后端准备。只保存相对时间所需的时标、优先级、计数、线程号和累计 GC 暂停读数；不序列化操作对象、委托、窗口文本或调用栈。
- t131 是 t3～t102 间已完成的最外层操作，t132 是观察到续体时尚在执行的栈顶操作（没有则三项为 0）；t133 为完成数、深度、线程。回读 `Busy` 仅合计已完成的最外层操作与 [t14,t102) 的交集，`Longest / Priority` 只挑其中的最长一项。它是经过时间，不保证整段消耗 CPU，也看不到未经过 Dispatcher 操作钩子的原生消息。未观测到的时间不可补成 UI 排队或磁盘 I/O。
- `PostGap` 为 t132 对应操作的投递回调与 t14 的差，可负。投递可能发生在另一个线程，若未观测到这次投递，则 `PostGap` 和 `Queued` 均缺测。后者为从投递回调到开始执行的间隔。不要用两者的和直接代替 `Dispatch`，也不要与 `Busy` 叠加。`GcPause` 为该交接窗口内的进程累计暂停之差。
- 起点轮换：使用 §13.18 的 SpanStages 母本，只在 `-Suite startup -StartupCase combined` 测试参数加 `-RotateStarts`。每次保留 initial、again 和最后的 monitor，把中间三次 2249/2250/2251 Tick 依次写作 0/1/2。轮号取模 6 为 0～5 时依次 012、201、120、210、021、102。每个点在三个序位各两次。按 `Round,Serial,From` 核对，不能按原序位推断起点。轮换只能观察**路径与顺序的关联**，不能独立证明 JIT 或 GC 的因果。`StartRotation=ticks-1` 和不同探针指纹与原版分开读，不进成对起播表。

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
$ui = ./eng/Testing/Read-PlaybackPreparationStages.ps1 -Reports "$base/ttcombined6.json.gz","$base/ttcross0.json.gz" -AsData
$ui | Sort-Object Dispatch -Descending | Select-Object -First 12 Case,Name,Tracks,Density,Round,Dispatch,PostGap,Queued,Busy,Longest,Priority,GcPause
$rot = ./eng/Testing/Read-PlaybackPreparationStages.ps1 -Reports "$base/rotcombined6.json.gz" -AsData
$rot | Where-Object Serial -in 3,4,5 | Format-Table Round,Serial,Name,From,SpanKey,Span,Stage
```

**同步求键的独立观测。** 在临时 SpanStages 的构建、离线 startlevel、六轮轮换实窗三个入口都再加 `-SpanWork`，仍只在测试部署中变化，另存 `keylv`、`keycombined6`。t123 / 124 各记录执行线程 JIT 总时长及方法数、进程累计 GC 暂停。在同一个同步调用两端读差，`KeyJit`、`KeyPause` 为毫秒，`KeyMethods` 为方法数。它们不是采样线程 CPU，也不要与 `SpanKey` 相加。方法数不是方法身份，不能仅据此指认某个具体方法或推断是否为 OSR。用相同分段读者另读 `keycombined6`。§13.15 追加参数：`-UiStages "$base/ttcombined6.json.gz" -Rotated "$base/rotcombined6.json.gz" -SpanWork "$base/keycombined6.json.gz"`

<a id="short-gesture"></a>

### 13.21 首次短按的接收、松开和交付（独立诊断，W+A）

- [观察器](New-PlaybackGestureWatch.ps1)只修改临时实验程序的副本，不在产品里记录用户输入。按 §13.14 使用两个带起播测量点的构建，各自先通过离线电平门。仅实窗、实时输出均获本轮许可时，对每个被测构建分别运行；不传 `-ProbeReference`，不做热读或时延配对。这里测试的是对实验主窗内指定控件处理器的合成输入，不注入 Windows 键鼠操作。
- `shortInput` 只观察 `handoff` 中主播放停止后的第 3 个任务（P2-short）。在分发前、按下处理器返回、松开处理器返回、首帧交付观察完成四处记录；最后一步若等待失败则输出 `timeout` 并沿用原有失败判据。若运行中断，不要依赖 `results.json` 里存在半轮记录：只在该轮隔离目录读 `child.stdout.log`。已通过的记录必须含四个按序步骤及原有按键、交付和终态证据。时间取该进程的单调时钟，不与其他进程直接相减。
- `losses / lastLoss` 从本轮打开乐器前开始统计窗口失活；`active` 只反映采样当下，不能据其为假就判定手势期间失焦。`owned` 是该测试主窗暂存的按键；`keyboard` 是协调器登记的键盘任务；`stages` 是取样看到的部分阶段编号，不代表调用顺序。观察不改变超时、失焦处理或投递规则，额外的反射和输出会影响耗时，禁止混进计时组。

```powershell
# 重采（本轮授权 W+A 必需，$subject 是当次构建或保留的启动见证母本）
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $subject -Suite startup -StartupCase handoff -ObserveGesture -First 6 -Repeat 3 -AllowWindow -AllowRealtimeAudio
# 离线（S）：查两份正常观测和一份独立的失败证据
$base = './eng/Testing/Baselines/Playback-VIe'
. ./eng/Testing/PlaybackReport.ps1
foreach ($v in 0,3) {
    $path = "$base/watch$v.json.gz"
    $null = ./eng/Testing/Compare-PlaybackStartup.ps1 -Candidate $path -AsData
    (Read-PlaybackReport $path).Runs.Rows.data | Where-Object test -eq shortInput |
        Format-Table step,losses,active,workspace,owned,keyboard,state,gateOpen,fault,stages
}
./eng/Testing/Export-PlaybackStartupRejections.ps1 -Check "$base-Short-Rejected"
```

- 原始失败记录属于**未加观察器**的交接测试，只能证明上一轮正确停止、下一次短按首帧等待失败。不能据它推断发生了窗口失活、后端欠载或松键争用。完整反例命令见下。
- 同时复核普通试听、交接和失焦中止的逐帧位置。只取松键后与 Gate 报告相同的发布位置；若实际交付越过它，第一次交付新内容的回调必须包含该位置，即它必须落在 `[contentBefore, contentAfter)` 内，且不能越过最终交付帧。主端和 Worker 身份、排队帧差、回调和发布次数也须吻合。若已在抵达边界前停止，不应有假交付。故意用晚一个 frame、晚于终帧、错误进程和错一帧的排队量测试拒绝。这里验证的是内容帧，不包括设备填充的静音。 分开观察**手动松键**。 `InputToFreezeMs` 为松键至暂停生产并冻结 Gate（t70，有时包括等起播）；`FrozenToAppliedMs` 是 t70→47、`AppliedToAckMs` 是 t47→71、`AppliedToDeliveryMs` 是 t47→48。后两者起点相同，不保证观测确认一定早于音频回调，不相加。用 `InputToGateMs`、`InputToDeliveryMs` 看松键到发布和实际交付。没有对应标记的历史记录保持缺测；t70、71 须成对、同一次释放、当前所属进程。

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Test-PlaybackHotStartup.ps1 `
    -Archive "$base" `
    -UnderrunArchive "$base-Rejected" `
    -HandoffArchive "$base-Handoff-Rejected" `
    -ForcedHandoff "$base/holdstop.json.gz" `
    -GateUnderrunArchive "$base-Gate-Underrun" `
    -HeldStages "$base/hs6.json.gz" `
    -PreparationStages "$base/prquota0.json.gz" `
    -SpanStages "$base/spcombined3.json.gz" `
    -UiStages "$base/ttcombined6.json.gz" `
    -Rotated "$base/rotcombined6.json.gz" `
    -SpanWork "$base/keycombined6.json.gz" `
    -ShortArchive "$base-Short-Rejected" `
    -GestureWatch "$base/watch3.json.gz"
```

<a id="hot-archive"></a>

### 13.22 一次回读 VI-e 档案（S）

```powershell
# 仓库根目录，PowerShell 7.2+。无需编译、窗口、设备、BASS DLL、外部 MIDI 或音色库。
$r = ./eng/Testing/Test-PlaybackHotArchive.ps1 -IncludeControls
$r | Select-Object Files,Runs,Rows,StartupGroups,PairedMetrics,PairedSubmit,BlockControls,StartupControls
$r.Matrix
$r.Cumulative
$r.Overlap
$r.Buffers
$r.Queries
$r.OpeningExcluded
$r.CalibrationExcluded
$r.InterruptedExcluded
$r.MatrixExcluded
$r.IndependentCheck
$r.GuardWindows
$r.LongStops
$r.CombinedReview
$r.Missing
$r.MissingByReason
$r.FailuresExcluded
$r.MatrixReview
$r.OtherReview
```

- [入口](Test-PlaybackHotArchive.ps1)针对本节固定档案而非任意输入。可传 `-Archive <目录>`，拒绝组也须按同名目录加相应后缀放在其旁。默认复算主索引、四份独立起播失败、七份首次补环失败、一次旧版三轮校准中的精简热播欠载、重启前的残缺记录及重启后的整轮失败（§13.27）、两组 M0 / M2、停止交叉检查、各组起播配对、双实例覆盖、日志探针对应最终版的程序集摘要与长短样本身份及可比较的附加组。加 `-IncludeControls` 会运行读块、起播、缓冲与线程取样、守护间隔、日志的损坏反例，只在内存或隔离的临时路径改副本，不用原设备。不能以该命令代替外部输入复测、逐帧测试或完整的旧版兼容性复查。
- 固定档案至少要跑到 44 项读块反例和 121 项起播及交接检查。两种 t24 错配（滚动计划漏标、直接计划多标）和同组镜像重叠各须出现一次；同时读取不同实验的同号 UI 轮次应成功。只看汇总非空或总数不能证明这些检查执行过。
- 若要用既有母本**重新采集**，`Test-PlaybackBaseline.ps1` 会比对实验输入的原始文件摘要，换行也参与。VI-e 涉及的起播脚本和 `PlaybackStartupTrace.cs` 由 [.gitattributes](../../.gitattributes) 固定 LF。`oplevel`、`opml` 是诊断迭代中两个较早版本的电平检查，不可用现行探针复用这两个旧母本；应重新构建并先查电平。离线回读归档不要求本机留有这些母本。
- 这次固定档案中的 73 份报告共有 464 个缺测字段：停止窗口内未观察到音频位置再次变化 456 个、Stay 下光标未再变化 5 个、一次停止回执观察未命中关联的 3 个字段。脚本逐报告按轮次和位置比对字段名；不同的缺项即使总数相同也拒绝。此清单只用于复核这批历史档案，不是新性能实验普遍允许缺测的规则。
- `WorkerRatio / BlockRatio` 是候选/旧版，越小越好，**不是**下降率；只对应 400 轨高密度热播。每一组分别执行原阈值检查。`Cumulative` 单列最终版的 M0/M2 与复查信号。`Missing` 是主档案的未观察到项；`FailuresExcluded`、`OpeningExcluded` 和 `CalibrationExcluded` 是必须另行保留的失败，不是通过计数。`PairedMetrics` 包含缺样的指标，不能解读为独立播放次数。`MatrixReview` 是两顺序都超线的分项，`OtherReview` 是其他成对样本的初筛，`CombinedReview` 核对最终版和改前 / 只改读桥的可比较组（包括最终校准组；零帧、停止命令、20/5 ms 等另验）；自动检查不替代同版本波动与归因。读详细数值使用 §13.2、§13.3、§13.9、§13.19。

### 13.23 仅针对最小缓冲的首次补环（W + A；回读 S）

本组来自与读块无关的独立故障。普通版用 `-Suite buffers -Ahead 20 -Request 5 -Repeat 9 -AllowRealtimeAudio`，另测 100/50、2000/200。常规启动见证版 `quick` 另跑 6 对冷/热。测前按 §11 做对应合成 / 显式获准的 SF2 短测电平检查。首次生产等待的**专用**构建只测合成输入，不能充当普通版的绝对耗时。

```powershell
$run = './eng/Testing/Test-PlaybackBaseline.ps1'
# S。按 §1 传入已经核验的原生目录；产品源码有改动且已复核时才允许额外传 -AllowProductChanges。
./eng/Testing/New-PlaybackBaseline.ps1 -BassNativeDirectory $native -StartupExperiment -OpeningStages
# 使用上条输出的母本目录作为 $open。先完成本段电平校验。
& $run -Subject $open -Suite startlevel -OpeningStages
# W + A，只有本次明确授权后才执行。用生成的 results.json 路径作为 $sample。
& $run -Subject $open -Suite startup -StartupCase quick -OpeningStages -Ahead 20 -Request 5 `
  -Repeat 12 -AllowWindow -AllowRealtimeAudio
# S。也可直接使用 $sample = "$root/opfinal.json.gz"
$null = ./eng/Testing/Compare-PlaybackStartup.ps1 -Candidate $sample -AsData
. ./eng/Testing/PlaybackReport.ps1
. ./eng/Testing/PlaybackOpeningTrace.ps1
foreach ($trial in (Read-PlaybackReport $sample).Runs) {
    foreach ($row in ($trial.Rows.data | Where-Object test -eq 'startup')) {
        Read-OpeningTrace $row $trial.Rows[0].data.frequency
    }
}
./eng/Testing/Export-PlaybackOpeningFailures.ps1 -Check "$root-Opening"
```

- 专用构建：[生成](New-PlaybackOpeningStages.ps1) · [阶段检查](PlaybackOpeningTrace.ps1)。在前 4096 帧观察等待前后 141/142、拉取前后 143/144、写完 145、消费快照 146 与通知 147，每个任务的等待对最多记 64 次。取第一次读取快照为相对零点。`FreeSignalMs` 是等到空间后返回的相对时间，不是信号 API 本身耗时；未在解码前看到等待返回则缺测，不能按 0。首次成功发布 / 下次读取为 `FirstRefillMs` / `PullMs`；不得以设备报告容量替代单次请求。单独检查回调与生产端分配、终点、窗口及协议。
- 早先 7 份失败见相邻 `-Opening`，不是正向性能样本；`opfirst/opstress` 先于故障看门，`opfinal` 为最终诊断。将 §13.21 的反例命令再加 `-OpeningStages "$base/opfinal.json.gz"` 或用 §13.22。普通和带阶段标记的启动不允许互相当对照。
- 最终构建仍采用 §13.1 的原轮序与反序（0～2 和 3～5 各测三对，分别检查），参考 VI-d。将 `em` 文件名前缀换为 `zm`，`eb` 换为 `zb`，原阈值不变；这是**累积**检查。仅比较生产唤醒对常规实窗体验的影响时使用 `zhandoff,zui,zpreview,zgestures,zauditions,zrenew,zquick,zcross`（每组首轮号 0，连续三轮，隔组变换先后），两端都已有读桥和松键保护。低缓冲旧版存在失败，不用它算相对性能。
- 在首组中有分项超过初筛线的 6 组另做反序 `z2handoff,z2ui,z2preview,z2renew,z2quick,z2cross`，用 `-First 3 -Repeat 3`，每组颠倒上述两端顺序。其余条件不变，包括 `renew` 的 `-StartupCase previews -Preparation PW0`。按同名任务和指标对齐，单列两轮结果以及每版重测差；`cross` 内部由奇偶轮改变布局顺序，不能按“第几次按播放”对齐。
- `zjui` 只复核反序后仍有信号的音高提示输入。使用同两套起播构建、`-StartupCase ui-pitch`，参照 §13.16 的 6～11 轮，一次一进程，偶数轮 0330，奇数轮 3003。前两次标为 a，后两次 b；按 `zjui<a|b><0|3><轮>` 归档。回读 `./eng/Testing/Read-PlaybackHotMirrors.ps1 -Block zjui -AsData`。P1 交付取输入至 t62，结束取释放至 t63。不要将它们与正式任务的 t40 首帧合并。

<a id="hot-extra-pairs"></a>

### 13.24 把非目标信号和计时噪声分开（回读 S）

§13.1 的 `$before`、`$after` 对应普通 VI-d 和**只改读桥**的普通版。下列重采均用同一个 `-ProbeReference $before`，不复用同一轮的进程。先跑 3 轮的正反顺序比较；若同一项连续触线，再用独立交错进程。用第二次同版测量作波动对照，不合并不同机器、设备、程序集、JIT 设置、诊断插桩或温度。多轮中位和**每对先相减再取中位**不同；两项都看，不能只摘最快一轮。

| 组名 | 重采的 Suite 和额外参数 | 许可 |
|---|---|---|
| `xomon` | `monitor -MonitorTimings -AllowWindow -AllowRealtimeAudio`；400 轨整批成功，1,056 轨整批拒绝后单轨仍工作 | W + A |
| `xomax` | `buffers -Ahead 2000 -Request 200 -AllowRealtimeAudio` | A |
| `xosf` | `buffers -SoundFont <获准的本地 SF2 路径> -AllowRealtimeAudio`；先独立离线校验该库的电平 | A + 本轮样本许可 |
| `xozsf` | 同 `xosf`，候选换为最后的普通版，轮内顺序反过来，以复查冷 Worker CPU 与热停尾部 | A + 本轮样本许可 |
| `xozmid`、`xozmax` | 同 `xomax`，分别用 `-Ahead 100 -Request 50`、`-Ahead 2000 -Request 200`。候选为最后的普通版，检查主端和 Worker 分时段分配及 CPU、启动、停止回执和返回 | A |
| `xowake` | 合成 100/50、同 `xozmid`；按 03、30、30、03、03、30、30、03。此处 0 **为已有读桥与松键保护的普通版**，3 为最终版。单独看首次补环通知；两边都保留缓存，不拿它算读桥收益 | A |
| `xozintr` | VI-d 对最终版，`-Suite interrupt -InterruptTimings`；各轮核对 64 / 16 轨的 8 次起停、活动关闭的消费帧及 Stop 内外计时，不混用自然结束 | A |
| `xozmon` | VI-d 对最终版，同 `xomon`。除播放中 UI 的最大输入排队（`input`），另计 Stopping 至 Stopped、回执、回执至 Input 和 Stopping 至 Input（`stopToInput`）。各段中位不相加，保留有符号差。`afterBoth` 从主窗进入 Stopping 与独立观察者看到回执中**较晚**的时刻算至 Input；`afterStopped` 从 Stopped 算。原始分项仍须报告，避免更换起点掩盖长等候。`batch` 分列解除组静音、重置、二者合计和九步合计（每进程先求和，再取八进程中位）。末 30 ms 没有帧变化的窗单列缺测 | W + A |
| `xozrest` | VI-d 对最终版，`-Suite restore`，检查 400 活跃轨、总 16,000/s、首次无命中和 6 趟命中后再监听的停止、输入和上层命令。每趟 `listen` 有 8 行 `switch`，仅下标 1 / 2 / 4 / 5 是静音 / 取消静音 / 独奏 / 取消独奏，另外 4 行是空对照；每进程合计 24 次命令，`listen/commands` 按这 24 次先求和，`mute / unmute / solo / unsolo` 各累计 6 次，`peak` 是同一进程最慢一次调用以及该次 JIT、GC（非各取最大），`unsolo4` 只看第 4 趟取消独奏；JIT 与耗时分列不相加。`listen/median/起点/终点` 取每进程后六趟监听各自时间差的中位，比较仍按 8 对进程。观察线程先后读到末帧、完成、回执；主窗 Stopping 时点可前后移动，不宜只看 Stopping→Stopped | W + A |
| `xozrs` | VI-d 对最终版，`-Suite restart`，先核对 42 次换圈 / 2 个零帧，再按 Tag 与轮询周期分别取每个进程内 2 或 5 圈中位（每轮 9 种）。同一进程内各圈并非独立抽样 | A |
| `vqrn`、`vroln` | `query -QueryTiming`、`rolling -QueryTiming`；未关闭分层编译 | S |
| `vrolx` | 仅用诊断进程在同一命令内临时传入 `DOTNET_TieredCompilation=0`，其余同 `vroln`；不改产品或机器配置 | S |

每组单独执行。按 `-First` 取 0 到 7，每个版本、每轮各运行一次 `-Repeat 1`。按版本顺序 **03、30、30、03、03、30、30、03**，其中 0 为参考、3 为读桥。`xozsf`、`xozmid`、`xozmax`、`xozintr`、`xozmon`、`xozrest` 和 `xozrs` 候选为**三项累计版**，使用 30、03、03、30、30、03、03、30；这七组不用于估算 PCM 单步收益。保存原始结果，导出名称为组名 + 版本 + 轮号，例如 `xomon31`。回读示例：

```powershell
$base = './eng/Testing/Baselines/Playback-VIe'
foreach ($group in 'mon','max','sf','zsf','zmid','zmax','wake','zintr','zrest','zrs','zmon') {
    ./eng/Testing/Read-PlaybackBufferPairs.ps1 -Archive $base -Group $group -AsData |
        Format-Table Metric,Baseline,Candidate,MedianOfDifferences
}
foreach ($group in 'vqrn','vroln','vrolx') {
    $suite = if ($group -eq 'vqrn') { 'query' } else { 'rolling' }
    $a = @(0..7 | ForEach-Object { "$base/${group}0$_.json.gz" })
    $b = @(0..7 | ForEach-Object { "$base/${group}3$_.json.gz" })
    $q = ./eng/Testing/Compare-PlaybackQueryPairs.ps1 -Baseline $a -Candidate $b -Suite $suite -RequireSameAccounting |
        ConvertFrom-Json -AsHashtable
    $q.Investigate
    $q.Metrics['sum/direct/totalMs']
}
```

- `BaselineRuns / CandidateRuns` 按轮号排列；同一版本同一顺序的 0～3 与 4～7 对位求绝对差，合起来取中位，可用作同版噪声参考。跨版本差保留方向。独立查询还校验摘要、请求数与未命中数。`-RequireSameAccounting` 适用于这里的读桥改动，不应用于有意改变查询策略的优化。
- 另做普通三轮 `restore`（W + A，正序 `erest`，反序 `e2rest`），`monitor`、`buffers`、`query`、`rolling`、`projection` 的反序名亦在 e 后加 2（例如 `e2mid`）；普通 `monitor` 两个顺序均加 `-MonitorTimings`；`-First 0 -Repeat 3`。反序与首组逐项核对，不以 `end/audio` 没有帧变化的窗口表示延时为 0。WPF 终点输入仅在确实测到时比较；监控命令和 JIT 分开读。长曲与现有重启沿用 §3 的 `windowend`、`windowcontrol`（额外传 `-WindowTransport`）、`end`（首轮号 0，二者长曲和 `end` 各单轮）与 `restart`（三轮）。

### 13.25 长曲、读取和短样本的交叉复核

- `ewe0 / ewe3`、`e2we3 / e2we0` 分别同轮号 0 按正、反序重测（W + A）。每侧都启动独立进程；两对分别交给 [Read-PlaybackStopPairs](Read-PlaybackStopPairs.ps1)。`zwe3` 是加入两项修复后的复测，不能和 `ewe3` 当作同一产品。另按 `ui` 样本核对整曲帧数、回执后首次输入、最大排队、主进程和 Worker 的私有提交量及 CPU；`run.Guard` 是**全进程树的整场峰值**，包含末尾的 3 次回放。窗口 `end/audio` 在最后一次观测到帧变化早于 Stopping 30 ms 时可能无样本；`end/cursor` 只统计 WPF 实际显示的不同 tick。在没有值时不得当作零或删除整次播放。
- `ewc / e2wc / e3wc / e4wc` 使用 `windowcontrol`（W + A，`-WindowTransport`，每份从首轮号 0 运行一轮），各对顺序 03、30、30、03。对照时分别保留 60 秒全程、距曲尾约 350 ms 主动停与 3 秒提前停；10 / 30 分钟 quiet 工程都只放最后 10 秒。不要将三种时长的工程相加当作实际播放总时长。`eend / e2end` 先 30 后 03，使用非实窗 `end` 组首轮号 0。
- 停止回执由独立线程观察。非实窗 `reply / postReply` 分别是相对进入、离开设备 Stop 的两个有符号时差，可有一个为负；两者之和应与非负的设备停止间隔相符。缺少回执观测时，三项 `ack / reply / postReply` 同时留空。不得用负数或 0 代替缺测；也不得把缺测当作 Worker 丢回执，后者由正式响应代次和退出结果另外检查。
- [短播放负例](Test-PlaybackBufferPairs.ps1)只改临时副本。`xomax / xomon` 各 6 项：顺序、观察端、设备，以及完成时钟和分配分解或监听回执、欠载和出口缺测。`costsf` 6 项独立计数；`xozintr` 3 项起停和供给；`xozrs` 3 项重复零帧场景、换代不连续和时差错误；`xozrest` 3 项：停止后仍锁定编辑、动作序号错误和同一观察线程在末帧前即报告完成。`-IncludeControls` 要求 27 项都因所改事实被拒绝。

```powershell
$base='eng/Testing/Baselines/Playback-VIe'
foreach ($group in 'ewe','e2we') {
    ./eng/Testing/Read-PlaybackStopPairs.ps1 -Before "$base/${group}0.json.gz" -After "$base/${group}3.json.gz" -RequireTargets
}
./eng/Testing/Read-PlaybackStopPairs.ps1 -Before "$base/ewe0.json.gz" -After "$base/zwe3.json.gz" -RequireTargets
./eng/Testing/Test-PlaybackBufferPairs.ps1 -Archive $base
```

#### 13.26 指定音色库冷播的独立复查

- 真实设备授权、低电平检查和冻结版本规则同短播。先观察正常版，再另用 `-Suite buffers -WorkerCost -First 0 -Repeat 1`（轮号可为 0～7，指定同一音色库及 `-ProbeReference`）。仅在 [Trial](../PlaybackProbe/Trial.cs) 的隔离副本中加入[计数器](PlaybackWorkerCost.cs)，不注入 Worker，不改进程亲和性，不读取其他进程。仅新探针结果可互比；其主进程时间、分配、一次性加载和调度不得混作普通版基线。
- 在 ready 后约 300 和 3500 ms 各做一次快照：读取当前子进程 CPU 时间、周期、I/O，并以线程号与创建时刻在本趟内交集。只输出固定角色的累计计数差及未配对个数，不写入线程名、编号、路径或声音。线程内核/用户时间单位 100 ns，周期不换算为实际秒数或频率。进程与线程读取非原子，分别保留耗时；不强求各线程周期之和严格等于进程周期。未知角色不按 CPU 高低猜测是否解码。没有观察到线程、计数失败和窗口不完整均不得补零。
- 轮 0～5 别名顺序 `03z / 3z0 / z03 / z30 / 0z3 / 30z`，分别是原普通版、只换读桥、三项最终普通版；每个位置每个版本各两次。标签为 `costsf` 加版本、轮号。同一主线程测量计划各轮使用新进程，各有一次冷写和一次热读。运行 [Read-PlaybackWorkerCost](Read-PlaybackWorkerCost.ps1) 可取每次角色分项，另有 [Test-PlaybackBufferPairs -Group cost](Test-PlaybackBufferPairs.ps1) 以临时副本反证交错次序、参考版本、探针标记、采样起点、角色和周期缺失。这里的 6 项与 §13.25 的 10 项分开计。

#### 13.27 重启、失败记录与两类布局的独立复查

1. 进程正常完成但出现欠载：对原始报告运行 [Export-PlaybackBaseline](Export-PlaybackBaseline.ps1) 单列归档，以 `-Check` 核对失败账，不把重跑覆盖到原目录。没有退出码或完成行的记录不进入该工具。此次[中断轮专用读取器](Export-PlaybackInterruptedMatrix.ps1)固定中断前 stdout 原始摘要和守护采样摘要，只接受既定种类的失败，另对同一 Worker、桌面和普通探针核验。保留完整行和采样 UTC，排除命令、路径、PID。只作旁证，不补造退出码。
2. 按 §13 的设备和电平条件，用相同 `-ProbeReference`，分别对最终 Z 和参考版运行 `-Suite matrix -First 0 -Repeat 3 -SupplyReview -AllowRealtimeAudio`。每个新进程仅复查 1,600/s 的 50 活跃轨及 16,000/s 的 16 有声轨补至 400 空段，18 s 冷后热。3 次 × 4 趟/版。不得替代正式 192 次。保留普通版和独立复核的输入摘要、完整尾帧、热抑制、页访问、欠载与分配断言。只在测试临时副本接入 [PlaybackSupplyWatch](PlaybackSupplyWatch.cs)，观察主端现有轮询前后的位置、渲染位置、首次检测到欠载及最长采样间隔；不是逐次设备回调或准确的环空闲量。
3. [Export-PlaybackGuardSeries](Export-PlaybackGuardSeries.ps1) 用 `-Reports @{zm00=…; …}` 和新 `-Destination …json.gz` 提取 UTC 时间戳，别名与主归档一致。只保存测试守护进程的计时，不采集整机进程清单；利用计数和每次单调时间戳锚定。每个窗口从主端 ready 到最终 Update 起点，只取两端都在窗口内的相邻样本。开头与每个播放结束的单调时钟和 UTC 相对差超过 10 ms 时拒绝跨时钟推算。未纳入的故障窗口单列，不能把其他线程的采样间隔当成卡顿原因。[反例](Test-PlaybackGuardIntervals.ps1)检查缺行、逆序、错时段、双时钟偏离和错配版本。 [观察器反例](Test-PlaybackSupplyWatch.ps1)用脱敏副本验证缺标记、时间倒退、越界位置、伪推进或错误欠载记录会被拒绝。

```powershell
$base = 'eng/Testing/Baselines/Playback-VIe'
./eng/Testing/Export-PlaybackInterruptedMatrix.ps1 -Witness "$base/zm30.json.gz" -Check "$base-Matrix-Interrupted.json.gz" | Where-Object Under
./eng/Testing/Export-PlaybackGuardSeries.ps1 -Archive "$base-Matrix-Rejected" -Check "$base-Matrix-Rejected-Guard.json.gz" | Where-Object Under
./eng/Testing/Export-PlaybackGuardSeries.ps1 -Archive $base -Check "$base-GuardSeries.json.gz" | Group-Object Sample
./eng/Testing/Test-PlaybackGuardIntervals.ps1 -Archive $base
```

<a id="final-stop-review"></a>

#### 13.28 最终版停止复核（采集 A，回读 S）

与第一次 PCM 单步的停止布局分开。先按常规及反序各跑完整 M0，记录为 `zm00…05` 与 `zm30…35`（轮号为最后一位）；读数专版单列 `zb`。再对两边同一对**普通**构建加 `-Suite matrix -FinalStopReview -ProbeReference $ref -First <轮号> -Repeat 1`，逐次用合成样本和 100/50，获得许可后才加 `-AllowRealtimeAudio`。每进程做 1,600/s 32 轨、1,600/s 50 轨与 16,000/s 400 活跃轨，均 18 秒冷、热各一次。只替换探针临时副本的播放顺序，避免 50 轨承担进程首次。

- 进程次序：`zbr00 zbr30 zbr31 zbr01 zbr02 zbr32`，再 `zbr33 zbr03 zbr04 zbr34 zbr35 zbr05`；倒数第二位为 0（VI-d）、3（最终版）。各进程串行，报告独立。与 `-BlockReview`、`-SupplyReview` 互斥。
- [读取器](Read-PlaybackBlockPairs.ps1)核对相同产品、声卡、编译与输入、轮号和冷/热顺序，聚焦组只输出 `Diagnostic`、`Metrics` 和 `Review`。不得混入完整 M0，不能接受 `-FailOnRegression` 或替代读数实验。解读时区分 `StopMs`、`CompletionToReturnMs` 和 `ReadyToStopMs`，配对差、同版差及顺序分组分别保留。

```powershell
$m = ./eng/Testing/Read-PlaybackBlockPairs.ps1 -Cumulative -IncludeStopReview -AsData
$m.Passes
$m.Checks | Where-Object Both
$m.StopReview | Select-Object Diagnostic,Review
$m.StopReview | ForEach-Object { $_.Metrics['1600-50-active-full-C'].StopMs }
```

<a id="gate-readback"></a>

#### 13.29 按键长度和试听交接（回读 S）

- [实窗配对读取器](Read-PlaybackHotStartup.ps1)回读 `handoff / preview / auditions / renew` 四类普通对照时，还需检查实际松键的最终长度。否定测试包含把报告副本中的 P2 短按、P2 常规、P4 短按和 P4 常规各改错 1 Tick。另查前沿、排队、替代代次及回调的证据；不能拿两端同时出错的相等数值当正确。旧失败、强制交接与插桩诊断继续单列。 另以 8,000、44,100、48,000、48,001、96,000、192,000 Hz 计算每组首末帧，以整数比例构造包含恰好半帧、不足一 Tick 和续窗长度的 360 个正确 / ±1 Tick 组合。这是[离线验证](Test-PlaybackHotStartup.ps1)，不代表在 6 种物理设备上实播。
- P2 由探针提交已知的 Tick 长度：短按 100，续期 10,800，其他该组手动松键 1,000。P4 预设键不传指定长度。以该次已消费的设备帧 `c`、实际采样率 `r` 以及预设任务 120 BPM、TPQN 1,000 求值；令 `F(t) = roundAway(t × r / 2000)`。返回时长 `t` 必须为正整数，满足 `F(t) ≤ c < F(t+1)`，不足一 Tick 按控制器最小 1 Tick。两个进程不要求刚好落在同一次回调。自动时长 P4 和 P3 无实际松键，不套用本规则。

```powershell
$p = ./eng/Testing/Read-PlaybackHotStartup.ps1 -Group zhandoff,zui,zpreview,zgestures,zauditions,zrenew,zquick,zcross -AsData
$p | Where-Object { $_.Metric -eq 'Submit' } | Select-Object Group,Test,N,Before,After,Delta
./eng/Testing/Test-PlaybackHotStartup.ps1 | Where-Object { $_ -like 'wrong gate *' }
```

<a id="hot-external"></a>

#### 13.30 离线音频、外部样本和编辑回归

[本次复测](../../misc/Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#journal-final)。§13.22 的命令覆盖档案与故障反例。只复核历史数据不需要 SF2 或 MIDI。以下是**重测**：使用两个已冻结、无插桩的 Release 配对目录，`$d` 为 VI-d、`$z` 为合并三项改动的 VI-e；不要把计数版用于普通对照。外部输入须逐次获准，`$sf2` 只交给 BASS 原地读取，`$midi` 仅用于离线查询、编辑和渲染，不发声、不回写。串行执行，给守护进程预留余量；任何超限或失败即停，保留现场与原报告。

```powershell
# 离线两路输出逐字节比对。首条合成 SFZ，第二条单独指定本地 SF2。
./eng/Testing/Test-PlaybackStem.ps1 -Subject $z
./eng/Testing/Test-PlaybackStem.ps1 -Subject $z -SoundFont $sf2
./eng/Testing/Test-PlaybackJournal.ps1 -Subject $z
./eng/Testing/Test-PlaybackJournal.ps1 -Subject $z -Coordination
./eng/Testing/Test-PlaybackJournal.ps1 -Subject $z -VolumeFault
./eng/Testing/Test-PlaybackBaseline.ps1 -Subject $z -ProbeReference $d -Suite journal -Repeat 3
```

在仓库根目录用绝对的冻结目录构建守护程序。`$work` 必须是仓库内全新的临时目录；不要复用先前结果目录。查询包在每次独立进程内按完整流核对分片及终点，超限立即停。若改前也有 RollingReader，两侧都是滚动读取，不是“旧版全扫”和“新版滚动”的对比。

```powershell
$d = (Resolve-Path -LiteralPath $d).Path
$z = (Resolve-Path -LiteralPath $z).Path
$work = Join-Path .tmp ("VI-e-" + [guid]::NewGuid().ToString('N'))
dotnet build eng/MemoryStage6Probe -c Release -m:1 "-p:MemoryProbeReferenceDirectory=$d" -o "$work/guard"
if ($LASTEXITCODE) { throw "Guard build failed." }
./eng/PureMidiRangeProbe/Run-Comparison.ps1 -GuardAssembly "$work/guard/MemoryStage6Probe.dll" `
    -BaselineReferences $d -CandidateReferences $z -MidiPath $midi -ResultsDirectory "$work/rolling" `
    -Repetitions 3 -RollingOnly
./eng/PureMidiRangeProbe/Compare-Rolling.ps1 -ResultsDirectory "$work/rolling" -Repetitions 3 -FailOnRegression
```

[编辑后回归包](PostEditPerformance.md)默认使用当前工作区自己的 Release 主程序及匹配探针。先保留原历史对照判定，包括正确性检查拒绝；另把本机同时期的 VI-d 冻结构建传入专用脚本，校验 subject.json 和 DLL 后重测。只接受受信任的本地普通母本，不接受插桩版。与 §12.10 同样，`$raw` 和 `$control` 各自取控制台 `Report:` 给出的**完整** results.json；摘要不能当作原始轮次。比较器在画面差异处抛错并不删除已完成的 27 份原始结果。以下为分步命令，遇到失败须查明原因，不能自动改用另一份参考计作通过。

```powershell
$old = 'eng/Testing/Baselines/Playback-VId-PostEdit.json'
./eng/Testing/Test-BulkEditPerformance.ps1 -Suite PostEdit -Repeat 3 -Midi $midi -Baseline $old -FailOnRegression
# 以上历史画面对照的原判单列。下两步另起同环境对照，不修改历史文件。
./eng/Testing/Test-PostEditPerformance.ps1 -ReferenceDirectory $d -Repeat 3 -Midi $midi
./eng/Testing/Compare-PostEditPerformance.ps1 -Candidate $raw -Baseline $control -FailOnRegression
./eng/Testing/Compare-PostEditPerformance.ps1 -Candidate $control -Baseline $old -FailOnRegression
./eng/Testing/Compare-PostEditPerformance.ps1 -Candidate $raw -Baseline eng/Testing/Baselines/PostEdit-R1-R5.json -FailOnRegression
./eng/Testing/Test-PostEditPerformanceComparison.ps1 -Report $raw
./eng/Testing/Test-BulkEditPerformance.ps1 -Suite Quick -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-Quick-P3-P5.json -FailOnRegression
```

只复查本轮编辑摘要时，按 [§12.10](#postedit-d) 把 `$before` 文件替换成 [Playback-VIe-PostEdit-Control.json](Baselines/Playback-VIe-PostEdit-Control.json)（同期重跑的 VI-d），`$after` 替换成 [Playback-VIe-PostEdit.json](Baselines/Playback-VIe-PostEdit.json)。两边均为 9 个场景、3 轮，核对 89 个输出和 236 项中位数。这不是精确还原原始轮次。本轮两份报告对历史 VI-d 均有 32 个成对画面指纹不符，同期 d 与 Z 则 89 项全相同；[实验与差异](../../misc/Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#postedit-control)另列。原 R1～R5、VI-d 参考均不改。
