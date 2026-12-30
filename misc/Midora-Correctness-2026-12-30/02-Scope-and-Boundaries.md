# GP2｜先确定谁参与，再决定恢复和清理

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 02](10-Acceptance.md#uat-gp-02) · [下一阶段](03-Channel-State.md)

**状态：已实施，[工程复验](#gp2-evidence)见下，与 GP3 联合[人工 02](10-Acceptance.md#uat-gp-02-result) 已通过。** 输入为工程索引、参与轨集合、消费范围和生命周期，输出为可信的可编译上下文、准确诊断、资源峰值和边界。**打开时检查关系是否可信，编译时检查选中内容是否有效，回查历史不等于参与本次发声。**

[原反例 01～04](../maintenance/srs-consistency.md#gap-srs01usage-引用与工程包读写不一致) · [空轨与范围](../maintenance/srs-consistency.md#无通道空轨与资源边界复核) · [终点 25](../maintenance/srs-consistency.md#gap-srs25同一-root-结束时的-cc120-随请求终点变化) · [§12.3～6、12.10、12.19 编译范围和诊断](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) · [§23.7～8 Root 生命周期与分配](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [INV-004、051～053、062、073](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。

<a id="gp2-design"></a>

## 实施前追踪与设计记录（基线 d51fe12）

- 工程结构的依据是可信的类型化索引；打开和保存都在采用或发布前校验。关系矛盾拒绝，不用损坏占位掩盖；可信索引下单个对象不可读仍按原有局部隔离规则处理。内存中绕过打开的非法参与关系由语义校验报 Error，阻断正式结果。没有模型、格式、保存归属或迁移变更。
- 编译先取显式参与轨，再按其成员段生成本次共享生命周期。相接连通，半开正交集才活跃；历史源只供状态与共享单元，不因回查而进入本次空声部或重叠诊断。空请求仍做结构与定义校验，保留 Fixed 预留和合法文件结构。增量与全量共用同一规则，不按监听状态改变集合。
- Pure MIDI 的真实连通区间末端或正长消费截断处，由编译器统一产生必要关音、一次 All Sound Off、状态清理；用户显式事件不去重。分页和连续数据、全段和分窗读取必须一致。可听差异限已确认的范围与边界修正，不给 Logical 普通 Gate 新增强制静音。
- 本轮只落实已裁定的 GAP-SRS01～04、25；不重定义 GP3 的状态值、GP5 的文件恢复载体、GP6 的监听规则或 GP8 的未分配轨文件表达。用户人工 02 与 GP3 合交。
- 旧读者复核补充：分页结果保留的是计划和延迟查询，不能继续引用可编辑轨的活动集合。实测改动兄弟轨 PC 后，旧结果重新查询时读到了新值。计划冻结时复用领域编译快照的写时复制根，仅保存所选 Pure 轨道及 Root 和段头，不复制分页记录或另持整个可变工程；旧结果能在原分页源有效期内独立读取。派生音频片段标识改用 V6，不沿用旧清理语义的 PCM。
- 消费入口复核补充（GP2a）：Segment 预览沿用源轨的 Usage 身份和可信占位，不能为实际轨另造正常绑定。音频导出只预先排除合法未绑定空壳，已选的异常绑定也须送到编译校验。按 §15.2.3、§15.17.5 缺少或错误类型的父引用阻断整个任务；按 §16.19.3、§15.13 保留可信索引下对象损坏的逐输出失败，不能把失败误报为“空范围”或跳过损坏轨。不变更渲染格式、监听和独立文件发布规则。

<a id="gp2a"></a>

## GP2a · GAP-SRS01｜工程包、编译、保存共用引用约束

- 按 [§7.12 Definition / Usage 损坏](../Midora-SRS-Initial-Release-v0.1/07-Event-Instrument-Library-and-Definition.md)、[§16.9.3、16.17～19 索引和占位](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md)复核 [project.json 索引](../../src/midora-core/Midora.Persistence/PackageStructureCodecsV1.cs)、[OpenAsync / ValidateArrangementGraph](../../src/midora-core/Midora.Persistence/MidoraProjectPackageV1.cs)、[编译校验](../../src/midora-core/Midora.Compiler/SemanticValidator.cs)。Usage 指向的目标必须存在于 Definition 索引且种类正确，不靠名称、正整数或两个错误字段互相印证。
- 沿用 [ReplaceEntryAndUpdateManifest](../../src/midora-core/Midora.Persistence.Tests/ProjectObjectProtobufV1Tests.cs) 造三个 Format 4 副本：合法、索引和对象均指向不存在项、两者均指向 Track。后两份校验和正确也必须拒绝采用；原会话、文件占用、Undo、源包不变。绕过打开直接编译非法参与轨应报结构 Error，无可消费结果；校正[旧的非阻塞断言](../../src/midora-core/Midora.Compiler.Tests/DamagedPlaceholderCompilationTests.cs)时保留其余正反例。
- 区分合法未绑定空壳、未引用定义、索引可信的局部文件损坏占位、失联参数 Lane。占位不按名称补绑，不放宽保存门。用合法包做打开、另存、再开及旧格式只读回归，不借机升级格式。

<a id="gp2b"></a>

## GP2b · GAP-SRS02｜显式选轨先于区间合并

[BuildLogicalUsageIntervals](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs) 只用本次纳入的成员建立共享 Usage 的连通区间；同法检查 Root。保留预卷导致的实际提前和同一生命周期的历史。非隔离 `A=[0,40)`，B 起于 39、40、41 各长 40：只选 A 的清理都在 40；选两轨时分别连到 79、80、或分成两个区间。只选 A 请求 `[45,55)` 不因未选的 B 产生恢复或清理。改轨序、只移动 B、切换选轨集合、新增/删除连接段后增量都与全量一致。**Mute 不等同于显式排除。**

<a id="gp2c"></a>

## GP2c · GAP-SRS03｜把诊断集合与历史集合分开

检查 `CompileCore`、`SelectRangeInstances`（取代 `IsHistoricalSharedUsageStateSource`）、空声部和 Overlap。段 `[0,480)`，实例 `[0,10)`，另加 `[2,10)` 做重叠组；`[10,30)`、`[120,240)` 不因已结束实例报 MIDORA1225/2201，`[9,11)` 是阳性对照。分别验隔离开关、Reject、Warn、Warning-as-error、只预览选中声部。另造历史控制仍有效的非空声部，证明没有通过删历史、提早释放共享 Unit 消除误报。有效定义校验、越界源点和断裂 Lane 沿用 [Q-SRS03～06 对照](../maintenance/srs-consistency.md#首轮静默复核)。

<a id="gp2d"></a>

## GP2d · GAP-SRS04｜空请求不是极短片段

- 正长度交集才参与：`max(start,a) < min(end,b)`。实例内部 `[5,5)`、已结束但能查历史、`[0,0)`、Auto 成员段 `[0,100)` 的 0/22/99/100/101 各取空请求。无实例音乐、空声部/重叠、虚假活动关音或峰值；Auto 不分配，已入选 Fixed 仍预留。非空白和空白的**正长段**同判。负数或逆序范围仍非法。
- 保留定义校验、合法状态查询与 [§14.4.4 零长度 MIDI 结构](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md)，不强制所有返回集合为空。区分 [VI-b2](../Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#zero-cases) 正 Tick 却不足一帧。未分配的文件表达交 GP8，不能把错误分配掩在写出层。

<a id="gp2e"></a>

## GP2e · GAP-SRS25｜只按真实 Root 硬边界清理

[AppendLifecycleRange / AppendDefaults](../../src/midora-core/Midora.Compiler/PureMidiRangeBoundaries.cs)：同一真实 `[0,10)` 区间，分别取自然终点、请求到 10、到 11；空白段、只有 Text、只有 CC11、有已结束音符、用户先写 CC120 均按 Root 规则在 10 **生成一次** CC120，再按实际闭包 Reset。区分消息角色和来源；显式用户 CC120 不折叠，不在同段的 Reset 闭包再补一条。另验只结束子段、紧接新段、消费者提前截断、End Marker、空请求、共享末尾归属、分页分片末端。不能把规则套给普通 Logical Gate。

**交付条件：** [Logical 窗口](../../src/midora-core/Midora.Compiler.Tests/LogicalRangeWindowTests.cs)、[Pure MIDI 边界](../../src/midora-core/Midora.Compiler.Tests/PureMidiBoundaryProjectionTests.cs)及 [两种布局](../../src/midora-core/Midora.Compiler.Tests/PureMidiRangeLayoutEquivalenceTests.cs) 加上述反例，同时看角色、时间、诊断、资源和实际 EOT。缺陷 01 的异常包由开发侧准备。GP3 在此基础上做状态，GP7/8 用这些结果验证文件。与 GP3 合交人工 02。

<a id="gp2-evidence"></a>
## 2026-12-30 · GP2 工程复验

基线 `d51fe12`，GP2 工程复验时的工作树；Windows x64，SDK 10.0.404，运行时 10.0.16，Release。变更限引用、范围参与和真实硬边界。有效工程的格式不变；原来能误开的结构矛盾包会被拒绝。选轨或截入时清理的时点、消息和诊断可能改变。**本轮不宣称已修复向前或向后跳转时所有控制器的值**。下表的“通过”仅指工程复验；与 GP3 联合的[人工 02](10-Acceptance.md#uat-gp-02-result) 已通过。

| 步骤 / 来源 | SRS 同步 | 复跑入口（下列同版测试类） | 修前 → 期望与修后 | 正反例、成本与资源 | 交接 |
|---|---|---|---|---|---|
| GP2a / 01 | 无需更新，§7.12、§12.6、§15.13、§15.17.5、§16.9、§16.17～19 | ProjectObjectProtobufV1Tests、ProjectOpenCoordinatorTests、DamagedPlaceholderCompilationTests、PreviewCompilerTests、AudioRenderCompilationCoordinatorTests | 错包 5 例及有段无绑定的反例未正确拒绝；参与轨可带错误定义。现包层先报 Structure，绕过打开则 MIDORA1303 Error，非空无绑定 MIDORA1412。 | 按索引集合校验，不扫音符；原工程 Undo、路径占用和内容不变。合法空轨、未引用定义、损坏占位、旧格式通过。 | 工程通过；[02.a 已通过](10-Acceptance.md#uat-gp-02-result) |
| GP2b / 02 | 无需更新，§12.3.4、§12.6、§12.10.8、§23.7 | LogicalRangeWindowTests、CanonicalMidiFileExporterTests | 只选 A 仍清理在 79/80，选中相接空白段却可能止于 40。现只选 A 一律 40，A+B 按 B 起点 39/40/41 得 79/80/两段。 | 选轨后按同一连通表分配与回查；换序、加减桥、预卷、切选、增量与新编译；见下方逻辑探针。 | 工程通过；[02.b 已通过](10-Acceptance.md#uat-gp-02-result) |
| GP2c / 03 | 无需更新，§8.47、§12.4、§12.6、§12.19.8 | LogicalRangeWindowTests、既有 Overlap 和定义校验组 | 回查引出 MIDORA1225、2201 或 2203。现 [10,30)、[120,240) 不报已结束冲突，[9,11) 保留有效冲突。 | 隔离、共享、同 Tick、只听一声部、警告升错；共享仍恢复 CC11=67，两声部占 2 Unit，实例计数 0。只在有历史源时分列。 | 工程通过；[02.b 已通过](10-Acceptance.md#uat-gp-02-result)；状态复验见 [GP3](03-Channel-State.md#gp3-evidence) |
| GP2d / 04 | 无需更新，§12.3.2、§14.4.4、§23.8 | 上组及 PureMidiBoundaryProjectionTests | 非零空请求被当成相交。现内部、边缘、段外均无实例、虚假关音和 Auto 占用；已选 Fixed 仍预留。 | 空白和含音符、模式 SysEx；负值、逆序仍拒绝；保留定义校验和 EOT。未分配轨的文件表达交 GP8。 | 工程通过，不需人工测空范围 |
| GP2e / 25 | 无需更新，§12.10.7、§23.7 | PureMidiBoundaryProjectionTests、PureMidiRangeLayoutEquivalenceTests、MidiExportPagedSourceIdentityTests、SampleLifecycleTests | 空白、Text、CC11、用户 CC120 四种反例均失败。现自然尾、请求到 10/11 都在 10 生成一次 CC120；先截断则在截断处清理。 | 精确 NoteOff 在前，相关目标 Reset 在后。显式两次 CC120 仍各保留；分页、SMF、音频计划、缓存与旧读者另验。 | 工程通过；不改变普通 Logical Gate |

### 独立核对及修复中发现的遗漏

- **打开、编译与预览。** 生产读者逐层读回，错误样本重写清单校验和。Definition 缺失、错指 Track 或 Usage、Usage 无成员、索引与可解析对象的父引用冲突都不能靠占位蒙混过关。索引可信而单个对象读坏或自身身份不符，仍用损坏占位，保留父关系和正确的编排位置，不允许带占位保存。修复了占位误触发 MIDORA1401/1415、Segment 预览换造 Usage 或遇到重复 Definition 直接取第一份、音频导出误跳过坏绑定的问题。分轨音频渲染遇到可信对象损坏仍可保留独立健康项；不是整批吞错。
- **边界独立判据。** 5 条共享轨的 31 个非空子集 × 6 种请求 × 常驻/分页，以逐 Tick 占用而非生产区间合并算清理位置和承载轨。372 组均符合；正长请求另拼接 1 Tick 窗口核对，总数一致。另测 [0,10) 与 [20,30) 断开：直接从 10 编译不带回前段关音，整段结果分窗读到 10 则仍保留。两种布局修前都失败。分页旧读者曾随可变兄弟轨的 Program 从 41 变成 42；改用快照后编辑 PC、改段长和移除子段均不改变旧读者。只保证现有分页源有效期内可读。
- **导出实物。** 5 种内容 × 自然尾/10/11/4/0，校验实际 Type 1 字节、逐轨 EOT、CC120 次数和裁切 Note Off 顺序。逻辑共享 A+B → A → A+B 轮换，输出清理点 80 → 40 → 80。另用六个手验包做打开和拒绝核对；「共享段」范围 0～100 实际导出再经流式导入，Port 1 / Channel 1 两次各 1 条 CC120=0，位置 40、80。重叠样本起点 9 被 MIDORA2201 拒绝，10 和 120 可消费。未开窗口。
- **旧断言没有整批刷新。** 首次边界回归 71/74。按 §12.10.4、§23.7 逐行对照混合夹具 `mixed 32`：全曲不变；截入 200 时合成的起始 CC121 不再被计作额外污染，末端 1500 仅有 CC120=0、CC11=127、PB=8192。对比旧结果只少末端多余的 CC121，PB 顺位相应前移，实际渲染计划和 SMF 同步。于是 [LogicalCompiledMemoryOracleTests](../../src/midora-core/Midora.Compiler.Tests/LogicalCompiledMemoryOracleTests.cs) 加精确消息断言，只换两枚范围摘要（0f072028→bfdc4a31、c6860476→ec20663b）。[PagedPureMidiCompilationTests](../../src/midora-core/Midora.Compiler.Tests/PagedPureMidiCompilationTests.cs) 明确排除旧片段指纹 8943293c，GP2 锁定 V6 6973d0b1（[GP3](03-Channel-State.md#gp3-evidence) 已升级 V7）。新进程不使用旧编译内存；逻辑和直接事件走正式事件 / 生命周期依赖，延迟 Pure 片段另用新标识，仍计入 CC74 缺省。既有磁盘缓存不清除。未重新定义 GP3 的源 CC121 行为。

### 静默回归与原失败

- 使用 `dotnet test <项目> -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`，可选样本路径保持未设置；应用、编译器、播放与 MIDI 导出最后一轮加 `-- xUnit.MaxParallelThreads=4`。标准 Desktop Release 与 `Run-MidoraDesktop.ps1 -PrepareOnly` 配套 Native AOT Worker 构建成功，未发布、未开窗或播放。
- 最终各组共 3,764 通过、8 跳过（按测试框架报告计，每组只计最后一轮，不代表已跑可选外样本）。完整项目：Compiler 645、Persistence 340、Application 1,872、Playback 316、MidiExport 98、AudioRender 49、AudioDevice.BassWasapi 93。Desktop 定向 125：MidiExportServices、DesktopSessionController、MemoryStage6ContextCleanup、TrackMonitoringBatch、RejectedMonitoringRevertsTrackAndSharedSwitchesInBothViews、ProjectFileSession、OnionWorkspace。
- Audio.Bass 定向 226 通过、8 个真实设备用例跳过：SharedAudioWorkerControl、MidiRenderEventStreamProtocol、WorkerBufferingRecovery、RollingPreparationRenderSource、PlaybackSpanRenderSource、BassMidiRendererIntegration、PersistentBassMidiAudioWorkerHostIntegration、WorkerStatusPublication、PlaybackSpanCacheStaging、AudioPcmCachePayload。原生路径和文件 Worker 变量同 [GP1](01-Monitoring-Commands.md#gp1-evidence)。最初的单一测试音色无释放尾音，2 项无法证明释放，另 1 项缺少第二音色。0.5 秒释放仍不足以覆盖模板提前关音的对照；使用独立合成的循环测试音色（48 kHz，440/220 Hz，releaseVolEnv 分别为 1200/-2400 timecents，分别设置 `MIDORA_TEST_SOUNDFONT_PATH`、`MIDORA_TEST_SECOND_SOUNDFONT_PATH`）后 3 项及整组均通过。没有使用用户音色库。
- 首轮为防继承样本路径传了空字符串，导致 A1/A2a 两个用例把空串当实路径；确认变量未设置后恢复原调用。另一次编译器生成表达式的零分配断言、并行应用组的 ResetWhileIdle 锁断言各失败一次，隔离重跑和最终整组均通过，未修改断言，未证实失败归因。新增测试曾把 EOT 当普通事件、以相同采样帧的 Tick 检查两帧、给分页 API 传零宽窗口，分别改为读取 EndTick、区分实际帧、直接检查空编译结果；手拼重复布局改走正式导出协调器。
- 深分页控制检查：20,000 个 CC11 中插入两个显式 CC120，原时点 100 和 18000 均保留；在 17000 与 19500 截入时检查点和回扫后均不补发 CC120，仍恢复最近的 CC11。
- **保留的 GP8 失败。** 新增共享 Auto 空请求的导出反例，最初断言每条 MTrk 都无任何 ChannelVoice，在第一组 tick 0 即失败。这是 [GP8a / GAP-SRS20](08-File-Fidelity-and-Review.md#gp8a) 的未分配通道表达：编译没有任何音乐事件、模式事件或 Unit，文件仍带导出专属 CC91/93 零值。GP2 验证 0/22/99/100/101 五个位置编译为空、三条 MTrk 均存在、EOT=0、无虚假清理及其他通道消息；**未将未分配轨无初始化记为通过**。没有提前改导出端路由。

### 范围与滚动成本（只读 9KX2，未播放）

- 按[范围探针](../../eng/PureMidiRangeProbe/README.md)用冻结依赖跑 `Run-Comparison.ps1 -Repetitions 3` 和独立 `-RollingOnly`，候选启用 `verify`，各配套 Compare 脚本用原门复核。所有大样本用 MemoryStage6Probe 进程树保护（Private 8 GiB、系统可用须留 2 GiB），轮换顺序串行。以下均是本机观测值，时间、分配取三次中位数，峰取各组最大值；不代表设备起播耗时。
- **不能直接对错误旧输出打性能分。** `d51fe12` 与首轮修复件的严格比较分别在 `seek-natural-end-cold` 和 `opening/512` 首次报差，原结果保留。全曲声明 36,003,450 事件 / 18,000,000 Note On 不变；截入至自然尾 13,750,244 → 13,750,235，Note On 6,872,183；密集窗编辑前 91,793 / 44,508，编辑后 91,809 → 91,795，Note On 44,509、末端 Note Off 3,018 不变。逐条比对生成的 RootBoundaryCleanup 多重集：全曲 71 条不变；开头 0～192 有 11 个原来漏掉的硬切断，60 → 71（+11 CC120）；168960 截入至自然尾 80 → 71（−9 CC121），密集、raw 和编辑后短窗 85 → 71（−14 CC121）。只对清理消息作此逐项归因，不宣称两版全曲所有消息逐字节一致。
- **同输出对照。** 临时对照件从旧实现只移入三处边界语义：按真实边界发 CC120、去掉 CC120 保持状态、Reset 用区间使用目标。未移入本次选轨/历史、分页快照和片段版本改动。用同一对照分别比较中间构建、性能复测构建；两轮各有 18 个常规结果一致，21 阶段无警报；滚动各 72 组通过，无警报。常规是探针规定的计数和摘要，滚动另验宽窗与分窗投影来源、顺序、帧和独立终点，非全曲物化。没有触发资源保护。

| 同输出对照 → GP2 | 毫秒 | 累积分配 MiB |
|---|---:|---:|
| 全曲冷编译 | 57.75 → 52.33 | 11.10 → 11.32 |
| 密集窗首次 / 重查 | 1,028 → 899 / 240 → 244 | 132.65 → 132.65 / 75.21 → 75.20 |
| 截入后首窗 | 190 → 162 | 75.21 → 75.20 |
| 编辑后增量 / 首查 | 435 → 469 / 309 → 325 | 43.91 → 44.07 / 114.71 → 114.67 |
| raw 区重查 | 1,010 → 1,172 | 281.72 → 281.70 |
| 512 帧滚动：密集 / raw | 342 → 332 / 745 → 886 | 42.15 → 42.11 / 219.10 → 219.06 |
| 12,000 帧滚动：raw | 949 → 1,181 | 178.36 → 178.32 |

- **波动保留。** raw 的 12,000 帧这一轮慢约 24%，上轮 1,224 → 945 ms；raw 512 帧上轮 781 → 758 ms。编辑后增量第二轮第三次约 894 ms，另两次约 412、469 ms，三次分配均约 44 MiB；同一进程的 raw 重查与编辑首查也偏慢。上轮增量 348 → 354 ms，旧版也有超过 1.6 秒的单次记录。三对不足以归因或排除尾延迟，不据此宣称普遍加速。第二轮常规 / 滚动进程树 Private 峰 MiB 分别为 839 → 816 / 940 → 877。
- 本地临时证据位于 `.tmp/GP2-20261230`（不入库）：原始 `ranges`、`rolling`；同输出两轮依次加 `-equal`、`-final`。Compiler MVID 前八位：原版 `6b892c53`，首轮 `ef936def`，同输出对照 `6d75e86a`，中间构建 `e988f456`，性能复测件 `4d1a8be0`。

### 逻辑展开、旧结果和释放

[LogicalCompiledMemoryProbe](../../eng/LogicalCompiledMemoryProbe/README.md) 的 `run` 各 3 对，混合场景用上面的同输出对照，其余用 `d51fe12`。比较完整序列、来源、顺序、全量 / 增量 / 重新全量，以及新编译后仍持有的旧结果；非法组比较预期拒绝。中间构建、性能复测构建分别 27 对通过，`alive=0`。下表取第二轮（`lc-last`），相同舍入值只记一次。Full 包含首次 JIT；分配是本次 Full 期间累计，保留是清编译缓存后按身份去重的三结果存储估算，峰值是整个进程树 Private，含生成核对数据的暂存，不可混为一谈。

| run 参数 | Note On | Full ms | 增量 ms | 新 Full ms | Full 分配 MiB | 保留 MiB | 峰 MiB |
|---|---:|---:|---:|---:|---:|---:|---:|
| `mixed 32` | 4,098 | 1026 → 915 | 181 → 193 | 101 → 99 | 10.4 → 10.3 | 2.7 | 54.9 → 53.6 |
| `shared 10000` | 10,001 | 1791 → 1726 | 602 → 692 | 541 → 523 | 129.5 → 129.3 | 36.0 | 167.2 → 164.3 |
| `isolated 32` | 4,096 | 1196 → 1154 | 339 → 390 | 223 → 190 | 10.2 | 2.7 | 44.7 → 44.6 |
| `complex 64` | 130 | 1042 → 901 | 352 → 316 | 231 → 189 | 7.0 | 1.6 | 47.0 → 46.8 |
| `invalid 8` | 0 | 516 → 565 | 8 → 7 | 4 | 0.4 → 0.3 | 0.0 | 17.0 → 17.7 |
| `segmented 5000 8 2 1` | 80,000 | 2661 → 3110 | 753 → 840 | 688 → 653 | 339.2 → 338.7 | 78.3 | 532.5 → 534.1 |
| `expansion 32 256 8 4` | 262,144 | 2916 → 2757 | 1117 → 1079 | 958 → 1040 | 383.9 | 144.5 | 560.1 → 862.0 |
| `shared 100000` | 100,001 | 5432 → 5270 | 3241 → 3228 | 3361 → 3273 | 1061.2 → 1058.6 | 359.5 | 1211.7 → 1453.7 |
| `expansion 128 256 8 4` | 1,048,576 | 8895 → 8330 | 6283 → 6130 | 6017 → 6126 | 1008.6 | 258.1 | 1369.2 → 1407.5 |

上一轮 `lc-seq` 的百万音符 Full 8,142 → 8,563 ms，增量 6,208 → 6,618 ms；分段 Full 2,689 → 2,708 ms，增量 880 → 869 ms。方向、幅度不总一致，尤其要保留表中的小规模增量变慢、分段首次变慢和峰值变化。26 万音符组三结果同时保留时受控 GC 后均约 146 MiB 托管存活，关掉后约 1 MiB，第二轮三次 Private 峰 566 / 648 / 862 MiB，关闭后 CLR 仍提交 470 / 519 / 686 MiB；上一轮最大也有 844 MiB。不能把高水位当成单个结果的大小，也不能只凭可回收性否认实际内存压力。

`cold` 只编一次，包含 JIT、不重置系统文件缓存；逐对按完整 Int64 指纹和数量核对，不用浮点转换，也不拿它代替序列比较。中间构建 `lc-seq` 共享 10k、分段、共享 100k、百万展开各 3 对；最终 `lc-post` 如下 12 对均符合，关闭后跟踪存活数为 0，均未触发守护。

| 单次编译 | Full ms | 单份保留 MiB（清缓存前后相同） | Private 峰 MiB |
|---|---:|---:|---:|
| 展开 262,144 | 2,786 → 2,794 | 48.2 | 214.6 → 216.1 |
| 分段 80,000 | 2,390 → 2,370 | 26.1 | 348.2 → 349.6 |
| 共享 100,001 | 5,834 → 6,273 | 119.8 | 391.7 → 389.8 |
| 展开 1,048,576 | 8,399 → 8,472 | 86.0 | 289.5 → 285.4 |

26 万音符的单次编译未重现三结果验证时的大幅峰值差异。共享 100k 单次本轮约慢 7.5%，前次 5,395 → 5,368 ms。现有数据支持“未发现结果持有量增长或稳定的数量级退化”，不支持“没有瞬时额外开销”。

**构建差异。** 常规、滚动和上面 `run` 两组后，复核 x64 对象头、四个引用及新增布尔位，把 Pure 分页计划的持有量估算从 48 调为 56 字节。用 PEReader 核对 `4d1a8be0` 和 `d82c4b4c` 的 Compiler，3,700 个方法定义的名称、顺序及 IL 仅 `PureMidiPagedCanonicalSource.CollectRetainedStorage` 在偏移 441 的常量 0x30 → 0x38 有差异。范围探针不调用这项计量，未把前一构建的结果写成重跑。后一构建重做 Desktop、Compiler、Playback、MidiExport、上表 cold。另跑 `mixed 32` 三对完整序列（Full 843 → 922 ms，区间 93 → 85 ms，保留均为 2.7 MiB，进程树峰 54.2 → 54.1 MiB）；无输出差异、无残留。

另复跑 Application 的 MemoryStage6ConsumerChain、PlaybackAdmission、PagedPureMidiAudioPlan、ProjectOpenCoordinator、CompiledOnionNoteIndex 共 24 项，已计入整组，不重复累计。桌面 win-x64 输出与测试用 net10.0 输出不是逐文件相同的构建；用同法核对 Compiler / Domain / Persistence / AudioRender 的 3,700 / 6,345 / 5,110 / 362 个方法，名称、次序、IL 一致。未运行实窗、实时设备或用户音色试听，工程复验不能替代 [UAT-GP-02](10-Acceptance.md#uat-gp-02)。
