# GP6｜静音保留控制，切换不重置无关声音

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 04](10-Acceptance.md#uat-gp-04) · [下一阶段](07-Routing-and-Import.md)

**状态：未实施。** 接 GP1～5。**PM-03 是新行为；PM-04 是现有切换缺陷。** 两者共享测试，但不能以“过去已这样规定”实施新行为，也不能以“新要求还没入规格”为由把已知误停判成正常。GP7 和 GP8 可不等本阶段。

[原需求、观测及链路](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-03) · [误停与帧偏差实测](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-04) · [Q-PM01～02](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#questions) · [§13.10、13.12、13.17、13.19、13.30](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) · [§23.4、23.10、23.13](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [§24.9 监听](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md) · [INV-011、016、018、060、065、067、068、070、071、073、087](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。

<a id="gp6a"></a>

## GP6a · 先把规格差异与技术风险分开

1. **PM-03 已确认但未同步。** 实施 GP6a 时按[长期授权](../../AGENTS.md#1-事实来源与语言)先更新 §13.10 主定义，不重复请示。逐条核对 .4～.10 与 §23.4.3、23.13.3 的过滤和恢复描述；联查 §12.6.2、13.12.2、13.19.10～13、13.24.2、16.7.5、24.9、00/22 和相关 INV、[音频 ADR](../audio/Midora-Audio-Backend-Architecture-Decisions.md)及 [VI-f 的接续约束](../Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#monitor)。只替换确认范围内的冲突部分，保留历史与原答，补记[衔接结果](../alignment.md#srs-pending)。规格未同步前不切换正式策略。新语义或 GP6c 协议方案不在这项授权内。
2. **Q-PM01 不适用。** 不重写 Note On、Note Off、零力度 Note On 的过滤、跨轨配对、FIFO 或释放规则。已有音符只能作为不误停、不泄漏的观察信号。若验证表明必须改变音符事件处理才能满足连续性，记录最小冲突、代价和受影响场景，停下该分支，不能自行选旧提案 A 或 B。
3. **Q-PM02 A。** 即使来源被静音，明确写入的 CC120/123 在原 Tick 仍可影响整个共享通道；起播或跳到之后不补放。要与 Root 规定的硬边界清理、监听器临时发出的清理分开断言；后者不能借此清空别轨。

<a id="gp6b"></a>

## GP6b · PM-03｜来源可听性、控制有效性、PCM 需求三件事

先做起播前已启用开关，再做跳转与现有回绕；播放中改变交 GP6c/d 整体验证。不得交付只在起播时正确的半套规则。

| 判定 | 保持或改变 | 验证反例 |
|---|---|---|
| 谁可发声 | 沿用组 Solo 优先，否则轨 Solo，再排除组/轨 Mute；保留批量原子性、当前工程成员及原音符行为 | 新增、改绑、删成员、重开、Reset All，组与轨独立，解静音不重触旧音 |
| 谁提供控制 | 新目标：所有正式参与主播放的来源，在其有效执行域内按原顺序贡献非音符，包括初始化、历史恢复、映射输出、普通 CC、Bank/PC、PB、参数、压力和已准入的模式 | 同 Channel 号但不同 Port/Root、同 Definition 不同 Usage、隔离声部、区间断开不能相互污染。CC91/93 仍 NOFX；未知 SysEx/Meta 不发，历史逐键压力不补 |
| 谁须解码/合成 | 精确命中仍抑制上游需求，混合只生产未覆盖部分。全静音域可省无可观察的工作，但必须保证下一次需要时的有效状态 | 同一共享域仍有可听来源时不得漏控制。不能每轨分别合成求和，不从已混合 PCM 减去一个成员 |

逐层核对 [事件需求](../../src/midora-audio/Midora.Audio/MidiRenderEventStream.cs) → [分页范围历史](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs) → [音频投影](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.cs) / [滚动读取](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.RollingReader.cs) → [ShouldSubmitScheduledEvent / UpdateOwnerAudibility](../../src/midora-audio/Midora.Audio.Bass/Internals/BassMidiPort.cs)。不要只改最后一个开关。控制已经持续生效时，解静音不能重复执行。显式选轨、独立 Segment 试听、音乐源、Modified、Undo、canonical、SMF、WAV 和监听开关的视图持久化归属不变。

**判据**：B 在 60 写 20、A 在 70 写 35；同一共享域，Mute A 或只 Solo B，120 处从头、直接开始、跳转和切换后均应是 35。分别换 CC11、PB、共享逻辑映射；独立域的 B 仍为 20。再测踏板、PC、跨轨拆写参数、GS/XG、明确清音、全静音后再启用。不能让 127、20、35 分别随存储路径出现。用同一正式结果中的真实来源，不以 SMF 承载轨代替。

<a id="gp6c"></a>

## GP6c · PM-04｜先证明能保住未操作来源，再决定改动面

**先做隔离原型并评审，不预设 ABI 变化。** 追踪 [控制器](../../src/midora-core/Midora.Playback/PlaybackController.cs)、[持久会话](../../src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerSession.cs)、[Worker.RunPlayback](../../src/midora-audio/Midora.Audio.Bass.Worker/Program.cs)、[滚动源](../../src/midora-audio/Midora.Audio.Bass/RollingPreparationRenderSource.cs) 到 [SeekForMonitoringColdStart](../../src/midora-audio/Midora.Audio.Bass/Internals/BassMidiPort.cs)。

1. 先测 B 只有未来控制、A 正在发声；再测独立 Unit、共享 Root/Usage、MIDI 与逻辑交错、隔离实例。用[原帧窗和对照](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-04)检查未动 A 的状态、波形连续性和后续事件。对比不切换、从头已静音 B、中途切换，控制与响度分开。不能用仅仅非零代替正确；明确通道命令导致的正常停顿另算。
2. 记下请求位置、已提交/已消费、实际端点生效帧、合成预取位置、Limiter 前瞻与事件代。CC11 在 Tick 40、110、130 依次写 36、73、51。请求位置 120 读到 73，实际落在 100/120/140 应分别是 36/73/51。按最终边界恢复真实域，不按新增可听轨 ID 分批拼末值。换轨顺序对照 CC121 与 CC11 先后；GS 和 XG Part Mode 在 T 前、T、T 后均验；当前常规监听命令不能携带模式，须证明正式类型如何到达生效点，不放开任意 SysEx。保留提前准备下界，不把它当成已生效位置。
3. 分开验证未受影响域的原生连续状态和有限预取续接、受影响共享域的单流正确性。先算最大预取跨度、Unit 数、内存和回收时机。已推进到未来的合成器不是过去状态，回放旧混音、删掉所有 Reset、给每轨新建长期 Stream 都不可直接采用。保护正在听的其他来源，不得重放旧 Note On。已有 §13.10.10 的受控 Buffering 和限定域冷启动仅能在规定条件下使用，不能把全局误停改成默认局部误停。
4. 评审输出：哪些路径可证明等价、哪些仍有缺口、候选及否决证据、是否真需 Worker 协议或并发变更。若需改协议，先补设计、读写版本配对、旧端拒绝与部署验证；审批前不把候选写成既成规则。部分通过要明确到独立/共享、冷/热路径，未证明的不得算完成。

<a id="gp6d"></a>

## GP6d · 合回归与交付

- 切换按修订和命令代次原子替换，旧代保持可读至明确 Seek；Reader 快照、代内计数与 Seek 同锁，持续遵守新代起点下界。回调不得等锁、分配、编译、读盘。精确命中免查，旧缓存失效后按现行协议持续不复用旧结果。检查 Unit/Span key、发布途中失败、连续快速反向切换、环满、Stop 抢占、Buffering 恢复和临近自然终点。短淡入不能掩盖持续断音；全局 Master/Limiter 只处理一次。
- 必测无滚动/仅事件流/滚动、常驻/分页、缓存关闭/冷/热/混合。GP1 合法消息和失败原子性、GP3/5 所有有效控制均复跑。校验编译、显式导出与离线渲染不被 M/S 改写。用 [工程验证页](09-Verification.md#audio) 复核源需求、设备交接、资源与 16～400 轨负载；无授权不把模拟后端结果当物理端点实测。
- **交付条件**：PM-03 与 PM-04 分开记结论，附监听前后对照和未测组合，交人工 04。此处不承诺切换提速、无缝循环或完成 [延期的 09.e、10.a～d](../Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat-deferred)。
