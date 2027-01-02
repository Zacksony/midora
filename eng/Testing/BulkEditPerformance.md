# 有界批量编辑回归包

配合 [测试分组](README.md) 使用。在仓库根目录用 PowerShell 7、Windows x64、项目锁定的 .NET SDK，使用本机普通固定盘。默认只用独立 CLI 进程、合成项目和临时的程序数据根目录；不启动桌面或音频、不读用户工程、不访问系统剪贴板、不写 dist。另有可选 9KX2 组，仅在显式指定时读取匹配的 MIDI，不修改原件。需要至少数 GiB 可用磁盘；百万 Split 的临时页可超过 3 GiB。不要与其他负载、测试或构建并行压测。

探针退出时清理成功夹具。若保护门或断言失败，查看日志末尾的隔离目录标识；可能保留诊断用的测试数据。可选 MIDI 副本在正常异常展开时也单独移除，进程被强杀、断电或文件系统出错不能保证清理。不要对其他会话目录做批量清理。

## 运行

本轮起建议用 `-Baseline` 显式指定 ORD 三轮 [Full](Baselines/BulkEdit-Full-ORD.json)、[PointPaste](Baselines/BulkEdit-PointPaste-ORD.json) 和 [9KX2](Baselines/BulkEdit-9KX2-ORD.json)。Quick 仍沿用原 16 项对照。Full 的 Partial 三项会检查未选邻居、ID 和起止顺序；9KX2 另核对逐字段摘要 ImportedFields，不能代替完整指纹。原始先后、腾位与旧指纹的差异见[ORD 复核](../../misc/Midora-Same-Tick-Order-2027-01-01/04-Implementation.md)。同一对照不能混用新旧顺序语义。

已留存 [Quick 三轮](Baselines/BulkEdit-Quick-P3-P5.json)、[Full 单轮](Baselines/BulkEdit-Full-P3-P5.json)、[9KX2 三轮](Baselines/BulkEdit-9KX2-P3-P5.json) 的 P3～P5 参照。只保留比较需要的数据，不依赖个人绝对路径；ParentCommit 是实现前的父提交，实际测量的是改动后的 Release DLL，以 ApplicationSha256 标识。后续新增的弱引用诊断不在前两份记录内。9KX2 汇总三次独立测试（逐轮 ProbeBuilds，后两轮额外清理异常退出的输入副本）。单轮只做初筛，尤其是 GC、磁盘和进程峰值。不默认阻断构建、不自动覆盖参照。实测口径、历史与复核见 [P3～P5 记录](../../misc/editing/Midora-Bulk-Edit-P3-P5-2026-12-17.md)。

```powershell
# 直接对照仓库样本
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-Quick-P3-P5.json
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite Full -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-Full-ORD.json

# 改动前保存一个基线，改动后用相同条件复跑并比较
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Repeat 3
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Repeat 3 -Baseline <上一次的results.json>

# 专项、规模曲线与大改动后的整体验证
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite CC -Count 100000
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite CC -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-Full-ORD.json
# EP-02 数值点跨 Lane，使用同一 PointPaste 套件的 results.json 对照
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite PointPaste -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-PointPaste-ORD.json
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite SplitCurve
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite Full -Repeat 3

# 可选：只读本地已知样本，在新夹具副本中测试，不属于 Full
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite 9KX2 -Midi 'D:\MIDI\Huge MIDIs\9KX2 18 Million Notes.mid' -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-9KX2-ORD.json

# 编辑后显示和后台编译（见 PostEditPerformance.md，真实 WPF 离屏，不属于 Full）
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite PostEdit -Midi 'D:\MIDI\Huge MIDIs\9KX2 18 Million Notes.mid' -Repeat 3

# Segment 预览冷/热、缩放和红线（见 SegmentPreviewPerformance.md，自动生成小型 MIDI）
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite SegmentPreview -Repeat 3

# 已有两份结果时不需要重跑
pwsh -NoProfile -File eng/Testing/Compare-BulkEditPerformance.ps1 -Baseline <旧结果> -Candidate <新结果> -FailOnRegression
pwsh -NoProfile -File eng/Testing/Compare-BulkEditPerformance.ps1 -Group Partial -Baseline <旧Full> -Candidate <新Partial>

# 仅自测比较器：中位数、阈值、缺项、次序、指纹、选区和保留内存
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformanceComparison.ps1
```

