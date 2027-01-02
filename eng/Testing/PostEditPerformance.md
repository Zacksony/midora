# PostEdit：编辑完成后用户还要等多久

与 [批量编辑命令回归](BulkEditPerformance.md) 互补。Windows x64，PowerShell 7.2+、锁定 SDK。以同一 9KX2 夹具做最终画面、编译、任务和资源检查，不属于 Quick 或 Full。全程只读样本，无窗口、系统剪贴板、音频或发布。只在稳定空闲机器上**串行**运行，不与其他套件、构建或游戏并行。运行前确保磁盘有数 GiB 可用空间。

```powershell
# 仓库根目录，按实际路径替换；一轮仅为初筛，一旦有信号请复测
$midi = 'D:\MIDI\Huge MIDIs\9KX2 18 Million Notes.mid'
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite PostEdit -Midi $midi -Repeat 3 -Baseline eng/Testing/Baselines/PostEdit-ORD.json

# 复核已有结果，无需重复导入
pwsh -NoProfile -File eng/Testing/Compare-PostEditPerformance.ps1 -Candidate <新results.json> -Baseline <旧results.json或摘要> -FailOnRegression
pwsh -NoProfile -File eng/Testing/Test-PostEditPerformanceComparison.ps1 -Report <完整results.json>
```

- `-Suite PostEdit` 对应 [运行器](Test-PostEditPerformance.ps1) 和 [专用探针](../PostEditProbe/Program.cs)。要求与 9KX2 一致的 SHA-256 和长度，不接收自定义 Count。默认先构建 Desktop、再编译探针并核对复制的产品 DLL 哈希；`-NoBuild` 仅用于显式复用已知探针。静默离屏使用产品的控件与 Dispatcher，不启动主程序。探针只借测试程序集的内部访问权限，产品无需依赖测试代码。
- 可对**本地可信**的普通 Release 冻结构建做同机对照：单独运行 `./eng/Testing/Test-PostEditPerformance.ps1 -Midi $midi -Repeat 3 -ReferenceDirectory $subject`，其中 `$subject` 是 [New-PlaybackBaseline](PlaybackBaseline.md) 生成且含 subject.json 的目录。不能与 `-NoBuild` 混用。先核对构建种类、SDK 和根目录全部 DLL 清单，再用当前探针源码生成独立的中间文件与输出，复核探针旁复制的每个 DLL。此校验防止混用产物，不是验证第三方包可信度。原始报告区分产品和探针的提交、改动、身份；摘要仍沿用现有 6 个产品哈希及探针哈希。
- 冻结对照也运行全部 9 个模式、原守护和同一比较器。先保留对历史基线的原判，再比较同机同环境下两份完整报告。若两版本同向偏离历史画面指纹，只能说明当前对照不能把差异归因于本次改动，不能据此覆盖原基线或宣称历史检查通过。
- 每个模式重开独立子进程，Windows Job 6 GiB 私有提交上限；约 100 ms 检查进程树私有字节、工作集和系统可用内存（至少 3 GiB）。这不是逐瞬间峰值。输出在 `.tmp/BulkEditPerformance/PostEdit-<随机值>`：每次保留 guard 和子进程 stdout/stderr；总表 `results.json` 每个模式后更新，有缺失时不可比较。原始日志含本地路径，不要提交；进程被强杀后可保留现场，不清理其他会话。

本轮起同机显式对照使用 [PostEdit-ORD](Baselines/PostEdit-ORD.json)。[早期 R1～R5 参照](Baselines/PostEdit-R1-R5.json)仅用于历史回查。ORD 使稀疏移入后的显式顺序及相应 canonical 摘要改变，不能将这些差异当作测量噪声或删掉校验。见[独立预期与前后对照](../../misc/Midora-Same-Tick-Order-2027-01-01/04-Implementation.md)。

## 场景口径

与产品一致，只在每次 `PrepareEdit` 期间附加批量资源上下文，命令返回后释放该上下文。已发布页仍按实际寿命计量。不要将导入、编译、首屏或局部查询一起包进准备作用域，否则会屏蔽普通查询的窄时间快速路径。

