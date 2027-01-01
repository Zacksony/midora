# CW1～2 · 选择、反馈与编辑工具

[专题总表](README.md) · [填写问卷](06-Decisions.md#start) · [人工检查](07-Verification.md#uat-cw-01)

以下是逐项分析和拟做的事。源码观察基线见[总表](README.md#scope)。**路径能解释现象不等于已在实机复现。** 开工先补能失败的最小用例，保留修前结果。

## CW1 · 不让用户猜上一个动作有没有生效

### CW-12

**第 22 行 · 新建 Note 后立即右键。** 草稿未说错的是哪些菜单项，不能先认定是菜单皮肤或命中失败。[MainWindow](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的 `OnTimelineNotePlacementCompleted → ExecuteAndSelectCreated → SelectCreatedWorkspaceObjects` 以新 ID 收集结果；若未被已准备的选择短路且未传入来源，走 Clear/Add。[WorkspaceSelection.Add](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/WorkspaceState.cs) 在集合改变时会清除原来源，而 `ResolveTimelineSelectionOperationContext` 需要同类来源或已缓存的 List 上下文。[TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 另有延迟右键查询。优先排查“新选择的类型信息缺失”和“右键仍持有旧修订”，两者不是一回事。

- 先对比「刚画好直接右键」「先重选同一音符再右键」「在空白右键已选集合」，按宿主记录 ID、来源、选区代次、命中、最终命令及禁用原因。检查不移动鼠标、双击等待期间改变选择、密集重叠、撤销重做、冷页等路径；不能用固定等候解决。
- 标准：同一有效选区相同权限，属性、复制、可用批量项、删除与快捷键均指向新对象；没有幸存音符不能伪造选择。保留右键双击切工具、右拖框选、延迟定位及已选时空白右键规则。若未复现，留下三路径差异再请用户指出缺项。

### CW-13

**第 23 行 · 画完只选这一笔。** 不能只靠“新 ID”：在同 Tick 覆写会复用原 ID，也可能写入同值。核对 [MIDI](../../src/midora-core/Midora.Application/BoundedDirectMidiEventEdits.cs)、[逻辑参数](../../src/midora-core/Midora.Application/ProjectBoundedLogicalPointDrawCommands.cs)、[模板](../../src/midora-core/Midora.Application/ProjectBoundedTemplatePointDrawCommands.cs) 与桌面单点/轨迹/快捷路径；已有分支会跳过同值，模板还有不发布选择的入口。

- 一笔指一次 Draw 单点、自由线、直线或水平线，先按原采样、吸附、冲突规则落定；[Q-CW01](06-Decisions.md#q-cw01) 决定结果集合。选取实际留下的点，不合并先前音符、隐藏 Lane 或旧点，更新 List、主项、菜单、浮动工具和键盘命令，不自动换 Lane。按结果流生成压缩身份集，不能扫描整个项目。
- 不把改 Vel. 当新建事件；普通点拖动、粘贴、List 操作各守原规则。Inst. 是包装创建，不拆散；Tempo 的同类绘制在 CW5 合验。取消、失败、过时回调不得复活旧选区；仅改选择不增加音乐 Undo。

### CW-16

**第 26 行 · 只选了事件仍能画力度。** [TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 的按下及悬停路径均以 `SelectionSnapshot.Count > 0` 判断受限，轨迹再按 Note ID 过滤。只选 CC 就会进入受限路径而没有合格音符。按当前编辑对象中的有效音符子集统一决定预览和提交：零个即经过的全体，非零只改已选的；已选音符在屏外仍是有效选择，混选不扩大范围。不得为绕过限制清掉其它事件。保留单柱直拖优先、重叠顶柱规则、框选、一次提交与 Esc 取消。三种卷帘均测，不能每帧枚举大选区。

### CW-23

**第 40 行 · Inst. 标尺和空白。** [布局](../../src/midora-desktop/Midora.Desktop/InstrumentChangeLane.xaml) 的 Backdrop 仅用于绘制，关闭了命中；[交互](../../src/midora-desktop/Midora.Desktop/InstrumentChangeLane.Interaction.cs) 的 `IsContentPoint` 排除了标尺，`OnPointClick` 在 Draw 空白启动包装编辑，在其它模式可能只清选。故不能简单给整层打开命中。

- MIDI Segment 普通单击按时间换算定位播放指针，播放中沿用既有跳转，Ctrl 单击只移蓝线并保留选择。内容空白与创建冲突见 [Q-CW02.a](06-Decisions.md#q-cw02-a)。不抢已有包装的属性、右键、Ctrl 多选、拖框、移动、复制、平移和播放锁。
- **SubVoice 特例，不能照搬。** [标尺入口](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.TimeRange.cs) 在禁用时间范围时仍会发普通点击。[主窗](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的 `OnTimelineRulerClicked` 对 Segment 用 `ToProjectTick`，对非时间线工作区普通点击则可能直接把传入的 Tick 交给主播放。模板页没有唯一的实例位置；普通点击与其它模板标尺的范围见 [Q-CW02.b](06-Decisions.md#q-cw02-b)。Ctrl 仍用模板编辑线。底部各 Lane 仍不建时间范围；拖动、失捕或跨区释放时不得重复发 click。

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

**第 18～20 行 · Add MIDI Event Lane。** [MIDI 对话框](../../src/midora-desktop/Midora.Desktop/DirectMidiLaneTargetDialog.xaml.cs) 取完整控制器列表；[模板入口](../../src/midora-desktop/Midora.Desktop/MidiTargetDialog.xaml.cs) 另有限制。共用 [控制器名称](../../src/midora-core/Midora.Domain/MidiControlChangeCatalog.cs) 与搜索匹配，候选集仍由调用处提供，不能通过历史标签绕过限制。涉及哪些入口和哪次算“最近”见 [Q-CW03](06-Decisions.md#q-cw03)、[Q-CW04](06-Decisions.md#q-cw04)。

- 保留下拉框；在 Control Change 区加单一搜索栏。`11` 优先 CC11，`exp` 不区分大小写可检到 Expression；区分编号、名字和无结果。清空恢复完整候选，方向键、Enter、Esc、输入法和滚轮不串到父窗口。输入搜索字不提交项目。
- 最近 10 个不同 CC 的标签按 `CC号 - CC名` 显示；同一项前移，按当前可用宽度自然换行，长名可读，缩放或窄窗时确定按钮可达。切走 CC 不占位。历史存编号而不是翻译后名称；点击仅选中，沿用原确认和验证。
- 程序级、跨重启，复用 [ApplicationPreferencesStore](../../src/midora-core/Midora.Application/ApplicationPreferencesStore.cs) 所属的便携存储与多实例协调规则；旧设置无该项为空，两个窗口依锁内最新版本更新，不能拿旧设置覆盖新历史或音频设置。历史写入失败要可见但不撤回已成功的音乐操作，不启动 Worker；不进入项目或 Undo。

### CW-27

**第 45 行 · Filter List 的 CC Number。** [ObjectListFilterDialog](../../src/midora-desktop/Midora.Desktop/ObjectListFilterDialog.xaml.cs) 的 CC 不是单值字段。复用 CW-10 搜索行和列表，允许逐项加入或移除，并能保留/编辑范围。例如已有 `1,5..10` 再选 Expression 得到 `1,5..10,11` 的并集；不允许被最后一次单选覆盖。仍支持只填一端的写法 `..10`、`64..`（端点包含）、空条件不限、其它字段取交集；非法条件保留上一结果。筛选不新增 Lane、不改最近、不清隐藏选区。

## 对照与交付

- [§18.2.5、§18.2.8、§18.4.2、§18.5.2](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)；[§20.1、§20.4、§20.5](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 和 [INV-097](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)：核清绘制结果、选择来源、不同工具和右键入口；Vel. 的“有选择”需写清是 Note 子集。
- [§13.31 统一音色选择器试听](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、[§17.2.2 程序偏好、§17.7.3 状态栏](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、[§19.5/7 两种导出配置](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md)、[§20.14 UI 偏好存储](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)。CC 最近记录是程序级设置，不是 §16.7 的工程设置。补 UI 和新历史的规则，不借机改变音频、导出或项目格式。
- 按 [UAT-CW-01～02](07-Verification.md#uat-cw-01) 收口；CW1 的其它项不等 CW2 的历史策略。
