# CW5 · Tempo 批量与 Arrangement 原位 Conductor 编辑

[专题总表](README.md) · [14～19 原答](06b-Decision-Record.md#q-cw14) · [46 B 初值](06b-Decision-Record.md#q-cw46) · [47 A 展开布局](06b-Decision-Record.md#q-cw47) · [内容框取消记录](06b-Decision-Record.md#cw-cancelled)

CW5 只涉及 Conductor 编辑，不开放在 Arrangement 跨段选取音符或事件。[CW9 已取消](06b-Decision-Record.md#cw-cancelled)，不影响 CW5 的范围和验收。

## CW5a · 先在独立 Conductor 验证命令

### CW-02

**第 3 行 · Tempo 多点批量操作。** [MainWindow.Conductor](../../src/midora-desktop/Midora.Desktop/MainWindow.Conductor.cs) 已有列表、定位、显示范围、属性和剪贴入口，[ProjectConductorBatchEditCommands](../../src/midora-core/Midora.Application/ProjectConductorBatchEditCommands.cs) 已有 `DrawTempoPoints / MoveConductorEvents` 和有界批量事务。但 [MainWindow.CreateTimelineSelectionOperationContext](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的普通数值工具不能直接接纳此类型；[§20.4.17 量化、§20.4.19 批量生成](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 目前都明文排除 Conductor；应为 Tempo 明确例外。不要把 Tempo 装成某条 CC 来复用。

| 功能 | 确认范围与实施边界 |
|---|---|
| 现有操作 | 保留 Free / Line / Horizontal、Shift 锁 Tick、Ctrl 拖复制、选框、移动、增删、复制剪切粘贴、单项属性与五类事件列表定位。先以旧测试作对照 |
| 已有点的数值、时间 | [14 B](06b-Decision-Record.md#q-cw14) 已选：水平翻转、垂直翻转、时间 Scale、Batch Edit 的 Tick/BPM、量化、共同属性。给出每项范围、锚点与结果摘要；菜单、浮窗和现有快捷键共享同一能力判断。[16 A](06b-Decision-Record.md#q-cw16)：垂直翻转 = 所选最低 BPM + 最高 BPM − 原 BPM，90、100、150 → 150、140、90；全等不变，与 Fit 无关 |
| 从零生成 | [14 B](06b-Decision-Record.md#q-cw14) 包含独立 Batch Create Tempo，不要求已有选择。在已有点命令之后单独接入受限表达式、预设、帮助、最大点数、终点、取消与错误反馈。初始 BPM 建议取生成起点的生效速度，不把通用数值点的 0 当合法默认速度 |
| 非目标 | 不给速度点移调、力度、Gate、Humanize、Split/Join 音符；不将拍号等对象当 BPM 点。选中多类时不静默丢掉非 Tempo；共同批量命令要求全是 Tempo；混选禁用，独立生成不偷用选择 |

先在相同输入上比较 [现有点量化](../../src/midora-core/Midora.Application/ProjectBoundedPointQuantizeCommands.cs)、[已有变换](../../src/midora-core/Midora.Application/ProjectSelectionTransformEditCommands.cs) 的时间规则，用全曲坐标和正式拍号网格，量化正中取早格（§20.4.17），不改 BPM。生成的同刻候选按迭代序号取最后者（§20.4.19），区别于对已有点的变换。结果为正式十进制 BPM，必须大于零、在数值域内，`60,000,000 / BPM` 仅最终一次按 AwayFromZero 舍入到 1～16,777,215。显示范围不裁值；用表达式时检查有限值及转换精度，恒等操作不得改低位。无效样本须指出第几个点、Tick、字段及原因，原子拒绝，不静默夹到 20～300。

**工具与预设兼容。** [14 B](06b-Decision-Record.md#q-cw14) 复用的是受限表达式、帮助和预设流程，不能把 CC 的显示偏移或限幅当 BPM 使用。按 §20.4.13 区分对现有点的 Batch Edit 与从初值递推的 Generator；空表达式保持原值，确需改变变量、精度或值域契约时使用显式独立版本。旧预设不得静默按另一种数值规则执行，加载必须重验；不把预设写进项目，不动 Mapping ABI。

**批量改时间：保护的是 Tick 0 的初始速度点，不是把它排除在计算外。** 同一份输入 `0:120、96:90、192:150`（Tick:BPM），分别执行：

| 操作 | 提交后的完整结果 | 成功后的选区 |
|---|---|---|
| [15 自定](06b-Decision-Record.md#q-cw15) 水平翻转 | `0:150、96:90、192:120`。有结果回到 0，就地更新，不另补 120 | 三个变换结果，含 0 |
| [46 B](06b-Decision-Record.md#q-cw46) 三点统一 +48 Tick | `0:120、48:120、144:90、240:150`。无人落回 0，保留操作前原速 | 只选 48、144、240，不选额外保留的初值 |
| 只选后两点 +48 Tick | `0:120、144:90、240:150`。未参与且未被命中的第一个点原样保留 | 只选 144、240 |

先冻结原点序、初值和选区。所有候选按正式规则验证、碰撞归并并与未选点合并，**按最终有没有结果落在 0** 决定是否保留原值。若同一次 Batch Edit 还改 BPM，留底取命令前的 BPM，改后的值用于移出的结果。补留不参与下一轮公式或胜者排序，不额外产生一条 Undo。不能借此修补非法公式或损坏源，不能发布一瞬间缺初值的工程。

**工程风险（静态核对）。** 现有 `Candidates` 逐项阻止移动必需点，`NormalizeRequired` 又在 `Winners` 决胜前把落到 0 的项改成原初值 ID。只删拒绝会让这个 ID 同时出现在两个 Tick。拟让 CW5a 的 Tempo 时间变换先在有界暂存中算出胜者，再落身份和结果选区：0 永远使用原初值 ID；其值移出且幸存时不得在非零 Tick 复用该 ID，需要新身份按 §16.5.3 分配；未命中对象保持身份。Redo 恢复本次 ID、值和选择。测试非对称间距、多个候选竞争 0、首点移出后被覆盖、同值、单点、超限与溢写。

**别扩大例外。** 这里只给新增的 Tempo 批量变换使用上述规则。保留[普通直接移动、删除含必需点时整笔拒绝，Ctrl 复制保留原件](../../src/midora-core/Midora.Application.Tests/ConductorBatchEditCommandsTests.cs)的对照，不允许剪走初始事件，不放宽拍号保护。生成命中 0 是原位改值，不再附加初值。

同类型同 Tick 保持后到编辑优先，Marker 不去重，End 唯一。改值与碰撞后的选择必须指向真实幸存记录；一次确认、至多一次 Undo，Redo 不重算表达式。更新节奏映射、光标时间、编译、播放范围、导出与缓存，不能只刷新图表；对照全量/增量、导出后读回与撤销。绘线仍是离散点，按设备列降采样只作用于绘图。

## CW5b～c · 把编辑器接回第一行

### CW-03

**第 4～6 行 · 展开原位编辑。** [§18.1.2、§18.7.6](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 当前将第一行限制为预览。草稿保留独立 Tab，新增展开态；不取消原入口。以 [ConductorWorkspaceView](../../src/midora-desktop/Midora.Desktop/ConductorWorkspaceView.xaml)、[展示数据](../../src/midora-desktop/Midora.Desktop/ConductorWorkspacePresentation.cs) 和 [事件列表读取](../../src/midora-desktop/Midora.Desktop/ConductorEventListSource.cs) 为复用边界。不要在一行嵌入带另一套命令和滚动条的完整 Tab。

**CW5b · 布局、读取和焦点。** 折叠时保持原概览和双击导航；展开后在轨道头同列放默认展开、可收起的事件列表，收起按钮归 Conductor 头。底部有独立预览分割条，松开确定高度，保留可操作的其它轨道区。右侧复用绿点与阶梯线、纵轴/Fit/复位、拍号/调号/Marker/End 的详细数据。沿用 Arrangement 全局横轴、工具、网格与 Snap；不另立横向时钟。

- **[17 自定](06b-Decision-Record.md#q-cw17)：** 初次默认固定，展开时有固定／解除固定按钮。固定时常驻标尺下，普通轨道独立纵滚；解除固定后作为加高的第 1 行随轨道滚走。两种布局均可收起，普通轨道高度不变。按钮文义按上下文理解，原答保留不改。
- **[18 A](06b-Decision-Record.md#q-cw18)：** 与独立 Tab 共享音乐，各自保留选择与视角；其它入口删除对象后剔除失效身份，不因同一数据刷新而把另一处拉到当前小节。
- **[47 A](06b-Decision-Record.md#q-cw47) 取代 19 A 中的“重开回默认”。** Arrangement 的展开、固定、编辑区高度、左侧 Conductor 列表开关共四项随项目显式 Save / Save Copy 保存；例如展开、不固定、高度 220、列表收起，重开仍是这四项。收起时不能把可恢复的展开高度写成 0。窗口过矮时按可用空间限制，仍能操作普通轨。仅改布局不进音乐 Undo、不标星、不单独提示保存，不新增工具、临时选区或独立 Tab 的持久化。19 A 的 Split 切换仍有效。
- **布局兼容。** 按 [§3.11](../Midora-SRS-Initial-Release-v0.1/03-Project-Model-and-Application-Lifecycle.md) 与 [§16.7.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) 扩展独立 presentation，不改音乐源格式。拟用新的视图版本和独立分区，原 1～5 读取保持不变。旧版没有该区时用默认（收起，首次展开固定、左表打开）；新区局部损坏只回退该区并提示。整份视图损坏及超预算沿用原隔离／省略和告知规则，不因布局阻止音乐加载、丢其它可用分区或保存时悄悄省略。

- 先把第一行布局与普通轨道行号分开，统一反算坐标。轨道头、组框、滚动条、选择、拖放插入线、播放/编辑线、时间范围、概览均查同一几何；不能只把下面的图往下平移。首行展开区、空白区和下边界禁止起建 Segment。
- 保留密集列 first/last/min/max 和可见区左前驱，列表虚拟化、后台取消、事件身份而非像素列命中，列表和右侧在同一宿主内双向同步。收起/切页卸下订阅和过期任务；选区隔离不能靠清空其它宿主强行实现。

**CW5c · 编辑闭环。** 单独焦点域含列表、图、标尺及相关工具。进入时禁用 Split，原 Split 立即改 Draw；防止切入的第一击误建 Tempo 或切段。A/D/S/E、Delete、属性、拖动、Ctrl 拖复制、画线、列表定位及 CW5a 批量命令按有效焦点路由。[19 A 的工具部分](06b-Decision-Record.md#q-cw19) 已定：退出只重新允许 Split，不自动恢复剪刀，未主动另选工具时保持 Draw。退出不把 Tempo 的选择当成 Segment 选择；不能同时激活两个时间范围手势。复验展开后已有范围手柄的[拖中滚轮与缩放](02-Timeline-and-Playback.md#cw-01-handles)，共享水平轴一次只响应一处。播放中只查看导航。对同一输入，独立页和展开页提交相同正式结果，另一处立即看到改变；不同窗口高度、水平缩放、缩放中切换、关闭重开也要测。

约束：[§4.3、§4.8](../Midora-SRS-Initial-Release-v0.1/04-Time-Conductor-and-Global-Musical-Events.md)、[§14.9.1 Tempo](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md)、[§20.4.11～19](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§24.6.1、§24.11](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、[INV-091/104/107/108/110/111/124](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。先在对应批次补齐 §4.8.1、§20.4.12.1 的初值保护与批量示例、§20.4.17～19 的量化、生成与选择范围、§18.1.2/18.7 与 §24 的原位职责；不取消初值不变量。按 47 A 补齐 §3.11、§16.7.5 及视图版本记录，与 CW6 的项目源格式分开。本页仅为规划。

## CW9 · Arrangement 内容框（已取消）

### CW-17

**[用户已决定不做](06b-Decision-Record.md#cw-cancelled)。** 以下只保留原分析，不安排后续讨论、开发或验收。

**第 27～32 行 · 在 Arrangement 的多个段内选内容。** 当前 [§20.4.8](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 能对整段/暴露区域做成批变换；[§18.2.11](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 的单段卷帘与 List 没有跨段选区。两者均不等于“在 Arrangement 框一段时间，只改框里那些音符或点”。这也不是重启曾撤回的跨段卷帘编辑。**跨多个段取对象，不等于把对象迁到别的段。**

例：轨 A 上段起于全曲 1000，内容左裁到本地 200，轨 B 上段起于 1020、偏移 0。框住两行的全曲 [1040,1080)，各读 A 的 [240,280)、B 的 [20,60)，并先和各段暴露窗口求交。移动 +12 后，A 本地 250→262，B 本地 30→42；各自 owner 不变。不能把全曲 Tick 直接写进对象，也不能把相交的整个 Segment 翻转。段起点、长度、裁剪、Track 顺序和绑定均不随框移动。

| 原调研切片 | 原拟验证的体验与边界 | 已关闭的原题 |
|---|---|---|
| CW9a · 入口与选框 | 新的内容选择入口不覆盖原 Segment Select。松开保留矩形，Ctrl 多框，重叠只计一次；只画框和必要计数，不把 Note 预览染红，不重建底图。Segment Select 点击空白清框。垂直轴是轨道行，不是假装有 128 个可点音高 | [Q-CW34](06b-Decision-Record.md#q-cw34)、[Q-CW35](06b-Decision-Record.md#q-cw35) |
| CW9b · 成员与生命周期 | 鼠标在任何有效框内右键、同一浮动工具均可“只选择音符/只选择事件”。显示各类型/各段命中数和不可参与项，区别 Inst.、原始数据、逻辑参数与只读项。框与成员跟随缩放、排序、编辑、Undo 的规则必须统一 | [Q-CW36](06b-Decision-Record.md#q-cw36)、[Q-CW37](06b-Decision-Record.md#q-cw37) |
| CW9c · 移动与复制 | Draw 在框内水平拖动，Ctrl 拖复制；边缘跨空隙或别的段只做合法性判定，不转交对象。说明碰撞、裁剪后不可见、选框与实际结果不符等影响 | [Q-CW38](06b-Decision-Record.md#q-cw38)、[Q-CW39](06b-Decision-Record.md#q-cw39) |
| CW9d · 批量命令 | 先列与既有批量工具同名、同语义的能力表，再确认具体子集。按段计算锚点，音符和点分别走 [逻辑](../../src/midora-core/Midora.Application/BoundedLogicalSegmentTransforms.cs) / [MIDI](../../src/midora-core/Midora.Application/BoundedDirectMidiSegmentTransforms.cs) 对应层的对象级适配；不可调用整段变换代替 | [Q-CW40](06b-Decision-Record.md#q-cw40)、[Q-CW41](06b-Decision-Record.md#q-cw41) |

原方案涉及以下三项技术风险，随提案一并存档：

1. 选择查询走正式源的范围/分页接口而非粗细两层预览图。按稳定 Track、Segment、对象身份和修订冻结，计算相交或按起点查询的复杂度；不能每帧扫全曲或给百万对象逐个建控件。框与其它选区、焦点、蓝线、快捷键互斥规则需可见。
2. 所有 owner 共用一次预算、进度、取消和原子发布；不得逐段提交再靠 Undo 补救。失败、磁盘不足、最后一个段验证失败或切换工程均零发布。[§20.4.11](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[INV-095/096](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 的分页、内存和暂存上限仍适用。撤销必须恢复整批内容；选区不能引用碰撞删除的 ID。
3. 对照单段对象命令，覆盖异类轨、跨段空隙、裁剪与超长音、重叠框、冷页、Inst. 关联、超大 Tick、复制碰撞、隐藏点、外部编辑、Undo/Redo。不得把整个框渲染为音符、把聚合红线误当真实点或更改段外未选对象（原碰撞规则除外）。

[UAT-CW-09](07-Verification.md#uat-cw-09) 已取消；[UAT-CW-05](07-Verification.md#uat-cw-05) 仍只验收 Conductor。
