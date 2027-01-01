# CW5 · Tempo 批量与 Arrangement 原位 Conductor 编辑

[专题总表](README.md) · [Conductor 问题](06-Decisions.md#q-cw14) · [内容框取消记录](06-Decisions.md#cw-cancelled)

CW5 只涉及 Conductor 编辑，不开放在 Arrangement 跨段选取音符或事件。[CW9 已取消](06-Decisions.md#cw-cancelled)，不影响 CW5 的范围和验收。

## CW5a · 先在独立 Conductor 验证命令

### CW-02

**第 3 行 · Tempo 多点批量操作。** [MainWindow.Conductor](../../src/midora-desktop/Midora.Desktop/MainWindow.Conductor.cs) 已有列表、定位、显示范围、属性和剪贴入口，[ProjectConductorBatchEditCommands](../../src/midora-core/Midora.Application/ProjectConductorBatchEditCommands.cs) 已有 `DrawTempoPoints / MoveConductorEvents` 和有界批量事务。反面是 [MainWindow.CreateTimelineSelectionOperationContext](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的普通数值工具不能直接接纳此类型；[§20.4.19 Batch Create](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 还明文排除 Conductor。不要把 Tempo 装成某条 CC 来复用。

| 功能 | 当前或拟议边界 |
|---|---|
| 现有操作 | 保留 Free / Line / Horizontal、Shift 锁 Tick、Ctrl 拖复制、选框、移动、增删、复制剪切粘贴、单项属性与五类事件列表定位。先以旧测试作对照 |
| 已有点的数值、时间 | 候选：水平翻转、垂直翻转、时间 Scale、Batch Edit 的 Tick/BPM、量化、共同属性。给出每项范围、锚点与结果摘要；菜单、浮窗和现有快捷键共享同一能力判断。见 [Q-CW14](06-Decisions.md#q-cw14)、[Q-CW15](06-Decisions.md#q-cw15)、[Q-CW16](06-Decisions.md#q-cw16) |
| 从零生成 | 若选入，再接受限表达式、预设、帮助、数量/终点上限和取消；适用性独立于是否已选择。不抄普通点的 0 默认值作合法速度 |
| 非目标 | 不给速度点移调、力度、Gate、Humanize、Split/Join 音符；不将拍号等对象当 BPM 点。选中多类时不静默丢掉非 Tempo；要么明确作用于 Tempo 子集，要么禁用 |

先在相同输入上比较 [现有点量化](../../src/midora-core/Midora.Application/ProjectBoundedPointQuantizeCommands.cs)、[已有变换](../../src/midora-core/Midora.Application/ProjectSelectionTransformEditCommands.cs) 的时间规则，显式定义例外。结果为正式十进制 BPM，必须大于零、在数值域内，`60,000,000 / BPM` 仅最终一次按 AwayFromZero 舍入到 1～16,777,215。显示范围不裁值；用表达式时检查有限值及转换精度，恒等操作不得改低位。无效样本须指出第几个点、Tick、字段及原因，原子拒绝，不静默夹到 20～300。

保留显式 Tick 0 Tempo 与拍号，不得移动/删除；同类型同 Tick 后到编辑优先，候选按确定顺序处理，Marker 不去重，End 唯一。改值与碰撞后的选择必须指向真实幸存记录；一次确认、一次 Undo，Redo 不重算表达式。更新节奏映射、光标时间、编译、播放范围、导出与缓存，不能只刷新图表；对照全量/增量、导出后读回与撤销。绘线仍是离散点，按设备列降采样只作用于绘图。

## CW5b～c · 把编辑器接回第一行

### CW-03

**第 4～6 行 · 展开原位编辑。** [§18.1.2、§18.7.6](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 当前将第一行限制为预览。草稿保留独立 Tab，新增展开态；不取消原入口。以 [ConductorWorkspaceView](../../src/midora-desktop/Midora.Desktop/ConductorWorkspaceView.xaml)、[展示数据](../../src/midora-desktop/Midora.Desktop/ConductorWorkspacePresentation.cs) 和 [事件列表读取](../../src/midora-desktop/Midora.Desktop/ConductorEventListSource.cs) 为复用边界。不要在一行嵌入带另一套命令和滚动条的完整 Tab。

**CW5b · 布局、读取和焦点。** 折叠时保持原概览和双击导航；展开后在轨道头同列放默认展开、可收起的事件列表，收起按钮归 Conductor 头。底部有独立预览分割条，松开确定高度，保留可操作的其它轨道区。右侧复用绿点与阶梯线、纵轴/Fit/复位、拍号/调号/Marker/End 的详细数据。沿用 Arrangement 全局横轴、工具、网格与 Snap；不另立横向时钟。纵向排布、共享状态与持久化见 [Q-CW17](06-Decisions.md#q-cw17)、[Q-CW18](06-Decisions.md#q-cw18)、[Q-CW19](06-Decisions.md#q-cw19)。

- 先把第一行布局与普通轨道行号分开，统一反算坐标。轨道头、组框、滚动条、选择、拖放插入线、播放/编辑线、时间范围、概览均查同一几何；不能只把下面的图往下平移。首行展开区、空白区和下边界禁止起建 Segment。
- 保留密集列 first/last/min/max 和可见区左前驱，列表虚拟化、后台取消、事件身份而非像素列命中，列表和右侧在同一宿主内双向同步。收起/切页卸下订阅和过期任务；选区隔离不能靠清空其它宿主强行实现。

**CW5c · 编辑闭环。** 单独焦点域含列表、图、标尺及相关工具。进入时禁用 Split，原 Split 立即改 Draw；防止切入的第一击误建 Tempo 或切段。A/D/S/E、Delete、属性、拖动、Ctrl 拖复制、画线、列表定位及 CW5a 批量命令按有效焦点路由。退出不把 Tempo 的选择当成 Segment 选择；不能同时激活两个时间范围手势。复验展开后已有范围手柄的[拖中滚轮与缩放](02-Timeline-and-Playback.md#cw-01-handles)，共享水平轴一次只响应一处。播放中只查看导航。对同一输入，独立页和展开页提交相同正式结果，另一处立即看到改变；不同窗口高度、水平缩放、缩放中切换、关闭重开也要测。

约束：[§4.3、§4.8](../Midora-SRS-Initial-Release-v0.1/04-Time-Conductor-and-Global-Musical-Events.md)、[§14.9.1 Tempo](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md)、[§20.4.11～19](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§24.6.1、§24.11](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、[INV-110/111](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。未批准前不改 Arrangement 职责、不放宽必需初值或生成器范围。

## CW9 · Arrangement 内容框（已取消）

### CW-17

**[用户已决定不做](06-Decisions.md#cw-cancelled)。** 以下只保留原分析，不安排后续讨论、开发或验收。

**第 27～32 行 · 在 Arrangement 的多个段内选内容。** 当前 [§20.4.8](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 能对整段/暴露区域做成批变换；[§18.2.11](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 的单段卷帘与 List 没有跨段选区。两者均不等于“在 Arrangement 框一段时间，只改框里那些音符或点”。这也不是重启曾撤回的跨段卷帘编辑。**跨多个段取对象，不等于把对象迁到别的段。**

例：轨 A 上段起于全曲 1000，内容左裁到本地 200，轨 B 上段起于 1020、偏移 0。框住两行的全曲 [1040,1080)，各读 A 的 [240,280)、B 的 [20,60)，并先和各段暴露窗口求交。移动 +12 后，A 本地 250→262，B 本地 30→42；各自 owner 不变。不能把全曲 Tick 直接写进对象，也不能把相交的整个 Segment 翻转。段起点、长度、裁剪、Track 顺序和绑定均不随框移动。

| 原调研切片 | 原拟验证的体验与边界 | 已关闭的原题 |
|---|---|---|
| CW9a · 入口与选框 | 新的内容选择入口不覆盖原 Segment Select。松开保留矩形，Ctrl 多框，重叠只计一次；只画框和必要计数，不把 Note 预览染红，不重建底图。Segment Select 点击空白清框。垂直轴是轨道行，不是假装有 128 个可点音高 | [Q-CW34](06-Decisions.md#q-cw34)、[Q-CW35](06-Decisions.md#q-cw35) |
| CW9b · 成员与生命周期 | 鼠标在任何有效框内右键、同一浮动工具均可“只选择音符/只选择事件”。显示各类型/各段命中数和不可参与项，区别 Inst.、原始数据、逻辑参数与只读项。框与成员跟随缩放、排序、编辑、Undo 的规则必须统一 | [Q-CW36](06-Decisions.md#q-cw36)、[Q-CW37](06-Decisions.md#q-cw37) |
| CW9c · 移动与复制 | Draw 在框内水平拖动，Ctrl 拖复制；边缘跨空隙或别的段只做合法性判定，不转交对象。说明碰撞、裁剪后不可见、选框与实际结果不符等影响 | [Q-CW38](06-Decisions.md#q-cw38)、[Q-CW39](06-Decisions.md#q-cw39) |
| CW9d · 批量命令 | 先列与既有批量工具同名、同语义的能力表，再确认具体子集。按段计算锚点，音符和点分别走 [逻辑](../../src/midora-core/Midora.Application/BoundedLogicalSegmentTransforms.cs) / [MIDI](../../src/midora-core/Midora.Application/BoundedDirectMidiSegmentTransforms.cs) 对应层的对象级适配；不可调用整段变换代替 | [Q-CW40](06-Decisions.md#q-cw40)、[Q-CW41](06-Decisions.md#q-cw41) |

原方案涉及以下三项技术风险，随提案一并存档：

1. 选择查询走正式源的范围/分页接口而非粗细两层预览图。按稳定 Track、Segment、对象身份和修订冻结，计算相交或按起点查询的复杂度；不能每帧扫全曲或给百万对象逐个建控件。框与其它选区、焦点、蓝线、快捷键互斥规则需可见。
2. 所有 owner 共用一次预算、进度、取消和原子发布；不得逐段提交再靠 Undo 补救。失败、磁盘不足、最后一个段验证失败或切换工程均零发布。[§20.4.11](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[INV-095/096](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 的分页、内存和暂存上限仍适用。撤销必须恢复整批内容；选区不能引用碰撞删除的 ID。
3. 对照单段对象命令，覆盖异类轨、跨段空隙、裁剪与超长音、重叠框、冷页、Inst. 关联、超大 Tick、复制碰撞、隐藏点、外部编辑、Undo/Redo。不得把整个框渲染为音符、把聚合红线误当真实点或更改段外未选对象（原碰撞规则除外）。

[UAT-CW-09](07-Verification.md#uat-cw-09) 已取消；[UAT-CW-05](07-Verification.md#uat-cw-05) 仍只验收 Conductor。
