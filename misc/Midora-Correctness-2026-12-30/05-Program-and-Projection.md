# GP5｜音色状态、恢复承载与实际预载

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 03](10-Acceptance.md#uat-gp-03) · [下一阶段](06-Live-Monitoring.md)

**状态：未实施。** 接 GP3、GP4。用同一组输入回答四个不同的问题：哪一项胜出、以什么顺序发给合成器、哪些生成消息落在哪条文件轨、真正要加载哪个音色。不要让其中一层替其他层重算。

[原音色矩阵](../maintenance/srs-consistency.md#音色状态与范围输出) · [双入口对照](../maintenance/srs-consistency.md#事件乐器) · [§8.55 Bank 与 Program](../Midora-SRS-Initial-Release-v0.1/08-SubVoice-and-MIDI-Event-Editing.md) · [§12.4.3、12.10～11 恢复和排序](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) · [§14.12～13 编码与顺序](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md) · [§23.7.5 归属](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [§6.4 音色来源](../Midora-SRS-Initial-Release-v0.1/06-SoundFont-and-Sound-Resources.md) · [INV-033、045、047、049～053、079](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。

<a id="gp5a"></a>

## GP5a · GAP-SRS18｜Bank 分量：入口不同、作用相同

- 按 [Q-SRS23 B](../maintenance/srs-consistency.md#q-srs23) 检查 CC0/MSB、CC32/LSB。先在各自入口完成正常编辑和组内累计；同层、同一生效时点、同分量仍有两种入口明确写入，即使都是 7 也报 Error 并定位双方。覆盖各层初值、Project Reset、模板/共享链、逻辑组；区分工程级错误和定义参与策略。不擅定后写覆盖、不因上层遮盖而无视错误。
- 上下层可换入口取基值：工程 CC32=9、声部 LSB=7 应为 7；反向则为 9。Project Reset 只给 CC32=9，要求该分量基线时，逻辑清理与 Pure MIDI 起始都取 9，不套用 0。不同 Tick、分量错开、缺省与显式 0、禁用映射、同一入口多条合法映射均作反例。保留双方源记录、可修旧工程、显式 Inst. 关联和纯 MIDI 原序。

<a id="gp5b"></a>

## GP5b · GAP-SRS07｜取值优先级不是发送顺序

- **GP3 实测补例，未解决**：[RangeExportDoesNotRestoreThePreviousExpressionOverANewActivation](../../src/midora-core/Midora.MidiExport.Tests/CanonicalMidiFileExporterTests.cs)。非隔离同一声部两次触发首尾相接；CC11 基线 77，首音相对 48 写入 40。导出 [95,192) 与 [96,192) 比较：后者在 96 先准备恢复组，再激活，输入的 CC11 已正确为 40 → 77，但合法的两个音色组仍触发 `MIDORA-MIDI-EXPORT-BANK-ORDER`。本步应把 96 的验证从编译序列扩至实际文件读回，检查 Tick 0 的 CC11=40 → 77 → Note On、音色及来源，并保留单组乱序反例。

[角色和投影](../../src/midora-core/Midora.Compiler/Contracts.cs)、[CompactCanonicalComparer](../../src/midora-core/Midora.Compiler/CompactCanonicalStorage.cs)、[ValidateBankProgramEvent](../../src/midora-core/Midora.MidiExport/CanonicalMidiFileExporter.cs) 一起检查。先区分恢复、旧生命周期结束、激活和当前写入，再逐组判断胜出值与顺序。保留来源及角色，不能把所有 Bank 提到全 Tick 所有 PC 前面。

- 激活初值 (5,7)、PC12，模板或映射只覆盖 LSB=9，首组为 `5 → 9 → PC12`。同组只覆盖 MSB=60 时保留 LSB 和 PC。运行中单写 Bank 不补 PC；普通 CC32 和 PC14 同组需先发 CC32。复跑 Tick 0/12、MSB/LSB 任意子集、带/不带 PC 及全量/增量。
- 弯音范围事务先于同组 PB，RPN/NRPN 内部不交错；旧音关闭、必要清理、新激活、写入、新音按生命周期顺序。Whole Project、Per Logical Track、Per Port 三入口均测适用样本；合法多组不再误报 `MIDORA-MIDI-EXPORT-BANK-ORDER`，故意破坏单组顺序仍拒绝。不能靠输出重排或跳过验证。

<a id="gp5c"></a>

## GP5c · GAP-SRS09｜音色何时被采用

共用 GP3 的历史和有界失效模型。显式记录最近有效 PC **执行时**采用的两项 Bank、Program，及之后仅等待下一次 PC 的 Bank 分量，连同真实来源。没有用户 PC 以实际激活基线为准。同编号 PC 仍可能切换 Bank。逻辑和共享 Fixed/Auto 都要测，不能仅拼三个末值。

基准：0 写 Bank(5,7)→PC12；12 只写 LSB=9；22 触发，36 才写 PC14。对照[原决定与字节样本](../maintenance/srs-consistency.md#q-srs10)：

| 截入位置 | 必须观察到的结果 |
|---|---|
| 0、11 | 区分正常建立和历史恢复，12 仍只写原事件一次 |
| 12 | 先恢复 5、7、PC12，再执行原始 9；不可把 7 提前去重 |
| 13、22 | 恢复 5、7、PC12，再放回待用 9，不多发 PC；22 仍用 (5,7) |
| 36、37 | 36 先恢复旧组和待用 9，再执行原 PC14；37 已采用 (5,9) 的 14 |

再测 36 的显式同编号 PC 与仅有同值逻辑点、多个连续 Bank、不同写入轨、共享区间相接/断开、Unit 重用与缓存命中。检验后续第一条 PC 的效果，不只看起播是否成功。

<a id="gp5d"></a>

## GP5d · GAP-SRS10｜执行来源和 SMF 承载分开冻结

- 同 Root 中途截入的所有**派生通道恢复**按冻结组序，集中写入入选且在 T 有活动段的最前子轨。检查 `ExportTrackId`、执行来源、通道、查询与实际编码字节。包括音色、普通 CC、PB、参数及选择、压力、必要重置和应写文件的模式；仅音频特权投影不额外输出。原始 T 写入、首次初始化、清理和 EOT 按各自规则。
- [跨轨对照](../maintenance/srs-consistency.md#gap-srs10共享-root-的通道恢复消息被拆到不同-mtrk)：第 2 轨段尾 E=100/14/13 × T=12/13/14/37，交换轨序、筛选和另一 Root。再测 `A=[0,10)` 在 9 写 73，`B=[10,110)`，导出 `[22,96)`：恢复写到 B，来源 A，A 的 EOT=0；改 B 起点为 11 或只选 B 不从 A 恢复。不能合轨、加控制轨或改监听归属。
- 用 [PureMidiRangeExportTests](../../src/midora-core/Midora.MidiExport.Tests/PureMidiRangeExportTests.cs) 和 [轨道归属测试](../../src/midora-core/Midora.MidiExport.Tests/MidiExportTrackOwnershipTests.cs) 对照执行页、分轨页及逐轨解析。GP8 按最终归属判断跨轨风险，不能把生成组内部多个原来源当成跨轨冲突。

<a id="gp5e"></a>

## GP5e · GAP-SRS12｜预载清单与实际起音相符

检查 [分页预收集](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs)、[音频 Unit 投影](../../src/midora-core/Midora.Playback/CanonicalAudioUnitProjection.cs)、[计划适配](../../src/midora-core/Midora.Playback/MidiRenderPlanAdapter.cs) 与 [计划自身收集](../../src/midora-audio/Midora.Audio/MidiRenderPlan.cs)。只从正式结果取引用，不改变触发或声音事件，不为收集再扫描整曲音符。按 [§13.12.9 预载](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、[§15.6 渲染](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md)分别核对引用和加载行为。

1. [16 组原对照](../maintenance/srs-consistency.md#gap-srs12预载清单可能漏掉当前真正采用的音色)：Bank(5,0)→PC12；12 只改 MSB=9，22 唯一新音，36 才重发 PC12，引用不能漏 5/12；改在 16 重发时实际需要 9/12。这里统计 MSB/Program，不能用它证明 LSB 路由正确。
2. 交叉常驻/分页、逻辑、实时/试听/离线和冷热计划；独立核对未映射 SF2、映射 SF2、SFZ 名义源和 fallback，区分准备缺项、真实加载失败和输出。先前只证明部分计划漏项，不能据此宣称曾有设备欠载。不要恢复静置预渲染或改 SoundFont 配置。
3. **PM-01 合验**：把 GP4 中的固定映射、手写 CC 与高级范围、GP5 的 PC/Bank 和接续写入叠到 GP3 的起点矩阵，比较从头、Start、Seek、适用的预览、范围 SMF 和 WAV。不要求不同容器字节相同；要求值、顺序、来源、实际使用音色一致。未完成的听测或外样本明确单列。

**交付条件：** 同一场景提供取值、执行序、分轨编码和预载四个层面的结果，交人工 03。GP6 消费正式状态而不重算；GP8 再验文件级组合。
