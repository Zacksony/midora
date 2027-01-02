# 按需求编号查决定与交付

[文档入口](README.md) · [只看未完成事项](STATUS.md) · [查验证工具](verification.md)

同一字母或数字在不同计划中会重复。先认编号前缀，再读最后一次明确修订；**计划表、工程实测、用户签收、正式发布是四件事**。查正式要求仍回到 [SRS](Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md)。规格差异见[衔接说明](alignment.md)和[本轮决策单](maintenance/srs-consistency.md)（[已定 Q-SRS01～28 总览](maintenance/srs-consistency.md#决策进度) · [22～25 数值与输出](maintenance/srs-consistency.md#已确认的双入口与导出边界) · [26 无通道空轨](maintenance/srs-consistency.md#q-srs26) · [27～28 轨尾与消息回读](maintenance/srs-consistency.md#已确认的轨尾与回读决定) · [实现差异](maintenance/srs-consistency.md#实现差异)）。

## ORD：纯 MIDI 同 Tick 编辑顺序与三种钢琴卷帘 List

[方案 C 与 CW 前置条件](Midora-Same-Tick-Order-2027-01-01/README.md) · [ORD0～4 与静态核对](Midora-Same-Tick-Order-2027-01-01/01-Plan.md#steps) · [Q-ORD01～12 原答](Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#round1) · [Q-ORD13～16 原答](Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#round2) · [Tick 768 复现、工程门与 UAT-ORD-01～02](Midora-Same-Tick-Order-2027-01-01/03-Verification.md)。[分步实测与复核](Midora-Same-Tick-Order-2027-01-01/04-Implementation.md)。含[补问 17](Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#q-ord17)在内的 17 项均已确认，ORD0～4 已实施，2027-01-02 用户确认[两组 8 项验收全部通过](Midora-Same-Tick-Order-2027-01-01/03-Verification.md#uat-results)，对 CW 的前置阻塞已解除。

## CW：编曲工作流与项目管理

[立项时草稿第 1～49 行与补充 → CW-01～32](Midora-Composition-Workflow-2027-01-01/README.md#coverage) · [批次与依赖](Midora-Composition-Workflow-2027-01-01/README.md#order) · [分批结论及原答](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#start) · [补充 3 原题与原答 45～55](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#round3) · [工程与人工验收草案](Midora-Composition-Workflow-2027-01-01/07-Verification.md)。CW1～CW7 共 30 条拟议任务，无待答项，尚未实施；[CW8、CW9 已取消](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#cw-cancelled)。

## GP：编译、播放与 MIDI 文件正确性

[阶段与依赖](Midora-Correctness-2026-12-30/README.md#order) · [GAP-SRS01～25、PM-01～04 逐项去向](Midora-Correctness-2026-12-30/README.md#coverage) · [工程验证和证据](Midora-Correctness-2026-12-30/09-Verification.md) · [UAT-GP-01～05](Midora-Correctness-2026-12-30/10-Acceptance.md)。GP 是实施计划；原始差异、复现和用户回答仍分别保存在 SRS 决策单和 PM 调查页。

## PM：播放范围与轨道监听

[PM-01 中途与跳转](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-01) · [PM-02 解除过滤报错](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-02) · [PM-03 静音轨的控制](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-03) · [PM-04 切换误停](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-04) · [Q-PM01～02](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#questions)。关联 GAP-SRS11、14、15、19 和延期的 VI-f，非批次验收记录。

## EP：编辑体验、批量操作与播放

[EP 工作台](Midora-Editing-and-Playback-2026-12-21/README.md)按 EP 号分配任务。需求原页：[命令与反馈](Midora-Editing-and-Playback-2026-12-21/01-Commands-and-Feedback.md) · [渲染与导航](Midora-Editing-and-Playback-2026-12-21/02-Rendering-and-Navigation.md) · [粘贴、列表与轨道](Midora-Editing-and-Playback-2026-12-21/03-Paste-List-and-Tracks.md) · [播放与默认值](Midora-Editing-and-Playback-2026-12-21/04-Playback-and-Defaults.md)。早期 W 编号不要当作批次编号。

| 问题 | 决定与原答 | 实现、失败与复验 |
|---|---|---|
| I～II：小操作反馈、文件选择器、绘制 | [第一轮](Midora-Editing-and-Playback-2026-12-21/05-Decisions.md) · [补充](Midora-Editing-and-Playback-2026-12-21/06-Follow-up-Decisions.md) | [I 签收](Midora-Editing-and-Playback-2026-12-21/09-Batch-I-Implementation.md#uat) · [II 签收](Midora-Editing-and-Playback-2026-12-21/10-Batch-II-Implementation.md#uat) · [EP-07 性能回修](Midora-Editing-and-Playback-2026-12-21/11-EP07-Preview-Performance.md#uat) |
| III：独立点、跨 Lane、列表 | [剩余决定](Midora-Editing-and-Playback-2026-12-21/07-Remaining-Decisions.md)；同时翻查第一轮和补充 | [原验收](Midora-Editing-and-Playback-2026-12-21/12-Batch-III-Implementation.md#uat) 后以 [05.b+/c+/f](Midora-Editing-and-Playback-2026-12-21/12-Batch-III-Implementation.md#follow-up) 和 [05.g](Midora-Editing-and-Playback-2026-12-21/12-Batch-III-Implementation.md#selection-tools) 限定的变更为准 |
| IV～V：区间、选轨、属性 | Q-NAV、Q-RANGE、Q-TR；[属性补充与 Q-TR26](Midora-Editing-and-Playback-2026-12-21/08-Track-Properties-Decisions.md) | [IV 操作与 UAT](Midora-Editing-and-Playback-2026-12-21/13-Batch-IV-Implementation.md) · [V 交付与复验](Midora-Editing-and-Playback-2026-12-21/14-Batch-V-Implementation.md#uat) |
| VI：停止、时序、起播与性能 | [计划和依赖](Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#order) · [修订 6](Midora-Editing-and-Playback-2026-12-21/18-Batch-VI-Decisions.md) · [修订 7～8](Midora-Editing-and-Playback-2026-12-21/20-Batch-VI-Follow-up.md) · [修订 9～11](Midora-Editing-and-Playback-2026-12-21/24-Batch-VI-d0-Startup.md#decisions) · [Q-AUD32](Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md#follow-up) | [最初调查](Midora-Editing-and-Playback-2026-12-21/15-Batch-VI-Investigation.md) · [逐次读数](Midora-Editing-and-Playback-2026-12-21/16-Batch-VI-Observations.md) · [统一验收](Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat) · [分步骤实测和 DX2](audio/README.md) |

工程验证时从 [证据口径](Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#evidence) 选场景，再到 [回放说明](../eng/Testing/PlaybackBaseline.md) 查对应冻结输入。VI-d0 的候选实验不是交付承诺；VI-e 中的“暂停”是历史断点，结论见 [§12](Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#completion)。

## R01～32：Next Development

从 [总览](Midora-Next-Development-Requirements-2026-09-11/00-Overview-and-Delivery-Plan.md) 找编号 → [具体问题与用户原答](Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md) / [决策摘要与第二轮](Midora-Next-Development-Requirements-2026-09-11/05-Decision-Summary-and-Q2-2026-09-14.md) → [执行与验收索引](Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md)。同一页会有多次“下一步”，交接优先查各主题最后一次明确记录，不能用早期“未开始”覆盖已签收范围。

- **A**：[交互与显示](Midora-Next-Development-Requirements-2026-09-11/01-Interaction-and-Display.md)、[乐器变更与 Lane](Midora-Next-Development-Requirements-2026-09-11/02-Instrument-Changes-and-Lanes.md)；执行 [通用编辑](Midora-Next-Development-Requirements-2026-09-11/execution/01-Common-UI-and-Editing.md)、[音色包装](Midora-Next-Development-Requirements-2026-09-11/execution/02-Instrument-Changes.md)、[Lane](Midora-Next-Development-Requirements-2026-09-11/execution/03-Lane-Tabs-and-Event-Display.md)、[手势](Midora-Next-Development-Requirements-2026-09-11/execution/04-Gestures-and-Selection-Tools.md)、[模板与编译反馈](Midora-Next-Development-Requirements-2026-09-11/execution/07-Template-Timeline-and-Compile-Feedback.md)。实测和追加入[桌面专题](desktop/README.md)。
- **B**：[多实例和工作区原需求](Midora-Next-Development-Requirements-2026-09-11/03-Multi-Instance-and-Workspace-State.md)；[B1 会话状态](Midora-Next-Development-Requirements-2026-09-11/execution/05-Workspace-State-and-Track-Navigation.md) → [B2 保存](Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md) → [B3 恢复](Midora-Next-Development-Requirements-2026-09-11/execution/06b-Workspace-State-Restore-B3.md) §10.6～8。B3-01～04 看用户反馈，05/06 看实际故障注入和资源验证，不能合称六项均经用户实测。旧 schema 哈希失败对照 [C4a §2](coordination/Midora-C4a-Baseline-Verification-2026-12-17.md)，不替换原记录。
- **C**：[多实例专题](coordination/README.md)列 C1 至 C4e，含跨 TPQN 和命令区域；[VM 07/12](Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm) 与普通版 [UAT-C4](Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4) 分开。
- **D**：[R04／OPEN](Midora-Next-Development-Requirements-2026-09-11/execution/06i-Unified-File-Opening-OPEN.md#uat-open) 与 [R30／TRACK 定案](Midora-Next-Development-Requirements-2026-09-11/execution/05a-Segment-Tracks-TRACK.md#track-final)。TRACK 先读 [交付和签收](Midora-Next-Development-Requirements-2026-09-11/execution/05b-TRACK-Delivery-and-Acceptance.md#sequence)，而非早期撤回的跨段内容编辑方案。下一批候选：[R10/11 跟随与琴键](Midora-Next-Development-Requirements-2026-09-11/execution/08-Playback-Follow-and-Key-Highlights.md) · [窗口、菜单、快捷键与动效](Midora-Next-Development-Requirements-2026-09-11/execution/09-Window-Menus-and-Effects.md)。

更早的阶段编号分别见[编辑与可视化 1～8](composition/README.md)、[内存 M1～M6](memory/README.md)、[编译 LC-T1～T3](compiler/README.md)、[性能 P/R 和正确性 EC](editing/README.md)。
