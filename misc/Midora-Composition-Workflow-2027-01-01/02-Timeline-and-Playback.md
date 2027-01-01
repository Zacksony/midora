# CW3～4 · 时间轴、跟随与卷帘显示

[专题总表](README.md) · [对应问题](06-Decisions.md#q-cw05) · [验收](07-Verification.md#uat-cw-03)

## CW3a · 相同的横坐标，不同的时基

### CW-05

**第 8 行 · 鼠标在时间标尺上也显示 X。** [TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 的 `UpdatePointerPositionTextCore` 用 `point.Y >= rulerHeight` 划定内容区，不能只去掉限制：那样会在标尺上算出虚假的 Key 或数值。分出标尺读数、内容读数、捕获中的编辑读数。沿用所属工具栏位置，标尺只显示一个 Tick，左右标题、按钮和滚动条不冒充标尺。[Q-CW05](06-Decisions.md#q-cw05) 确定吸附读数。

| 轴 / 入口 | X 用什么 | 蓝线和读数归谁 |
|---|---|---|
| Arrangement、Conductor（独立及 CW5 展开后的 Tempo / Meta） | Project 绝对 Tick | 主时间线；展开后的焦点与工具见 CW-03 |
| Segment 上方 Segments | Project 绝对 Tick | 上层独立蓝线；与下方共用一处读数槽，离开即归还 |
| MIDI / 逻辑 Segment 主卷帘和各自下部 Vel.、Inst.、事件或参数 | 当前段局部 Tick，非投影后的全曲 Tick | 使用该编辑器的蓝线及当前区 Snap，Inst. 只在有此页的宿主出现 |
| SubVoice 卷帘、Vel.、Inst. 和事件 | 模板 Tick | 蓝线和读数归本模板。普通单击标尺另见 [Q-CW02.b](06-Decisions.md#q-cw02-b) |
| All Tracks 两种模式 | Project 绝对 Tick | 可导航、无蓝线，不加编辑命令 |
| 非 Tick 轴、普通列表、静态缩略图 | 不套用 | 不凭空增加时间线、蓝线或工具栏 |

画布内容原有 X/Y、Key 和点拖出视区的捕获读数优先保留。补查 [Inst. 自绘层](../../src/midora-desktop/Midora.Desktop/InstrumentChangeLane.xaml.cs)、[独立 Conductor](../../src/midora-desktop/Midora.Desktop/ConductorWorkspaceView.xaml)、[段条与只读入口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml)；缺少读数槽的在所属工具栏补齐，不使按钮来回移位。

### CW-07

**第 12 行 · Select 灰色虚竖线。** 按实际具有 Select 工具的时间画布逐个覆盖：Arrangement、Segments、三种卷帘、Vel.、数值 Lane、Inst.、Conductor 可选事件区。普通列表、只读 All Tracks、非 Select 工具不加。只在当前指向的操作区域显示；横向锚点见 [Q-CW05](06-Decisions.md#q-cw05)。独立、不可命中的指示层，低于播放实线和编辑虚线，不能盖住手柄或抢选框。切工具、出界、菜单或失捕清理。测高 DPI、重合、分屏、超长 Tick 与快速移动；不得使 Note、事件阶梯线或概览瓦片失效。

### CW-20

**第 35 行 · Set Edit Line Here / Set Edit Line At…。** 按上表审查已有蓝线的标尺与内容右键菜单，不给只读页新增编辑线。Here 冻结右键按下时的宿主、视口换算结果与 Snap 条件，菜单延迟期间不能用后来鼠标的位置。At… 用明确标了坐标系的 Tick 输入框，不以小节号冒充 Tick；位置规则见 [Q-CW09](06-Decisions.md#q-cw09)。没有可靠横坐标时无 Here；命令作用在蓝线上，不 Seek、不移动音乐、不清选择或时间范围。沿用各区既有播放锁、焦点、边界和持久化例外，不把菜单点击变成编辑事务。测试键盘打开菜单、负值、溢出、切页过期和同 X 两个时钟。

### CW-04

**第 7 行 · Arrangement 顶部 Marker 即时读全。** [§18.7.4 Marker](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 的标签是只读、不可命中投影，普通 Marker 可空、可重名、同 Tick 多个。当前手绘标签宽度受限。按最终绘制布局做旁路悬停探测，优先窗内即时展示完整文本，无普通 Tooltip 初次延迟，不拿键盘焦点、点击、拖选或滚轮。极长文本换行，超窗内容须可读到末尾；重叠按正式 Tick 和稳定身份区分，不能把一列聚合点当成唯一 Marker，也不把 End Marker 当普通标签。复用 §20.15 的窗内反馈约束，只有命中目标变化才查询，重绘、滚动和离开后不留旧字。播放中测指针帧间隔，不能重引入 VI-c 卡顿。

## CW3b · 捕获、修饰键和浮窗

### CW-01

**第 2 行 · 拖动顶部段条时平移、缩放。** 上层 Segments 现有段的 Move / Copy+Move / 左右裁剪应能使用原滚轮水平平移与 Ctrl+滚轮水平缩放。核对 [SegmentEdits](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.SegmentEdits.cs)、[段条命令](../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentStrip.cs)。段条空处新建不是拖动既有段。

1. 按下时固定对象、原起止、指针到抓点的 Tick 差。平移或缩放后用新视口重算落点，不把累计像素当 Tick；即使鼠标没动也刷新预览和提示。段体移动与复制如何区分见 [Q-CW08](06-Decisions.md#q-cw08)，不套到手柄上。
2. 不串动下部卷帘、Lane 或蓝线；联测自动边缘滚动、浮动工具、选择多段、Snap、下一段边界。保留仅单段右界到下一段起点的特例。拖得再远也只在松手提交一次；取消或换源不得提交旧投影。

<a id="cw-01-handles"></a>

#### CW-01 补充 · 拖住任一时间标尺手柄时仍能滚动、缩放

**用户原话（2027-01-01）：** “拖动任何Timeline上的手柄时，鼠标滚轮、Ctrl+滚轮目前都不起作用。”这是对第 2 行的扩围，取代原计划中“仅上方段条”的限制。归 CW3b 一起处理，不改草稿行号。

| 已有手柄 | 需要保持的行为 |
|---|---|
| MIDI / 逻辑 Segment 主卷帘的本段结束手柄 | 上方 Segments 收起时也可用。保留本段裁剪偏移、最小长度和下一段起点上限；上方可同步边界预览，但视口独立，不代理上方多选。 |
| SubVoice 主卷帘的 Template、Loop Start、Loop End、Pre-Roll | 按原模板内容下界、循环端点先后和 Pre-Roll 范围约束；缩放使手柄重叠或错开时仍拖原来那一个。模板、Vel. 和事件区同轴预览。 |
| Arrangement、两种 Segment 主标尺、Conductor Meta 的已有时间范围左右端 | 只改抓住的一端，另一端不动，至少 1 Tick，不反转。与本段尾部同 X 时按按下时的命中区区分。保持原选择及双指针；播放中沿用旧循环直到提交。CW5 展开后复核共享标尺。 |

**已查源码，未做实窗复现。** [TimelineSurface.OnMouseWheel](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 在判断 Ctrl 前就把 `_rulerDrag`、`_templateMarkerDrag`、`_segmentDrag` 和 `_stripPlacementContext` 的滚轮标为已处理并返回。不能只删这个判断：

- [时间范围](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.TimeRange.cs) 依赖按下时的视口；改 `StartTick` 或 `TickSpan` 又会经 `OnRasterProjectionChanged` 取消拖动。要区分本次滚轮产生的视口更新与外部替换，后者继续取消，不能全局跳过失效检查。
- [模板手柄](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.TemplateMarkers.cs) 用屏幕位移除以按下时的比例，算不出平移后的时间差，也跟不上新缩放。[本段尾部](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.SegmentEdits.cs) 已使用新视口换算，但滚轮后还要在没有下一次 MouseMove 时立即更新预览。

**拟处理方式。** 普通滚轮方向见 [Q-CW42](06-Decisions.md#q-cw42)。Ctrl+滚轮以鼠标下的时间为锚水平缩放，Shift+滚轮仍水平滚动。只让原手势所属视口响应一次；同轴面板同步，鼠标越过其它区域不转交手势。按下冻结对象、修订、原值、抓点和 Snap；滚动后按实际生效的视口求抓点的时间差，再从原值吸附和限界。不按手柄画出来的位置反推 Tick，不累计已取整的结果。缩放本身不应造成端点跳动；与边缘自动滚动相遇时不重复计位移。

只刷新预览、读数和必要的视口内容。松手使用最后一次有效结果，有变化才提交一次；Esc、失捕、换页或目标过期不提交。滚轮本身不产生音乐 Undo，不触发 Seek、蓝线定位或切换复制。保持未拖动时的普通导航；不借机改变空白处新建范围、拖范围中部、概览滚动条拖边或普通对象拖动，也不给原本没有手柄的区域添加手柄。验收见 [03.e](07-Verification.md#uat-cw-03-e)。

### CW-06

**第 9～11 行 · 单对象拖动显示终值。** 核对 `DrawDragDeltaLabel / DrawDeltaLabel`、`DrawSegmentDelta` 与 [Inst. 手势](../../src/midora-desktop/Midora.Desktop/InstrumentChangeLane.Interaction.cs)。第一行仍是原 delta；用同一编辑计划提供第二行，不用鼠标横坐标猜。比如 Tick 120、Gate 72，左界右移 12 后显示 `Tick 132 · Gate 60`，右界右移 12 则只加 `Gate 84`。单音符、单事件点、单段移动显示目标起始 Tick；直接拖、浮窗拖、复制拖都测。段落为全局 Tick，音符/点用本地或模板 Tick，单个 Inst. 包装按一次操作识别。多个对象保持原状，不把碰撞后碰巧幸存一个误作单拖；无有效落点不报虚假成功值。缩放后、极长数值和屏边也须读全。

### CW-08

**第 13～14 行 · 让 Alt、Shift 的现有手势可见、可点。** [TimelineToolPolicy](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/TimelineToolPolicy.cs) 已区分多套语义，不能模拟系统按键。按钮只影响本区已定义的鼠标动作，Tooltip 结合当前工具说明操作、键名和解除办法。[Q-CW06](06-Decisions.md#q-cw06)、[Q-CW07](06-Decisions.md#q-cw07) 区分应用范围与手动状态寿命。

- Draw 音符边界 Alt 强制移动，Shift 在支持的动作锁时间；数值区 Alt 强制绘线，Shift 在支持处单点或锁时间。Vel. 没有对应点移动时不承诺该能力；Inst. 不产生数值绘线。框选时 Alt 减、Shift 加、Ctrl+Alt 切换，与 Draw 不同。
- 分开跟踪实体键、手动开关和本次手势冻结值。按下实体键亮起，松开熄灭，**手动已开再按同键松开也关闭**。测试左右键并按、重复键、双开关、Esc、切工具、弹窗、失焦、IME、Alt+F4、Ctrl 组合和窄工具栏。不截获无关菜单或系统快捷键。

### CW-09

**第 15～17 行 · Draw 切 Select 时避开鼠标。** [SelectionToolPlacement.Follow](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/SelectionToolPlacement.cs) 已有松手点附近 24×24 的避让和角落记忆；进入 Select 并非刚刚释放新选区，旧坐标和旧角落都可能不再适用。检查 `_selectionRelease`、`Reconsider` 与 [Inst. 单独实现](../../src/midora-desktop/Midora.Desktop/InstrumentChangeLane.SelectionTool.cs)。切入 Select 自动弹出前取切换当时的指针位置，比较各候选经裁剪后的实际可点区域，优先不压鼠标，再避开选区；只有放不下才容许接近。手动摆放/Pin 沿用原优先级，不追着鼠标跳，保留 T、暂隐、手动显隐与失焦规则。联测键盘 S、工具按钮、右键双击和小窗口。

## CW4a · 播放中手动看谱

### CW-30

**第 48 行 · 可见时不拉回。** [MainWindow.EndFollowPlaybackViewportInteraction](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 结束时 `force: true`；[TimelinePlaybackFollowPolicy](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/TimelinePlaybackFollowPolicy.cs) 平常也在约 10%～90% 之外重定位至约 20%。只去掉强制标记，指针在 95% 时下一帧仍会回跳。

检查中键、滚轮、Ctrl 缩放、概览拖动和两端缩放、键盘及工具按钮所有可用入口。手动变更时暂停拉回，结束时按播放线在当前视口中的位置决定；恢复时机见 [Q-CW10](06-Decisions.md#q-cw10)。测试指针在左边、右端前一格、刚出界、暂停刷新、拖动中跨出又回到屏内及同时切页/跳转。分清同轴下栏和独立段条，不把没有 Follow 的视图强行接上；不改主播放时钟。此项改善现有跳跃跟随，不开工 [R10 连续滚屏](../Midora-Next-Development-Requirements-2026-09-11/execution/08-Playback-Follow-and-Key-Highlights.md)。后者有“缩放保持播放锚点，手动平移后立即恢复”的独立约定，不用 CW4 的回答偷偷改掉。

### CW-31

**第 49 行 · 时间戳 / Tempo 后的四个按钮。** [主工具栏](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 的 `PositionText`、`TempoText` 后加前一小节、后一小节、开头、结尾，先确定 [Q-CW11](06-Decisions.md#q-cw11)、[Q-CW12](06-Decisions.md#q-cw12)、[Q-CW13](06-Decisions.md#q-cw13)。按项目时间控制播放线，不能取正在编辑的模板 Tick。复用正式小节映射、当前修订的终点和播放跳转，不能用固定 4/4、音符最后起点、视图右缘或旧编译末端代替。项目刚打开/重新编译中若终点未知必须可辨，不能为显示按钮在 UI 线程强编译。

边界用例：Tick 0、恰在小节线、拍号中途切换产生截短小节、显式 End 早于内容、零长度、超大 Tick、循环与时间选区、准备/停止、连续点击。保留同一播放任务的 Stop Cursor 策略，定位不清选、不改蓝线、不改音乐。无工程、任务锁及预览状态遵守原命令限制。

## CW4b · 分开测几何和亮度

### CW-14

**第 24 行 · 缩放闪烁需复现。** [TimelineSurface.PresentPianoRasterFrame](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 有同投影配套帧逻辑，缩放后的新投影不一定已有完整结果。尚不能说闪烁就是某一层缓存造成。先固定同一音乐、选区及缩放轨迹，逐帧区分空帧、瓦片分批到达、旧选区与新几何混合、栅格边界抖动、过期任务挤占。分别记录请求/完成/实际绘制的版本、队列、首次可见与完整帧时间。

针对证据选修法：若确为先清再画，对可复用的同源内容做成套交接；视口变化只能在坐标能正确重投影且数据仍有效时复用，不能用陈旧位图挡住新编辑。若是舍入或拥塞，分别修统一设备列或调度。不能阻塞 UI 等全屏、重建多级缓存掩盖、跳过选区或缩减源记录。三种卷帘必测，共享绘制链的 All Tracks、Vel. 和洋葱皮做防回归，不扩大视觉需求。

### CW-18

**第 33 行 · Vel 只调填充。** [PianoVelocityPalette](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/PianoVelocityPalette.cs) 和 [TimelineRasterCache](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRasterCache.cs) 需一起审查。现行 §18.2.4 **明确连边框、极短线都调亮度**，这是需求变更而不是单纯违例。开启后沿用原力度公式，仅作用于可见内部填充；轮廓及没有内部填充像素的极短音符与关闭开关时同色。按设备像素几何判断，不定死 Gate、TPQN 或缩放阈值。普通/密集路径、瓦片缝、同列多音符须一致，不融合贴邻音符、不丢最小 1 px。仍排除选中、警告、Vel. 柱、洋葱皮、All Tracks 和概览。先冻结 CW-14 的旧配色对照，再单测变色，不能混报。

## 规格与检查点

- [§20.1、§20.4.12、§20.7.9.1、§20.12、§20.15](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)；[§18.2.2、§18.2.4、§18.2.11、§18.4.4、§18.7、§18.11](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)；[INV-097/098/113/131/136](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。上方段条始终只手动唤出浮窗。
- [§4.9.4 小节边界](../Midora-SRS-Initial-Release-v0.1/04-Time-Conductor-and-Global-Musical-Events.md)、[§13.6～7 播放光标与跳转](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、[§17.2.2、§17.7.1](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md) 与 [§16.7.5 独立视图](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md)。手动开关、指示线和避让位置不自动成为可持久化字段。
- 工程取证与人工验收分别见 [CW3](07-Verification.md#uat-cw-03)、[CW4](07-Verification.md#uat-cw-04)。
