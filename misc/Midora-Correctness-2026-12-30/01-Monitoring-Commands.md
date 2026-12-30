# GP1｜解除 Mute / Solo 时不再误拒绝控制消息

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 01](10-Acceptance.md#uat-gp-01) · [下一阶段](02-Scope-and-Boundaries.md)

**状态：未实施。** 独立先修 [PM-02](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-02)。只解决合法的 Pure MIDI CC91/93 走错音频入口，**不承诺本步能消除切换断音或恢复错误**。原异常：`The audio worker MIDI command payload is invalid. (Parameter 'command')`。

## 输入和底线

- [§13.12.6 Reverb / Chorus 禁用](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) · [§23.13.2 音频特权](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [§14.12.5、7 文件保留和初始化](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md) · [INV-011、016、060、070](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。本步无需先改监听规格。
- 基于当前播放修订、有效 M/S 集合、正式恢复组和**已经在用的 Unit 路由**，提交一批完整可执行的监听命令，或明确失败且原状态可用。只处理消费侧，不改项目、历史、编译指纹、MIDI 文件或混响/合唱支持范围。不把“投影忽略”等同于“数据非法”。

<a id="gp1a"></a>

## GP1a · 用真实发送端复现，再统一投影

1. TPQN 480，A/B 共享 Root，A 在 10 写 CC11=43，40 写 CC91=40、41 写 CC93=36；B 有持续内容。冻结消费帧到 Tick 120，分别解除 A 的 Mute、取消 B 的 Solo。[PlaybackTests](../../src/midora-core/Midora.Playback.Tests/PlaybackTests.cs) 的假设备可给出位置，但接收器必须接到真实 [SharedAudioWorkerControl](../../src/midora-audio/Midora.Audio/SharedAudioWorkerControl.cs) 写入与读回，不能只检查构造成功。
2. 逐项交换：仅 91、仅 93、两者、两者均 0、两条首次都在 150（起点仍可能有系统零值）、只剩 CC11、两条消息来自不同轨、取消逻辑轨 Solo 间接恢复 MIDI。旧版失败先留存。命令环未满也会失败，不归因于设备、Worker 退出或重试次数。
3. 对照 [常规计划](../../src/midora-core/Midora.Playback/MidiRenderPlanAdapter.cs) 与[分页投影](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.cs)，在 [PlaybackController.ApplyMonitoringChange](../../src/midora-core/Midora.Playback/PlaybackController.cs) 仍保有消息角色、来源和路由时共用准入规则。只有允许忽略的消息不产生发送命令；其他合法消息保持原顺序、来源和活动路由。只剩来源开关仍须提交。非法逻辑目标仍在原门拒绝，不得放宽 IPC、吞异常或让后端执行效果。
4. 对照同一输入的编译事件、逐轨 SMF 与最终音频命令。前两者仍有用户原值和重复，SMF 专属零值仍单列；不会把显式 BASS 忽略推广到所有未识别消息。

<a id="gp1b"></a>

## GP1b · 失败原子性与重试

- 逐轨、组、批量、Reset All、已在 Buffering、开头无历史、最后一帧、Stop 抢占均测。对照 [共享区的拒绝与优先级测试](../../src/midora-audio/Midora.Audio.Bass.Tests/SharedAudioWorkerControlTests.cs)、[桌面批量监听](../../src/midora-desktop/Midora.Desktop.Tests/TrackMonitoringBatchTests.cs)及持久会话。分别断言 UI、控制器开关、事件需求、队列、消费端最终状态。修合法输入不能导致命令落在上次播放。
- 按投影后的真实批次做容量预检。空余刚好、少一位、绕环、非法内容放在末项、并发 Stop、下一次合法替换。调查基线协议 v10 的 1,024 项和 1,053 条反例是**另一条失败路径**；若无法完整提交就按约明确拒绝，不能先发布一半、扩容掩错或静默丢控制。失败后原过滤不变且下一次可正常操作。
- 原调查中 Cyber Night 有 49/235 次解除 Mute 被拒，另有 Solo 反例；获当次授权才复跑同一表。目标是这些合法批次不再出现该异常，保留 eek 与 Tick 0 阴性对照。样本不可用时用自包含合成例做自动门，外样本单记未跑，不拿合成结果顶替。

**交付条件：** 给出修前拒绝、修后实际命令、故意非法批次无半提交、正式 MIDI 未改四类证据。交 [01](10-Acceptance.md#uat-gp-01)；后续 GP3 改恢复内容、GP6 减少冗余恢复时都重跑。若新路径不再需要恢复包，另留直接投影用例，不能以“没走到”证明修好。
