# GP4｜事件乐器：映射、弯音范围与高级参数

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 03](10-Acceptance.md#uat-gp-03) · [下一阶段](05-Program-and-Projection.md)

**状态：未实施。** 接 GP2，GP3 作为手写控制的比较基线。修的是**从头编译也会错**的有效值、发送与诊断。输入包括初值、模板、曲线/包络、独立 CC 和逻辑参数；输出是正式目标组，不能写回源对象或改变映射身份。

[§8.55～57 高级 MIDI 目标](../Midora-SRS-Initial-Release-v0.1/08-SubVoice-and-MIDI-Event-Editing.md) · [§9.1、9.4、9.8.5 分层求值](../Midora-SRS-Initial-Release-v0.1/09-Curves-Logical-Parameters-and-Mapping.md) · [§11.16～18 实例与参数](../Midora-SRS-Initial-Release-v0.1/11-Logical-Tracks-Segments-and-Arrangement-Semantics.md) · [§12.6、12.8.7、12.11.5 校验与排序](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) · [§16.9.2 旧记录](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) · [§20.4.1、20.6.8 批量与粘贴](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) · [INV-046、047、100、102](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。

<a id="gp4a"></a>

## GP4a · GAP-SRS06｜每层各自完成，逻辑层只在组末应用目标策略

按 [Q-SRS07、08](../maintenance/srs-consistency.md#已确认的映射决策)、[两层对照](../maintenance/srs-consistency.md#两层映射与结束-tick)核对 [MappingEngine.Apply](../../src/midora-core/Midora.Compiler/MappingEngine.cs) 与 [EmitParameterMappings / NormalizeTargetValue](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs)。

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
