# 音频、播放和试听

[文档入口](../README.md) · [当前交接](../STATUS.md)

先查 [任务约束](../rules/audio.md) 与 [§13 播放和预览](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)，再按编号找决定。若只问现在还需做什么，读[当前交接](../STATUS.md)和 [人工合并批](../Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat)。本页链接不授权接触设备、实窗、外部音色库或样本。

## PM：中途起播与共享监听

[调查与复现](Midora-Playback-Range-and-Monitoring-2026-12-30.md) · [修复与复验建议](Midora-Playback-Range-and-Monitoring-2026-12-30.md#plan) · [Q-PM01～02](Midora-Playback-Range-and-Monitoring-2026-12-30.md#questions)。PM-02 解除 Mute/Solo 的入队错误已修复并通过[人工验收](../Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-01-result)：[ADR-AUDIO-029](Midora-Audio-Backend-Architecture-Decisions.md#gp1-handoff) · [GP1 离线复验](../Midora-Correctness-2026-12-30/01-Monitoring-Commands.md#gp1-evidence)。PM-01 中途起播与 Seek 的[通道恢复](../Midora-Correctness-2026-12-30/03-Channel-State.md#gp3-evidence)已离线复验，[人工 02 及两首实曲补听](../Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-02-result)已通过；映射、音色和预载仍待 GP4/5。PM-03 静音轨非音符、PM-04 其他轨持续音被切断仍待处理。

## DX2：停止后很快重播

[Q-AUD32 原答与实验边界](../Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md#follow-up) → [§13.14.9 已停流设备的短时复用](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md#13149-已停流设备的短时复用)、[INV-137](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md#221-跨系统不变量) → [ADR-AUDIO-028](Midora-Audio-Backend-Architecture-Decisions.md#1019-adr-audio-028dx2同一工程会话内短留已停流的-wasapi-连接2026-12-29) → [DX2 最终对照与实机边界](../Midora-Editing-and-Playback-2026-12-21/31-DX2-Stopped-Output.md) §3～5 → [UAT-EP-09.f、h](../Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat)。正式播放及正式试听可在同会话重验连接；不是静置预渲染。纯音高反馈、首次或超时不套用收益；主窗排队另看 §3.4。

- [ADR-AUDIO：BASS、Worker 与设备生命周期](Midora-Audio-Backend-Architecture-Decisions.md)：按条读。001～008 为基础链；021～022 为状态发布与缺帧；023～028 为近期修订。开头的日期和“实现中”不代表每条的现状。

## 查停播、欠载与缓存

[VI 计划与延期](../Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#deferred) · [VI-0 基线](../Midora-Editing-and-Playback-2026-12-21/21-Batch-VI-Baseline.md) · [索引接收](../Midora-Editing-and-Playback-2026-12-21/22-Batch-VI-a1.md) · [停止交接](../Midora-Editing-and-Playback-2026-12-21/23-Batch-VI-a2.md) · [自然排尽](../Midora-Editing-and-Playback-2026-12-21/25-Batch-VI-b1.md) · [零帧](../Midora-Editing-and-Playback-2026-12-21/26-Batch-VI-b2.md) · [Tooltip](../Midora-Editing-and-Playback-2026-12-21/27-Batch-VI-c.md) · [起播和试听](../Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md#results) · [冷播](../Midora-Editing-and-Playback-2026-12-21/29-Batch-VI-d.md) · [热播结论](../Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#completion)。VI-e 的 [读块](../Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#read-design)、[松键争用](../Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#gate-handoff)、[最小缓冲](../Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#opening-wake) 分开计，[中断与恢复](../Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#reboot) 不进入成功统计。复跑入口是 [播放验证包](../../eng/Testing/PlaybackBaseline.md)。

- [VM-12 共享状态读取修复与双窗复测](Midora-Audio-Worker-Status-Publication-2026-12-18.md) · [共享状态 seqlock 旧读法](Midora-Shared-Audio-Worker-Status-Seqlock-Requirement-Trace.md)：021 原子发布取代早期单副本读取，保留 VM-12 失败与复测。
- [Q-NUI-034～042：分段与缓存设计问答](Midora-Segment-Compilation-and-Audio-Cache-Design-Discussion-2026-08-08.md) · [Segment／Unit PCM 缓存追踪](Midora-Segment-Unit-Audio-Cache-Requirement-Trace.md) · [Segment Pack 与滚动准备](Midora-Segment-Pack-and-Rolling-Preparation-Requirement-Trace.md)：先看缓存层次和设计问答，实际实现和后续读放大见 VI-d/e。
- [恢复连续性与缓存保留](Midora-Playback-Recovery-Continuity-and-Cache-Retention-Requirement-Trace.md) · [恢复缓冲与游标](Midora-Playback-Recovery-Spool-and-Cursor-Requirement-Trace.md) · [终态快照与重开音色库](Midora-Playback-Terminal-Snapshot-and-SoundFont-Reopen-Requirement-Trace.md)：历史恢复和终止条件，连续缺帧另查 ADR-AUDIO-022。
- [Mute/Solo 滚动预备](Midora-Mute-Solo-Rolling-Preparation-Requirement-Trace.md)：既有滚动准备不代表 VI-f 已实施。
- [跨轨道的中途状态还原](Midora-Cross-Track-Range-State-Restore-Requirement-Trace.md) · [Pure MIDI Channel Mode SysEx 投影](Midora-Pure-MIDI-Channel-Mode-SysEx-Audio-Requirement-Trace.md)：同通道中途状态与有限 SysEx 特权；投影不等于发送任意 SysEx。

## 查试听和文件渲染

§13.22.7 按住预览与 §13.24.5 纯音高反馈分开。文件按 [§15 渲染](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md) 检查，不用实时端点的现象证明文件正确。

- [持久 Worker、Lane 与纯音高试听](Midora-Persistent-Audio-Worker-Event-Lanes-and-Pitch-Audition-Design.md) · [按键时长与可听因果边界](Midora-Held-Preview-Causal-Gate-Requirement-Trace.md) · [离开工作区只停止键盘预览](Midora-Event-Instrument-Preview-Workspace-Exit-Requirement-Trace.md)：早期反馈通道与按键边界，后续以 ADR-AUDIO-027/028、INV-039/082 为准。
- [完整试听上下文与旧 Folder 限定](Midora-Preview-Instrument-Context-Requirement-Trace.md) · [预览范围的 Int64 边界](Midora-Preview-Int64-Range-Requirement-Trace.md) · [SubVoice 独立监听与可听集合](Midora-SubVoice-Preview-Listening-State-Requirement-Trace.md)：上下文、时间与监听；旧 Folder 范围不适用。
- [Segment 试听绑定](Midora-Segment-Preview-Binding-Requirement-Trace.md) · [损坏绑定的试听边界](Midora-Segment-Preview-Damaged-Binding-Requirement-Trace.md)：Segment 正常及损坏绑定。
- [音频文件渲染](Midora-Audio-Render-Requirement-Trace.md) · [损坏绑定：文件渲染边界](Midora-Audio-Render-Damaged-Binding-Requirement-Trace.md)：[Q-GP05](../Midora-Correctness-2026-12-30/05-Program-and-Projection.md#q-gp05) 后只输出一个 Whole Mix WAV，支持勾选一条或多条轨道。
- [Tempo 到采样帧的 Int64 映射](Midora-Tempo-Sample-Map-Int64-Requirement-Trace.md) · [BASS 分块结果确定性](Midora-BASS-Block-Size-Determinism-Requirement-Trace.md) · [原生互操作与 ABI](Midora-Native-Interop-Requirement-Trace.md)：时基、分块确定性和互操作，不替代实际设备测试。

## M-AUD 早期验收

这是 2026-08 的历史人工门，不是本次设备或正式发布结论。

- [M-AUD-001～012 总签收](Midora-Manual-Audio-Acceptance.md) · [M-AUD 阻塞修复](Midora-Manual-Audio-Blocking-Fixes-Requirement-Trace.md)：总判定与修复点；下方原始失败不回填。
- [M-AUD 初测失败快照](Midora-Manual-Audio-Acceptance-Snapshot-2026-08-07.md) · [M-AUD 复测快照](Midora-Manual-Audio-Acceptance-Retest-Snapshot-2026-08-07.md) · [M-AUD-012 最终通过快照](Midora-Manual-Audio-Acceptance-M-AUD-012-Pass-Snapshot-2026-08-07.md)：依次为初测、复测、最后一项补证。