默认构建 Release。只有已知使用的二进制时才传 `-NoBuild`；此时 HEAD 和工作区状态仅为运行环境，不能证明二进制的来源。报告写入独立的 `.tmp/BulkEditPerformance/<UTC-随机后缀>/`，每轮、每组有原始日志，完成后用 `results.json`。该目录不提交。可另存基线到个人测试档案。不要用未完成的报告比较。`-Count` 取 4,097～1,000,000，保证 Direct Event 等走大选区路径；不是产品下限。4,096 附近切换点另用单测与 C4d sizes 核对。

单跑 P3、P4、P5、CC、P1P2、Extras、Controls、Partial 时，可直接给同一规模的 Full 作基线，自动限定到对应完整组。分离比较器只有显式传入 `-Group` 才限定组。仍严格比较组内的预热、命令顺序、规模、结果和轮次完整性；没找到组则失败。Quick、Full、SplitCurve、9KX2 请与同套件比较，不做隐式裁剪。

## 覆盖面与成本

| 套件 | 默认每项规模 | 入口与负载 |
|---|---:|---|
| Quick | 8,192 | 跨 4,096 边界的短测。音符与 CC 量化、类人化、分割、两类移动、右边界、跨进程粘贴与覆盖、Logical 与 SubVoice。只适合冒烟，不可推断百万级性能 |
| P3 | 1,000,000 | 3 Tick 量化（每三条约一条无需改值）、力度类人化、8 Tick CC 量化（合并约一半） |
| P4 / SplitCurve | 1,000,000 / 10、20、40、100 万 | 间隔 4、Gate 2、每 Tick 一刀，产物为原来的两倍；曲线固定四档 |
| P5 | 1,000,000 | 音符/CC 移动、属性修改、删除，以及音符右边界、水平翻转、结合 |
| CC | 1,000,000 | 独立 CC11，跨实例复制、空目标、全覆盖、剪切再粘贴、同实例候选及进程内旧入口 |
| PointPaste | 1,000,000 | EP-02 独立点跨进程 CC11 → CC74（空目标与全部替换）、CC11 → Pitch Bend（等比）；核对逐个 Tick、编码值、实际选择数、询问次数、撤销/重做与释放。用 `-Suite PointPaste -Repeat 3` 单独运行并与相同套件比较，不改变 Full/CC 历史基线。 |
| Extras | 1,000,000 | 音符和 CC Scale、Batch、复制拖动、音符上下翻转、移调、左边界、CC 水平翻转 |
| P1P2 | 1,000,000 | 音符三种粘贴、密集和稀疏的 CC 跨实例粘贴（间隔 1 和 480） |
| Controls | 1,000,000 | Logical Note、Logical Parameter、SubVoice Note、SubVoice CC 的移动、量化、删除 |
| Partial | 1,000,000 | N 个选中对象与 N 个未选对象交错，音符/CC 移动通过保留选择的包装命令，音符分割在每个刀口有一个旧音符，其中一半同键。逐个核对结果、端点顺序、释放力度、幸存 ID |
| Full | 1,000,000 | P3、P4、P5、CC、Extras、P1P2、Controls、Partial 依次执行，共 55 条结果。需要较长时间，建议先以较小规模试跑 |
| 9KX2 | 1,000,000 | 单独 opt-in。按查询顺序取 MIDI Out #23 上 Project Tick ≥ 168960 且起点在 Segment 内的前 N 个音符，分别执行量化与力度类人化，核对选择、整条源/结果/Undo/Redo 的音符数据 |

