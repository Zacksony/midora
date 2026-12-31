# GP4｜事件乐器：映射、弯音范围与高级参数

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 03](10-Acceptance.md#uat-gp-03) · [下一阶段](05-Program-and-Projection.md)

**状态：[工程复验](#gp4-evidence)完成，与 [GP5](05-Program-and-Projection.md#gp5-evidence) 合测完成，[人工 03](10-Acceptance.md#uat-gp-03-result) 已通过。** 接 GP2，GP3 作为手写控制的比较基线。修的是**从头编译也会错**的有效值、发送与诊断。输入包括初值、模板、曲线/包络、独立 CC 和逻辑参数；输出是正式目标组，不能写回源对象或改变映射身份。

[§8.55～57 高级 MIDI 目标](../Midora-SRS-Initial-Release-v0.1/08-SubVoice-and-MIDI-Event-Editing.md) · [§9.1、9.4、9.8.5 分层求值](../Midora-SRS-Initial-Release-v0.1/09-Curves-Logical-Parameters-and-Mapping.md) · [§11.16～18 实例与参数](../Midora-SRS-Initial-Release-v0.1/11-Logical-Tracks-Segments-and-Arrangement-Semantics.md) · [§12.6、12.8.7、12.11.5 校验与排序](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) · [§16.9.2 旧记录](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) · [§20.4.1、20.6.8 批量与粘贴](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) · [INV-046、047、100、102](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。

<a id="gp4a"></a>

## GP4a · GAP-SRS06｜每层各自完成，逻辑层只在组末应用目标策略

按 [Q-SRS07、08](../maintenance/srs-consistency.md#已确认的映射决策)、[两层对照](../maintenance/srs-consistency.md#两层映射与结束-tick)核对 [MappingEngine.Apply](../../src/midora-core/Midora.Compiler/MappingEngine.cs)、[TryMapLogicalGroup](../../src/midora-core/Midora.Compiler/LogicalMappingGroups.cs) 与 [NormalizeTargetValue](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs)。

1. 同一实例、Tick、SubVoice、精确标量内，按显式顺序传递有限累计值。共享事件链先按自己的策略结束，逻辑层接收有效值。`TargetOriginalValue` 在组内固定，各自的参数输入不串值。空步骤/全关步骤直接赋源，Ignore 保留累计值，禁用整链不生成该层结果；来源也要分得清。
2. 同目标两条映射，合法源 200 → Override → ×0.5，Clamp、Fail 都应为 100；显式中间 Clamp 到 127 后乘，在 Round 下才是 64。输入 201 测 Round/Floor/Ceiling 为 101/100/101；最终未取整值 127.01 在 Fail 下不能靠 Floor 通过。另测同条多步、快捷 Append/Replace、表达式原值、独立常量和不同参数。声部 80×0.50625 先 Round，逻辑层再 ×1.5 最终为 62，不是 61。
3. 非有限、源越界、步骤显式 Clamp、除零、Remap 和前层失败仍按各自阶段处理。不可用后续覆盖掩盖。错误位置含参数、映射、目标声部和触发上下文。复跑[合法输入与双策略矩阵](../maintenance/srs-consistency.md#合法输入的映射复核)，保留映射表达式 ABI 和音符目标的原边界。

<a id="gp4b"></a>

## GP4b · GAP-SRS05｜先确定输出，再去掉真正重复的状态

- 分开保留模板原值、声部有效值、逻辑组最终值及已发送状态。在[持续覆盖反例](../maintenance/srs-consistency.md#gap-srs05映射值保持不变时模板事件仍可改写目标)中，CC11 模板 80/20/30/40、Override=60，输出和 21 截入均持有 60；参数在工程 25 改为 35 后只变一次。再验 PB、饱和 Add、禁用映射、共享与隔离、同 Tick 多组、左裁、循环及 Release。不能每 Tick 重发、改写模板或移除安全清理。
- [Q-SRS14 B](../maintenance/srs-consistency.md#q-srs14)：活动实例同值 Program 参数点，**无显式模板 PC 就不重发**。若模板 36 有 PC14 被映射到 12，即使当前也是 12，仍发送最终 PC12 一次；原 14 不穿透。实际 Bank 采用时点由 GP5 复核。
- 守住 [Q-SRS13](../maintenance/srs-consistency.md#q-srs13)：普通实例止于 80 时，79/80/81 的变化只有 79 作用于旧实例；同 Tick 新实例读自己的状态。尾段、提前起点与 Envelope 按实际作用期，不把模板里某个关音当作实例结束。

<a id="gp4c"></a>

## GP4c · GAP-SRS16、GAP-SRS17｜参数号与参数值分开，合法写入与旧数据修复分开

[Q-SRS20 补充原答](../maintenance/srs-consistency.md#q-srs20)、[21 A](../maintenance/srs-consistency.md#q-srs21) 优先于原提案。先固定[旧记录兼容反例](../maintenance/srs-consistency.md#gap-srs17通用-rpn-0-绕过弯音范围的合法性检查)，再收紧入口。两个问题分开留证：

| 项 | 成功与失败的区分 | 必测路径 |
|---|---|---|
| 16：身份与解除 | 高级 RPN 16382、NRPN 16383 都能赋值 16383；RPN **编号** 16383 不可赋值。高级两类及弯音范围完成后只用 CC101=127 → CC100=127 解除。NRPN 16383 数据 257 应为 99:127、98:127、6:2、38:1、101:127、100:127 | 初始、复用/最终 Reset、模板、映射、恢复、导出；选择→数据→解除整组连续。Pure MIDI 原始控制器、独立 CC、续写选择上下文不能一起收窄 |
| 17：RPN 0 值域 | 整值 1635、1664、16355 合法，1636～1663、16356～16383 非法。不得进位、截成 99 或夹到相邻值。按层取整后验组合；同组中间值 1636 最终变成 1664 可以，声部已经失败不能救 | 曲线、映射、模板和专用入口；专用单一音分按其字段规则，不把整值非法组合当普通 Clamp。NRPN 0、普通参数、Pure MIDI 原字节是反例 |

- 对照 [初值规则](../../src/midora-core/Midora.Application/MidiStateValueRules.cs)、[模板命令](../../src/midora-core/Midora.Application/ProjectTemplateEventEditCommands.cs)、[粘贴域](../../src/midora-core/Midora.Application/MusicClipboard/MusicPointDomain.cs)、[目标选择](../../src/midora-desktop/Midora.Desktop/MidiTargetDialog.xaml.cs)、[初值编辑](../../src/midora-desktop/Midora.Desktop/MidiStateEntryDialog.xaml.cs)和语义验证。补普通输入、事件绑定、批量 delta、粘贴、不同源数值转换、跨实例入口。单项失败按原命令整体拒绝，不留半条 Lane、脏状态或部分 Undo。
- 旧值结构合法时原样打开、保存、重开，能定位、更正、删除，Undo 可恢复、Redo 可再改。删除旧项不能先要求旧值合法。已参与定义、未引用定义、显式排除、工程级配置分别验等级，不能统一按包损坏处理。保留 [ValidTargets](../../src/midora-core/Midora.Application.Tests/ProjectMidiStateEditCommandsTests.cs) 的正例，迁移冲突期待时补足原值保真和新写拒绝两条用例。

<a id="gp4d"></a>

## GP4d · GAP-SRS08｜弯音范围先整值后分量

按 [Q-SRS22 A](../maintenance/srs-consistency.md#q-srs22)复核 [缺省](../../src/midora-core/Midora.Domain/MidiValueTargetDefaults.cs)、[原始状态查询](../../src/midora-core/Midora.Compiler/LogicalRawStateTimelines.cs)、初值合并、Reset、映射组、事件展开和恢复。整值先合法，再从有效值取分量；同层只发合成结果，高层部分覆盖不能抹掉未写的低层分量。保留已有模板碰撞、链身份和显式顺序。

- 初值 (12,35)，只加半音 1 得 (13,35)，只加音分 1 得 (12,36)。模板在 0 或 12 改成 (24,50)，对应为 (25,50)/(24,51)。整值 931 即 (7,35)，再指定半音 12 得 (12,35)；同层、跨层、Reset 和交换两类映射排列均验。缺省 (2,0) 等价 256，不因此创建源点。
- 覆盖低位非法但分量本可修好的反例、整组取整与中间不发送、同 Tick 弯音和连续保持。复跑 [MappingAndLifecycleTests](../../src/midora-core/Midora.Compiler.Tests/MappingAndLifecycleTests.cs) 与 [MappingEngineTests](../../src/midora-core/Midora.Compiler.Tests/MappingEngineTests.cs)，比较逐 Tick 小样本参考、实际输出事务、单段预览和增量来源。

**交付条件：** 分别列出旧工程可能改变的声音、旧误报解除与新错误可修路径。GP5 复核 Bank 同义入口（规则与整值/分量不同）、Program 和组内发送顺序后合交人工 03。

<a id="gp4-design"></a>

## 实施前设计记录 · 2026-12-30

基线 `fe7ab4e`。**SRS 同步：无需更新。** 本批只落实上列已确认的 Q-SRS07、08、12～14、20～22 及相应条款，分别修正 GAP-SRS06、05、16、17、08，不以旧版声音作为错误输入的判据。

- **输入与寿命。** 在实例、SubVoice、精确目标和实际活动半开区间内，模板基值来自分级合成初值及当前原始状态，不从清理、其他实例或上一 Tick 的映射结果反推。静态共享链仅变换适用的事件；连续源沿用模板时钟、保持值及释放规则。声部层结束后才给逻辑层。同一标量按显式顺序传递有限累计值，各条仍有自己的参数输入；层内整值完成并验证后才以分量为起点。复用既有有界事件存储和取消机制。
- **输出与失败。** 先确定本实例的最终目标，再在最终层去重；显式模板 PC 要求重发最终编号。Reset、硬边界及范围初始化独立。高级事务按 §8.57 输出、以 RPN Null 结束；有效值进入 canonical，预览、截入、导出不另行解释。步骤数值错误立即定位，目标越界和组合错误定位到完成该层的映射或曲线；定义诊断按 §12.6.1 分级。分量保留未指定的有效部分，不输出中间整值。
- **所有权。** 结构读取、复制供内部快照及历史回放不等于新写入。编辑入口先验证新增或改变的结果，再原子提交；保留非法旧记录的身份、原值及删除和修正路径。无项目格式迁移、不改表达式 ABI，不向工程写入合成状态、Reset 或运行缓存。保持手写 CC、Pure MIDI 和已有模板碰撞规则；Bank 同义冲突、激活音色与跨轨承载顺序留给 GP5。

<a id="gp4-evidence"></a>

## 工程复验 · 2026-12-30

基线 `fe7ab4e`，Windows x64、.NET 10.0.16、Release。**SRS 同步：无需更新**，四步均为修复现行规格与实现的差异，沿用[上方设计记录](#gp4-design)。范围限本页五项 GAP；GP3 只负责恢复，不能以补发某个值代替改正从头编译的结果。

| 步骤 / 条款 | 修前反例 → 正式结果 | 回归入口及边界 |
|---|---|---|
| GP4a · §9.1、9.4、9.8.5、12.8.7 | 目标为 CC11 时，先赋值 201 再乘 0.5，原先会中途拒绝或先夹到 127 而得 64。现在 Fail、Clamp 的结果均是 Round 101 / Floor 100 / Ceiling 101；显式 Clamp 步仍可得 64。声部与逻辑层分开，80 × 0.50625 → 41，再 × 1.5 → 62。| [同目标矩阵](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.cs)：旧版 16/88 失败。多条、不同输入、固定原值、全关步骤、Ignore、禁链、127.01、表达式、除零及非有限结果。失败不允许后续步骤掩盖。 |
| GP4b · §8.58.6、9.3.1、11.18、12.11.5 | 原先漏出 20、30、40 或 PC14。现在模板变化时 CC11 维持 60，切到 21 仍是 60，25 才变 35。显式模板 PC14 只发映射后 PC12；仅同值参数点不重发。 | [持有与寿命](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.HeldState.cs)、[曲线及连续源](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.Envelope.cs)：首轮 9/111 失败，另复现 2 例曲线绕过连续变换；核对 79/80/81、左裁、提前触发、循环、Release、跨页、共享/隔离、静态禁用及同 Tick 优先级。 |
| GP4c · §8.56～57、12.6.1、12.9、16.9.2、20.4.1、20.6.8 | 原先允许赋值给 RPN 16383，NRPN 用自己的选择器结尾，通用 RPN 0 可绕过音分检查。现在 RPN 16382 / NRPN 16383 仍可写 16383；NRPN 16383 数据 257 输出 `99:127 98:127 6:2 38:1 101:127 100:127`。RPN 0 的 1635、1664、16355 合法，1636～1663、16356～16383 非法。 | [高级参数](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.Advanced.cs) 16/22、[编辑入口](../../src/midora-core/Midora.Application.Tests/ProjectMidiStateEditCommandsTests.cs)首轮相关组 9/339 失败。覆盖新建、事件绑定、批量与跨来源粘贴、复制定义、初值及 Reset、未引用和排除、曲线中间采样、Undo/Redo。纯 MIDI 原字节、独立 CC 与 NRPN 0 不套用该限制。 |
| GP4d · §8.56.2～3、9.8.5、12.11 | 原先只看某个入口，使用错误基值，或恢复了被分量更新前的整值。现在 931 → (7,35)，同层半音加 1 得 (8,35)，只改音分不重置半音。跨重叠实例同时写时，实际抓到 (17,55) 与只发高位 8 两种错误；现合成 (8,55)，数据字节分别保留其来源。 | [整值与分量](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.BendRange.cs)首轮 8/9 失败；[事务与弯音先后](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.BendOrdering.cs) 7/8 失败。核对分级初值、(2,0) 缺省、整值先验证、交换映射顺序、静态 / Envelope / 逻辑叠加、同 Tick 生效、恢复及内部和最终清理。 |

### 用户可观察的变化

- 旧工程的声音可能变化：原来未保持的 CC、弯音、Program 会按最终映射生效；受过早取整或夹限影响的目标改用正确值。原来因中间值临时越界而误拒绝、但组末合法的映射可以编译。整条禁用不接管目标；**启用但没有启用步骤**的逻辑映射直接赋源，不等于禁用。
- RPN 16383 是解除选择，不可作为高级写入目标。旧工程仍能打开、保存和重开；按来源在工程 / 乐器 / SubVoice 的初值、Reset、模板、曲线、映射或 Lane 删除或修正。清空旧初值即移除；无需先改成另一个合法号。通用 RPN 0 按 `128 × 半音 + 音分` 输入，音分 0～99；检查曲线插值和映射**每层**的最终结果，不能靠 Clamp、进位或更高层覆盖修正。源记录未修复时按参与范围诊断，不另造迁移或覆盖原文件。
- 模板、初值、曲线基础数据和动态求值分别保留定位（如 MIDORA1246、1252、1224、2101/2102）。复核中两例 MIDORA2101 错带未执行的后续包络，已改为取最后实际到达的步骤。失败不能留下半次写入：跨页删除 4,100 个旧 RPN 事件并保留 NRPN，同步检查修复、撤销和重做后的来源与独立全量结果。

### 独立对照与边界

1. [分层求值](../../src/midora-core/Midora.Compiler/LogicalMappingGroups.cs)和[状态保持](../../src/midora-core/Midora.Compiler/LogicalRawStateTimelines.cs)使用本次实例的时间、参数和 Envelope，不把 Reset 或已发控制流倒灌为基值。按组运行时观察**有效值**而非只比较最后一条映射是否发过。小样本比对 Full、Incremental（含旧结果继续读）、Segment 预览及切点前后；[逐 Tick 参考](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.Timelines.cs)另验 Pre-Roll=5、Gate 结束 85、Release 最后 89、90 排除，以及正反序 4,101 点，在 4,096 边界改值、恢复。重复查询核对值、来源、消息次序及诊断。

2. [弯音范围](../../src/midora-core/Midora.Compiler/LogicalBendRange.cs)保留两个值和两个来源。[重叠实例](../../src/midora-core/Midora.Compiler/LogicalSharedBendWrites.cs)只合并同一 Tick / 端口 / 通道的范围数据，不拆散高级写入，不把跟随实例本地初值的另一半写回。在 [SMF 字节](../../src/midora-core/Midora.MidiExport.Tests/CanonicalMidiFileExporterTests.cs)核对从头和 Tick 13 截入的 RPN 16382、NRPN 16383、整值 931、弯音 +512 及 Tick 150 的清理。高级 RPN/NRPN 两类都以 RPN Null 结束；不代替手写序列解除选择。

3. [48 kHz 音频计划](../../src/midora-core/Midora.Playback.Tests/CanonicalAudioUnitProjectionTests.cs)验证整曲和 Tick 21 截入的 CC11、RPN 0 与 PB 顺序；有效值 60 → 35 → 60 时，缓存键随结果改变并回到原键，旧计划仍读原消息。不改 PCM 格式或缓存容量。[高级写入混合手写序列](../../src/midora-core/Midora.Compiler.Tests/EffectiveParameterTests.Advanced.cs)在两种历史入口各取 7 个切点，核对恢复前缀、后续选址和数据。另用[合成音色离线解码](../../src/midora-audio/Midora.Audio.Bass.Tests/BassMidiRendererIntegrationTests.ChannelState.cs)核验共享与隔离实例：每种 10 个切点 × 19 类状态，以从头解码为参照，对同一会话交替先 Start 或先 Seek。各 190 条基准、两条路径均 0 差异，并独立断言 CC11 为 101 / 35、范围为 8 / 13 半音、弯音为 8192 / 9216。这是可查询通道状态，不是设备听测或对音符续音的保证。

4. 原逻辑编译固定摘要包括旧的弯音 / 范围顺序，不能将新实现自己的输出当作预期。用 `fe7ab4e` 的独立副本，只在比较处按消息和角色赋排序级别（先恢复，生成的范围先于相应弯音），末尾清理将弯音置于该通道范围之后，不引入新映射算法。小样本单独比对 shared 64、isolated 32、complex 8 / 64 和 mixed 32 的整段 / 适用的截入、invalid 8，共 9 组。原版与顺序对照逐组计数和终点前无序消息摘要相同；顺序对照与最终版本包括来源、顺序和终点摘要均一致。仅据此校正[固定摘要](../../src/midora-core/Midora.Compiler.Tests/LogicalCompiledMemoryOracleTests.cs)，另用明确的消息断言检查清理顺序，未删除旧输入、减少检查字段或放宽性能门。

### 逻辑编译性能与资源

[逻辑编译包](../../eng/LogicalCompiledMemoryProbe/README.md)，前项为上述**只校正顺序**的对照，后项为逻辑候选（Compiler 程序集 MVID 前缀 `1720b7f8`，下文同）；不能直接拿原版不同消息顺序当成等价输入输出。各组各侧 3 个独立进程、串行，不并跑重测；进程树 Private 上限 8 GiB、系统余量下限 2 GiB。时间与分配取中位数，峰值取 3 次最大值，横线代表此夹具没有对应阶段。窗口为 512 Tick，分开看首次、末窗。

| run · 对照 → 逻辑候选（ms） | Full | 增量 | 独立 Full | 范围 | 首次读窗 | 末窗 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `mixed 32` | 824.2 → 837.3 | 161.7 → 165.4 | 69.6 → 62.9 | 88.1 → 86.1 | 11.2 → 10.7 | 1.27 → 1.38 |
| `shared 10000` | 1625.5 → 1598.6 | 545.1 → 508.5 | 457.9 → 464.4 | — | 19.7 → 18.7 | 0.65 → 0.79 |
| `isolated 32` | 614.0 → 636.4 | 167.2 → 151.9 | 70.9 → 77.9 | — | 19.6 → 19.8 | 1.54 → 1.39 |
| `complex 64` | 669.4 → 640.2 | 203.0 → 172.2 | 104.3 → 66.7 | 112.2 → 71.0 | 18.6 → 18.4 | 1.31 → 1.33 |
| `invalid 8` | 413.8 → 417.2 | 5.6 → 5.8 | 2.8 → 2.8 | — | — | — |
| `segmented 5000 8 2 1` | 2366.7 → 2438.3 | 763.7 → 788.7 | 647.1 → 679.9 | — | 20.3 → 19.5 | 0.81 → 0.83 |
| `expansion 32 256 8 4` | 3064.1 → 3156.7 | 1120.1 → 1100.2 | 1095.9 → 1094.6 | — | 22.8 → 23.5 | 0.52 → 0.59 |
| `shared 100000` | 6125.5 → 5887.7 | 3618.5 → 3227.6 | 3253.8 → 3192.4 | — | 11.1 → 10.8 | 0.40 → 0.45 |
| `expansion 128 256 8 4` | 8183.6 → 8395.7 | 6002.8 → 5787.7 | 6240.5 → 5932.5 | — | 13.8 → 14.9 | 0.59 → 0.53 |

| run · 对照 → 逻辑候选（MiB） | Full 分配 | 增量分配 | 独立 Full 分配 | 范围分配 | 三结果去重 | 树 Private 峰 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `mixed 32` | 10.34 → 10.17 | 10.03 → 9.86 | 10.02 → 9.85 | 4.41 → 4.25 | 2.68 → 2.68 | 53.7 → 54.8 |
| `shared 10000` | 129.25 → 115.32 | 126.62 → 112.69 | 126.03 → 112.70 | — | 35.96 → 35.96 | 164.1 → 178.2 |
| `isolated 32` | 10.24 → 10.05 | 9.98 → 9.81 | 9.94 → 9.77 | — | 2.67 → 2.67 | 44.9 → 43.7 |
| `complex 64` | 7.03 → 6.81 | 6.68 → 6.46 | 6.73 → 6.51 | 3.11 → 2.93 | 1.64 → 1.64 | 47.9 → 47.3 |
| `invalid 8` | 0.33 → 0.32 | 0.10 → 0.09 | 0.10 → 0.09 | — | 0.0045 → 0.0045 | 18.5 → 18.5 |
| `segmented 5000 8 2 1` | 338.89 → 337.76 | 141.86 → 141.57 | 302.90 → 302.07 | — | 78.34 → 78.34 | 533.8 → 536.2 |
| `expansion 32 256 8 4` | 383.88 → 383.72 | 383.39 → 383.23 | 383.38 → 383.23 | — | 144.50 → 144.50 | 841.6 → 828.5 |
| `shared 100000` | 1058.46 → 924.35 | 1039.21 → 905.70 | 1039.22 → 905.71 | — | 359.53 → 359.53 | 1113.6 → 1458.7 |
| `expansion 128 256 8 4` | 1008.55 → 1007.88 | 1007.93 → 1007.26 | 1007.93 → 1007.27 | — | 258.12 → 258.12 | 1117.9 → 1498.1 |

| cold · 对照 → 逻辑候选 | Full（ms） | 分配 MiB | 清缓存后结果 MiB | 树 Private 峰 MiB |
| --- | ---: | ---: | ---: | ---: |
| `mixed 32` | 897.7 → 938.8 | 10.34 → 10.17 | 0.89 → 0.89 | 23.8 → 23.8 |
| `shared 10000` | 1763.8 → 1811.0 | 129.26 → 115.32 | 11.99 → 11.99 | 62.4 → 62.3 |
| `isolated 32` | 1016.9 → 871.9 | 10.24 → 10.07 | 0.89 → 0.89 | 23.1 → 23.6 |
| `complex 64` | 841.9 → 806.0 | 7.03 → 6.81 | 0.55 → 0.55 | 22.7 → 22.6 |
| `shared 100000` | 5943.6 → 5329.8 | 1058.56 → 924.35 | 119.84 → 119.84 | 390.0 → 390.0 |
| `expansion 128 256 8 4` | 9059.2 → 15186.3 | 1008.55 → 1007.88 | 86.04 → 86.04 | 286.8 → 284.0 |

首轮 `run` 共 54 进程（27 对），`cold` 共 36 进程（18 对）。完整流、增量、独立全量、范围、旧结果和窗口按各自适用的摘要 / 精确计数比较，未见不一致，关闭受检所有者后弱引用存活 0。分配为各阶段累计值，不是同时占用；保留量是显式可达存储估算，cold 为首次单编译（含 JIT，不是清磁盘缓存）。两组信号另作复核：

- **单编译耗时。** 1,048,576 个展开 Note On 的首轮，逻辑候选为 15.19 / 15.69 / 7.73 s，前两次慢在展开、物化、裁剪和发布多个环节，读写总量均为读 101,990,616 / 写 69,729,319 字节。保留原高值，另交替换序 5 对：对照 7.68 / 7.73 / 7.46 / 7.54 / 9.03 s，逻辑候选 10.56 / 7.35 / 7.39 / 7.54 / 7.74 s，中位 7.68 → 7.54 s；10 次结果计数及指纹相同，受检所有者均释放。未稳定复现首轮的大幅退化，也未确定异常长尾的外因。
- **多结果进程峰。** 首轮 10 万共享、百万展开的树峰值最多增加 345、380 MiB，各再换序 3 对。复测共享 Full 5,745 → 5,118 ms、树峰 1,455 → 1,112 MiB；百万展开 Full 7,973 → 7,628 ms、增量 5,888 → 6,095 ms、树峰 1,347 → 1,479 MiB。原组与复跑全部通过计数、完整 / 窗口摘要及受检所有者回收检查。仅百万展开的 12 次三结果受控 GC 中，显式保留约 258.12 MiB、托管存活 259.9～260.0 MiB，但 GC 已提交 862～1,348 MiB；关闭后受检引用释放，托管约 1.2 MiB 而已提交内存未立即归还。没有证据表明新增同等规模的常驻结果；也不据此排除瞬时额外内存或断定峰值下降。单编译与含四次全流摘要、保留三个结果的验证进程分别看，不用后者估算播放器占用。

**单独检查高密度映射。** 新的[按时间读取](../../src/midora-core/Midora.Compiler/LogicalMappingTimelines.cs)对有序点用游标，回跳 / 跨越用二分，乱序才做有界排序，释放时不保留每实例索引。一次性微测：一个长实例，8,192 个逻辑 Step 点映射 CC11 与 8,192 个 CC16 曲线点同时逐 Tick 改变。每方向跑 4 次，每次要求正好 16,384 个数据事件，逐条按 `tick % 127` 和 `(tick + 19) % 127` 验值，顺序对照和逻辑候选的指纹相同。排除每方向第一次的 3 次墙钟中位数：升序 1,344.6 → 107.3 ms，逆序 1,258.2 → 74.4 ms。短测受预热影响，不能外推为整个编辑器的倍数。持久回归用 4,101 点的正反序和跨页编辑。

**交付版交叉复核。** 上述三表是逻辑候选的原始数据。末版仅收窄纯 MIDI 专用外排比较（见下），另取会同时走两类路径的 `mixed 32`，最终版和顺序对照各新跑 3 个进程。逐进程对照所有适用阶段的事件计数、原始 64 位指纹、编译与消费摘要及关闭后的受检存活数，6 次均一致，受检存活均为 0。Full / 增量 / 独立 Full / 范围 / 首窗 / 末窗的中位数（ms）分别为 807.2 → 809.9、186.8 → 163.2、77.3 → 79.6、88.0 → 81.6、10.2 → 10.5、1.23 → 1.23。三结果去重仍为 2.68 MiB，进程树峰 54.4 → 54.5 MiB。密集点微测交付版重跑 8 次全部验值通过，顺序指纹仍为 `3295371812468811920`，升序、逆序中位数为 96.7、127.2 ms（同样排除各自第一轮）。

### Pure MIDI 查询隔离

[Pure MIDI 范围探针](../../eng/PureMidiRangeProbe/README.md)，以 `fe7ab4e` 为基线，用本轮批准的 9KX2 只读对照，不回写、不播放。每轮普通范围与 Rolling 各 3 对独立进程，8 GiB / 2 GiB 保护，全部串行。计时和分配取中位数；沿用包内判据（时间同时增加超过 30% 和 100 ms，或分配同时增加超过 30% 和 96 MiB 即复查）。全曲仅比较元数据，窗口另对照读取结果。非音符规则不以只有音符的路径证明。

- 早期候选 `14f2a6a6` 两组无复查项；诊断定位补齐后的 `1720b7f8`（上表）普通范围 **有 1 项触发**：`early-end-query-cold` 522.54 → 740.82 ms，111.18 → 111.18 MiB；18 项输出一致，滚动组无复查项。不删除这次信号。
- 排查发现 [PureMidiPagedCanonicalSource](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs) 的两个外排器只会处理纯 MIDI 及其边界，不产生需要延后的逻辑弯音，故移除多余判断，恢复原先的按角色比较。混合归并、逻辑编译、播放和文件投影仍按实际消息排序。新增排序传递性与纯 MIDI 角色子集等价检查。末版 Compiler `065ba085` 的 204 项定向和 9 组独立参考通过。无法把此前全部波动归因于这处比较。
- 交付版复跑：21 阶段 18 项输出一致，4 个区间 × 3 种块长与各自宽窗、独立终结和跨版本摘要一致，均无复查项。普通 / 滚动进程树 Private 峰分别为 866.7 → 857.1 和 859.5 → 897.3 MiB。普通首次短区间读到 91,766 个事件（44,508 个 Note On）；编辑后 91,768 / 44,509。滚动组同时跟踪位置最多 93 / 8,192，容量回退 0。单次计量最大跨页回退 92；这是页边界的保守路径，不是超容量或遗漏事件。

| 普通范围 · 阶段 | ms | 累计分配 MiB |
|---|---:|---:|
| import | 19867.48 → 20752.77 | 407.38 → 400.56 |
| full-cold | 49.68 → 52.57 | 11.58 → 11.58 |
| full-warm | 33.60 → 44.12 | 11.12 → 11.12 |
| opening-window | 131.27 → 133.19 | 9.66 → 9.66 |
| dense-window-cold | 949.97 → 909.90 | 132.57 → 132.57 |
| dense-window-warm | 337.39 → 212.52 | 75.13 → 75.13 |
| seek-natural-end-cold | 62.72 → 47.46 | 5.95 → 5.95 |
| seek-natural-end-warm | 44.97 → 35.57 | 5.95 → 5.95 |
| seek-opening-window | 193.43 → 184.61 | 75.13 → 75.13 |
| early-end-cold | 52.11 → 49.66 | 3.86 → 3.86 |
| early-end-query-cold | 494.40 → 512.00 | 111.18 → 111.18 |
| early-end-warm | 34.18 → 34.94 | 3.86 → 3.86 |
| early-end-query-warm | 251.68 → 326.50 | 97.22 → 97.22 |
| raw-area-end-cold | 657.92 → 581.00 | 51.33 → 51.33 |
| raw-area-query-cold | 1343.75 → 1276.99 | 281.41 → 281.41 |
| raw-area-end-warm | 287.89 → 314.13 | 28.26 → 28.26 |
| raw-area-query-warm | 1012.62 → 1076.56 | 281.58 → 281.60 |
| edited-incremental | 419.44 → 486.39 | 44.14 → 44.14 |
| edited-full | 33.15 → 47.90 | 3.86 → 3.86 |
| edited-query | 300.20 → 294.76 | 114.57 → 114.57 |
| clear-cache | 0.10 → 0.09 | 0.00 → 0.00 |

| 滚动 · 区间 / 帧数 | ms | 累计分配 MiB |
|---|---:|---:|
| dense/12000 | 164.23 → 167.17 | 60.97 → 60.97 |
| dense/2400 | 149.60 → 159.44 | 56.98 → 56.98 |
| dense/512 | 384.92 → 371.78 | 42.02 → 42.02 |
| edited/12000 | 155.08 → 153.40 | 60.97 → 60.97 |
| edited/2400 | 147.12 → 151.19 | 56.99 → 56.99 |
| edited/512 | 148.74 → 141.05 | 42.05 → 42.05 |
| opening/12000 | 2.85 → 2.80 | 0.18 → 0.18 |
| opening/2400 | 3.12 → 3.04 | 0.19 → 0.19 |
| opening/512 | 5.32 → 5.30 | 0.25 → 0.25 |
| raw/12000 | 1009.95 → 974.46 | 178.23 → 178.23 |
| raw/2400 | 865.19 → 863.28 | 231.17 → 231.16 |
| raw/512 | 748.46 → 776.38 | 218.97 → 218.96 |

### 新写入检查的批量成本

用[批量包](../../eng/Testing/BulkEditPerformance.md)的 `PointPaste` 和 `Controls`，每个场景 100,000 个对象。隔离两份同一个 CoordinationProbe（SHA-256 前缀 `68427E54`），本地脚本副本仅指定装载位置，分别装入 `fe7ab4e` 和交付依赖（Application `37674DF3` → `3225F345`）。两侧先验证原 6 GiB 进程树保护，各组各 3 轮，串行，启用原 `-FailOnRegression`。**18 个收发 / 操作场景均无复查项**，结果、选区数和内容摘要逐轮相同。均为内置合成输入，验证共用批量路径；RPN 特有的保留号、非法组合、失败不留修改另由上面的边界测试验证。

下表均为中位数。发送（cross）本身不执行历史操作，记作「—」；其余 Undo / Redo 是探针中的历史切换，不含界面等待，0.00 代表保留两位小数后的显示值。三组 receive 每次实际选中 100,000 个粘贴点；前两组为 CC11 → CC74（空目标、全部替换），第三组转 Pitch Bend。

| 场景 | 完成 ms | Undo ms | Redo ms | 累计分配 MiB |
|---|---:|---:|---:|---:|
| point-cc:cross | 409.6 → 432.1 | — | — | 43.7 → 43.7 |
| point-cc:receive | 1031.8 → 1067.3 | 0.03 → 0.03 | 0.01 → 0.01 | 89.2 → 89.2 |
| point-cc:crossreplace | 380.6 → 290.8 | — | — | 43.7 → 43.7 |
| point-cc:receivereplace | 1613.1 → 1603.3 | 0.02 → 0.02 | 0.01 → 0.01 | 172.9 → 172.9 |
| point-bend:cross | 186.9 → 187.1 | — | — | 43.7 → 43.7 |
| point-bend:receive | 354.1 → 390.8 | 0.01 → 0.01 | 0.01 → 0.01 | 89.2 → 89.2 |
| logical:move | 2225.0 → 2186.8 | 0.02 → 0.03 | 0.01 → 0.01 | 309.4 → 309.4 |
| logical:quant | 1601.7 → 1676.7 | 0.20 → 0.17 | 0.02 → 0.01 | 413.3 → 413.3 |
| parameter:move | 2143.6 → 2119.4 | 0.10 → 0.08 | 0.01 → 0.01 | 359.8 → 359.8 |
| parameter:quant | 1580.7 → 1677.5 | 0.02 → 0.02 | 0.01 → 0.01 | 472.1 → 472.1 |
| template:move | 2126.6 → 2049.1 | 0.10 → 0.09 | 0.01 → 0.01 | 365.6 → 365.6 |
| template:quant | 1623.7 → 1581.0 | 0.02 → 0.02 | 0.01 → 0.01 | 479.0 → 479.0 |
| template-cc:move | 1627.4 → 1724.7 | 0.01 → 0.02 | 0.01 → 0.01 | 506.4 → 506.3 |
| template-cc:quant | 1483.9 → 1446.9 | 0.02 → 0.02 | 0.00 → 0.01 | 490.0 → 490.0 |
| logical:delete | 847.0 → 970.9 | 0.01 → 0.01 | 0.01 → 0.01 | 100.6 → 100.6 |
| parameter:delete | 991.5 → 1054.1 | 0.01 → 0.01 | 0.02 → 0.02 | 120.5 → 120.5 |
| template:delete | 882.4 → 874.5 | 0.01 → 0.01 | 0.01 → 0.01 | 146.7 → 146.7 |
| template-cc:delete | 859.9 → 866.9 | 0.01 → 0.01 | 0.01 → 0.01 | 164.3 → 164.3 |

- 进程树 Private 峰（各组三轮最大值）：PointPaste 343.1 → 345.2 MiB，Controls 884.6 → 716.9 MiB。关闭后强制回收，参与进程托管堆合计中位数分别为 50.8 → 53.4 MiB 和 25.8 → 25.8 MiB。每侧检查 24 + 39 个夹具（含预热），项目、会话、文档存活计数及编辑页缓存残留均为 0。
- 有变慢项，例如逻辑音符删除中位数 +123.9 ms（+14.6%）、模板 CC 移动 +97.3 ms（+6.0%），未同时达到包内 20% 与 100 ms 的耗时复查线。不能据此推断所有规模都无时间代价。

### 回归、交接与限制

- SDK 10.0.404，Release `win-x64`；`Run-MidoraDesktop.ps1 -Configuration Release -PrepareOnly` 准备本地固定原生基线与 Native AOT Worker，标准桌面构建 0 错误 / 0 警告（不包括一次性 UAT 检查器自身的 WindowsBase 引用警告）。测试禁用交互及实时音频；BASS 原生仅用合成音色解码，未打开实窗、未向输出设备播放。标准目录供后续联验，不是 `dist` 发布。
- `src` 下 12 个测试项目共 **5,914 通过，0 失败，30 跳过**。通过数：Compiler 867、Playback 318、MidiExport 103、AudioRender 50、Audio.Bass 470、AudioDevice.BassWasapi 93、Application 1,907、Persistence 340、Desktop 911、Common 81、Midi 54、Desktop.Presentation 720。跳过：实窗 10、实时音频 18、外部音频样本 2（eek、Cyber Night，本轮未读）。不据此宣称设备或实曲听感已验。
- [编辑正确性包](../../eng/Testing/EditCorrectness.md) Full 在候选和交付版均另跑 1,324 通过（含重复覆盖，不与上项相加）：Presentation 134、Desktop 413、Application 771、Compiler 6。首次还原遇到 NU1900，已有依赖可用，重试与最终复测仅在各自命令进程关闭联网审计；不代表完成依赖漏洞扫描。未调用可选实曲 EC-08/09。在桌面、测试和隔离交付依赖目录中复核 6 种产品程序集共 37 份，SHA-256 均与交付版报告相符（Compiler `2D509B82`、Application `3225F345`）。另在离屏校验 BAML、输入与旧行删除；未弹窗、未切换焦点。
- [人工 03.a / 03.b](10-Acceptance.md#uat-gp-03)：三个合成项目已放本机 `outputs/GP4-20261230/`，分别用候选依赖和桌面 Release 依赖装载、编译及核对 20/20 个检查点，不计为人工通过。GP5 合验前如正式行为有变需重查样本。Bank 同义、PC 采用及跨轨承载顺序归 [GP5](05-Program-and-Projection.md)，尤其复核跨承载轨的 RPN / PB 与 Bank / PC，不能由本页的单轨导出测试推断已经通过。
- [文档检查](../../eng/Testing/Test-Documentation.ps1)另有 12 条既有引用未解析，按来源、类别和目标与修前逐项对照，无新增；不将全仓检查记作零问题。
