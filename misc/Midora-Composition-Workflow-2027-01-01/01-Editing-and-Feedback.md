# CW1～2 · 选择、反馈与编辑工具

[专题总表](README.md) · [01～04 原答](06b-Decision-Record.md#q-cw01) · [43～44 原答](06b-Decision-Record.md#q-cw43) · [人工检查](07-Verification.md#uat-cw-01)

以下是逐项分析和拟做的事。源码观察基线见[总表](README.md#scope)。**路径能解释现象不等于已在实机复现。** 开工先补能失败的最小用例，保留修前结果。

## CW1 · 不让用户猜上一个动作有没有生效

### CW-12

**第 22 行 · 新建 Note 后立即右键。** 草稿未说错的是哪些菜单项，不能先认定是菜单皮肤或命中失败。[MainWindow](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的 `OnTimelineNotePlacementCompleted → ExecuteAndSelectCreated → SelectCreatedWorkspaceObjects` 以新 ID 收集结果；若未被已准备的选择短路且未传入来源，走 Clear/Add。[WorkspaceSelection.Add](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/WorkspaceState.cs) 在集合改变时会清除原来源，而 `ResolveTimelineSelectionOperationContext` 需要同类来源或已缓存的 List 上下文。[TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 另有延迟右键查询。优先排查“新选择的类型信息缺失”和“右键仍持有旧修订”，两者不是一回事。

- 先对比「刚画好直接右键」「先重选同一音符再右键」「在空白右键已选集合」，按宿主记录 ID、来源、选区代次、命中、最终命令及禁用原因。检查不移动鼠标、双击等待期间改变选择、密集重叠、撤销重做、冷页等路径；不能用固定等候解决。
- 标准：同一有效选区相同权限，属性、复制、可用批量项、删除与快捷键均指向新对象；没有幸存音符不能伪造选择。保留右键双击切工具、右拖框选、延迟定位及已选时空白右键规则。若未复现，留下三路径差异再请用户指出缺项。

### CW-13

**第 23 行 · 画完只选这一笔。** 不能只靠“新 ID”：在同 Tick 覆写会复用原 ID，也可能写入同值。核对 [MIDI](../../src/midora-core/Midora.Application/BoundedDirectMidiEventEdits.cs)、[逻辑参数](../../src/midora-core/Midora.Application/ProjectBoundedLogicalPointDrawCommands.cs)、[模板](../../src/midora-core/Midora.Application/ProjectBoundedTemplatePointDrawCommands.cs) 与桌面单点/轨迹/快捷路径；已有分支会跳过同值，模板还有不发布选择的入口。

- **已定 · [01 A](06b-Decision-Record.md#q-cw01)。** MIDI、逻辑参数、SubVoice 与 Tempo 数值区的一笔是一次 Draw 单点、自由线、直线或水平线。先按原采样、吸附、冲突规则落定，只选这笔各采样位置最后实际留下的点，含新增、覆写和同值复用，不选仅被画线像素扫过的邻点。同一 Tick 多次采样只归入最终幸存者一次。即使全笔同值也替换选择，不新增空的音乐 Undo。
- 不合并旧的音符、隐藏 Lane 或其它点。一次发布 List、主项、菜单、浮动工具和快捷键共同使用的选择，不自动换 Lane。按结果流生成压缩身份集，不因同值跳过写入而漏掉 ID，也不扫描整个项目。
- 不把改 Vel. 当新建事件；普通点拖动、粘贴、List 操作各守原规则。Inst. 是包装创建，不拆散；Tempo 的同类绘制在 CW5 合验。取消、失败、过时回调不得复活旧选区；仅改选择不增加音乐 Undo。

### CW-16

**第 26 行 · 只选了事件仍能画力度。** [TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 的按下及悬停路径均以 `SelectionSnapshot.Count > 0` 判断受限，轨迹再按 Note ID 过滤。只选 CC 就会进入受限路径而没有合格音符。按当前编辑对象中的有效音符子集统一决定预览和提交：零个即经过的全体，非零只改经过且已选的；已选音符在屏外仍是有效选择，混选不扩大范围。不得为绕过限制清掉其它事件。保留直接命中优先、重叠顶柱规则、框选、一次提交与 Esc 取消。**绘线只看经过的柱；多选音符后直拖已选柱按 [CW-32](#cw-32) 联动。** 三种卷帘均测，不能每帧枚举大选区。

### CW-32

**补充 2 · Vel. 直拖联动、实时预览和数值提示（CW1）。** 用户原话（2027-01-02）：

> （补）Vel 视图，当多选了音符后，拖动某个选中的Vel，请把选中的音符全部一并应用Vel偏移。预览跟上。
>
> （补）要给Vel视图的Vel点也加拖动单个时的Vel偏移量和调整后的值的提示文本。多个时，只展示偏移量。

**适用范围。** MIDI Segment、逻辑 Segment、SubVoice 的 Vel. 共用。力度柱代表原音符，不是独立事件。Draw 直接按住柱顶方块或柱身，按既有重叠顺序命中一个音，再决定本次操作对象。按下时冻结当前段或模板、数据与选区修订、抓点和修饰键。[Q-CW43 选 B](06b-Decision-Record.md#q-cw43)，[Q-CW44 选 A](06b-Decision-Record.md#q-cw44)。

| 按下时 | 影响与预览 | 鼠标旁即时提示示例 |
|---|---|---|
| 至少两颗音符已选，命中其中一颗 | 全部已选音符按同一偏移请求分别调整原力度，不统一设值。可见的联动柱和顶点同步预览，屏外已选音也参与运算 | 两颗从 40、70 调到 50、80：只显示 `+10 Vel.` |
| 只调一颗：无音符选择、仅一颗已选或命中未选音 | 保留原单柱按高度调值，只改命中的音。不把未选音当成整组选中音的抓点 | 80 调到 92：`+12 Vel.` 和 `Vel. 92`；回到 80 则是 `0 Vel.` 和 `Vel. 80` |
| 空白起笔、Alt 强制绘线 | 仍是 [CW-16](#cw-16) 的 Free / Line / Horizontal 轨迹，松手才结算经过的柱 | 不套直拖偏移 |
| Select、右拖框选、只读或播放锁定 | 保留既有选择、导航与编辑限制，不触发调值 | 无调值提示 |

- **以手势实际涉及的音符数判断单/多。** 选了一颗音和三个 CC 仍算一颗；两颗音只有一颗可见也算多颗。联动只处理本编辑区内有效的已选音符，屏外、裁剪窗外、仅被 List 筛选隐藏的已选音不漏掉；同一音符只算一次。Vel. 是明确的音符属性入口，不清空其它选择，也不放宽混选的普通快捷键。
- **多音从按下处算位移。** 从柱身或柱顶起拖，按下时不跳值。把鼠标相对按下处的纵向位移换成整数力度偏移 `d`，向上为正。每颗音按 `clamp(原力度 + d, 1, 127)` 单独限界；不累加上一帧结果，也不从已触边的抓取音倒算偏移。多音只显示请求的 `d`；单音仍按绝对高度，显示实际变化量和最终值。
- **例：** 选中 `30、70、120`，抓第三根柱身从刻度 50 移到 70，结果为 `50、90、127`，显示 `+20 Vel.` 而非 `+7 Vel.`。退到 55 得 `35、75、125`，退到 50 全部还原。向下同理：`1、20、100` 减 10 得 `1、10、90`，不删音。
- **预览与提交同算。** 只改力度，不动 Tick、Gate、Key、身份、同刻顺序或 MIDI NoteOff velocity，不触发重新碰撞。松手有实际改变才一次原子提交；无变化、Esc、失捕、换页、修订过期或失败不得留下修改、旧预览或空 Undo。撤销、重做恢复完整对应状态。

**源码核对与实施建议（`c629fed`，静态）。** [TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 的 `TryHitVelocityBar` 可命中柱身，按下就调用 `UpdateSingleVelocity` 按绝对 Y 写单值；`DrawVelocityEditOverlay` 仅覆盖一个 ID。现有 [MainWindow.OnTimelineVelocityEditCompleted](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 传具体值字典，[Direct](../../src/midora-core/Midora.Application/ProjectPureMidiTimelineEditCommands.cs) 大段虽分流，入口仍收全表；[Logical / Template](../../src/midora-core/Midora.Application/ProjectVelocityEditCommands.cs) 还会展开键及新旧数组。不能把单柱字典扩到百万条再逐帧传递。

**易漏边界。** `ValueYToNormalized` 先把指针高度限制在可见刻度内，适合单柱绝对赋值，却不能直接用两个这样的值相减来算联动。比如从 127 的柱顶向上拖入标尺，抓住的音不变，另一颗 70 的音仍应能变大。参照 `GetDragNormalizedValueDelta` 的相对位移换算，先根据纵向比例求出请求偏移，再按音符限界。核对 §18.2.5 的跨标尺捕获与 §20.5.5 的视口边界，不能让位置裁切反过来截断编辑。

1. 复用 [Note 与 Vel. 共享身份的选择快照](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRenderModel.cs)。从本编辑区的有效音符子集判断零、一或多颗及命中音是否入选，不需要为限界先求整组选区最小、最大力度。冷页缺摘要时有界、可取消地补齐，未就绪不能把多选当单选提交，不能将冷命中当空白起笔。
2. 小选区直接画临时柱；大选区用可见范围内的选中投影和有界瞬时层。柱底固定，不能平移整个柱图；下调时不能留下旧顶点或遮掉同刻未选柱。不逐帧改项目、遍历全选区、重建基础瓦片或为每颗音建控件。用同一份预览值就近显示提示，复用 [CW-06](02-Timeline-and-Playback.md#cw-06) 的样式，不等到 CW3 才补 Vel. 提示。
3. 松手按冻结的音符集合与偏移走有界编辑，检查归属、取消和版本后一次发布。三类音符都验证小/大路径等价，保留既有单柱、绘线和其它批量操作。见 [UAT-CW-01.f 及工程补测](07-Verification.md#uat-cw-01-f)。

### CW-23

**第 40 行 · Inst. 标尺和空白。** [布局](../../src/midora-desktop/Midora.Desktop/InstrumentChangeLane.xaml) 的 Backdrop 仅用于绘制，关闭了命中；[交互](../../src/midora-desktop/Midora.Desktop/InstrumentChangeLane.Interaction.cs) 的 `IsContentPoint` 排除了标尺，`OnPointClick` 在 Draw 空白启动包装编辑，在其它模式可能只清选。故不能简单给整层打开命中。

- **内容空白 · [02.a A](06b-Decision-Record.md#q-cw02-a)。** MIDI Segment 和 SubVoice 的 Inst. 普通单击按工具分流：Select 移所属编辑蓝线、按原规则清选；Draw 同时定位蓝线并打开该处的包装创建窗口，取消也保留蓝线，但不留新事件或空 Undo。不抢已有包装的属性、右键、Ctrl 多选、拖框、移动、复制、平移和播放锁。
- **MIDI Segment 标尺。** 普通单击用段内位置换算到工程播放指针，播放中沿用正式跳转；Ctrl 单击只移局部蓝线、保留选择。不要把这一分支用于模板。
- **SubVoice 全部标尺 · [02.b 自定](06b-Decision-Record.md#q-cw02-b)。** 主卷帘和各 Lane（含 Vel.、Inst.、普通事件）普通点和 Ctrl 点都只定位本模板编辑蓝线，不动主工程播放线，不推断最近触发实例，不发 Seek 或试听跳转。先判标尺手柄和已有手势，不新增时间范围，拖动、失捕或跨区释放不得补发单击。[标尺入口](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.TimeRange.cs) 禁用时间范围时仍可能发普通点击；[主窗](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的 `OnTimelineRulerClicked` 对 Segment 用 `ToProjectTick`，其它入口要在转给主播放前区分宿主。

### CW-24

**第 41 行 · Vel. 与 Inst. 的 Select 指针。** §20.1.6 要求十字；Vel. 分支有显式 Arrow，Inst. 用自绘覆盖层。按工具、命中区域、正在执行的手势统一处理。空白、柱顶、柱体、事件、密集重叠均保持十字；离开、改工具、结束中键平移即还原。不要把十字强加给工具条、分割线和进行中的专用手势。

### CW-25

**第 42～43 行 · 试听提示不能先于试听消失。** [Select Instrument](../../src/midora-desktop/Midora.Desktop/InstrumentSelectionDialog.xaml.cs) 设置提示，[InstrumentPresetAuditionSession.Drain](../../src/midora-desktop/Midora.Desktop/InstrumentPresetAuditionSession.cs) 成功返回时却可能把空消息送回提示栏。启动命令完成不是声音结束。

| 动作 | 文字保留到 | 异常与抢占 |
|---|---|---|
| 按琴键试听 | 按住期间显示 `Preview · release the key to end the note`；松开或等效释放后清掉 | 按下后立即松开、移出失捕、关窗都能收尾；已释放不能被迟到的启动通知点亮 |
| 切换预设试听 | `Preview` 到本次试听自然结束、主动停止或被取代 | A→B→手弹，A 的完成不能清 B，B 的通知不能清手弹；出错保留原因 |

追到拥有本次试听的实际任务结束信号，核对会话、请求代次和窗口存活；必要时补通知。不要用定长计时器猜，也不改变发声时长、退出等待、Worker 或主播放状态。

### CW-26

**第 44 行 · 状态栏过渡色。** [MainWindow.xaml](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 的 `PlaybackStatusText` 为 Preparing、Stopping 复用主题橙色或同体系语义色；检查 Preparing→Playing→Buffering→Stopping→Stopped 及失败返回。Buffering 黄色、正在播放、错误/告警优先级不变；不以文字内容猜状态，不改变状态机。

### CW-28

**第 46 行 · MIDI Export 的轨道列表。** [MidiExportDialog](../../src/midora-desktop/Midora.Desktop/MidiExportDialog.xaml) 的 `SelectedTracksCheck` 与 `TrackListBox` 是两个控件。关闭 `Use only the checked Tracks` 时让整组选择控件不可操作，轨道名用主题现有禁用浅色（实际子文本也要生效）。重新开启恢复本次草稿勾选，不改导出范围计算、空选校验和共享依赖。鼠标、键盘、虚拟化复用列都要检查。本条只提 MIDI，不自动改 Audio 的筛选行为。

### CW-29

**第 47 行 · 两个 Browse 按钮。** 对照上述窗口与 [AudioRenderDialog](../../src/midora-desktop/Midora.Desktop/AudioRenderDialog.xaml)；固定宽度 78 留给字形的空间还要扣掉模板内边距。按真实字体内容、最小宽度和共享按钮间距重排，路径列优先收缩；100/125/150/200% DPI、最小窗宽、长路径检查完整 `Browse…`，不改对话框路径记忆。

## CW2 · 少找、少填，保留原有精确输入

### CW-19

**第 34 行 · 一次复制参数范围。** [LogicalParameterDefinitionDialog](../../src/midora-desktop/Midora.Desktop/LogicalParameterDefinitionDialog.xaml.cs) 已区分创建与修改。只在新建且两组范围可编辑时提供一键操作：按现有数值类型解析 Legal Min/Max，成对写入 Display Min/Max。不是永久联动；点完还能改显示范围。缺值、非法范围不写半边；枚举自动推导值不被覆盖。不改变 Default、既有点、迁移或映射。

### CW-10

**第 18～20 行 · Add MIDI Event Lane。** [MIDI 对话框](../../src/midora-desktop/Midora.Desktop/DirectMidiLaneTargetDialog.xaml.cs) 取完整控制器列表；[模板入口](../../src/midora-desktop/Midora.Desktop/MidiTargetDialog.xaml.cs) 另有限制。共用 [控制器名称](../../src/midora-core/Midora.Domain/MidiControlChangeCatalog.cs) 与搜索匹配，候选集仍由调用处提供，不能通过历史标签绕过限制。[03 A](06b-Decision-Record.md#q-cw03)：MIDI Segment 与 SubVoice 两处 Add Lane 都支持搜索，共用程序级最近 10 个不同编号。显示时按各自合法集过滤，允许不足 10 项，不把受限项从共享记录删除。

- 保留下拉框；在 Control Change 区加单一搜索栏。`11` 优先 CC11，`exp` 不区分大小写可检到 Expression；区分编号、名字和无结果。清空恢复完整候选，方向键、Enter、Esc、输入法和滚轮不串到父窗口。输入搜索字不提交项目。
- 最近 10 个不同 CC 的标签按 `CC号 - CC名` 显示；同一项前移，按当前可用宽度自然换行，长名可读，缩放或窄窗时确定按钮可达。切走 CC 不占位。历史存编号而不是翻译后名称；点击仅选中，沿用原确认和验证。
- **[04 A](06b-Decision-Record.md#q-cw04)：** 从“+”确认并成功打开目标才记一次，含激活已存在的 Lane，重复项移到最前。只搜索、点标签未确认、取消、失败或一般 Tab 切换、Directory 定位、Filter List、快捷新建逻辑参数绑定均不计入。
- 程序级、跨重启，复用 [ApplicationPreferencesStore](../../src/midora-core/Midora.Application/ApplicationPreferencesStore.cs) 所属的便携存储与多实例协调规则；旧设置无该项为空，两个窗口依锁内最新版本更新，不能拿旧设置覆盖新历史或音频设置。历史写入失败要可见但不撤回已成功的音乐操作，不启动 Worker；不进入项目或 Undo。

### CW-27

**第 45 行 · Filter List 的 CC Number。** [ObjectListFilterDialog](../../src/midora-desktop/Midora.Desktop/ObjectListFilterDialog.xaml.cs) 的 CC 不是单值字段。复用 CW-10 搜索行和列表，允许逐项加入或移除，并能保留/编辑范围。例如已有 `1,5..10` 再选 Expression 得到 `1,5..10,11` 的并集；不允许被最后一次单选覆盖。仍支持只填一端的写法 `..10`、`64..`（端点包含）、空条件不限、其它字段取交集；非法条件保留上一结果。筛选不新增 Lane、不改最近、不清隐藏选区。

## 对照与交付

- **修订 1，实施前核对。** §18.2、§18.4、§18.7、§20.1/3/4 要分开画后选择、内容点击及标尺点击，特别是 SubVoice 不接主播放。§17.2.2、§20.14 核对程序偏好、最近 CC 历史和多实例合并；CC 候选规则不改。未开工，不代表已修订 SRS。

- **补充 2，需求变更。** [§18.2.5 Logical Parameter Lanes](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md#1825-logical-parameter-lanes) 现规定直拖只调命中音，允许只画一个预览柱。CW1 实施前须改为 CW-32 的单音与联动分支，另核对 §18.2.6～8、§18.4.2、§20.1.7、§20.3.4/10/15、§20.4.1/5/12、§20.5.5 和 INV-069/095/096/098/099。§20.1.7 区分单音实际偏移和多音请求偏移；普通事件点的共同限界不改，不套到力度。

- [§18.2.5、§18.2.8、§18.4.2、§18.5.2](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)；[§20.1、§20.4、§20.5](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 和 [INV-097](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)：核清绘制结果、选择来源、不同工具和右键入口；Vel. 的“有选择”需写清是 Note 子集。
- [§13.31 统一音色选择器试听](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、[§17.2.2 程序偏好、§17.7.3 状态栏](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、[§19.5/7 两种导出配置](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md)、[§20.14 UI 偏好存储](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)。CC 最近记录是程序级设置，不是 §16.7 的工程设置。补 UI 和新历史的规则，不借机改变音频、导出或项目格式。
- 按 [UAT-CW-01～02](07-Verification.md#uat-cw-01) 收口；CW1、CW2 均无待答项，仍待授权实施。
