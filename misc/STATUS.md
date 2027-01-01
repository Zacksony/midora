# 当前交接

[文档入口](README.md) · [按需求查证](workstreams.md) · [规格衔接](alignment.md)

核对至 **2027-01-01，先处理 ORD，再进入 CW；GP1～GP8 工程复验及五批人工验收均已通过**。这里只写影响接续的变化。实际开工范围、实窗、实时音频、外部样本及发布仍需当次明确授权。

## ORD 同 Tick 顺序与三种钢琴卷帘 List · 阻塞 CW

[方案 C](Midora-Same-Tick-Order-2027-01-01/README.md#confirmed) 与 [Q-ORD01～16](Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#start) 全部确认，当前无待答项。下一步收到实施指令后从 [ORD0](Midora-Same-Tick-Order-2027-01-01/01-Plan.md#ord0) 开始，先固定[联合反例](Midora-Same-Tick-Order-2027-01-01/03-Verification.md#cases)并同步[规格与设计](alignment.md#srs-pending)。[ORD0～4 与解除条件](Midora-Same-Tick-Order-2027-01-01/README.md#order)独立于 CW；未实施、未[验收](Midora-Same-Tick-Order-2027-01-01/03-Verification.md#uat)。

## CW 编曲工作流 · 规划待答

用户指定的草稿“待办”第 1～49 行已列入 [CW-01～31](Midora-Composition-Workflow-2027-01-01/README.md#coverage)。按[批次建议](Midora-Composition-Workflow-2027-01-01/README.md#order)，可先答 [Q-CW01、02.a、02.b](Midora-Composition-Workflow-2027-01-01/06-Decisions.md#q-cw01) 确定第一批的画后选择、Inst. 空白点击与模板标尺行为。[CW8、CW9 已取消](Midora-Composition-Workflow-2027-01-01/06-Decisions.md#cw-cancelled)；保留 CW1～CW7 共 29 条，待答范围为 Q-CW01～27 和[补充 Q-CW42（拖动标尺手柄时的滚轮方向）](Midora-Composition-Workflow-2027-01-01/06-Decisions.md#q-cw42)。尚未启动产品实施、规格修订或人工验收。原阶段 D 的选择和延期项不变。

## GP 正确性修复 · GP1～GP8 已验收

[GP1 工程复验](Midora-Correctness-2026-12-30/01-Monitoring-Commands.md#gp1-evidence)：统一合法 CC91/93 的音频投影，补强批次及代次交接。Cyber Night 解除 Mute、Solo 失败分别从 49/235、4/5 降至 0；此数据取自离线命令复测。[UAT-GP-01.a～b](Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-01-result) 已由用户确认全部通过。

[GP2 工程复验](Midora-Correctness-2026-12-30/02-Scope-and-Boundaries.md#gp2-evidence)：拒绝矛盾的 Usage → Definition 引用；按选轨和正长交集限定参与范围，区分共享历史与当前诊断，修正 Root 清理。按[根 §5](../AGENTS.md#srs-sync)核对，SRS 无需更新。

[GP3 工程复验](Midora-Correctness-2026-12-30/03-Channel-State.md#gp3-evidence)：修复参数、压力、命令、重置和共享声部新激活时的切点恢复。SRS 无需更新。[UAT-GP-02.a～c](Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-02-result) 及 eek、Cyber Night 补听均已通过。

[GP4 工程复验](Midora-Correctness-2026-12-30/04-Mapping-and-Parameters.md#gp4-evidence)：修复逐层求值、持续覆盖、弯音范围及高级 RPN/NRPN 的值域、发送与旧数据修正。SRS 无需更新。同 Tick 合法的两组 Bank 消息被拒问题已由 GP5b 修复。

[GP5 工程复验](Midora-Correctness-2026-12-30/05-Program-and-Projection.md#gp5-evidence)：修复 Bank 双入口、分组发送、已采用与待用音色、恢复消息文件承载与预载。[03.a～c 人工验收](Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-03-result)全部通过；另报的[单音符渲染与力度显示、诊断来源导航](Midora-Correctness-2026-12-30/10-Acceptance.md#gp03-desktop)均已修复，用户实窗复验通过。[Q-GP05](Midora-Correctness-2026-12-30/05-Program-and-Projection.md#q-gp05) 已实施并同步规格：不再按逻辑轨拆文件。MIDI 仍支持整曲及按 Port，音频固定 Whole Mix；两者均可只勾选一轨。

[GP6](Midora-Correctness-2026-12-30/06-Live-Monitoring.md#gp6-evidence) 已按 Q-PM01/02、Q-GP06/07 同步规格。主程序与 Worker 配套（控制 v11、事件流 v6），不能混用旧 Worker。[人工 04.a～c](Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-04-result) 已通过。

[GP7](Midora-Correctness-2026-12-30/07-Routing-and-Import.md#gp7-evidence) 已统一内存和磁盘导入、路由回退、固定开头及派生轨尾。[GP8](Midora-Correctness-2026-12-30/08-File-Fidelity-and-Review.md#gp8-evidence) 已落实 Auto 未分配、按 Port 归档和文件跨轨风险合并，补齐预检与严格门。两阶段 SRS 均无需更新；`.midora` 格式不变。[UAT-GP-05.a～d](Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-05-result) 已由用户确认全部通过。VI-f～i 仍延期。

## PM 播放正确性 · PM-01～04 已验收

[PM-01～04](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md)：原先两份实曲都复现弯音范围恢复错误。GP3 和 GP5 修后 31 个位置的 Start、Seek 分别与从头离线解码比较，7,429 项读数各 0 差异。GP3 的实曲补听已通过，GP4 / GP5 的映射和音色已通过离线对照，PM-01 人工 03 已通过。解除过滤时报错定位到合法 Pure MIDI CC91/93 绕过音频投影；另发现监听切换可重置未操作轨的长音。用户已要求静音轨继续提供非音符消息，§13.10 已同步，GP6 只过滤来源音符，监听按实际消费帧接续，必要时私下推进同一次主播放内的状态。[Q-PM01](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#q-pm01) 不适用，不改音符事件；[Q-PM02](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#q-pm02) 已选 A，显式 CC120/123 按原 Tick 执行，不补发历史清音命令。[实施建议](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#plan) 不改变 VI 延期安排。

## SRS 一致性修订 · 28 题已确认，暂无待答项

[Q-SRS01～05](maintenance/srs-consistency.md#首轮决策) 已按 C、B、A、A、A 写入 SRS。[Q-SRS06](maintenance/srs-consistency.md#q-srs06)、[07、08](maintenance/srs-consistency.md#已确认的映射决策) 均选 A：越界源点保留并阻断编译；已启用的逻辑参数映射没有启用步骤时直接取源值；同一目标上所有启用的逻辑参数映射算完才做目标越界处理。

[Q-SRS09～13](maintenance/srs-consistency.md#已确认的音色与映射边界) 均选 A：激活时分字段取值再按 Bank → PC 发送，中途恢复区分已采用音色与待用 Bank，新音色恢复组由最靠前的参与活动子轨承载。声部链先完成自身处理，再进入逻辑参数映射组；普通终点的参数点不再交给旧实例。

[Q-SRS14～21](maintenance/srs-consistency.md#已确认的参数与通道决策) 已确认。14 选 B：无模板 PC 且编号不变不重发。15～19 选 A：中途区分参数、命令、压力，同一 Root 的派生通道恢复集中写到一条参与轨，风险按各 Root 的不同工程 Tick 数统计。20 按补充答复：保留 NRPN 16383，RPN 16383 只作解除，两类均以 RPN Null 结束。21 选 A：统一 RPN 0 和弯音范围的音分限制。

[Q-SRS22～25](maintenance/srs-consistency.md#已确认的双入口与导出边界) 依次选 A、B、A、A：弯音范围同层先整值再分量；普通 CC 与专用 Bank 同层双写同一分量报错；独立选择或数据字节不逐号补零；文件初始化的实际跨轨风险并入导出预检。

[Q-SRS26](maintenance/srs-consistency.md#q-srs26) 选 A：Auto 组的入选成员均无参与段时，每轨保留一条无通道 MTrk，合法标记可还原分组。按 Port 时随编号最小的实际文件归档一次，没有实际 Port 文件才用 `Unassigned.mid`。已获配组内的空成员仍有路由。见[选轨对照](maintenance/srs-consistency.md#共享通道与空轨对照)和[容量、空范围与回读实测](maintenance/srs-consistency.md#无通道空轨与资源边界复核)。

[Q-SRS27](maintenance/srs-consistency.md#q-srs27) 选 A、[28](maintenance/srs-consistency.md#q-srs28) 选 B：仅为在源轨尾仍有普通点的派生轨延长 1 Tick。只认能核验的固定开头，不为首尾消息新增来源标记。无法区分的初始化和清理保留，反复导入导出可能累积消息或延长段。见[拆轨实测](maintenance/srs-consistency.md#拆轨与尾点对照)及[版本差异](maintenance/srs-consistency.md#固定开头与版本对照)。

[25 组实现差异](maintenance/srs-consistency.md#实现差异)的原始反例、负责步骤与验收条件见 [GP 逐项对照](Midora-Correctness-2026-12-30/README.md#coverage)。不改变项目格式，不重开已验收批次。

## EP 播放 · 合并批已验收

- **[UAT-EP-09 合并批 7/7 通过](Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat)**。2027-01-01 用户补充确认 09.a～d、09.g 此前已通过；09.f、09.h 已于 2026-12-29 通过。当前无需补验。
- **延期 5 项**：[VI-f1/f2 监听与 VI-g/h/i 连续循环和交接](Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#deferred)，对应 [09.e、10.a～d](Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat-deferred)。不阻塞收尾、未取消、无恢复日期。**条件未触发**：[VI-a3](Midora-Editing-and-Playback-2026-12-21/23-Batch-VI-a2.md#cold-stop)，不是待验或延期。
- **观察，不作根因结论**：[VI-e §12](Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#completion) 三次一般供给欠载均恢复，原始延迟未定。[DX2 §3.4](Midora-Editing-and-Playback-2026-12-21/31-DX2-Stopped-Output.md) 主线程排队可能抵消设备节省；不是继续预载的批准。首段预生成、预编译和整会话持有的边界见 [Q-AUD32](Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md#follow-up)。

## 接下来可选：回到阶段 D

[EP](Midora-Editing-and-Playback-2026-12-21/README.md) 非延期项已验收。[TRACK 交接](Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md#track-handoff) 后，不重开 OPEN 和 TRACK，不预定其余 D 主题顺序。

- [R10 连续跟随、R11 琴键染色](Midora-Next-Development-Requirements-2026-09-11/execution/08-Playback-Follow-and-Key-Highlights.md)：各自先做性能实验，各自判定。
- [R03、R08、R09、R02](Midora-Next-Development-Requirements-2026-09-11/execution/09-Window-Menus-and-Effects.md)：窗口可暂缓（Win10 虚拟机不算实机）；菜单图标等用户选型；快捷键先查冲突；动效须等正式发布且稳定。

## 保留项与验证缺口

- [C4 §5.3／VM-07](Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)：同账户、同安装、两个并行登录会话，未测且非阻塞。有环境再补，不能拿不同用户或同会话双窗替代。
- [DEFER-LPARAM-01](desktop/Midora-A4a-Acceptance-Followup-2026-09-17.md)：只延期专用点类型和写入约束强化，Step-only 仍有效。[F4 / Shift+F4 诊断导航](history/Midora-Pre-Expansion-Closeout-and-Next-Step-2026-09-09.md) 为暂缓的既有规格缺项，不是删需求。
- [A 阶段 §10～13](Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md) 的未跑压力门单列；[诊断精细体验](memory/Midora-Int64-Diagnostics-and-Bounded-Readme-Verification.md)等留到完整编曲复核。**尚非发布放行**：候选需重核[兼容、自动门、人工与许可](delivery/README.md)，先处理[规格与旧清单差异](alignment.md)。
