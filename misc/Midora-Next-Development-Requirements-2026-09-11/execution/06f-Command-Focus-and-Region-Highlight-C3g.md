# C3g｜命令目标与编辑区域高亮

2026-12-17 · R01 / T-MI-13 · **依据 [D-MI10.a～c](../04-Decisions-and-Preparation.md#c3g-questions) 逐项答复实施，三项均已验收。** 前置：[C3a～f 两项验收通过](06e-Complex-Clipboard-and-TPQN-C3.md#c3-accepted)。后续：[C3h](06g-Logical-Clipboard-Time-Conversion-C3h.md) → C4。返回 [专题计划](06-Multi-Instance-and-Clipboard.md)。

## 1. 要解决的交互问题

窗口 A 复制事件乐器后，用户在 B 点击 Event Instruments 区域，按 Ctrl+V 没能粘入；在列表空白处右键 Paste 可以。这里有两条独立验收标准：**点击即能指定接收区域** ，包括没有行可选的空列表；**看到高亮就能判断快捷键发给谁** ，即使其它区域仍有选区。只修某个列表的 Focus() 或只补外框，都不足以说明两者一致。

| 已核对的入口（C3f 工作区） | 事实及应验证的差异 |
|---|---|
| [MainWindow.xaml.cs](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) | 左键 OnInstrumentListMouseLeftButtonDown 记录拖动起点和行身份，并未明确建立空白处的键盘目标；右键 OnEventInstrumentBrowserRightButtonDown 会按命中行设定或清空本列表选择。 |
| [音乐菜单与键盘](../../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs) | OnStructureMusicMenuOpened 从菜单 PlacementTarget 直接找到列表；FocusedMusicContext 从键盘焦点的列表祖先判断，也可能走入轨头、旧选择或时间线分支。两条路径并不等价。 |
| [目标与过期检查](../../../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs) | Browser 已支持选中行之后插入或无行时追加，且会复验会话、修订和选择；不需要新增一种剪贴数据。 |
| [TimelineCommandTarget](../../../src/midora-desktop/Midora.Desktop/TimelineCommandTarget.cs) | 已有弱引用能恢复部分 Timeline，但并不描述列表、同一个 Surface 内的轨头与内容。现有 F6 分支直接聚焦 WorkspaceTabs，不等于规范中的双向导航。 |

C3f 未保证空白点击后 Ctrl+V 能解析到 Browser。右键有明确的列表作为 PlacementTarget，而键盘依赖 WPF 当时的焦点或旧轨头；两者可以指向不同目标。本轮消除这条分歧。离屏测试能验证目标选择、菜单状态和实际事务，不足以重建当时的 Windows 原生焦点事件顺序。

**依据：** [SRS §17](../../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、[§18](../../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)、[§20.2、20.6、20.12～13](../../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§24](../../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)。

### 2026-12-17｜实施决定（D-MI10.a～c，修订 1）

- 列表行作为插入参照，列表空白只清除该列表的参照，标题空处只激活。没有行时追加，不新建轨道。
- 保留选择，按区域、对象归属和 Lane 判断能否使用；不兼容时不穿透到旧选区。显式混选分区和整批删除保持原规则。
- 按 D-MI10.c 明确答复废弃 F6 / Shift+F6，取代 §20.2.3 原导航约定；不引入新的循环。保留 Tab、Ctrl+Tab 和对话框恢复。
- 窗口持有一个当前目标及失效序号；工作区只弱关联最近区域，不存选择内容。菜单与延迟操作复用既有上下文和失效校验。轮廓为不参与输入的单个装饰层。没有持久化、剪贴格式、项目语义或音频变化。

## 2. 需求追踪与目标模型

- **输入：** 当前窗口、项目会话、活动 Tab、可见编辑区域、具体所有者／Lane、实际焦点和本次显式命中。**输出：** 每条命令一个合法目标或明确不可用；显示同一目标。选区仍由现有模型拥有，不能用选区推断刚点击了哪里。
- **运行时：** 每窗口独立维护活动区域（暂称 `ActiveCommandRegion`），每个工作区仅记本会话最近有效位置。区域只记录种类、必要身份及弱引用，不持有项目图、行容器或选择副本；关闭即释放。不进入 Project、presentation、应用偏好、Undo、Modified、编译或共享槽。B3 已有恢复流程不额外写入焦点。
- **优先级：** 按 §20.2.2：任务锁 → 模态 → 弹层／菜单／行内编辑 → 文本／代码输入 → 当前面板 → 活动工作区 → 项目／应用。文本 Ctrl+V 仍粘文本，Ctrl+Z 优先撤销文本。菜单本身处理按键，执行绑定命令时才使用打开时捕获的目标。不能因记录了上次面板就穿透这些层。
- **失败：** 当前目标不支持、已过期或当前忙时不向别处重试。禁用状态与实际调用同判；显式失败说明目标、原因或恢复办法，不暴露 ID，不产生空 Undo、不改变音乐槽。失效后可以为**下一次输入**恢复安全父区域，但不把本次命令转交给它。
- **非目标：** 不更换 WPF 焦点系统，不重写控件模板或选择、拖放、快捷键表；不更改已有菜单的插入／替换、剪切保护、播放限制和音频行为。不引入全局键盘钩子、系统输入注入或后台激活窗口。

## 3. 区域与命令矩阵

| 可见区域 | 激活／恢复 | 命令合同及反例 |
|---|---|---|
| Arrangement 事件乐器栏 | 行、空白、空列表、标题空处分别测；行内按钮保留自身动作 | Definition 粘贴不创建轨道；无插入参照时追加。空白清本列表旧行，标题保留，见 [10.a](../04-Decisions-and-Preparation.md#d-mi10-a)。 |
| Arrangement 轨头／内容 | 同一画布按命中分区；含尾部空白、Conductor、共享括号 | 整轨与片段不因旧选择互相抢命令。括号不是可选轨道；保留现有分类、空白菜单和不可放置区。 |
| 逻辑 Segment、MIDI Segment、SubVoice | 对象列表、卷帘、Velocity、普通事件／参数、Inst.、适用的曲线与特殊列表单独识别 | A 跟随对应的 Snap；D/S/E 按原工具范围。区分整 Lane／点／包装及显式混选分区；不能把部分 raw 当整个包装。异类选区见 [10.b](../04-Decisions-and-Preparation.md#d-mi10-b)。 |
| 事件乐器结构区 | SubVoice、参数定义、参数映射、Chain、Step、Envelope、Function 七类列表各自识别；配置与初始值输入不冒充列表 | 明确区分新增、插入与需选中目标的替换。空列表可激活不等于能任意粘贴；不能按同名或旧属性对象猜目标。 |
| Conductor | 数据列表、Tempo 与其它元事件区，保留其时间线目标和独立工具 | 核对 Locate、Snap、属性及对应事件选择；保持起点／End Marker 保护。 |
| All Tracks、其它非编辑页 | 只读画布允许导航，非编辑页退出旧编辑目标 | 不向上一个编辑页写入；项目 Undo/Redo、播放和既有全局键仍按权限可用。 |

## 4. 实施顺序与退出条件

| 任务 | 实施内容 | 退出证据 |
|---|---|---|
| T-MI-13a 复现与盘点 | 对照 B 中原焦点为轨头、内容、列表行、文本输入时的行／空白／空列表、键盘／Edit／右键。记录命中种类、实际焦点类型、解析目标、CanExecute、Handled、提交计数和恢复结果，不采集音乐内容。 | 能区分未激活、路由被消费、目标误判、事务失败。若静默环境无法复现真实焦点，保留用户复验项，不能用直接调用 Paste 替代。 |
| T-MI-13b 区域状态 | 接入工作区切换、有效键盘导航、左／右键显式命中。仅悬停、滚轮、重绘、播放、编译或选区刷新不改区域。工具栏、浮动工具按所属区域处理；菜单和对话框不作为新的音乐目标。 | 嵌套控件按最近有效所属区域处理一次，含空背景、Run、模板子元素与虚拟化行。点击不阻断双击、拖动阈值、右键拖动或框选。 |
| T-MI-13c 统一路由 | 区域解析 → 既有命令上下文 → 能力与执行。键盘与 Edit 同源；局部菜单、Paste Here 和显式分区使用命中及原落点。接 Ctrl+C/X/V、Delete、Properties、批量命令、A、D/S/E 和已有导航，不把项目级命令变成面板专属。 | 菜单呈现与执行目标相符。异步读槽前冻结来源、目标、代、修订和选区，完成后复核，切 Tab／改 Lane／换项目／换槽后不误贴。旧路径不能重复执行或绕过禁用。 |
| T-MI-13d 恢复与导航 | 接 [Lane](../../../src/midora-desktop/Midora.Desktop/MainWindow.LaneTabs.cs)、[对象列表](../../../src/midora-desktop/Midora.Desktop/MainWindow.TimelineObjectList.cs)、[选择工具](../../../src/midora-desktop/Midora.Desktop/MainWindow.SelectionActions.cs) 和 [Conductor](../../../src/midora-desktop/Midora.Desktop/MainWindow.Conductor.cs)。按 §20.2.5 处理提交、取消、Locate、添加 Lane、面板折叠、所有者删除、任务结束及换页；F6 细节见 [10.c](../04-Decisions-and-Preparation.md#d-mi10-c)。 | 合法来源优先，同页失效退回可见父区。延迟回调不得覆盖用户后一次点击或抢回另一窗口的焦点。保留输入法、Tab、Alt 和原有文本撤销。 |
| T-MI-13e 视觉与性能 | 按 §9 D-MI10.d 方案 B 在实际命令区域内绘制四角短线，不参与命中或布局。区分选中、Hover、控件焦点虚线、错误、粘贴落点与区域标记。窗口失活时弱化，文本／模态占用时不暗示背景可写。 | 同一窗口至多一个活动区域。旧／新两块局部更新，不创建逐行或逐音符装饰，不使卷帘、Velocity、事件瓦片和 Arrangement 概览重算。高 DPI、分隔条、滚动条处标记完整。 |
| T-MI-13f 回归交付 | 汇总静默结果、未测实窗项和 3 组短步骤。普通入口与候选共用的 UI 分开回归，音乐命令仍遵守各自后端。 | 下列自动门有证据，人工 01～03 独立记录；不得仅凭旧 C3-01 的右键成功关闭此问题。 |

## 5. 自动验证（实施时）

1. 基于 [TimelineCommandTargetTests](../../../src/midora-desktop/Midora.Desktop.Tests/TimelineCommandTargetTests.cs)、[候选集成](../../../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateIntegrationTests.cs) 和 [事务路由](../../../src/midora-desktop/Midora.Desktop.Tests/ClipboardSelectionRoutingTests.C3.cs) 做表驱动测试：输入区域 × 旧选择 × 键盘／Edit／局部命令，分别断言解析结果、允许性、执行次数、插入顺序、Undo 和无关区域不变。
2. 离屏验证边框位置、同窗互斥、两窗隔离、隐藏或销毁控件回收、菜单取消、任务竞争、文本优先、空列表、只读和错误路径。连续切换大选区时比较选择枚举、布局、重绘和瓦片请求次数；仅切区域不遍历选区。
3. WPF 默认静默，显式传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。不显示窗口或弹层、不抢焦点、不动系统剪贴板。真实焦点、输入法及观感交由用户验收，不能把离屏测试记为实窗通过。

<a id="uat-c3g"></a>

## 6. UAT-C3g｜一轮三项，2026-12-17 用户确认全部通过

复用 [A-480、B-480 与复位说明](06e-Complex-Clipboard-and-TPQN-C3.md#c3f-uat)。无需播放。

- [x] **UAT-C3g-01｜原问题。** A 复制 Orbit；B 先选轨头，再点击事件乐器栏空白，确认只有该栏亮。Ctrl+V 新增一件、不增轨；Undo。对照 Edit 与右键空白。再在空列表和非末行复测追加／插入位置；选中非末行后点标题空处仍插在该行后，点列表空处则追加；没有旧轨道被改动。
- [x] **UAT-C3g-02｜看得到作用区。** 在 MIDI Segment 的音符、Velocity、CC、Inst. 与对象列表间点击，观察边框，移动鼠标不改变它。分别按 A 核对独立 Snap，旧音符选择不让 CC 区误删；切回仍可继续编辑。在逻辑参数 Lane 和 SubVoice 各确认一次。
- [x] **UAT-C3g-03｜恢复与防误操作。** 从事件点打开属性，在文本框粘贴／撤销只改文本；取消或确认后可继续使用事件快捷键。切 Tab 再返回、收起 Lane、打开 All Tracks、切换窗口，确认 F6／Shift+F6 不切换区域，核对高亮和命令一致，无后台误贴、焦点抢回或项目脏标记。

## 7. 实施记录与证据（2026-12-17）

- [区域归属与轮廓](../../../src/midora-desktop/Midora.Desktop/MainWindow.CommandRegions.cs)：显式点击与有效的键盘焦点改变区域。轨头／内容共用一块画布，四角标记只落在当前作用区内。按窗口保留一个不参与命中、布局和选区计算的装饰层；工作区回忆区域种类，不引用旧行。未失效的延迟恢复也只可聚焦当前活动窗口。
- [命令路由](../../../src/midora-desktop/Midora.Desktop/MainWindow.RegionCommands.cs) 与 [候选音乐槽](../../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs)：区域和选区分开判断，文本优先，键盘与 Edit 共用目标，局部菜单仍可显式指定分区和落点。异步命令复核区域、工作区与既有事务条件；旧菜单不可在切走再切回后重新生效。只切换高亮不做选区分类；缺分类时由实际命令或菜单按需后台读取。
- 普通入口：[离屏区域测试](../../../src/midora-desktop/Midora.Desktop.Tests/CommandRegionIntegrationTests.cs) 检查标题、列表空白、旧轨头、单一轮廓及切页释放、七类结构列表和无历史／脏标记。[三种卷帘](../../../src/midora-desktop/Midora.Desktop.Tests/A3GestureIntegrationTests.cs) 检查同一组选中 ID 在 Events 拒绝异类命令、Velocity 和卷帘仍可操作，保留原有显式分区菜单。未以真实系统剪贴板执行普通复制。
- 隔离候选：[事务集成](../../../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateIntegrationTests.cs) 在测试槽中经过轨头 → 乐器栏空白，检查 Edit 的 Paste 可用、空列表选择下 Copy 禁用、旧菜单提交数为零，调用与 Ctrl+V 相同的入口实际追加一件，轨数及原选轨不变，Undo 恢复。这里没有注入按键。上述用例复用已有 STA 测试宿主，不另计测试总数。
- 工程门：`dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`：583 通过、0 失败、4 跳过，共 587 项。跳过实窗弹层及焦点、两项 A1 实窗 Lane、All Tracks 原生装卸。另执行 `dotnet build eng/C2Candidate/C2Candidate.csproj -c Release`：0 警告、0 错误。
- 未覆盖：真实系统鼠标／键盘消息、输入法、双窗口原生激活、不同 DPI 的视觉效果由 §6 签收。未做大工程连续切换的瓦片请求计数或实窗帧耗时测量。

## 8. 签收后的局部修订

- 原三项均已签收。新增检查：三种宿主点击 Lane 标签后的空白，焦点进入当前 Lane，不换 Tab、不改选区，不截获按钮、标签拖动和输入框；左端固定 `Add Lane`、`Lane Directory`（MoreHorizontalRegular）。本次明确要求取代 §18.2.5 原定的右侧位置。
- MIDI Segment 和 SubVoice 的 Inst. 工具按 §20.4.12、INV-098 对齐普通事件工具的外框、名称栏、图标、禁用和悬停状态；不改变命令、选择、出现条件或 Pin/Follow。改动只属于窗口交互，不写入项目、历史或视图数据。
- 此次修订的 49 项静默定向测试全部通过，覆盖三宿主的离屏命中、控件交互边界、Inst. 工具模板及小高度滚动。C2Candidate Release 构建 0 警告、0 错误。自动化未运行实窗验证。
- 2026-12-17，用户确认上述 Lane 焦点、按钮布局和 Inst. 浮动工具样式修订通过人工复验。原答：“验收通过，先提交、推送。”
- 关于单笔自动选择和批量拖动时的工具遮挡，另见 [D-UI04.b](04-Gestures-and-Selection-Tools.md#selection-toolbar-occlusion)。本轮未修改显示策略。

**交接：** 本轮不变更可复制对象和 TPQN 策略。C3h 新增的菜单资格与风险提示也必须走此目标解析和恢复路径。C4 再验证长会话及多进程组合。

## 9. 2026-12-17｜区域焦点的视觉反馈

- **已验收（2026-12-17）：** 当时保留的区域红框已由下方方案 B 取代。编辑列表及行、可聚焦的浏览器外框、对象／Conductor 列表、Inst. 和 Lane 标签等不再额外绘制 WPF 键盘焦点虚线；没有全局禁用主题焦点样式。普通按钮、文本框、弹窗及下拉选项继续保留各自提示。不改焦点归属、快捷键或选择。
- **D-MI10.d（方案 A 试行记录，已由 B 取代）** 切换钢琴卷帘、Velocity、事件区或列表时，怎样看出键盘命令将作用在哪里，又不让整圈红框像报错？建议沿活动区顶部现有分隔线绘制一段横向强调线，左端约 24 DIP 使用主题红，向右渐隐到约 64 DIP，厚 2 设备像素。与内容区左边缘对齐；Arrangement 轨头和内容分开定位；列表跟随自身边缘；窗口失焦时弱化，输入控件／模态占用时隐藏。复用单个装饰层，不改变尺寸或重新生成内容瓦片。若横跨多区域时需要精确看清作用范围，可改为四角短线，不使用整圈描边。
- **用户原答（2026-12-17）：** “Deselect All 采用 Ctrl+Shift+A，焦点高亮先按方案 A 实施，我看看效果。”
- **试行边界：** 仅替换现有命令区域装饰层的绘制。沿用焦点判定和命令路由，窄区域在本区内裁剪，不改变布局、命中、选择、历史、项目或诊断。非命令区的键盘导航提示保持原样。
- **复验：** 在不同缩放下切换 Arrangement 轨头／内容、钢琴卷帘／Lane、对象列表，确认只出现一个左端实色、向右渐隐的顶边短线；检查失焦、输入和模态状态。
- **静默验证（2026-12-17）：** 离屏核对两区起点、24～64 DIP 渐变位置和窄区裁剪，100%／125%／150%／200% 下换算厚度均为 2 设备像素。Desktop.Tests 583 通过、4 个真实桌面测试跳过；未打开真实窗口。方案 A 不再单独验收。

### D-MI10.d｜方案 B：四角短线（2026-12-17，已验收并正式采用）

- **用户原答：** “焦点高亮试试B方案”
- **正式规则：** 将同一活动区域的顶部渐隐线替换为四个朝内的主题红直角标记。每臂最长 12 DIP，线宽 2 设备像素；狭窄区域缩短臂长，边缘中间留空。区域不足以绘制时不画，不越界。仍只用一个不参与命中的装饰层，保留轨头与内容区分界、窗口失焦弱化及输入／模态隐藏。无快捷键、选择、焦点切换、布局、瓦片、项目数据、历史或诊断变更。
- **复验：** 比较 Arrangement 轨头与内容、钢琴卷帘与 Lane、对象列表及事件乐器栏切换时，四角是否能标明当前目标，又不遮挡编辑。
- **静默验证：** Desktop.Tests 离屏主题集成测试通过，检查 100%／125%／150%／200% DPI、轨头与内容区的四角位置、线宽、窄区缩短、极小区不画；C2Candidate Release 构建 0 警告、0 错误。未启动实窗。
- **人工验收（2026-12-17）：** 用户原答：“B方案验收通过，就用这个。记录、提交、推送。” 方案 B 为命令区域唯一的焦点高亮样式，不再绘制整圈红框或方案 A 的顶部渐隐线。