MIDI Out #23，1,824,636 条 Direct Note。Tick ≥ 168960 取至 193536（1,382,908 条）；**按正式枚举取样，不按屏幕像素选样**。批量命令按现有碰撞规则筛除，不能假定编辑后仍有相同数量。内容宽度 1024，固定 8 DIP 键高，96 DPI，Grid 192 Tick。两类控件共同运行，比较的不是同一时刻内串行绘制两次的总和。

| 场景 | 覆盖 |
|---|---|
| human、quant | 取前百万，固定种子 123 的力度 ±5 或 3 Tick 量化。隔离编译（会话延迟 15 分钟，离开时取消）；编辑前后分别看 1024/4096/8192/16384/32768 Tick，撤销、重做再看 8192。含 0.125 px/Tick 的两侧；各修订组之间清成品瓦片，不清操作系统与值页缓存。|
| edge | 末段全部 Gate +1，越过边界。先测编译，再看 8192/16384 以及 >104 万正式选区下 8192。|
| move、sparse | +256 Tick，全部或隔个移动，包含跨 Segment 尾和交错覆盖，独立测编辑、Undo、Redo 的后台编译。|
| boundary | 百万类人化后额外插一条长音，恰好止于边界，再做越界 1 Tick；每次都核对撤销。|
| concurrent、unselected | 先预热编辑器再交错移动；带或不带正式选区，与真实后台编译及概览并发，校验时间交集。选区 ID 准备与命令分开计，按应用方式延后 100 ms 建选区索引。|
| burst | 同一组三个控件，连续 10 次 Undo/Redo 并换缩放；最后的音符、力度、概览与独立冷建对比，再核对最后修订编译和后续撤销重做。|

涉及 Direct MIDI 编译范围、Content Pack、解码页预算或缓存淘汰变更时，另串行运行 [Pure MIDI 范围对照](../PureMidiRangeProbe/README.md) 并用其 `Compare-Results.ps1` 核对。特别注意先读完整短范围再重复编译；这里的九组渲染工作负载不能替代该顺序。

## 读结果

- 可用原始报告每行的 `memory` 对照 `guard.jsonl`：`managed` 是采样时尚未回收的托管字节，`lastGcCommitted`、`lastGcHeap`、`lastGcFragmented` 是上一次 GC 的快照，不是此刻工作集或存活集。对照各代 GC 次数、自然关闭与核验回收后的差异，不得只看总分配量判断泄漏。同一报告中所有子进程必须运行相同的程序集与运行时；比较器另查每个编译修订的场景顺序。
- `commit.ms` 是命令准备加发布，`concurrent` 提交前为视图构造压缩 ID 选区所花的 `packingMs` 单列、不计入该值，**不等于**画面显示。`notes/velocity.ms` 从提交视窗范围到首个完整可见合成帧，约 10 ms 轮询；不含导入、冷建控件、测试哈希计算。以产品合成帧的投影、瓦片、选择代次判定，不能用任意已绘制像素代替。`settled.ms` 还包含邻近瓦片、待算指纹和并发的选区指标。禁用浮动工具以排除 UI 遮挡；最后光栅取 SHA-256，不测 GPU 出屏和真实鼠标到屏延迟。
- `selection.ms` 是完整指标及可选几何的构建，非高亮首见。`overview.ms` 是两个通道的计算，核对 NoteOn 列摘要。`range0/1` 表示通用局部查询；`displayFirst/Repeat` 表示时间优先查询，另测起点查询 `onsets`。查询在同一修订依次执行，不能当作独立冷启动。
- `compile.ms` 从命令返回至该修订成功发布，含后台去抖。对比冻结的 canonical fingerprint、NoteOn、事件数，非全量 MIDI 写出；不依赖未来手动开始播放。并发校验只保证工作时间段重叠，不代表线程每个 CPU 周期都在同时执行。
- MiB 区分进程树峰值、编辑工作/暂存/临时峰值和托管累计分配（含同期其他线程）。各场景检查缓存、编辑预算和关闭后计数，泵送 Dispatcher 和强制 GC 后用弱引用查持有者，不用强制 GC 后的低值代替实际峰值。内存计数不涵盖全部系统原生/驱动内存。
- 比较器默认按同机中位数给出信号：比参考同时增加 >30% 且超过 100 ms 或 96 MiB；human、quant 编辑后 8192/16384 分别设 350/600 ms，boundary +1 编译 300 ms，concurrent 编译 1000 ms。性能信号加 `-FailOnRegression` 才触发非零退出；正确性或预算问题始终失败。机器/DPI/框架/字体/调度变化须独立复核，不静默换参考或改阈值。
- 只对完整、复核过的报告手动提取 `Compare-PostEditPerformance.ps1 -Candidate <results.json> -AsBaseline`，保留二进制身份、环境、摘要和中位数，不携带用户路径。旧工程 HEAD 不是已修改二进制身份，须核对 Product 和 ProbeSha256。变更场景或测量口径须版本化，不能冒充历史对照。实现及实测见 [R1～R5](../../misc/editing/Midora-Post-Edit-R1-R5-2026-12-18.md)。

