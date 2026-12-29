# 当前交接

[文档入口](README.md) · [按需求查证](workstreams.md) · [规格衔接](alignment.md)

核对至 **2026-12-29，产品基线 `a68110a`**。这里只写影响接续的变化。实际开工范围、实窗、实时音频、外部样本及发布仍需当次明确授权。

## SRS 一致性修订 · 28 题已确认，暂无待答项

[Q-SRS01～05](maintenance/srs-consistency.md#首轮决策) 已按 C、B、A、A、A 写入 SRS。[Q-SRS06](maintenance/srs-consistency.md#q-srs06)、[07、08](maintenance/srs-consistency.md#已确认的映射决策) 均选 A：越界源点保留并阻断编译；已启用的逻辑参数映射没有启用步骤时直接取源值；同一目标上所有启用的逻辑参数映射算完才做目标越界处理。

[Q-SRS09～13](maintenance/srs-consistency.md#已确认的音色与映射边界) 均选 A：激活时分字段取值再按 Bank → PC 发送，中途恢复区分已采用音色与待用 Bank，新音色恢复组由最靠前的参与活动子轨承载。声部链先完成自身处理，再进入逻辑参数映射组；普通终点的参数点不再交给旧实例。

[Q-SRS14～21](maintenance/srs-consistency.md#已确认的参数与通道决策) 已确认。14 选 B：无模板 PC 且编号不变不重发。15～19 选 A：中途区分参数、命令、压力，同一 Root 的派生通道恢复集中写到一条参与轨，风险按各 Root 的不同工程 Tick 数统计。20 按补充答复：保留 NRPN 16383，RPN 16383 只作解除，两类均以 RPN Null 结束。21 选 A：统一 RPN 0 和弯音范围的音分限制。

[Q-SRS22～25](maintenance/srs-consistency.md#已确认的双入口与导出边界) 依次选 A、B、A、A：弯音范围同层先整值再分量；普通 CC 与专用 Bank 同层双写同一分量报错；独立选择或数据字节不逐号补零；文件初始化的实际跨轨风险并入导出预检。

[Q-SRS26](maintenance/srs-consistency.md#q-srs26) 选 A：Auto 组的入选成员均无参与段时，每轨保留一条无通道 MTrk，合法标记可还原分组。按 Port 时随编号最小的实际文件归档一次，没有实际 Port 文件才用 `Unassigned.mid`。已获配组内的空成员仍有路由。见[选轨对照](maintenance/srs-consistency.md#共享通道与空轨对照)和[容量、空范围与回读实测](maintenance/srs-consistency.md#无通道空轨与资源边界复核)。

[Q-SRS27](maintenance/srs-consistency.md#q-srs27) 选 A、[28](maintenance/srs-consistency.md#q-srs28) 选 B：仅为在源轨尾仍有普通点的派生轨延长 1 Tick。只认能核验的固定开头，不为首尾消息新增来源标记。无法区分的初始化和清理保留，反复导入导出可能累积消息或延长段。见[拆轨实测](maintenance/srs-consistency.md#拆轨与尾点对照)及[版本差异](maintenance/srs-consistency.md#固定开头与版本对照)。

[25 组实现差异](maintenance/srs-consistency.md#实现差异)尚未改软件。01～05 涉及 Usage 引用、选轨范围、历史诊断、空范围与映射保持值；06～09 涉及目标过早截断、同 Tick 发送顺序、弯音范围原值、[中途起播及导出的 Bank 状态](maintenance/srs-consistency.md#音色状态与范围输出)；[10～13](maintenance/srs-consistency.md#音色与通道状态补充复核) 涉及音色恢复分轨、RPN / NRPN 恢复、预载缺项及 MIDORA2251 漏报和误报。14～17 涉及参数增减及重置、通道压力、参数号与解除、通用 RPN 0 值域。18～20 涉及 Bank 两入口争用及跨层值、独立参数字节补零、无分配 Auto 轨误用停用地址及范围外段延长结束位置。空请求误占 Auto Unit 并入第 04 组。21～23 涉及第三方打散 Auto 成员、末尾事件消失、拆轨后未配对提示重复、Tick 0 模式消息误删及两条导入路径判断不一致。新增 [24：文本与模式消息的拆轨归属](maintenance/srs-consistency.md#gap-srs24文本先于模式消息时两种导入的归属不同) 和 [25：Root 终点的 CC120 数量](maintenance/srs-consistency.md#gap-srs25同一-root-结束时的-cc120-随请求终点变化)，均有现行条款可依。未改变项目格式，不重开已验收批次。

## 当前：EP 播放收尾

- **待人工 5 项**：[UAT-EP-09.a～d、09.g](Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat)。依次为长曲结束与停止、前置命令与零帧、提示、等负载多轨、钢琴卷帘纯音高。09.f 和 09.h 已通过，不重复；正式试听通过不包含纯音高。
- **延期 5 项**：[VI-f1/f2 监听与 VI-g/h/i 连续循环和交接](Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#deferred)，对应 [09.e、10.a～d](Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat-deferred)。不阻塞收尾、未取消、无恢复日期。**条件未触发**：[VI-a3](Midora-Editing-and-Playback-2026-12-21/23-Batch-VI-a2.md#cold-stop)，不是待验或延期。
- **观察，不作根因结论**：[VI-e §12](Midora-Editing-and-Playback-2026-12-21/30-Batch-VI-e.md#completion) 三次一般供给欠载均恢复，原始延迟未定。[DX2 §3.4](Midora-Editing-and-Playback-2026-12-21/31-DX2-Stopped-Output.md) 主线程排队可能抵消设备节省；不是继续预载的批准。首段预生成、预编译和整会话持有的边界见 [Q-AUD32](Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md#follow-up)。

## 接下来可选：回到阶段 D

[EP 的非延期项优先](Midora-Editing-and-Playback-2026-12-21/README.md)。[TRACK 交接](Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md#track-handoff) 后，不重开 OPEN 和 TRACK，不预定其余 D 主题顺序。

- [R10 连续跟随、R11 琴键染色](Midora-Next-Development-Requirements-2026-09-11/execution/08-Playback-Follow-and-Key-Highlights.md)：各自先做性能实验，各自判定。
- [R03、R08、R09、R02](Midora-Next-Development-Requirements-2026-09-11/execution/09-Window-Menus-and-Effects.md)：窗口可暂缓（Win10 虚拟机不算实机）；菜单图标等用户选型；快捷键先查冲突；动效须等正式发布且稳定。

## 保留项与验证缺口

- [C4 §5.3／VM-07](Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)：同账户、同安装、两个并行登录会话，未测且非阻塞。有环境再补，不能拿不同用户或同会话双窗替代。
- [DEFER-LPARAM-01](desktop/Midora-A4a-Acceptance-Followup-2026-09-17.md)：只延期专用点类型和写入约束强化，Step-only 仍有效。[F4 / Shift+F4 诊断导航](history/Midora-Pre-Expansion-Closeout-and-Next-Step-2026-09-09.md) 为暂缓的既有规格缺项，不是删需求。
- [A 阶段 §10～13](Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md) 的未跑压力门单列；[诊断精细体验](memory/Midora-Int64-Diagnostics-and-Bounded-Readme-Verification.md)等留到完整编曲复核。**尚非发布放行**：候选需重核[兼容、自动门、人工与许可](delivery/README.md)，先处理[规格与旧清单差异](alignment.md)。