9KX2 仅接受上述已知本地文件（144,175,201 字节，SHA-256 `948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249`）；不随仓库提供。哈希从只读打开的同一源句柄计算，确认后才复制；不保存项目。每项从导入重新开始，单列 ImportMs、SessionMs 和 SelectMs（均按 20% 且 100 ms 复核），不含在 DoneMs。Result 是编辑后整个 Segment 的音符数量，不等于选中数量。预热仅使用合成数据。哈希读取与复制将预热系统文件缓存，不当作机器冷启动计时。

## 口径、校验与阈值

- 每轮每组在新进程开始；组内固定操作顺序，每个操作独立项目和命令历史。`warm-` 用 8,192 预热，不计报告。Direct 走真实 .mpk 分页。默认排列为每 4 Tick 一个对象，音符 Key 循环 12～107、NoteOn 90、NoteOff 73；结合用成对相接音符。检查数据在计时之外，反映的是生产命令路径，不是窗口、冷启动、渲染首帧、编译完成或各轨道共享项目的总耗时。
- `DoneMs` 从命令/请求开始到提交完成，含 `PreparationMs`。不含造数据、初始编译、选区输入构造、表达式编译、结果逐项校验和 Undo/Redo。跨实例拆成 `cross*` 发送端和 `receive*` 接收端，后缀 cut 包含源删除、replace 表示全部旧点被覆盖；`same` 为同文档共享槽、`local` 为进程内原入口，二者均只计粘贴。未暴露准备时点的请求 PreparationMs 为 0。`FirstMs` 是首次收到各阶段进度回调的时刻，不是精确分段，受节流影响。
- 对每个操作核对数量、可撤销命令 Undo/Redo 数量、编辑资源释放、选区及正式范围指纹；粘贴另核对完整对象字段。Hash 表示依次写入确定的对象值、顺序、选区及范围字段后的 SHA-256，不包含动态 generation、目录、进程和耗时。未发布选区的指令 Selected 为 -1，不代表 UI 清空了选择。哈希只能发现不同，不能替代独立正确性断言与专项测试。
- 9KX2 另记 `ImportedFields`：按正式源列表写入全部幸存音符的 ID、起点、长度、音高、两种力度，再按命令结果写入选中的 ID；刻意不写两端的同 Tick 序号。三轮必须一致，基线有此项时缺失或不同均拒绝。仅供区分“先后改变”和“赢家或数值改变”；即使该项相同，完整 `Hash` 不同仍失败。旧报告没有该项时仍严格比完整指纹。

- `Allocated` 仅为该进程在操作期间累计 GC 分配（含并行工作）；不等于存活堆。`Peak*Bytes` 是该次编辑预算的高水位，Tree 是各组控制器和自建参与端合计约 40 ms 采样峰值，含预热、装配、校验、释放阶段。预算与进程数值不可相加。每组校验共享槽已释放。会先运行保护自检；触发 6 GiB 工作集或私有字节、系统可用低于 2 GiB、持续异常增长时立即停测并保留失败信息。单命令父端等待上限 600 秒，含准备与验证。
- 默认同样本中位数超过旧值 20% 且绝对增加超过以下阈值才提示：命令/准备 100 ms、Undo/Redo 40 ms、累计分配 16 MiB、编辑工作/驻留/借用各 4 MiB、临时页 32 MiB、整树工作集或私有字节 128 MiB、句柄 50、线程 10。仅为复查触发器，不是产品 SLA；比较脚本可用 `-TolerancePercent` 调整相对阈值，`-FailOnRegression` 把提示升级为失败。不匹配的用例、操作顺序、结果与指纹，或探针失败，始终失败。至少 3 轮，异常在相同机器和电源/磁盘条件下隔离复跑；大幅改变用例、语义或环境时重新留基线。

### 怎么看回收和临时占用