<a id="ep2-layers"></a>

## EP 批次 II：独立图层探针

EP-07 的导入 → Arrangement/顶部 Segments 独立走 [SegmentPreview](SegmentPreviewPerformance.md)，可从同一 `Test-BulkEditPerformance.ps1` 入口调用，不依赖 9KX2。

下列模式复用本工具的离屏 WPF 宿主和 6 GiB 进程树 / 3 GiB 可用内存保护，不修改上面的九场景报告协议或门限。每次用新输出目录，上一条完成后再跑下一条；结果在各目录的 `child.stdout.log`（逐行 JSON）和 `guard-result.json`。用普通 `lane`、`light` 计时，勿混用采样进程的耗时。

```powershell
dotnet build src/midora-desktop/Midora.Desktop -c Release
dotnet build eng/PostEditProbe -c Release
$probe = 'eng/PostEditProbe/bin/Release/net10.0-windows/win-x64/Midora.Desktop.Tests.dll'
$run = '.tmp/ep2-' + [guid]::NewGuid().ToString('N')
dotnet $probe guard "$run-lanes" synthetic lane
dotnet $probe guard "$run-stress" synthetic lane-stress
dotnet $probe guard "$run-alloc" synthetic lane-alloc
dotnet $probe guard "$run-light" $midi light
```

- `lane`：10、1 万、100 万点，同分布、1024 × 200 DIP，Tempo 点线同层，逻辑参数、模板 CC、Direct CC 分别开关辅助线。cold / warm / revision（只换工作区版本）/ zoom / pan 共 105 个画面。按 kind、count、enabled、phase 比较 hash；首块与可见四块就绪时间是离屏观察值，约 2 ms 轮询加绘制开销，非显示器呈现时间。无单独线层为 −1。gaps 是没有任何辅助线的观测帧数，newTiles 包含点及预取，不是重建线数。lane-cpu 单试末块准备及绘制，不与整帧相加。
- `lane-stress`：每组 48 次连续更新，切比例、位置、版本与开关；核对无关更新首帧、线缓存对象身份及真实编辑后的最终画面与重新冷绘一致。记录在途峰值、离屏步进 p50/p95/最大值。仅对已经实现无关更新复用的版本执行。每轮查看退出码、complete 标志、保护器和 stderr。
- `lane-alloc`：仅本进程监听运行时 GCAllocationTick，按类型输出抽样次数（不是对象总数或精确字节）。仅诊断异常分配，不作性能判断。
- `light`：固定 9KX2 #23 的四档视窗，交替开关，5 轮、每组 60 次平移。首轮单列，后四轮取中位数。检查哈希稳定、开关确有差异；区分单瓦片工作量、首见、稳定、缓存、平移耗时和全进程分配。representative 是额外的逐音符等工作量对照，用于比较同格后写与峰值，不是正式画面耗时。
- 同探针对照没有亮度 API 的历史构建时，只对该探针编译传 `-p:MemoryProbeReferenceDirectory=<旧版桌面Release绝对目录> -p:BeforeVelocityLight=true -o <单独目录>`，只测 `lane`，不可覆盖正式候选程序。保持运行时、机器、字体、DPI 和输入不变；完整结果和人工检查见 [批次 II](../../misc/Midora-Editing-and-Playback-2026-12-21/10-Batch-II-Implementation.md)。
