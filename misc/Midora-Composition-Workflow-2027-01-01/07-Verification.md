# CW · 工程验证与人工验收草案

[实施次序](README.md#order) · [追溯表](README.md#coverage) · [作者决策](06-Decisions.md#start) · [仓库验证入口](../verification.md)

**状态：尚未实施、未执行、未送验。** 本文给出准备方法，不是测试结果。用户选定方案后，提交候选前要把“按决定”的位置填写成可核对的具体期望，保留编号、删减理由和历次失败记录。当前计划为 CW1～CW7 共 25 项（含补充 03.e）；[CW8、CW9 已取消](06-Decisions.md#cw-cancelled)，不计入验收。

## 共用要求

- **工程侧先做。** 缺陷保留修前失败或无法复现的记录；在相同构建配置与输入下复测。交付写版本/环境、命令、样本规模、耗时、分配/峰值、通过/失败/跳过和实际未测边界。优先 [静默分组](../../eng/Testing/README.md)，复用[正确性](../../eng/Testing/EditCorrectness.md)、[批量](../../eng/Testing/BulkEditPerformance.md)、[编辑后](../../eng/Testing/PostEditPerformance.md)、[概览](../../eng/Testing/SegmentPreviewPerformance.md)及[音频](../../eng/Testing/PlaybackBaseline.md)的适用部分；新断言回到对应包。已有门槛不能降低。没有历史阈值的先记录对照与多轮分布，不虚构达标结论。
- **大规模操作。** 稀疏、密集、冷/热、重叠、编辑后、取消、错误、切换修订和重做逐案取证。按 [INV-095/096](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)：分页 4,096，至多每 256 条检查取消，工作区和驻留暂存各 64 MiB，自有磁盘暂存 16 GiB，候选/结果各守 1 亿条上限。按包做进程树保护，不用系统失去响应作停止线。
- **人工只看可感知差异。** 实施者交付可复用的小工程、起始状态、具体步骤和预期；只向用户列本批用例，建议一次交一批，小改只复验相关字母。实窗、外部样本、实时音频与发布不是本计划授予的权限。反馈与复验追加在本批下方，不覆盖首轮结果。人工检查不能替代工程断言。
- **交付记录。** 每批补实际改动、非目标、SRS 同步结论/条款/ADR、工程证据与遗漏，再记 UAT 编号、首次反馈、复验结果和唯一后续入口。未执行不得标通过。

<a id="uat-cw-01"></a>

## UAT-CW-01 · 输入、选择与导出小修

**准备：** 一份含普通 MIDI 段、逻辑段和 SubVoice 的小工程，外加一次打开音色选择器。

**工程侧：** [编辑正确性](../../eng/Testing/EditCorrectness.md) 检查 ID、选区来源与下一条命令，比较立即/重选菜单。伪造试听启动、松键、结束、失败乱序；离屏检查禁用与最小宽度，不以构造窗口代替验证生命周期。

| 编号 | 对应任务 | 人工操作 | 应看到 |
|---|---|---|---|
| UAT-CW-01.a | [CW-12](01-Editing-and-Feedback.md#cw-12) | 在三种卷帘分别画一个音，松开就右键，然后重选同音再右键。 | 两次可用命令和属性对象一致；取消菜单后快捷键可用。 |
| UAT-CW-01.b | [CW-13](01-Editing-and-Feedback.md#cw-13)、[CW-16](01-Editing-and-Feedback.md#cw-16) | 选其它 Lane 的点再画 CC 或参数，在新旧点上各过一次；只留事件选择画 Vel.，再加选一个音符重画。 | 绘制后只选本笔约定的结果。没有选音符时经过的柱都改变；混选时仅改已选音符。Undo 一次还原本笔。 |
| UAT-CW-01.c | [CW-23](01-Editing-and-Feedback.md#cw-23)、[CW-24](01-Editing-and-Feedback.md#cw-24) | 在 MIDI 的 Inst. 标尺单击、Ctrl 单击，按约定点内容空白；切 Vel.、Inst. 的 Select；在 SubVoice 对照普通标尺。 | MIDI 播放线与蓝线各走各的，模板普通点击按 Q-CW02.b，Ctrl 只移模板蓝线。无额外时间范围，Select 经过点和柱仍是十字。 |
| UAT-CW-01.d | [CW-25](01-Editing-and-Feedback.md#cw-25)、[CW-26](01-Editing-and-Feedback.md#cw-26) | 按住试听键再松开；连续切两个预设，等后一次试听结束；观察主播放状态过渡。 | 按住提示不提前灭，换音色提示跟着最新试听结束；Preparing、Stopping 橙色，Buffering 仍黄。 |
| UAT-CW-01.e | [CW-28](01-Editing-and-Feedback.md#cw-28)、[CW-29](01-Editing-and-Feedback.md#cw-29) | 在 MIDI Export 选择几轨，再关、开勾选限制；把两个导出窗缩到允许的最小宽度。 | 关闭时轨道禁用、文字变淡，重开保留草稿；两个 Browse… 都读得全。无需实际写出文件。 |

**记录：** 未送验。

<a id="uat-cw-02"></a>

## UAT-CW-02 · 参数和 CC 查找

**准备：** 复用 CW1 工程，允许额外关闭重开一次程序。

**工程侧：** 对所有控制器逐项比较候选白名单、格式和搜索结果。覆盖连续加入 11 个、重复、取消、失效编号、旧设置、双实例次序与保存失败；验证筛选并集/交集、恢复焦点和无音频重载。

| 编号 | 对应任务 | 人工操作 | 应看到 |
|---|---|---|---|
| UAT-CW-02.a | [CW-19](01-Editing-and-Feedback.md#cw-19) | 创建参数，改合法范围，点一次复制，再手改显示范围；试一次错误输入。 | 成对带入、可再手改，非法时不只改一半；不改初值。 |
| UAT-CW-02.b | [CW-10](01-Editing-and-Feedback.md#cw-10) | 分别用 exp、11 找到 Expression，确认；重复选择、取消其它项、重开应用，缩窄窗口。 | 最近按所选口径去重、跨重启、换行不挡确定；受限入口不出现违规 CC。 |
| UAT-CW-02.c | [CW-27](01-Editing-and-Feedback.md#cw-27) | Filter List 已有 1 和 5..10，再搜 CC11 加入，清筛选。 | 原条件仍在，加入后命中并集；不改图形选区、最近历史或 Lane 数。 |

**记录：** 未送验。

<a id="uat-cw-03"></a>

## UAT-CW-03 · 时间轴与手势

**准备：** 含同 Tick Marker、两个有间隙的 Segment、音符、数值点和已有选择的工程。补充 03.e 用已有时间范围、左右可滚动的时间轴和启用 Loop、Pre-Roll 的长模板。

**工程侧：** 参数化验证时间轴换算、冻结修饰键、拖中滚轮重投影与鼠标捕获；失捕/切窗/右键双击/长 Tick；离屏测浮窗实际矩形、提示和主题，校验指示层移动不触发音乐层重建。

| 编号 | 对应任务 | 人工操作 | 应看到 |
|---|---|---|---|
| UAT-CW-03.a | [CW-04](02-Timeline-and-Playback.md#cw-04)、[CW-05](02-Timeline-and-Playback.md#cw-05)、[CW-07](02-Timeline-and-Playback.md#cw-07) | 悬停长 Marker；跨标尺、内容、侧栏，切换 Select 和 Draw，开关 Snap。 | 即时读全，鼠标操作仍穿过标签；标尺仅 X，灰线只在 Select。段条与卷帘时基不同。 |
| UAT-CW-03.b | [CW-01](02-Timeline-and-Playback.md#cw-01)、[CW-06](02-Timeline-and-Playback.md#cw-06) | 在段条移动和两端裁剪途中滚轮、Ctrl+滚轮，不再移动鼠标就松开；在音符边界和单事件上再拖，多选对照。 | 新镜头下落点和提示一致，未误复制。单项有终值，多项仍只报原提示；右端保留下一段限制。 |
| UAT-CW-03.c | [CW-08](02-Timeline-and-Playback.md#cw-08)、[CW-09](02-Timeline-and-Playback.md#cw-09) | 按键、点击开关、再按同键松开；从 Draw 按 S 后立即在原空位点击。 | 动作与提示一致，无卡键；有空间时浮动工具避开鼠标，Pin 和手动位置未被重置。 |
| UAT-CW-03.d | [CW-20](02-Timeline-and-Playback.md#cw-20) | 在有蓝线的各区试 Here、At… 与取消。 | 只改目标蓝线；不误跳播放，不改其它轴。All Tracks 无新增编辑命令。 |
| UAT-CW-03.e | [CW-01 手柄补充](02-Timeline-and-Playback.md#cw-01-handles) | 拖 SubVoice 的 Loop End，按住左键滚轮，再用 Ctrl+滚轮缩放，停住鼠标直接松手。换本段尾部、时间范围端点各试一次，其中一次按 Esc 取消。 | 普通滚轮按 [Q-CW42](06-Decisions.md#q-cw42)；缩放锚在鼠标下，手柄不丢、不串，松手值与最后预览一致，取消不改原值，蓝线和播放线不误跳。 |

<a id="uat-cw-03-e"></a>

**03.e 工程补测（不要求用户逐个重复）：**

- [时间范围](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineA3GestureTests.TimeRange.cs)：Arrangement、MIDI / 逻辑 Segment、Conductor Meta 左右端；1 Tick、边缘裁剪、同 X 与本段尾部重合、循环中先预览后提交。保留外部改起点或跨度会取消的旧断言，新增同一手势自己滚动时不断开的对照。
- [模板四柄](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineA4bTests.cs)与[两种段尾](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineA3GestureTests.SegmentStrip.cs)：近邻手柄错位、缩放往返、模板下界、Loop 先后、Pre-Roll 饱和、裁剪偏移、段条显隐和下一段上限。检查同轴 Lane 跟随、独立视口不串动。
- 各组分别测无修饰键、Shift、Ctrl 按下与松开、滚动后无 MouseMove 直接松手、连续缩放再拖、边缘自动滚动、Snap 开关、超大 Tick、失捕和修订过期；单次有效提交或零提交。非手柄区域的点击、框选、普通滚轮和底部概览拖边单独回归。

**记录：** 未送验。

<a id="uat-cw-04"></a>

## UAT-CW-04 · 跟随、导航和缩放

**准备：** 有变拍、提前 End、可循环段、不同力度极短音和长音的项目。

**工程侧：** 先固定缩放轨迹做修前对照，再在相同环境核对空白帧、错层帧、首次可见时间、帧间隔 p95/p99、排队和内存。用设备像素断言比较稀疏/密集、DPI、平移和缩放；Follow 覆盖下一帧和视口边界。复用[编辑后性能](../../eng/Testing/PostEditPerformance.md)；离线结果不能代替实际画面。

| 编号 | 对应任务 | 人工操作 | 应看到 |
|---|---|---|---|
| UAT-CW-04.a | [CW-30](02-Timeline-and-Playback.md#cw-30) | 开 Follow 播放，手动平移和缩放到播放线在最右侧但仍可见，再让它出界。 | 可见时不回弹，出界按确认规则恢复；停止、切 Tab 后不残留手调状态。 |
| UAT-CW-04.b | [CW-31](02-Timeline-and-Playback.md#cw-31) | 分别在小节中段、变拍处、循环开关两态点前后小节及首尾；停止与播放各检查一轮。 | 定位按约定，不改蓝线或音乐，不越过当前可跳转终点。 |
| UAT-CW-04.c | [CW-14](02-Timeline-and-Playback.md#cw-14)、[CW-18](02-Timeline-and-Playback.md#cw-18) | 三种卷帘快速缩放，选中、取消并编辑后再缩放；开关 Vel 亮度看低力度短音。 | 同一音符不闪空、不回旧选区；填充随力度变，轮廓与极短线不变，邻音不粘连。 |

**记录：** 未送验。

<a id="uat-cw-05"></a>

## UAT-CW-05 · Tempo 批量与原位 Conductor

**准备：** 同一个含 0 点、多个速度点、拍号、调号、同 Tick Marker、End 和多轨的工程，先独立页后展开页。

**工程侧：** 复用 [Conductor 命令用例](../../src/midora-core/Midora.Application.Tests/ConductorBatchEditCommandsTests.cs) 与[大表性能](../../src/midora-core/Midora.Application.Tests/ConductorEditPerformanceTests.cs)。同点序、非法值、0 点、混选、临界舍入、百万点、取消、Undo/Redo；对比两个宿主源数据、全编/增编、时间换算、正式导出并读回。展开后叠测轨道拖放、滚动条和焦点路由。

| 编号 | 对应任务 | 人工操作 | 应看到 |
|---|---|---|---|
| UAT-CW-05.a | [CW-02](03-Conductor-and-Arrangement.md#cw-02) | 独立页选一段 Tempo 变速和量化，试初始点、重叠、取消和 Undo；若纳入生成，再跑一次小型公式。 | 按批准清单启用，BPM 不随显示范围被夹紧，初始点不消失，没有半次编辑。 |
| UAT-CW-05.b | [CW-03](03-Conductor-and-Arrangement.md#cw-03) | 从 Split 展开并进入 Conductor，折叠左表，调整高度，滚到后面轨道。 | 切入 Draw、Split 禁用，列表和时间图对齐；展开区不意外建段，普通轨道命中正常。 |
| UAT-CW-05.c | [CW-02](03-Conductor-and-Arrangement.md#cw-02)、[CW-03](03-Conductor-and-Arrangement.md#cw-03) | 原位编辑 Tempo 与 Marker；对比独立页，交替使用 A、Ctrl+Z、属性、拖选、复制。 | 同一批音乐立即一致，选择/视角按决定；命令不误作用于其它区域、时间范围或整段。 |

**记录：** 未送验。

<a id="uat-cw-06"></a>

## UAT-CW-06 · 乐器目录与选择器

**准备：** 旧项目加一批同名、未绑定和已引用乐器，至少两层目录；复用另一个小工程测试粘贴。

**工程侧：** 树结构不变量、循环、重复引用、过深/过大、损坏隔离按所定归属；旧文件→保存副本→重开、版本拒绝、Undo、跨工程身份重映射。大树测查询取消、可视行数量与键盘导航，不以改名推断身份。

| 编号 | 对应任务 | 人工操作 | 应看到 |
|---|---|---|---|
| UAT-CW-06.a | [CW-21](04-Instruments-and-Monitoring.md#cw-21) | 旧文件打开，建鼓组及子目录，跨层拖动，删非空目录、保存再重开。 | 顺序和保存提示符合选择；原轨不重排、引用不丢，不误删乐器。 |
| UAT-CW-06.b | [CW-22](04-Instruments-and-Monitoring.md#cw-22) | 侧栏与新建、换绑、单/多轨属性和整组入口分别搜同名乐器及目录，确认一次、取消一次。 | 路径能区分，搜索不即刻换绑；原混合值、解绑与受影响轨道预览保持。 |
| UAT-CW-06.c | [CW-21](04-Instruments-and-Monitoring.md#cw-21)、[CW-22](04-Instruments-and-Monitoring.md#cw-22) | 复制定义及含定义的整轨到另一工程，回到源工程核对。 | 按约定落位，无同名误合并；复制本身不改源项目。 |

**记录：** 未送验。

<a id="uat-cw-07"></a>

## UAT-CW-07 · 按组设置轨道监听

**准备：** 旧 M/S 混合工程、共享逻辑组、非相邻 Fixed 成员、共享 MIDI 的控制轨与音符轨。

**工程侧：** 枚举旧轨/组 M/S 真值表、新旧存取与期望可听集合，测成员变化、孤组、坏视图区和失败回滚。[GP6](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md) 按源比较非音符控制、队列、兄弟音、切换次数和冷热缓存；同输入对照编译、MIDI 和音频文件输出。

| 编号 | 对应任务 | 人工操作 | 应看到 |
|---|---|---|---|
| UAT-CW-07.a | [CW-11](04-Instruments-and-Monitoring.md#cw-11) | 按决策中的 A/B/C 例子打开旧文件，检查提示、按钮和可听轨，保存副本再打开。 | 与选定迁移方案一致，不在打开时覆写原件。 |
| UAT-CW-07.b | [CW-11](04-Instruments-and-Monitoring.md#cw-11) | 从半选组切换 M/S；拆分、并入、Undo，再在另一栏看并重置。 | 只改目标成员与对应位，无幽灵组开关、跨选区误写或 Undo 覆盖后来修改。 |
| UAT-CW-07.c | [CW-11](04-Instruments-and-Monitoring.md#cw-11) | 共享通道一轨只发 CC、一轨发音，播放中切组再切单轨。 | 控制未丢、未被关掉的音不断、不误重触、停播正常。 |

**记录：** 未送验。

## 取消记录

依据[用户原答](06-Decisions.md#cw-cancelled)，下列编号仅保留用于追溯，不执行、不送验，不计为通过或待补测。

<a id="uat-cw-08"></a>

- **UAT-CW-08.a～c 已取消** · [CW-15](05-SoundFont-Mappings.md#cw-15)：多条映射设置、优先级及错误处理、各音频消费者对照。

<a id="uat-cw-09"></a>

- **UAT-CW-09.a～b 已取消** · [CW-17](03-Conductor-and-Arrangement.md#cw-17)：Arrangement 跨段内容框的选择与批量操作。原 [UAT-CW-05](#uat-cw-05) 的 Conductor 验收不变。