- 每行 `Closed` 是关闭本次编辑数据后、**未强制 GC** 的即时观测，包含校验、测试宿主、待回收对象和之前操作的堆空间。Gen2 是累计次数；Committed 取最近一次 GC 的堆提交统计，不代表所有页面都存有对象。
- 只在**整组全部命令计时和自然状态采样结束后**，对每个参与进程在探针内执行完整 GC、等待终结器、再次 GC。`Participants` 中的 `RetainedManagedBytes` 是此时托管堆观测，按组相加比较，阈值为 20% 且 16 MiB；另存 GC 前后私有字节和堆提交量帮助解释。它不等于泄漏量，也不代表日常进程会立即交还内存。产品及组内各项之间不强制 GC。进程树保护和峰值采样持续到组结束，包含 GC。早期报告缺此指标时只比较双方可用的旧指标并提醒。
- `WallMs` 是从启动该组探针到其退出的总时间，含造数、预热、指纹、回收及日志；不能拿来当一次操作的耗时。若预算高水位、进程树峰值、关闭后自然堆、完整回收后堆的变化不一致，应先单独复跑同组，再决定是否需要做堆分析。
- `Fixtures` 包括预热；`LiveProjects / LiveSessions / LiveDocuments` 是整组结束时弱引用仍可达的对象数，`NaturalEditCacheBytes / RetainedEditCacheBytes` 是当前进程编辑分页读取缓存的两次观测。它们与命令准备预算独立。若提供寿命记录，候选任一轮完整 GC 后的存活计数或编辑页缓存非零会单独告警，不取中位数；配合 `-FailOnRegression` 可阻断。基线有寿命记录而候选缺失则比较失败。非零应查追踪链、终结器与异步任务，不能只凭一次 GC 判断泄漏。

## 以后大改要复用哪些门

先冻结旧二进制和结果，记录版本、磁盘、负载配置、冷热顺序、测量边界和输入文件哈希。运行前审查探针是否仍匹配当前依赖与静默要求；以下是按需选用的独立入口，并非运行 Full 就已经执行。所有重型入口串行。只读文件样本用副本目录输出；不要在用户工作区或正式发行目录复用测试数据根。

| 涉及面 | 在批量编辑包之外补测 |
|---|---|
| 普通编辑、分页、撤销 | [静默 Release 单测](README.md) + [分页、稀疏 ID、Opaque、准备计划](../MemoryStage3Probe/README.md) + [历史与实际项目](../MemoryStage5Probe/README.md) |
| Arrangement 和顶部 Segments | [SegmentPreview](SegmentPreviewPerformance.md)：独立入口，比较内容像素、实际重绘、空闲、热帧和进程峰值；不包含在 Full 与 PostEdit 中 |
| 粘贴、跨 TPQN、跨实例、资源回收 | [C4d](README.md)：先 guard，再 sizes 各受影响族、paste 四路径、matrix、smoke；改协议、所有权、清理或长会话时加 soak。保留 C4 真实平台验收门 |
| SMF、项目保存和重开 | [导入/编辑/回读](../MemoryStage1Probe/README.md)、[持久化](../MemoryStage4Probe/README.md)，另跑导入、导出和 Persistence 测试项目 |
| UI 与编辑后首帧 | [WPF 离屏](../MemoryStage2Probe/README.md)、[9KX2 与后台编译](../MemoryStage6WpfProbe/README.md)。真实窗口、用户操作与实时音频需另行明确授权 |
| 编译、范围、诊断 | [Logical 结果](../LogicalCompiledMemoryProbe/README.md)、[退栈生命周期](../MemoryStage6Probe/README.md)、[Pure MIDI 冷热范围](../PureMidiRangeProbe/README.md)、[大诊断离屏](../DiagnosticPagingProbe/README.md)。关心 Full/Incremental 等价和资源释放，不能只看吞吐 |

扩展：在 `eng/CoordinationProbe/BulkProbe*.cs` 添加场景与**独立**结果断言，将确定性字段纳入指纹，再在 `Test-BulkEditPerformance.ps1` 的 plans 中加入预热和场景。在旧二进制上先固定参照；新增或改变字段含义、输入与计时边界时提升报告 Schema 或用新名称，不能直接覆盖旧记录。若有意改变输出，先用规范或独立参照核实，再分开记录新基线。
