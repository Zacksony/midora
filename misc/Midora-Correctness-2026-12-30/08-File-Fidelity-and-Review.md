# GP8｜未分配轨、文件预检与往返保真

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 05](10-Acceptance.md#uat-gp-05)

**状态：GP8a～d 工程验证已过，[人工 05.a～d](10-Acceptance.md#uat-gp-05-result) 全部通过。** 接 GP2、GP5、GP7。把“本次有无地址”“如何装入文件”“同文件内的竞争”分开验证。只消费正式结果，不能靠导出时回查工程补救错误分配。文件风险修正不改变音频。

[§14.3～4、14.10～17、14.19](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md) · [§19.5.4～9 选轨、Review 与严格门](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md) · [§23.7～8、23.12](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [INV-036、045、052～055、085、118](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) · [未分配的对照](../maintenance/srs-consistency.md#无通道空轨与资源边界复核) · [跨轨对照](../maintenance/srs-consistency.md#共享通道与空轨对照)。

<a id="gp8a"></a>

## GP8a · GAP-SRS20｜在编译出口明确表示未分配

**GP2 实测交接（2026-12-30，当时尚未修复，[GP8 复验见下](#gp8-evidence)）：** [EmptySharedAutoWindowsEncodeBothTracksWithoutPhantomCleanup](../../src/midora-core/Midora.MidiExport.Tests/MidiExportPagedSourceIdentityTests.cs) 中，共享 Auto 的音符、CC11 两段均为 [0,100)，从 0 开始取空请求。编译无 Unit 和通道事件，实际写出后却各有通道初始化。GP2 只检查零占用、零音乐与清理、全部 EOT 为 0；导出专属的 CC91/93 零值例外不是正确期望。GP8a/b 改造时在 0、22、99、100、101 均恢复严格断言：每轨均无任何 ChannelVoice（包括 CC91/93）、无虚构路由，并补上分文件及回读。

1. 从 [FreezeSmfTrackDescriptors](../../src/midora-core/Midora.Compiler/PureMidiCompilation.cs) 追到全量、增量、分页和导出缓存。按本次选轨、范围与路由结果，冻结每条入选轨的身份、原序、名称、组、模式、自身 EOT 和互斥的“实际 Unit / Auto 未分配”。明确未分配不能与分配失败、遗漏描述混同。检查比较器、指纹、缓存失效与所有读取者，禁用地址、上次结果、零哨兵均不算分配。未分配轨不占执行资源、不产生初始化或清理。
2. A、B 共享 Auto，A 仅有 `[110,120)`，B 无段，请求 `[22,96)`。Conductor、A、B 的 EOT 应为 **74、0、0**。分别做部分相交、段在请求前、空请求、空成员与有段成员同组、长度不同和保留尾白。逐轨按真实交集重基，不把全曲终点给所有成员。
3. A 改为相交正长空白段：两轨全选时 B 也有路由，单选 B 时无；正长空白段在 B 本身时单选也有。Fixed 入选仍预留。对照历史恢复承载与原事件、Compact / Preserve、换序、改变选择与反复移动段，不能从事件条数猜路由。

<a id="gp8b"></a>

## GP8b · GAP-SRS20（续）｜随文件归档，不给地址

按 [Q-SRS26 A](../maintenance/srs-consistency.md#q-srs26) 先写版本化结构标记设计及读写对照；这是 SMF 私有结构，**不是项目格式升级，也不是逐条消息来源标记**。检查[导出规划](../../src/midora-core/Midora.MidiExport/MidiExportCompilationCoordinator.cs)、[编码与 BuildMidoraTrackMetadata](../../src/midora-core/Midora.MidiExport/CanonicalMidiFileExporter.cs)、文件清单、冲突预检、README 与 [GP7 双入口](07-Routing-and-Import.md#gp7b)。

| 场景 | 文件断言 |
|---|---|
| 整曲 | 每条入选 Pure MIDI 一条 MTrk；未分配仅有轨名、明确未分配的结构标记、EOT，全在相对 0。无 Port、通道、GS/XG、CC91/93、恢复或清理；已获配组空成员照常写初始化 |
| 按 Port，甲无、乙 6、丙 3、丁无 | 按文件内归一化前的实际编号，`Port 03.mid` 收甲丙丁，`Port 06.mid` 收乙。若最小实际 Port 仅有 Logical，也由该文件归档一次；改选后重新计算 |
| 按 Port，仅选无通道成员 | 只建 `Unassigned.mid`，含 Conductor；没有此类轨不凭空创建文件。 |
| 重新打开 | 按文件实际顺序和合法身份恢复已有组、名称、模式，不恢复缺席成员，不按同名或“都无地址”合组，不因归档文件补段或占用 Unit。新工程身份仍唯一；旧有路由、未知版本、矛盾内容和打散组走 GP7 正反例 |

257 个无段 Auto 组、258 轨：0 个 Unit、259 个 MTrk，回读仍为 257 组，不因无通道请求地址映射。让其中 256 组有参与段应仍可消费（MIDORA2250），第 257 组真正需要 Unit 则 MIDORA2203。按**归档后单文件**测含 Conductor 的 65,535 / 65,536 轨；单 MTrk 数据区 `0xFFFFFFFF` 上限独立，不拆分，不事后挪轨。

<a id="gp8c"></a>

## GP8c · GAP-SRS13｜按实际文件报告 MIDORA2251

[原 36 例](../maintenance/srs-consistency.md#gap-srs13跨轨兼容检查漏报误报且汇总缺少计数)补到实际写出。用 `AppendPureMidiExportCompatibilityDiagnostics` 核对导出编译可见的风险；预检采用编码器同一份计划，把文件专属的初始化与已有位置合并。以最终文件、同 Root、不同 MTrk、同工程绝对 Tick 为单位，保留各轨内部顺序。用按 Tick 归并和有界目标摘要代替全轨两两比较，独立小样本可穷举合法交错作判据。

- 先证明跨轨先后可改变结果。应覆盖：起点恢复 PC 对另一轨 Note On、Bank 对 PC、参数选择对数据、重置对控制、同地址同键关开、模式针对同伴事件、相同目标不同值。纳入实际保留的关音端点和清理。只识别规定模式，不能猜测其他 SysEx 或重复计算音频投影。
- 加上适用的模式与每轨 CC91/93=0。A 在起点 22 写或恢复 80，B 只有同目标初始化 0，计 22 一处。22 上再有其他风险仍一处；38、40 各有两轨写不同 CC11，应合计 **3 处，首处 22**。单测 `[22,38)` 去掉起点风险，38 的普通写入不能触发。没有先后影响的同值零、不同文件、未选轨、同一承载轨内部有序的恢复组不单独报警。
- 每 Root 一条 Warning。先按位置取并集、给出数量和最早位置，再做报告展示上限。不得把两个计数相加或先截断到千条。预检、任务执行、诊断与 README 一致。诊断级别仍是 Warning；严格门看合并结果，不能只看编译首条；不得把严格失败结果交给写出器。默认可导出，严格时发布前整体拒绝。仅风险检测前后同输入文件字节一致，不移动事件、不污染普通编译、播放或 WAV。

<a id="gp8d"></a>

## GP8d · 检查实际交付物和剩余缺口

扩充[协调器](../../src/midora-core/Midora.MidiExport.Tests/MidiExportCompilationCoordinatorTests.cs)、[逐轨编码](../../src/midora-core/Midora.MidiExport.Tests/CanonicalMidiFileExporterTests.cs)、[编码上限](../../src/midora-core/Midora.MidiExport.Tests/MidiExportEncodingBoundaryTests.cs)及[输出事务](../../src/midora-core/Midora.MidiExport.Tests/MidiExportOutputTransactionTests.cs)测试。解析实际产物，与计划逐轨核对；再以 GP7 两个入口重读。对严格拒绝、覆盖取消、尾个文件失败、路径冲突、写入取消，均检查原文件和整个结果集，不留半套新文件。

**交付条件：** 附分文件清单、轨尾、两路回读、风险与性能证据，交人工 05。最后按[主责表](README.md#coverage)逐项标注工程与人工状态；若 GP6 尚未验证，单列 PM-03/04，不以文件链通过代替监听验收。

<a id="gp8-design"></a>

## 需求追踪与设计 · 2026-12-31

基线 `88772d6` 加 GP7，依据 [Q-SRS19](../maintenance/srs-consistency.md#q-srs19)、[25 A](../maintenance/srs-consistency.md#q-srs25)、[26 A](../maintenance/srs-consistency.md#q-srs26)，[ADR-PMIDI-004、007](../midi/Midora-Pure-MIDI-Tracks-and-SMF-Import-Architecture-Decisions.md) 与页首条款。**SRS 同步：无需更新**，实现追平上述规定。接口与文件细节如下，不改变项目、播放、混音、音频缓存、SMF 标准或用户路由选择。

1. 按选轨和正交集冻结每轨 EOT，按本次成功分配的 Root → Unit 表构造 SMF 描述。地址是整体可缺席的二元组，缺席仅限无参与段的 Auto；其他缺席不得降级。描述保留全局 Arrangement 位置（包含穿插的逻辑轨），不用导出子集或 MIDI 轨的序号代替。保留执行事件的现有次序，描述和缺席状态参与正式比较与指纹；无地址轨不请求合成资源。
2. **SMF 私有标记。** 有路由沿用 v2（分文件使用文件内 Port）；v1 按可核实的路由读取。仅无地址写 v3：ASCII `MIDORA`、版本 3、Root/Track 正 ID 各 i64、Root/全局轨位置各 i32、Auto 与 Channel Mode 各 u8、显式种类 u8=1（未分配），随后 u16 名称字节数和严格 UTF-8 Root 名；整数小端，共 36+名称字节数。不含 Port/Channel 字段。仅当有效轨名、这一标记、EOT 全位于 0 且没有其他记录，组和身份一致、连续才采信；未采信者仍交 GP7 按实际文件处理。无地址不参加端口映射。
3. **文件与风险。** 整曲或最小实际原 Port（含只含逻辑事件的文件）一次收齐无通道成员；无实际 Port 才单独归档。冻结输出表供 Review、路径冲突、README、编码与事务共同使用。按实际文件内 MTrk 归属和同一初始化规则复核跨轨先后，保留同轨顺序，使用工程绝对 Tick。编译可见的风险与文件起点取并集，先计数后截断，严格门在写出前执行。无通道不参与。不能改变消息去消除 Warning，不在播放、普通编译或音频导出插入检查。
4. **失败。** 不能分配、超出每文件轨数、可识别的结构矛盾、无效编码、冲突、取消、后续文件失败分别按既有层级报错或取消。验证既有文件不变、无半套输出。只读实际样本；人工用合成小文件，不改原工程。
5. **预检不反写（§12.19.3）。** 同一 Root 只有一个 Unit，整曲和按 Port 均不拆它；同一文件内不同 Root 不比较。仅在导出协调器调用时附加一次性的预检接收端，使用写出器同一份每轨初始化方案。按实际通道投影（含恢复与硬边界）逐 Root 有界归并，只有起点需要并行检查带文件前缀的状态；保留每轨内顺序和状态依赖，再归约成「首个工程 Tick、不同 Tick 数」。正式结果只带编译可见的诊断；预检在原诊断位置替换本组汇总，不展开大规模重复诊断。导出任务的严格门、Review、README、任务返回读同一份合并序列。若只有文件前缀引发风险，编译成功、严格预检失败；若编译自己已被严格门拦下，仍返回完整合并提示。普通编译、回放、音频导出均不创建该分析。
6. **任务交接与取消（§14.4.4、14.17～18、19.5.6～9）。** 从桌面准备阶段一路传递本次任务的取消令牌，支持安全取消范围扫描、归并、逻辑枚举与诊断冻结。接受相等起止；在精确输出目录下用公共固定模板展示完整整曲目标，按 Port 由预检列出全部最终文件。允许新目录，Review 不创建目录，拒绝非法路径或文件阻挡；重新预检不沿用授权。
7. **稀疏轨资源。** 有地址但没有内容的成员仍须逐轨输出初始化；不能按 EOT=0 略过关音或在 SMF 查询里把真实文件内容裁掉。仅对编译器自己的全分页 Pure 投影，按冻结 ID 索引直接返回已排序、受页记录数与 payload 上限约束的通道和 opaque 页；索引按轨计入保留量。驻留与通用归并缓冲按需增长，不为每条空轨分配满页，不改变排序上限和外排阈值。
8. **严格拒绝时的预览。** 实测原严格编译只交付失败诊断时，按 Port 的待写清单退化为仅 README。按 §12.20.2、§19.5.6～9，在只有 Warning 拦截且确实请求 Review 时，允许预检接收端留一份只读拓扑（已决定的纯 MIDI 轨描述与逻辑范围结果中实际出现的 Unit），仅用于显示路径、冲突与归档。沿用同一次正式编译和同一范围算法，不衍生第二套音乐结果；部分结果仍无音乐，不送编码器、不创建目录。结构或资源等真实 Error 时不猜测缺失路由。

<a id="gp8-evidence"></a>

## 工程记录 · 2027-01-01

`88772d6` → GP7 → GP8 工作区。Windows x64 / .NET SDK 10.0.404，Release，静默套件与另行授权的实窗分列。**SRS 同步：无需更新**。落实页首条款及 Q-SRS19、25、26；已在本页记录内部描述、结构字节、预检与资源策略。v3 仅为 SMF 有界结构扩展，既有 `.midora` 格式和音频协议不变。

### GP8a/b · 实际地址和输出

- 修前 [8 个范围与路由用例](../../src/midora-core/Midora.MidiExport.Tests/MidiFileFidelityTests.cs) 有 7 败；例如未相交的远处段把本应为 0 的轨尾错误拉到 74，缺席地址会把未启用的 Fixed 字段写回文件。修后对应请求 EOT 为 74 / 0 / 0。[GP2 暂留例外](../../src/midora-core/Midora.MidiExport.Tests/MidiExportPagedSourceIdentityTests.cs)已去掉，0、22、99、100、101 处取空范围均只有结构、无通道初始化。正长空白段与无段、选子集、改序、移段、全量与增量另作对照。
- [读回](../../src/midora-core/Midora.Application.Tests/MidiImportFidelityTests.Unassigned.cs)修前 4 例中 2 败。现已核对 v1/v2 兼容、v3、无效载荷、矛盾版本/路由/分组与 ACB 回退。[257 个 Auto 组、258 轨](../../src/midora-core/Midora.Application.Tests/MidiImportFidelityTests.EmptyGroups.cs) 无段时用 0 个 Unit、259 个 MTrk，重新打开还是 257 组；256 组真正参与时仍可用（MIDORA2250），257 组参与时 MIDORA2203。
- [归档与事务](../../src/midora-core/Midora.MidiExport.Tests/MidiFileFidelityTests.Archive.cs)：Compact 与 Preserve 在该上下文分配相同。Fixed 优先预留，编译本身从最小可用 Unit 分配；无需导出器第二次改址。全选甲乙丙丁，Port 03 收甲丙丁，06 收乙；只选甲丁则仅 `Unassigned.mid`。最低 Port 仅有逻辑事件时仍随其一次归档。每文件含首轨计 65,535 实写成功，另一 Port 独立；65,536 在预检失败。保留 MTrk 超限、长间距填充、拒绝覆盖、非法目录、尾文件故障和中途取消对照。
- [混合快照](../../src/midora-core/Midora.Compiler.Tests/LogicalCompiledMemoryOracleTests.cs)最初 4 个旧常量不符，单独对照了基线和候选：逻辑轨在前时旧两条 SMF 位置 0/1 应为 1/2；地址从平铺字段改为可缺席 Unit，例中仍为零基 (2,3)。只更新受此影响的 mixed 常量。全曲及截入消费者顺序摘要各 9,550 / 300 条相同（SHA-256 前缀 `52d1c759087c` / `b710bb0e67d6`）；连同查询、统计、分配及诊断等另核对 19,082 / 588 项一致（`e6260bc5e1b4` / `c811218d0657`）。不要求错误的描述和相关指纹仍相同。

### GP8c/d · 风险和发布

- [原 36 次编译对照](../../src/midora-core/Midora.MidiExport.Tests/MidiFileFidelityTests.Order.cs)：改前 12 组中 10 组失败。改后 Fixed / Auto 均识别工程起点恢复 PC、直接 PC 与同伴开音，识别 Bank 与 PC；相邻 Tick 不算，右界处排除的源 CC 不算，38 与 40 分别计数，普通播放不加此警告。另测[模式和通道依赖](../../src/midora-core/Midora.MidiExport.Tests/MidiFileFidelityTests.Dependencies.cs)：多组交错时预检按组读原始消息，模式历史只带同一活动区间最后一条，音频恢复不作文件写入；发布前按全局稳定顺序排列，临时模式数组不再由分页源继续持有。
- [文件合并与严格门](../../src/midora-core/Midora.MidiExport.Tests/MidiFileFidelityTests.Preflight.cs)：05.d 旧提示首处 38 且无总数，现为 **3 处，首处 22**。同一输入在修正预检前后风险文件、无风险文件各自字节一致，摘要前缀分别为 `1FD067ABDCCC`、`6CB8EC0A6AA2`。额外测试发现按 Port 严格失败时清单只剩 README；修后混合轨两种终点下完整列出 Port 01、06 与 README，控制归档且不交付音乐、不创建目录。
- [穷举小样本](../../src/midora-core/Midora.MidiExport.Tests/MidiFileFidelityTests.Oracle.cs)：从实际文件读出三轨写入，125 种输入分别枚举保序交错，90 种有风险，逐次一致。另验超过 Int32 的紧凑诊断中插入与替换、尾部随机访问。[外排与边界](../../src/midora-core/Midora.MidiExport.Tests/MidiFileFidelityTests.Boundaries.cs)覆盖同 Tick 131,075 条消息与跨页 2,049 个风险 Tick，各位置只计一次。
- 资源对照（单次、仅说明问题量级）：同一共享组 256 成员，仅一条有内容。旧写法每条空轨也分配满页缓冲。驻留编码累计分配 1,108,395,376 → 1,057,088 B，100.02 → 2.07 ms；分页 2,924,157,824 → 847,864 B，386.07 → 1.89 ms。1、64、256 成员分别逐份比对同路径前后 SMF 摘要相同。候选单测到 4,096 成员分别约 17.0、13.3 MB。累计分配不是进程峰值；不能外推成所有 MIDI 的加速比。

### GP7 → GP8 · 用同一份输入核对 9KX2

- **原对照失败，保留。** [PureMidiRangeProbe](../../eng/PureMidiRangeProbe/README.md) 原基线与候选直接各自导入时，第一对 `full-cold` 就报输出不同。40 条段中恰有 14 条从 208898 到 208899，都是 Tick 208898 上含真实点的派生轨，汇总 Info 首处 MTrk 4。全曲规范事件数 36,003,396 → 36,003,570。在隔离副本里只将这 14 条段恢复原长，计数与终点随即复原；按来源和类型查出差额 **174 = CC 140 + Pitch Bend 28 + Program Change 6**，全部是直接消息，不是 Root 清理，也没有多开音。原输入文件不改写。不能要求再次截掉这些消息以换取旧比较器通过。
- **分开比较。** 先保留[导入本身的成本](07-Routing-and-Import.md#gp7-evidence)，再给基线的编译、播放程序集配上相同的 GP7 导入逻辑（只替换测试副本的 Application、Midi），用修正后的同一工程语义测 GP8。常规和 `-RollingOnly` 分别跑 `Run-Comparison.ps1 -Repetitions 3`；候选带校验，分别跑 `Compare-Results.ps1`、`Compare-Rolling.ps1` 加 `-FailOnRegression`。进程树 8 GiB、系统余量 2 GiB，串行，不调整判据。第一轮同输入 18 项输出、21 个阶段与 72 组滚动窗通过；最后版本另测。

| 最终版本原次序三对，中位 ms | GP7 输入下的旧编译 / 播放 | GP8 | 累计分配 MiB（前 → 后） |
|---|---:|---:|---:|
| 导入（探针口径） | 20,049.04 | 20,471.07 | 400.59 → 401.11 |
| 冷全编译 | 48.45 | 39.81 | 11.60 → 11.58 |
| 密集区首次查询 | 877.83 | 810.38 | 132.62 → 132.63 |
| 密集区重复查询 | 229.18 | 263.96 | 75.18 → 75.18 |
| 编辑后增量 | 357.34 | 440.87 | 44.58 → 44.57 |
| 编辑后查询 | 165.34 | 169.23 | 84.61 → 84.61 |
| 密集区滚动 512 / 2400 / 12000 帧 | 349.10 / 115.50 / 111.14 | 325.76 / 149.83 / 101.92 | 两版均 23.07 / 38.03 / 42.02 |

- 18 项范围结果一致；21 个阶段、72 组滚动窗均未触发原有复查线。两组测试进程树工作集分别最高 735.7、795.8 MiB。**不等于所有阶段都变快。** 密集区 2,400 帧滚动在两轮各三对的顺序中都更慢；最终三对两版每次均为 4 窗、90 次解码页请求、254 次片段复用、无冷页与容量回退。另按相反顺序与同计划重复读取复查。
- **顺序复测。** 不变更版本及样本，三对都改为先候选后基线。72 组滚动窗仍无复查项。上述密集区每次 91,766 条、39,881,032 B，基线三次 163.00 / 148.52 / 123.74 ms，候选 139.52 / 129.33 / 169.43 ms；中位数反为 148.52 → 139.52 ms。不能把此前差异简单外推为稳定退化，也不能据此称有提速。
- **同计划补测。** 在隔离副本中按候选、基线、基线、候选启动 4 个进程。每组先与独立参考逐项比较，再在同一计划下各建 12 次新滚动读取器，计时取满所有窗口，每次核对条数；计时不含摘要计算。按同一场景的摘要、事件数和读取统计完全一致。每版本合并全部 24 次，密集区中位数 101.16 → 105.46 ms，编辑后 99.67 → 103.85 ms。单进程各 12 次的密集区中位数按运行顺序为 94.83 / 100.14 / 102.72 / 115.06 ms。小幅差距仍应保留观察；进程间波动较大，未定位到稳定的额外读取开销，不能归因于某种具体运行时行为。
- **普通范围预警和同序重跑均保留。** 交换为候选先跑后，18 项仍匹配，密集区热查询 265.21 → 281.83 ms、编辑后增量 365.28 → 374.71 ms；21 项中只有 `seek-opening-window` 触发原有时间条件（同时高于 30% 和 100 ms），比较器按预期返回 1。原次序该项中位数 166.49 → 210.31 ms，反序三对为 188.76 → 292.28 ms，差 103.52 ms。保留上述结果，另建目录，同一程序集、仍先候选，三对完整重跑，18 项仍匹配、21 项无复查项，首窗 187.63 → 167.83 ms。该组基线 187.63 / 295.18 / 176.73 ms、候选 167.83 / 164.34 / 286.07 ms。两轮两版首窗累计分配中位数均为 75.18 MiB。
- **首窗专项。** 隔离复用 `PureMidiRangeProbe` 的导入、两次全编译、开头与密集窗、两次自然终点请求，固定 `[168960,169056)`，每进程对同一结果读 20 次。按候选、基线、基线、候选各单跑一轮，默认和仅诊断子进程使用 `DOTNET_TieredCompilation=0` 各四进程。160 次均 88,704 个事件、44,508 个 Note On，末端关音计数为零，摘要 14672552802011266321。默认首读依次 364.77 / 293.27 / 213.53 / 156.09 ms，调用线程 CPU 约 375 / 266 / 219 / 156 ms（系统计时有量化），GC 暂停均为 0；所有 40 次中位数基线 83.41、候选 77.34 ms。取消分层编译的对照组首读 78.02 / 74.03 / 70.82 / 74.94 ms，所有 40 次中位数基线 74.10、候选 76.17 ms。两版都对预热条件敏感；未复现 GP8 特有的持续性退化。该对照不证明具体 JIT 方法、不替代默认门，也不是设备起播延迟；正式运行配置未变。

### 合验范围及交接

- Windows x64，SDK 10.0.404 / .NET 10.0.16。Release 逐个运行 `dotnet test`，`Category!=Interactive`，两个交互环境变量均为 0，进程树单跑守护、测试子进程处理器计数为 2。Common 78、Midi 54、Application 1,958、Compiler 975、MidiExport 190、Persistence 340、Playback 322、AudioRender 51、Desktop.Presentation 721、Desktop 920：共 **5,609 通过、0 失败、0 跳过**（筛选后）。此数是测试入口数；默认不带外部输入的 opt-in 入口不当作实曲通过，额外输入另列，不累计重复执行次数。
- [桌面离屏回归](../../src/midora-desktop/Midora.Desktop.Tests/WpfInteractionRegressionTests.cs)覆盖主题、虚拟列表、非重复 Port 选择、实际输出名及严格阻断。另在授权下用隔离 WPF 进程加载标准目录的界面和主题，按最小尺寸实际打开 5 次弹窗：参数窗 590×520、Review 680×460（三次）、Port 映射 660×340。控件内触发检查了非法起止不关窗、仅选甲丁、覆盖授权后取消或确认、已有内容保持原样、严格时 Start 禁用且 Go to Source 返回定位请求、未映射的端口需指定目标才能确认。没有注入系统输入；只验弹窗返回，不把主窗最终导航或用户手感记作人工通过。
- 离线 BASS 另跑 **17 例，全部通过**。eek + gm dls remastered version 2.1 alternative、Cyber Night + i2D4BM-NoFx 只读原配样本。[真实通道状态](../../src/midora-audio/Midora.Audio.Bass.Tests/BassMidiRendererIntegrationTests.ChannelState.cs)：11 个指定切点及相邻 Tick 去重后分别为 15、16 处，9、16 个 Unit，各 19 字段，合计 7,429 个比较键。从头为基准，起播、跳转、初始静音与播放中切换均无差异。另含 Cyber Night 第 1 通道、合成共享控制、逻辑预卷与映射、[逻辑有效音色跨消费者](../../src/midora-audio/Midora.Audio.Bass.Tests/BassMidiRendererIntegrationTests.EffectiveTimbre.cs)。守护采样进程树工作集峰值 4,536,246,272 B、私有字节峰值 550,608,896 B。未使用 WASAPI、未录音，状态对照不是听感验收。
- 标准 Release 目录 `src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64` 已更新。SHA-256 前缀：`Midora.dll CE8F18A89C70`、`Midora.Compiler.dll 29B6F6CBA3C0`，配套 `audio-worker/Midora.Audio.Bass.Worker.exe F05F11CB5B64` 沿用 GP6。已用该目录的程序集复读 `outputs/GP78-20270101/` 下四份合成 MIDI、三份工程，与独立验证构建比对一致。样本不随源码发布。[05.a～d](10-Acceptance.md#uat-gp-05-result) 已由用户确认通过。
- 兼容边界：v3 是无地址轨的私有 SMF 标记；不能指望不识别它的旧读者保留分组。第三方播放器仍可能以不同顺序处理并列的跨轨事件，MIDORA2251 只提示，不替用户改音符或控制值。[旧工程的导入损失](07-Routing-and-Import.md#gp7-evidence) 需要重读原 MIDI，不根据猜测重写工程。
