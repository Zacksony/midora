# 桌面、交互与视图渲染

[文档入口](../README.md) · [当前交接](../STATUS.md)

先对照[界面工作规则](../rules/desktop.md)与 [§17 导航](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、[§18 编辑器](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)、[§20 交互](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§24 平铺层级](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)。新需求从[工作批次](../workstreams.md)按编号查，勿按旧原型还原已移除的面板。

## 视觉与渲染

- [已批准的 Style Gallery 视觉基线](Midora-WPF-Style-Gallery-Requirement-Trace.md)：批准的是视觉与控件行为，业务数据仍以正式模型为准。
- [ADR-UI：界面、状态与交互](Midora-WPF-UI-Architecture-Decisions.md) · [WPF 需求与实现追踪](Midora-WPF-UI-Requirement-Trace.md)：决定按条生效。原 ADR-UI-024 的层级等部分查 ADR-UI-039；原 Project Panel 和 Inspector 不再是入口。
- [时间线光栅缓存、局部失效与修复](Midora-WPF-Timeline-Raster-Cache-Requirement-Trace.md) · [桌面后台编译修订与并发](Midora-Desktop-Background-Compilation-Requirement-Trace.md)：光栅缓存和后台编译是两条路径。后续量测见 [R1～R5](../editing/Midora-Post-Edit-R1-R5-2026-12-18.md) 及 [事件预览 EP-07](../Midora-Editing-and-Playback-2026-12-21/11-EP07-Preview-Performance.md)。
- [诊断列表滚轮修复](Midora-Diagnostics-Wheel-Requirement-Trace.md) · [时间线、播放与渲染缺陷追踪](Midora-WPF-Timeline-Editing-Playback-and-Render-Diagnostics-Requirement-Trace.md) · [Arrangement 交互与诊断的历史修正](Midora-WPF-Arrangement-and-Diagnostic-Interaction-Requirement-Trace.md)：诊断滚轮、时间线与早期层级交互，别把修复记录当作新授权。

## A 与 B：从已交付行为反查

[执行页](../Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md) §8～16 连接计划和原答。命令区域现用 [D-MI10.d 四角方案 B](../Midora-Next-Development-Requirements-2026-09-11/execution/06f-Command-Focus-and-Region-Highlight-C3g.md#d-mi10d方案-b四角短线2026-12-17已验收并正式采用)，优先于旧整框和试行顶部线。

- [A1 通用控件、编辑及 Add Lane 焦点复验](Midora-A1-Common-UI-and-Editing-Implementation-2026-09-14.md)：通用操作与 A 键归属。
- [A2a ADR：Instrument Change 的 source、事务与试听](Midora-A2a-Instrument-Changes-ADR-2026-09-14.md) · [A2a 落地、UAT 与未跑门](Midora-A2a-Instrument-Changes-Implementation-2026-09-14.md) · [A2b Lane Tabs、包装编辑与压力门](Midora-A2b-Instrument-Changes-and-Lane-Tabs-Implementation-2026-09-14.md)：A2a 关联与 A2b 交互分开，后者人工通过未覆盖所有扩大压力门。
- [A3 手势、选择工具与空白菜单返修](Midora-A3-Gestures-Implementation-2026-09-15.md)：A3 入口及验收后修正，涉及具体手势时再查 C3g。
- [A4a 事件显示、值域与阶梯线](Midora-A4a-Event-Display-Implementation-2026-09-15.md) · [A4a 助手线调整与 Step-only 延期](Midora-A4a-Acceptance-Followup-2026-09-17.md)：全局 Lines 适用范围以补充为准。DEFER-LPARAM-01 只延期约束强化，不恢复 Linear。
- [A4b 模板时间线、编译反馈](Midora-A4b-Template-Timeline-Feedback-2026-09-17.md) · [A4b Loop／Pre-Roll 手柄与复验](Midora-A4b-Marker-Editing-Followup-2026-09-17.md)：A4b 原交付与补充手柄。
- [B1 会话内工作区记忆](Midora-B1-Workspace-State-Implementation-2026-09-18.md)：后续显式保存见 [B2](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md)、[B3 §10.6～8](../Midora-Next-Development-Requirements-2026-09-11/execution/06b-Workspace-State-Restore-B3.md) 及 [TRACK-g](../Midora-Next-Development-Requirements-2026-09-11/execution/05i-TRACK-g-Implementation.md)，不以 B1 首版的会话范围推断今天的持久化。

## 早期设计来源

对应草稿只登记在[历史来源](../history/README.md)，不作为验收或实现依据。

- [WPF 第一轮：控件与布局](Midora-WPF-First-Round-Optimization-Requirement-Trace.md) · [WPF 第二轮：概览与状态栏](Midora-WPF-Second-Round-Optimization-Requirement-Trace.md) · [WPF 第三轮：工具与手势](Midora-WPF-Third-Round-Optimization-Requirement-Trace.md) · [WPF 第四轮：SubVoice 与结构编辑](Midora-WPF-Fourth-Round-Optimization-Requirement-Trace.md)：按轮次追踪；每轮的未完成条目先查后续记录。
- [编辑器、乐器与旧面板交互](Midora-Desktop-Editor-and-Instrument-UX-Requirement-Trace.md) · [表达式弹窗及滚轮等修正](Midora-Desktop-Interaction-Corrections-Requirement-Trace.md)：已取消面板与后续弹窗修订要分开看。
