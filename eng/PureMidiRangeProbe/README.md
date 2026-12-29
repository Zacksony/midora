# Pure MIDI 范围正确性 / 冷热性能探针

使用冻结的生产 DLL，读取真实 MIDI，不改输入文件，不打开物理音频设备，不生成 `dist`。输出目录必须为新的仓库内 `.tmp` 子目录。

```powershell
dotnet build eng/PureMidiRangeProbe/PureMidiRangeProbe.csproj -c Release --no-restore -m:1 -nodeReuse:false -p:UseSharedCompilation=false -p:MemoryProbeReferenceDirectory=<冻结的 Application.Tests 或完整应用依赖目录> -o <新的探针目录>
dotnet <guard目录>/MemoryStage6Probe.dll guard <guard输出> 8192 2048 'C:\Program Files\dotnet\dotnet.exe' <探针目录>/PureMidiRangeProbe.dll 'D:\MIDI\Huge MIDIs\9KX2 18 Million Notes.mid' <结果目录> verify
```

必须使用阶段 6/5 共用的进程树 guard：8 GiB private commit 硬上限、2 GiB 系统 available reserve。正式性能对比串行运行，不与 WPF/其他大样本探针同时跑。

`verify` 核验完整短范围的实际 NoteOn / event count 等于声明值；省略该参数可测量旧版已知错误结果，但不能把旧版记录算作正确性通过。`raw` 只导入并列出原始未配对 Note 消息的分布，用于调查，不运行后续性能流程。

默认流程覆盖：导入、全曲冷/热编译、开头窗口、密集窗口冷/热查询、中途至自然结束冷/热编译、短范围提前终点冷/热编译及完整查询、原始 Note 消息区域的冷/热截断、添加一个 Direct Note 后 Incremental/Full、ClearCache。只查询短范围，不把 18M 源全曲 canonical 物化。

`Run-Comparison.ps1` 接收 guard、两组冻结 DLL、MIDI 路径及新 `.tmp` 输出目录；为同一探针分别引用旧/新 DLL，默认串行交替各运行三次，候选使用 `verify`。任何构建/断言/守护失败立即终止后续流程，不覆盖历史证据。请在其他测试结束后运行。

日志包含生产 Compiler/Domain MVID、elapsed、累计 allocated、当时 Private/WS/managed、准确计数与事件摘要。guard 另记录进程树峰值。`cold` 表示该运行中首次该请求，不代表清空操作系统文件缓存；整段流程刻意保留多个结果以覆盖并存，峰值不能当作一次 Play 的最低内存。

Full/Incremental 的大型门比较 metadata/fingerprint；完整事件/source 的独立小数据 oracle 位于 Compiler/Application/MIDI Export 测试。不要只凭此探针的摘要值宣称全曲逐字节等价或音频听感已通过。

已执行的 2026-09-09 三轮串行前后对照、实际计数、额外时间成本和进程峰值见 [验证报告 §3](../../misc/memory/Midora-Pure-MIDI-Range-Correctness-Repair-Validation-2026-09-09.md)。结果不是“全部场景更快”：完整终点读取、raw 交互判定和编辑后首次范围预备确有额外成本。

## 已知正确版本之间的护栏

用 `Run-Comparison.ps1` 的同一次、同一夹具（9KX2）、同一运行时的完整输出目录。这个额外比较器用于已经修好 Pure MIDI 范围计数的版本之间的回归；**不要**把修复前的错误结果当作正确基线。无需重新运行导入，也不覆盖历史证据：

```powershell
pwsh -NoProfile -File eng/PureMidiRangeProbe/Compare-Results.ps1 -ResultsDirectory <该次含before-1及after-1的目录> -Repetitions 3 -FailOnRegression
```

检查每组构建身份、进程保护、完整有序的 21 个阶段、18 项结果、短范围元数据和实际读取计数。跨进程逐行比对原始结果 JSON（不把 ulong 哈希先转为双精度）。没有摘要的全曲、自然终点等只比较声明的边界和计数。各阶段逐项取中位数；时间同时增加超过 30% 和 100 ms，或累计分配同时增加超过 30% 和 96 MiB，标记复查，加 `-FailOnRegression` 时返回失败。不能把单个阶段的累计分配看作峰值。不要选取部分试次；初次信号应复跑并保留两次输出。

`early-end-warm` 必须在完整 `early-end-query-cold` 之后。中间读取会改变共享 64 MiB 解码缓存的内容，单独连续运行两次编译不能验证这一点。先核对 `early-end-query-warm`、`seek-opening-window`，并与 [PostEdit](../Testing/PostEditPerformance.md) 的编辑后视窗、编译并发和预算门交叉检查。

## VI-d：实际播放事件查询（独立的离线扩展）

另选一个新的结果目录，同一套 `Run-Comparison.ps1` 调用额外加 `-RollingOnly`，启用 `-p:RollingProbe=true`。基线需已有 b2 的正式终结查询，候选需有 VI-d 的 `RollingReader`。默认测试和编译不引用该类型，仍可复验以前的版本。以 `Compare-Rolling.ps1 -ResultsDirectory <结果目录> -Repetitions 3 -FailOnRegression` 读回，`-AsData` 输出 JSON；不替代默认的 21 阶段。

只读同一份真实输入，编译开头 0～192、密集段 168960～169056、含 raw 区域 181200～181400 及编辑后的密集段。对 48 kHz 每个短范围，512 / 2,400 / 12,000 帧切片与同版本宽窗逐条比较，含独立终结查询。跨版本核对同一输入的来源表、每条投影消息所有字段、模式、归属、次序和终结标记的流式摘要，以及帧数、事件和末尾数量；二者不能替代全曲独立参考。紧接着单独创建读者计量热查询，不计参考校验、导入及编译、Worker、设备或音频。计时组只枚举计数，保留默认护栏的时间与分配复查条件。
