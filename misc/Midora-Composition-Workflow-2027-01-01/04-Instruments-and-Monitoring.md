# CW6～7 · 项目事件乐器与共享轨监听

[总表](README.md) · [目录原答 20～24](06b-Decision-Record.md#q-cw20) · [目录补充 48～55](06b-Decision-Record.md#q-cw48) · [组监听原答 25～27](06b-Decision-Record.md#q-cw25)

**先分清对象。** Event Instrument 是工程内可复用的定义；Usage 是逻辑轨道引用定义时的执行归属，可能被多轨共享；Root 是纯 MIDI 轨道的通道归属。文件夹只整理定义，不建轨道组、不重新绑定。下文的监听命令只操作实际轨道，不通过文件夹批量静音。音色库仍是[程序级资源](../Midora-SRS-Initial-Release-v0.1/06-SoundFont-and-Sound-Resources.md)，不属于这里的目录管理或组监听。

## CW6a · 目录是项目结构，树序是唯一顺序

### CW-21

**第 36 行 · 嵌套文件夹。** [§7.1、§7.13](../Midora-SRS-Initial-Release-v0.1/07-Event-Instrument-Library-and-Definition.md) 与 [§18.8](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 明确不提供 Folder；[§16.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) 指定 `project.json` 是 Definition order 的权威。[主窗口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 拖放命中由扁平序号和列表容器求插入点。不能只给列表套一层树，尤其不能用过滤后的第 3 行去修改原索引第 3 个乐器。

**已定的组织操作。**

1. [20 A](06b-Decision-Record.md#q-cw20)：新增、重命名、移动和删除目录算项目编辑，支持撤销重做、标记已修改并有保存提醒。仅搜索、临时高亮或展开文件夹不是音乐编辑。旧文件依原顺序放根层，不猜历史目录。
2. [21 A](06b-Decision-Record.md#q-cw21)：从根层按兄弟顺序展开，遇目录先列其内容再到下一个兄弟。折叠、搜索不改变编号。例：最前的 Drums 下有 Kick、Snare，接着根层 Piano；平面顺序就是 Kick、Snare、Piano，不再并行维护另一份可编辑的顺序。
3. [22 A](06b-Decision-Record.md#q-cw22)：删除非空目录先说明直接上提数量和影响，确认后在原位置用直接子项替换容器，层内相对次序和更深子树不变。不删定义，不解除绑定；整次一个 Undo。涉及改名时，把下述预览合进同一次确认。

### 名称、移动与存储：目录负责归属，名字不承担路径解析

**[48 A](06b-Decision-Record.md#q-cw48)：每一层共用一份名字表。** 根层也一样。去首尾空白、忽略大小写，文件夹和定义一起查重。`Style1/Kick` 与 `Style2/Kick` 可以并存，但 Style1 内不能再建 ` kick ` 文件夹。新建时使用目标层空闲的默认名；手填或重命名撞名仍提示修改。改名排除自己，不能把给目录改名当成重命名所有子定义。

[§3.7.2](../Midora-SRS-Initial-Release-v0.1/03-Project-Model-and-Application-Lifecycle.md) 与 [§7.2.3～4、§7.4～6](../Midora-SRS-Initial-Release-v0.1/07-Event-Instrument-Library-and-Definition.md) 当前要求全工程唯一。[定义库](../../src/midora-core/Midora.Domain/EventInstrumentLibrary.cs) 的创建、重命名、复制和默认命名、[创建命令](../../src/midora-core/Midora.Application/ProjectCreationEditCommands.cs)、粘贴、保存重开及 [SemanticValidator](../../src/midora-core/Midora.Compiler/SemanticValidator.cs) 的 MIDORA1202 都要改看同一层。特别要测两件同名乐器同时参与全编、增编、选轨导出，含只选其中一件；不能只改对话框或直接移除唯一性校验。身份、定义内部参数／函数的命名范围、逻辑轨默认取乐器本名及可重名的规则不变。

**[49 A](06b-Decision-Record.md#q-cw49)：名称框只改本名。** 输入或读取 `Style1/Kick` 不自动建目录。根层一件带斜杠的乐器显示为 `"Style1/Kick"`，而目录 Style1 下的 Kick 是 `Style1/Kick`。路径按分量展示，含斜杠的分量单独加引号；测试原名也带引号的情况，保证可区分，不解析展示文本来定位、粘贴或写盘。[短文本](../../src/midora-core/Midora.Domain/ProjectTextRules.cs) 的 256 个 Unicode 标量上限逐个本名检查，不拿整条路径当本名，不按系统文件路径解释。

**[51 B](06b-Decision-Record.md#q-cw51)：移动或解散时先看改名结果。** 只给移入层内的冲突项另取名。根层已有 Kick，拖入另一个 Kick 或删除其父目录时，列出原路径和拟落地路径（如 `Kick 2`）；保留目标层原有 Kick。文件夹重名也改名，不合并子树。确认后才整笔改变位置、名称和显示；取消、目标过期、非法移动或验证失败全部不变。撤销恢复名称、父级、原序和绑定，重做使用原先确认的结果。

- 拟先扣除腾空的位置与已移走的项，保留原地项和本批无需改名的本名，再按冻结的树序从数字 2 向上找空号。例如上提 Kick、Kick 2，外面已有 Kick，预览为 Kick 3、Kick 2，不连带改第二项。自动名称要为后缀预留 Unicode 标量空间，按最终完整本名预览并再次查重，不截断用户手填的原名。**这是对 51 B 的预览实现建议，粘贴副本走 52 A。**
- [Move Up/Down](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 现为平面索引加减一。按 21 A 将原相邻排序映射到树内：上移／下移按当前层兄弟项处理，目录连同后代一起排序；不因跨过折叠目录而隐式改父级。拒绝把目录拖进自身或后代。同层排序不触发对自身的改名。

**建议的数据组织，非已定格式。** 可以平铺存，但不能只存拼接名称（答 22 追加问）。保留定义本体；在项目索引中用平铺记录表示目录及其父级、同层位置，定义条目按稳定 ID 引用本体，参与同一套排序。目录有自己的身份和名称，允许空目录。遍历顺序派生平面索引，路径按需生成，改上级不重写子定义。不能保存两套相互矛盾的排名或为同一乐器再造一个可编辑的名称。检查无效父级、循环、重复位置、遗漏或重复定义、过深过大的树（深度和总量预算在格式设计时核定）；保持已有损坏占位和不可恢复结构错误的区别，正常定义仍以对象内名称为准，快照只供索引、诊断和损坏占位，不能按名称修补绑定。目录不参与发声或分配，移动不应创建 Usage、重排 Track、改变控制输出或 MIDI 事件次序。

**版本边界。** 目录是当前 Format 4 无法无损表达的项目源。依 [§16.5、§16.19、§16.24、§16.31.4](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) 和 §21.7，开工先记 ADR，使用递增的项目格式，不改写已冻结的旧版契约。保留 1～4 读取，旧数据迁到根层，不按斜杠拆名；打开不回写，原路径升级保存仍须确认和旧版副本，另存、失败保护照旧。旧软件须识别不支持，不得读了再丢目录。项目源、CW5 的布局版本、剪贴包能力各自校验，不以任何一项代替另一项。

**[55 A](06b-Decision-Record.md#q-cw55) 新建位置。** 左栏“+”在选中目录内新建，选中定义则建在它的同层；文件夹右键明确在该目录内新建。无目标、Project 菜单、全局快捷入口、新建逻辑轨时附带新建定义都在根层，不看后台左栏选择。均追加到**目标层末尾**，打开刚创建的定义。与 Paste 的插入位置和 Duplicate 分开。

[左栏“+”、快捷入口与 Project 菜单](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 目前共用 `OnNewInstrumentClick`，[新建及随轨创建](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 都以 `EventInstruments[^1]` 取新对象。例：在 Style1 新建 Bass，最后一件仍是根层 Piano。须区分入口并按命令返回的新 ID 打开、定位与绑定，不能取末项、名字或过滤后行号。建轨和建定义同笔提交。被冻结的目标过期须中止，不重新猜测根层或同名目录。

### 粘贴到哪里、带什么、如何处理同名

[24 自定](06b-Decision-Record.md#q-cw24) 的“粘贴整个文件夹树”已由 [53 A](06b-Decision-Record.md#q-cw53) 澄清为**只带这一件和祖先路径**，建议菜单叫“粘贴并保留原路径”。假设源里有 `鼓组/低鼓/Kick`，同层还有 Sub，鼓组里另有 Snare 和空目录。只复制 Kick：

| 入口 | 目标 | 结果 |
|---|---|---|
| 普通 Paste／Ctrl+V | 备用／未指定目录 | `备用/Kick`／根层 `Kick` |
| 右键粘贴并保留原路径 | 备用／根层 | `备用/鼓组/低鼓/Kick`／`鼓组/低鼓/Kick`。都没有 Sub、Snare 或源空目录 |
| 整轨粘贴确需带入新定义 | 不借用目录焦点 | 新定义进根层；原有按身份复用的分支不变 |
| 定义 Duplicate | 原项 | 在原项旁创建副本，不能影响绑定原件的轨道 |

- **目标落点。** [当前键盘／菜单上下文](../../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs) 选中定义时按原列表的下一位插入，[点空白](../../src/midora-desktop/Midora.Desktop/MainWindow.CommandRegions.cs)清除选择。按 24 A 延续当前相对位置：选定义时定位在同层紧随它的空隙，不因下一行属于另一目录而改父级；指定文件夹时落在其内，没有目标时才追加到根层末尾。带路径时从同一目标层向下补链，已有目录不搬位。目标要按父级、邻接项身份及修订定位，不传过滤后的可见序号。
- **路径层：[54 A](06b-Decision-Record.md#q-cw54)。** 沿目标逐级走，已有同名文件夹就用它，缺的才建。已有 `备用/鼓组/军鼓/Snare`，补入低鼓不动军鼓。若 `备用/鼓组` 是乐器，不能当成文件夹，指出冲突路径，整次不做；不另建“鼓组 2”、不自动改贴到根层。只保留本名里的斜杠，不将其拆成路径分量。
- **最后一项：[52 A](06b-Decision-Record.md#q-cw52)。** 目标层未重名就保留本名；和已有乐器、文件夹或同批先落地的名称冲突，依序试 `Kick Copy 1`、`Kick Copy 2` 等，跳过已占用的名字，不为改名另弹窗。含普通粘贴、带路径粘贴及跨工程整轨新增依赖；同一源依赖只映射一次，两个同名不同 ID 不能合并。TPQN 转换、来源核验和损失确认仍有效。检查[粘贴定义](../../src/midora-core/Midora.Application/ProjectMusicStructurePaste.cs) 的 `CreateMusicDefinition`（现无冲突也加 Copy）、[整轨新依赖](../../src/midora-core/Midora.Application/ProjectMusicArrangementPaste.cs) 和[单独复制入口](../../src/midora-core/Midora.Application/ProjectObjectClipboardEventInstrument.cs)，避免不同入口得出不同目标名。
- **快照和失败边界。** [现有结构捕获](../../src/midora-core/Midora.Application/ProjectMusicStructureCapture.cs) 没有目录链。单件 Copy / Cut 在复制时冻结原祖先的有序本名和定义本体，不扩展为目录复制，不捎带 Track／Usage。源关闭、移动或重命名不改变该快照。普通粘贴忽略链；没有路径信息的旧包只能普通粘贴，未支持的新能力须明确拒绝，不能把损坏误当旧包。按 §20.6 校验能力、容量和有效性；Cut 先完整发布再删源，Paste 失败不撤销源 Cut、不清剪贴板。新建的路径和定义同笔提交、同笔撤销，不删复用的目录；Redo 不重读槽、不重新分配名字或改绑。

## CW6b · 选择器与 Arrangement 辅助栏共享投影

### CW-22

**第 37～39 行 · 搜索乐器和文件夹。** 使用共用的可搜索树及当前身份定位，选择器只负责返回定义 ID 或原有特殊选项，原调用者负责起草、确认、损失检查和提交。不要把搜索预览变成即时换绑。入口清单：

| 入口 | 对照位置与保持项 |
|---|---|
| Existing / New Logical Track | [NewLogicalTrackWithInstrumentDialog](../../src/midora-desktop/Midora.Desktop/NewLogicalTrackWithInstrumentDialog.xaml.cs)，保留新建、未绑定等原有分支 |
| Logical Track Properties，包括多轨 | [TrackPropertiesDialog.AddInstrument](../../src/midora-desktop/Midora.Desktop/TrackPropertiesDialog.xaml.cs)，保留不修改、混合值、解除绑定及预览语义，点选不提交 |
| Bind / Change Event Instrument、Shared Group 全组换绑 | [MainWindow](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 中 `OnTreeBindInstrumentClick` 及构造 `SelectionDialogItem` 的单轨和组入口；[轨道头菜单](../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs)，区分只改选中轨和整个原组 |
| Arrangement Event Instruments | 保留定义颜色竖线、轨/Usage 计数、未用定义、双击编辑、复制和拖至轨道空隙；文件夹只导航和管理 |
| 实施前补扫 | 反搜所有 `EventInstruments` 候选集合、快捷入口与等价弹窗。只接受既有定义 ID 的入口接入；MIDI Bank/Program 的 Select Instrument、逻辑参数和 SubVoice 选择不是本功能 |

[23 A](06b-Decision-Record.md#q-cw23)：命中目录可展开整棵子树；只命中乐器则显示它和必要祖先链，不带无关兄弟；多次命中按同一节点去重，清空回到原展开状态和有效身份。按 §20.9.2～4、§20.18.5，搜索隐藏既选对象时保留其身份，不把首个命中当成新选择；操作目标与当前查询不一致时要明确展示。搜索框获得文本焦点时保留文本粘贴，不吞成乐器粘贴。过滤时避免在不完整的兄弟顺序中错误插入；明确选中目标、清筛选后才允许重排。目录搜索要可取消、滚动不为每项建整套控件，旧查询不得覆盖新词。回归中文输入法、键盘上下/回车/Esc、焦点与全局快捷键，关闭窗口不改绑定。

**两处轨道头。** [Arrangement 绘制和命中](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TrackHeaderPainter.cs) 与 [Segment Tracks](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/SegmentTrackHeaders.cs) 共用绘制逻辑。[50 A](06b-Decision-Record.md#q-cw50)：目录下的定义始终显示完整路径，哪怕只有一件 Piano，也写 `Style1/Piano`；根层只显示本名。宽度不足从左省略、保留尾部（如 `…erName/Style1/Kick`），悬停看完整路径。用实际次级标签内宽而非字符数量，缩放、DPI 及拖宽后重新测量，绘制与点击、换绑拖放区域一致。名称和路径变化要同步选择器、已开页及两栏，不改变共享组标识和 MIDI 标签；不改主轨道名。名称框只编辑完整本名，不写入路径、引号标记或省略号。树外的乐器纯文本入口沿用相同路径规则；核对 [Tab 标题](../../src/midora-desktop/Midora.Desktop/LazyWorkspaceViewModel.cs)、[页面恢复](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.WorkspaceNavigation.cs) 与[轨道属性预览](../../src/midora-core/Midora.Application/TrackBatch.cs)；同名项不能因视图缓存、重命名或移动而指向另一件乐器。

**开工衔接：** [§20.5.6.2、§20.6、§20.8.3～8、§20.9.6/8](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§24.2.1、§24.6.2、§24.7.5、§24.8.1、§24.13～15](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、[原架构决定](../project/Midora-Flat-Arrangement-and-Shared-Usage-Architecture-Decisions.md)。项目源和交换包各自先有 ADR、版本和兼容测试；复核 §3.7.2/3.18.1、§7 的不变量和诊断、§16.5/19/24、§18.8、INV-058/059/062/088/092/127～129。§20.8.6 的手动重名拒绝不变；另列 51 B 的确认式改名、52 A 的新副本命名与原地 Duplicate。按 §20.8.8 检查诊断来源显示、搜索和名称预览，任务已冻结的输出名不随后续编辑改变。

## CW7 · 组 M/S 从独立状态改为批量命令

### CW-11

**第 21 行 · 一次直接设置当前成员。** [25～27 已确认](06b-Decision-Record.md#q-cw25)：以后只有每条轨道各自的 Mute/Solo，组仅决定命令作用范围，没有独立或可恢复的组开关。当前 [§13.10.2](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 和 [§24.9](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md) 与这个方向明确相反。旧 [Q-TR20 保存](../Midora-Editing-and-Playback-2026-12-21/07-Remaining-Decisions.md#q-tr20)、[Q-TR23 组变化](../Midora-Editing-and-Playback-2026-12-21/08-Track-Properties-Decisions.md#q-tr23)、[Q-TR26 单成员](../Midora-Editing-and-Playback-2026-12-21/08-Track-Properties-Decisions.md#q-tr26) 必须分别标出保留和替代部分，不能把 GP6 的非音符传递当作本次变更。

### CW7a · 旧文件与真值表

[工作区恢复](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.WorkspaceState.cs) 目前分别存取两套开关；[PlaybackController.RebuildAudibleTracks](../../src/midora-core/Midora.Playback/PlaybackController.cs) 优先看组 Solo。**[26 自定](06b-Decision-Record.md#q-cw26) 不是原题的 A、B 或 C。** 只读回合法的单轨开关；旧组 Mute、Solo 均忽略，不折算、不合并、不再提示这项丢弃。听感有可能改变，这是明确选择。

| 输入示例（A、B 同组，C 独立） | 打开后的单轨设置 | 可发音的轨道（假定都有音符） |
|---|---|---|
| 只有组 Mute | 全部关闭 | A、B、C |
| 只有组 Solo | 全部关闭 | A、B、C |
| 组 Solo，A 自己 Mute，C 自己 Solo | 只留 A Mute、C Solo | 从原来仅 B 改为仅 C |

同一份单轨设置，不论旧组位如何组合，重开后的单轨开关与有效集合都应相同。保留单轨 Mute 的最终否决。没有独立组位后，退组不会恢复被组命令覆盖之前的值；入组也不继承其它成员的值。

**不要只在界面隐藏组开关。** [§16.7.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) 与 [ProjectPresentationCodecV4](../../src/midora-core/Midora.Persistence/ProjectPresentationCodecV4.cs) 的 `ValidateMonitoring` 目前一并验证单轨和组引用。需在恢复单轨之前隔离废弃的组字段，不能让失效组引用连带清空合法单轨状态。对旧单成员组也不再单独告警。文件损坏、无效单轨、未知版本等其它诊断照旧，不能为取消该提示而全局吞错。测旧无监听、单轨/组混合、空工程、无效组及视图回退。新保存不再携带有效组位；兼容写空集合或升级视图版本由设计核对。打开不自动覆写原件，不改变项目音乐格式。

### CW7b · 运行、交互与合验

- **[25 自定](06b-Decision-Record.md#q-cw25)：** 组入口直接列 `Mute These Tracks`、`Unmute These Tracks`、`Solo These Tracks`、`Unsolo These Tracks`。无论全开、全关或混合都不猜切换方向，不提供有勾选态的组开关。只设置指定的那一位，不清另一位。
- **[27 A 及补充](06b-Decision-Record.md#q-cw27)：** 找到命令发出时该 Usage 或 Root 的全部真实成员，包括非连续 Fixed、空轨与未选成员，不含 Conductor。选 B、C 时在 B 的组上下文执行只改 A、B；多选命令只改 B、C；行内只改本行，Reset 全局。等同对组成员执行一次批量命令，不把用户当前选区改成整组。
- 从[主会话](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 的 `SetSharedGroupMonitoringState` 到[组菜单与轨道头](../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs)、[关系变更](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.TrackCommands.cs)、候选集合和 Reset 全链检查。拆组、迁出、并入、整组换地址、复制/删除及音乐撤销重做不复活旧开关，不借 Undo 覆盖后来手动设置。Arrangement 和 Segment 侧栏同步。
- 同一动作冻结一份成员和目标位，计算最终可听集合并一次下发，失败还原，不能循环触发 N 次播放重建。保留 [GP6 监听交接](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md) 的共享控制、精确停音、兄弟轨不断音、恢复和热缓存规则；全静音也不丢有效非音符。旧→新对照听到的来源和控制命令，不只比较按钮颜色。编译、独立导出轨选择、渲染、音乐 Modified 和 Undo 历史不受影响。

**开工衔接：** 上述条款外，交叉核对 [§11.5](../Midora-SRS-Initial-Release-v0.1/11-Logical-Tracks-Segments-and-Arrangement-Semantics.md)、[§23.4、§23.13](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md)、[§20.18.4 监听](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[INV-011/060/091/132](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 与[桌面规则 §7.24](../rules/desktop.md)。新的可听选择和迁移先记 ADR，再同步实际受影响的主管条款及规则引用。独立复验 [UAT-CW-07](07-Verification.md#uat-cw-07)，不并入延期中的 VI-f 性能项目。
