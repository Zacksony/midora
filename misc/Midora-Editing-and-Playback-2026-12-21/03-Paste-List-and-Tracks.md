# 03｜跨类型事件粘贴、对象列表、轨道多选与统一属性

[工作台](README.md) · [事件与列表原答](05-Decisions.md#data) · [轨道原答](05-Decisions.md#tracks) · [第二轮原答](06-Follow-up-Decisions.md) · [第三轮原答](07-Remaining-Decisions.md) · [轨道属性与旧项目原答](08-Track-Properties-Decisions.md)。以下区分已确认规则和实现建议；旧项目的单成员组开关见 [W7b](#saved-monitoring)。事件转换和可筛选列表涉及跨实例与分页；轨道多选与统一 Properties 还会影响路由、共享状态及同刻发声顺序。本页不改变现行规格。

> **2026-12-22 验收记录：** W4、W5 [原清单已验收](12-Batch-III-Implementation.md#uat)。[独立点扩长、同刻决胜及快捷键](12-Batch-III-Implementation.md#follow-up)与[跨 Lane 浮动工具](12-Batch-III-Implementation.md#selection-tools)均复验通过；问卷保留原答。W7 属批次 V，此次不改。

<a id="w4"></a>

## W4　EP-02：把点的形状带到另一条 Lane

### W4a　先约定“粘的是什么”

**现状：** [SRS §20.6.5/8/11](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 不允许独立事件猜目标；[MusicTimelinePolicy.Paste](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelinePolicy.cs) 验证 family、[MusicLane.Matches](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimeline.cs) 验证 shape/编号，Bank 有特定匹配规则。空 Lane 代表保留正式来源目标，不是“使用屏幕上看到的 Lane”。[逻辑参数匹配](../../src/midora-core/Midora.Application/MusicClipboard/MusicParameters.cs) 还要验证定义和类型契约。不能删掉匹配检查来实现转换。

**使用原入口，不增加转换命令。** [Q-PASTE02](05-Decisions.md#q-paste02)、[Q-PASTE08](06-Follow-up-Decisions.md#q-paste08)：Ctrl+V、Paste、Paste Here 粘贴独立事件点，写入当前已建、可写的数值 Lane。在主卷帘或 List 发起时，只借用**本页展开且可见的当前数值 Lane** ，明确展示去向。目标收起、未创建、只读或明确落在不兼容的 Vel. / Inst.，提示先激活可写目标，不去隐藏的来源 Lane，也不自动建 Lane。音符、整 Lane、完整 Inst.、曲线、Segment、整轨等按原命令处理。

**三种宿主双向互通。** [Q-PASTE09 追加](06-Follow-up-Decisions.md#q-paste09) 覆盖下表全部九个方向，含同窗口、两个窗口、同工程不同乐器、另一个工程和不同 TPQN。只投影时间与可表示的数值，不导入源 Definition、Mapping、Usage 或模板；跨实例仍限 C4 已允许的同用户、同一实际程序目录音乐槽。

| 来源 ↓ / 目标 → | MIDI Segment | 逻辑 Segment | SubVoice |
|---|---|---|---|
| MIDI Segment | CC1 → CC11 | CC → 已建数值参数 | CC → 模板 CC |
| 逻辑 Segment | 参数 → 弯音 | 参数 A → 参数 B | 逻辑参数 → 模板 CC |
| SubVoice | 模板弯音 → MIDI 弯音 | 模板 CC → 数值参数 | 乐器 A 的 CC → 乐器 B 的 CC |

表中是合法样例，不表示任意类型都能写。**模板末端按粘贴内容区分，不按点的来源区分：**

- 独立事件点粘入明确可写的 SubVoice 数值 Lane 时，同乐器、跨乐器、跨工程、跨窗口一律按成功写入的最后一个点按需扩长，与原有同源行为一致。例：模板长 192，落点 191 不扩长，落点 192 扩至 193。适用原时间锚、TPQN 投影和数值策略，丢弃的尾点不撑长模板，Undo 同时还原。此项取代 Q-PASTE09 原越界限制，见[验收后变更](12-Batch-III-Implementation.md#follow-up)。
- 音符、整 Lane、曲线、完整 Inst. 和整个 SubVoice 不适用上述点规则。整个 SubVoice 搬迁仍按 [§10.14.5](../Midora-SRS-Initial-Release-v0.1/10-Instance-Lifecycle-Loop-Envelope-and-Overlap.md) 独立审查。

| 数据形式 | 已定范围 | 保护条件 |
|---|---|---|
| 同类同目标且语义和值域相同 | 原路径原值，不为了统一流程来回变成浮点 | 核对原事件顺序、精度和原有适用限制 |
| 具有明确数值的单点 | CC、通道压力、复音压力、Pitch Bend、逻辑 Integer / Double、合法的指定编号 RPN / NRPN 等 | 目标决定 CC、Key 或参数编号；不把编号当幅值，不给目标模型发明不存在的类型 |
| 多个可转换来源 → 当前一条 Lane | 可以合并，事先展示损失；同刻先用正式次序，无先后时按固定来源顺序取一个 | 逻辑参数多 Lane 的复制、剪切、快照与校验也要支持，不能只改写入端 |
| Program、Bank 分量、命令 CC、协议类等 | [Q-PASTE05 A](06-Follow-up-Decisions.md#q-paste05)：可独立表达的数值可转，向会换音色、切模式或发协议命令的目标转换，说明后果并按批确认一次 | 原始 CC 各自处理，不按相邻值拼 RPN 等。不得绕过 SubVoice 的合法目标限制（如 CC91/93、通道模式命令） |
| 复合记录 / 枚举 | 分量明确且不会覆盖其他字段才能做分量转换，否则仅限已有的精确路径。枚举只接受数值与名称对应表一致的枚举 | 不把完整 Bank 或弯音范围当一个数字，不把枚举映射到连续数轴 |
| 不进入标量互转 | 完整 Inst.、Vel.、opaque、音符、Conductor | 不从导入 raw 事件推断包装；不能在混合选择里默默略过不支持项 |

<a id="paste-values"></a>

### 三种数值策略不能共用一套显示数字

按 [Q-PASTE01](05-Decisions.md#q-paste01)、[Q-PASTE03](05-Decisions.md#q-paste03)、[Q-PASTE06 B](06-Follow-up-Decisions.md#q-paste06)，可选等比、按值丢越界、按值夹限，允许取消。覆盖、合并和特殊目标的影响确认独立保留。

- **何时询问（[Q-PASTE10 A](07-Remaining-Decisions.md#q-paste10)）：** 先比完整合法范围及转换规则。底层按值范围不同，或等比和按值可能产生不同结果，即使本批数值碰巧一致也问。仅显示偏移、三种结果等价不问。CC74→CC11 不问；有符号逻辑参数 −8192～8191 → 弯音虽同标尺，也要问（参数 0 等比成 0，按值成 −8192）。多来源只问一次。
- **何时取整（[Q-PASTE11 A](07-Remaining-Decisions.md#q-paste11)）：** 先以原精度判断越界并丢弃或夹限，整数目标最后一次取最近整数，恰好半值远离零；Double 目标不取整。弯音统一在 0～16383 取整，偏移 CC 在 0～127 取整，逻辑整数在自身域取整。例：弯音 8191.5 → 8192 → 显示 0，不在有符号侧再舍入。

- **等比：** 用各自合法全量程，不拿选区极值、画面缩放或当前点集的高度作范围。两端都是双极时按零点分段、保持两端和零点，其余按端点比例。CC11 的 0、64、127 → CC74 显示 −64、0、63。CC74 显示 0 → 弯音显示 0；若错用无符号全域一段直线会得到 +64。没有明确有效跨度不能伪造范围。
- **按值：** 两种策略用同一底层数值，差别只在越界时丢点还是夹限。CC10、71～78 的显示数 +64；其他 CC 按本身值。弯音统一取 0～16383：Direct MIDI 取已有无符号值，SubVoice 有符号值 +8192；目标写入时按其模型反向编码一次。逻辑数值参数使用其自身定义，不因名字像弯音或 CC 而平移。这里只规定粘贴；List、坐标、Properties 等仍显示友好数值，不改映射或工程数据格式。

| 来源（界面值）→ 目标 | 底层按值输入 | 等比（目标界面） | 按值丢弃 / 夹限（目标界面） |
|---|---:|---:|---|
| CC74 的 0 → CC11 | 64 | 64 | 64 / 64 |
| CC74 的 0 → 弯音 | 64 | 0 | −8128 / −8128 |
| 弯音的 −8192 → CC11 | 0 | 0 | 0 / 0 |
| 弯音的 0 → CC11 | 8192 | 约 63.504，最终 64 | 丢弃 / 127 |
| 弯音的 8191 → 另一宿主弯音 | 16383 | 8191 | 8191 / 8191 |

**一批一次选。** [Q-PASTE07 A](06-Follow-up-Decisions.md#q-paste07)：每个来源按自身完整范围换算，同域不拉伸。原最早点在 Tick 0，被丢后留下 +24 的点，同 TPQN、蓝线 100 时落 124 而非 100。先按原锚投影，移除明确丢弃的越界点，再判新碰撞；若无可写点，解释结果，保留原点和选择、不记 Undo。丢越界的授权不包括非法来源、损坏记录、无效时间或不支持的类型。

### W4b　从复制到提交

1. [命令路由](../../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs) 复制逻辑参数点时要求单个参数 Lane，[选区解析](../../src/midora-desktop/Midora.Desktop/TimelineObjectSelection.cs) 及 [写入端](../../src/midora-core/Midora.Application/MusicClipboard/MusicEventWriter.cs) 也要核对。为多来源标量点建立明确的可读快照，记录各自的类型、范围、坐标和可用次序。不能回查已关闭窗口的实时模型，不能把整 Lane 的定义当单点粘进别的参数。若公共槽缺信息，先设计版本和旧包安全拒绝/直通规则，不改工程格式来解决槽问题。
2. 冻结项目、owner、来源槽代、目标 Lane、修订和蓝线或 Paste Here 的位置。按九向矩阵逐对验证来源和目标，不能只在显示菜单时解除 family 限制。禁止猜同名目标、暗建 Lane、改映射或绕过只读/模板约束。按既有保节拍/保 Tick 规则从冻结输入投影一次，值域决策与时间投影分开；需要选择策略或确认损失时立即询问；W1 的计时不分段重置，确认期间不得另弹进度窗争焦点。
3. 在有界分页中预演，汇总来源、去向、处理数、丢弃、夹限、内部合并和替换原有点的数量，附有限样例。同来源合法的既有同刻组不因换 TPQN 被拆散；转换或合并新产生的碰撞按原时刻与正式次序后者胜；仅命中同一目标同一 Tick 的键，不清无关导入重复值。按 [§8.55.4](../Midora-SRS-Initial-Release-v0.1/08-SubVoice-and-MIDI-Event-Editing.md) 看最终态：只改 raw 值且成员齐全则保留包装，若成员被替换致原关联断裂，预告解组、保留其余 raw，撤销同时还原。[MusicRow](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimeline.cs) 明示 Direct 两个 order 字段不是编辑冲突裁决键，SubVoice 的 Order 还固定为 0。同一原 Tick 且无正式先后时，逻辑参数按冻结的 Segment Lane 序号取后，同优先级普通 SubVoice 事件按目标类型、编号取后。不得用临时 ID、UI 点击次序或集合遍历顺序。
4. 预演、确认和提交同一计划；按 §20.6.3，申请读取前发现观察的槽代已失效则拒绝；一旦持有有效租约，别窗替换或清空不打断原代读取。换页、失权、目标变更、取消均不提交，不改读新槽。一次提交，选中实际幸存者；Redo 不重读公共槽。100 万点不建全量托管对象图。W1 负责显式拒绝、空槽、无变化及错误反馈。
5. **规格差异留档：** §20.6.5/8/9/11 及 §20.7.7 需界定“显式目的地的独立点”对原类型、精确目标、跨乐器与多目标限制的例外；§20.4.1 要区分用户明确选择的丢越界、正式归并与忽略校验失败。与 §18.4.4 对照明确外部模板保护的适用对象。§18.2.7/9、INV-121 的界面显示规则继续生效。另获授权再修订规格。
6. **UAT-EP-05：** a 原命令与 List/主卷帘借用目标，收起、只读、切页及无效目标；b 三种宿主的九个方向及三种策略，含跨窗口普通 MIDI 试写 → SubVoice → 另一 MIDI、原窗关闭、不同 TPQN 与模板末端；c 混合来源、丢首点/全丢、同刻合并与无序同刻决胜；d 特殊目标确认、复合分量、枚举、包装关联、取消与 Undo/Redo；e CC74→CC11 不问数值策略、同标尺的有符号逻辑参数→弯音要问；−0.2、0.5、127.2 贴到 CC11，丢越界仅余 1，夹限为 0、1、127。自动对照原值与重新编码结果、稀疏/密集页、旧槽租约、同目标不损精度、百万点资源回收。

<a id="w5"></a>

## W5　EP-22：先能找到，再能筛选

[TimelineObjectListSource](../../src/midora-desktop/Midora.Desktop/TimelineObjectListSource.cs) 明确三种 owner、页读取、由行范围解析选择、按选择枚举行；[列表状态](../../src/midora-desktop/Midora.Desktop/TimelineObjectListState.cs) 有 FirstRow。已有“行 → 对象”不等于已有“ID → 过滤后可见行号”的廉价查询。[§18.2.8](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 规定 local tick、正式同刻顺序、Inst. 合并行、统一选择和隐藏不建索引。

### W5a　反查，不改变选区

- [Q-LIST03](05-Decisions.md#q-list03) 选 C：从选中 CC、音符、参数点显式“在 List 中定位”，必要时打开列表。目标命中筛选则居中并短暂强调；若被过滤，只说明原因，**不清筛选、不临时展开、不改选邻居** 。已有 List → 图形 Locate 反向保留。不自动跟随日常选择，不触发定位循环。
- 先取有效主项，仅无有效主项时按正式顺序找首个有效选择，不能因为主项被过滤就擅自改找第二个。用稳定身份定位同 Tick 多行；目标已失效不跳错行。完整 Inst. 映射包装行，单成员反查可定位该行但不补选其他成员；不得把部分选择当整个包装改写。

### W5b　筛选是投影，不改音乐或播放

| 维度 | [Q-LIST01](05-Decisions.md#q-list01) 已定范围 |
|---|---|
| 共通 | 对象类型多选、local 起始 Tick、单值/上下界、重置和命中数 |
| 音符 | Key、Gate、Velocity；仅有实际字段时提供 NoteOff Velocity |
| 事件/参数 | 正式 target（含 CC/Key/参数）、数值区间；按界面域输入，CC74 显示 0 查 raw 64；枚举用选项 |
| 复合类型 | Bank MSB/LSB、Program 按存在的字段；Inst. 只一行；opaque 先按可识别类型，暂不分析字节内容 |

- 同字段多选 OR、不同字段 AND、缺字段不匹配、区间包含上下界。筛选起点而非相交；不与播放的右开区间混用。无条件代表不限，错误范围不替换旧结果。无表达式、嵌套或跨 owner 继承；条件仅本 owner 的本次会话保留。
- 优先对已有排序目录做页级筛选、页命中计数和前缀索引，稀疏索引或受限位图支持第 k 项和反查；冷读取消、限额、快照隔离。Revision、owner、筛选版本、请求序号不一致时旧结果丢弃；编辑改变命中时锚定仍在的稳定行。隐藏、卸载、关闭释放资源，不为百万对象常驻第二套行/字符串/控件。无筛选保留原读取快路。
- [Q-LIST02](05-Decisions.md#q-list02)：List 发起的命令输入为“全部已选 ∩ 筛选命中 ∩ 命令适用类型”，不是已加载的几十行。筛选本身不动选区；Ctrl+A、Shift、拖选、复制/剪切、批量菜单、删除与快捷键不能绕开筛选，显示实际参与及隐藏数量。保留未参与且仍存在的隐藏选择；回画布仍按原区域。行命中不等于包装成员全选；若编辑结果按现有精确碰撞规则会替换隐藏事件，在操作前计入影响，不能把它伪装为用户主动选中。
- **与旧规格的分界：** 按 §20.3.10，列表检索隐藏与编辑器内容过滤不同。此次只筛 List 行，不删减画布选择。§20.3.12 的删除清选和新对象选中，需明确仅替换本次 List 命令参与的部分，其余仍有效的隐藏选择保留。混合类型仍按 §18.2.8 的显式子菜单，不因一项不适用就自动改成只操作其他类型。
- **UAT-EP-06：** 同 Tick 多行、隐藏再定位、主项被过滤而次项命中、改条件/清空、Ctrl+A、Shift、Ctrl、拖选、混合右键、删除/撤销。例：选 100，筛出 30 条已选，其中仅 8 条在屏内；List 删除应删 30 而非 8 或 100，清筛选后剩余 70 条仍选中。自动验证筛选与小数据全排序基准逐行相同；百万级测首屏、深滚、跳中间、尾页、快速改条件和卸载占用。Conductor 的独立事件表不在本项。

<a id="w7"></a>

## W7　EP-24、EP-30：轨道多选、统一属性与共享路由

**2026-12-23：** [W7 人工验收通过](14-Batch-V-Implementation.md#uat)。本节下文涉及“现状”“未实施”“不修改”的描述均指实施前基线；已授权的规格差异已同步到 §24 及关联章节，不改写原决策。

**现状证据：** [§24.6～8](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md) 是单选、连续 Logical Usage / Auto Root 块、可分散 Fixed、独立 Duplicate 和显式分享；[轨道命令票据](../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs) 依赖当前单轨与选择版本。不能只改颜色和点击。

**实施前需对照的规格：** §20.7.7、§20.7.10.2、§20.12.5、§24.6～8 的单选、拖放、单轨 Paste/副本规则需区分单轨和多轨；§18.2.11 的单段页、段条所属轨不变。Ctrl+D 按 Q-TR15 只改轨道焦点多选分支，F2 的多选无动作、文本框优先不变；批量改名走统一 Properties 的名称字段。音乐多选不等于导出轨道勾选，不应连带勾选或改变导出范围。颜色、运行时监听与影响共享身份的音乐操作分别验证。

- [抓取](../../src/midora-core/Midora.Application/ProjectMusicArrangementCapture.cs) 已能按全局顺序遍历多个选中 ID，[整轨校验](../../src/midora-core/Midora.Application/MusicClipboard/MusicArrangement.Validation.cs) 约 26、36、61 行却按一种整轨类型验证。混合 Segment 载荷不能伪装成混合整轨。先验证同类多轨完整往返，再设计有明确版本、逐轨类型与依赖目录的混合整轨快照。
- [粘贴规划](../../src/midora-core/Midora.Application/ProjectMusicArrangementPaste.cs) 的 `ReviewTracks` 中同会话粘到有目标的表头会取目标的共享身份；外部插入通常落在目标块后。跨项目 Fixed→Auto 时，A/B/A 交错无法同时保持原序、共享及连续，现有保护会拒绝。不能把多轨批次都塞进一条目标路由。

### W7a　操作选区

[Q-TR01](05-Decisions.md#q-tr01) 已定：Arrangement 和 Segment 轨道栏共享本工程的操作选轨集合，可混选逻辑与 MIDI。Ctrl 切换、Shift 替换闭区间、Ctrl+Shift 并入范围，按全局 Arrangement 排，不按 Ctrl 点击顺序。Conductor 只单选，brace 是组，不是 Track。操作选轨不改变当前编辑段、洋葱来源、指针、下方音符选择或监听。

建议以真实 Track ID 集合、主项、Shift 锚点、来源区域、选择修订记录。保留现有单选点击、空白、菜单和子按钮的分工：按下已有多选成员先保留，松开未拖才收窄；右键已选行保留集合，未选行按单选处理。链接、眼睛、设置和 M/S 不借焦点改变选区；删除/Undo、重排、换页、菜单打开后选择变化均重验。上方 Segments 仍是单轨入口，不从操作选轨反推其宿主。

### W7b　移动、监听与多选命令

假设全局顺序为 `[A1 A2 A3] B [C1 C2] D`，方括号是必须连续的块。[Q-TR02](05-Decisions.md#q-tr02) 选 C、[Q-TR03](05-Decisions.md#q-tr03) 选 B。第一步先判断落点是**排序间隙** 还是**共享目标** ，再决定参与轨道；绝不能先扩大源集合再判断意图。

| 选中并拖动 | 参与集合及目标（已定） |
|---|---|
| B、D 到第一组之前 | `B D [A1 A2 A3] [C1 C2]`；选中项原相对顺序不变 |
| A1～A3、B 到 D 后 | `[C1 C2] D [A1 A2 A3] B`；不变更共享 |
| A1、A3 到同组 A2 后 | 允许组内稳定重排，`[A2 A1 A3]`；只变成员顺序 |
| A2、B 到组外间隙；或 A2、C1 到外部间隙 | 先列出会一起移动的未选成员，确认后按完整块排序；后一例 A、C 各扩大一次。取消则完全不动；不拆组 |
| A2、B 到 C 组中部或兼容乐器标签 | [Q-TR09](06-Follow-up-Decisions.md#q-tr09)：只加入 A2、B，确认后为 `[A1 A3] [C1 C2 A2 B] D`。A1、A3 不改绑。混合或不兼容整批拒绝，不降级为附近排序 |
| 分散的 Fixed 成员混选独立轨 | Fixed 无连续限制，只移动选中项；不得把未选同端口成员带走 |

- 命中与预览：组外插入线、组中虚框、独立乐器/Route 标签分开；Fixed 只有标签能显式加入，整行其他位置仍排序。brace 自身拖动仍只移整组，不变成合并命令。冻结输入与正式计划，移除实际移动集合后再算位置；预览与提交必须相同。单轨拖放沿用原约定。空移动不入历史。
- **显式共享（[Q-TR11](06-Follow-up-Decisions.md#q-tr11)）：** 菜单在同类可用轨中选目标，允许未选轨，优先预选可用主项；拖动以落点为准。沿用目标身份与设置，按原顺序追加至连续块末，Fixed 插在明确目标轨后，不收拢其他 Fixed 轨。已在该组者不重复加入。未绑定空壳可接收、不可提供；同族且全部兼容才可执行。与“仅更换乐器/路由”分开，见 [W7d](#w7d)。
- **倒序（[Q-TR12](06-Follow-up-Decisions.md#q-tr12)）：** 组内只反转被选成员的槽位，例 `[A1 A2 A3]` 选 1、3 → `[A3 A2 A1]`；跨块只反转所选块的位置，例 `[A1 A2] X B` 选 A 组与 B → `B X [A1 A2]`。部分组先确认补全；未选块相对保序，绝对行号可能变化。Fixed 以单轨计。
- **属性与命令（[Q-TR10](06-Follow-up-Decisions.md#q-tr10)、[Q-TR13](06-Follow-up-Decisions.md#q-tr13)）：** 支持全选、取消全选、删除；批量改名可加前后缀或基名＋起始编号＋补零，按最终全局顺序预览。统一色、逐轨随机、按组随机只写所选 Track 的颜色或覆盖；可清除逻辑轨覆盖。不改 Definition/Root。分色按 [最终绑定](#combined-preview)，键为逻辑 Definition、Fixed 的 Port.Channel、Auto 的持久 Root、空壳各自独立；不同组不保证绝不重色。确认与 Redo 都用预览的实际颜色。名称和颜色由 [W7e](#w7e) 统一承载，不另做第二套批量编辑窗。
- **监听（[Q-TR14](06-Follow-up-Decisions.md#q-tr14)）：** 只对选中 Track 提供全部静音、取消静音、全部独奏、取消独奏。仅设所指一位，不动另一位、未选成员及组开关，点单行 M/S 仍只改本行。按播放中既有监听规则一次应用、失败还原，不改音乐 Undo、音乐 Modified、编译及导出；组仍静音时不承诺成员可听。[Q-TR20 A](07-Remaining-Decisions.md#q-tr20)：与单行、组开关相同，沿用 B2 的独立视图记忆，显式保存时按现有 presentation 预算、隔离和省略告警规则写入，重开恢复有效部分，单成员组的例外见 [下文](#saved-monitoring)。§11.5、§13.10、§18.1.3、[§20.18.4](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、§24.9 的旧表述需与 §16.7.5、INV-091 对齐，不在本轮修改。
- 风险不是纯 UI：[§23.4.2](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) 与 §24.4.1 中同共享身份的同刻合并依赖 Arrangement 顺序。移动、收拢和倒序可能改变结果；改绑还会影响同组状态、生命周期和 Unit。预览应列出未选受影响者及旧→新关系。校验内容依赖、目标模式、连续性、生命周期和路由约束，不把“有编译诊断”等同于“任何工程编辑都非法”。

<a id="group-monitoring"></a>

#### 共享关系改变时，组 M/S 跟谁走

[Q-TR23 A](08-Track-Properties-Decisions.md#q-tr23) 已定。以原组身份和本次操作**最终的成员集合** 判断，不依赖大括号、轨头位置、乐器名称或只在命令执行中暂时出现的单成员状态。以下假定原组 A、B、C 开了组静音，各轨 M/S 均关，无其他过滤；组独奏同样判断开关归属。

| 最终关系 | 组开关结果 |
|---|---|
| 只迁出 B，原组剩 A、C | A、C 仍受原组静音；B 不继承 |
| 同时迁出 B、C，原组只剩 A | 提交前说明组开关将清除。A 不再被组静音；新组 B、C 不继承。A 若仍绑定则保留其 Usage / Root，不是删掉这个身份 |
| 整组换乐器或改到空地址，仍为同一组 | 原组开关保留。多成员 Auto 转 Fixed 后即使不再有大括号也如此 |
| 迁入已有组 / 多个来源合并到全新地址 | 已有组沿用目标开关；全新组默认关，不复制或合并各源组开关。源组看最终剩余人数，零成员时身份和失效过滤一起清理 |

**验证要求：** 组行为绝不覆盖现存轨自己的 M/S。拆组预览说明监听变化，取消、失败不提前清；音乐 Undo/Redo 恢复关系，不用旧开关覆盖随后的手动操作。覆盖单行与批量换绑、拖放共享/移出、独立化、解绑、剪切/删除和撤销重做，尤其是不同组互换地址、Fixed 非相邻成员、未选同伴与组独奏消失后重新生效的单轨独奏。 [轨头菜单](../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs) 只在 `SharedGroupMemberCount > 1` 时提供组 M/S；菜单打开后若成员关系变化，执行前也要复核，不能通过过期菜单给单成员组重新开启不可见的组开关。

**源码查漏（静态检查，未实机验证）：** [桌面会话](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 与 [播放控制器](../../src/midora-core/Midora.Playback/PlaybackController.cs) 分别持有监听集合；`RebuildAudibleTracks` 检查组是否存在，并非是否仍有多名成员；判断轨道独奏时直接取集合计数。应验证：删除唯一开了轨道独奏的轨道后，若无其他过滤，其余轨道应能正常播放；已删除轨道的 ID 不应继续参与独奏判断。两栏显示、下一次播放、Worker 重建和 [显式保存](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.WorkspaceState.cs) 必须使用一致的有效集合。不能靠只隐藏菜单、只清界面或放宽文件校验处理。

<a id="saved-monitoring"></a>

#### 已保存的监听：先校验，再按实际成员恢复

[Q-TR20 A](07-Remaining-Decisions.md#q-tr20) 规定监听随视图显式保存。[Q-TR23 A](08-Track-Properties-Decisions.md#q-tr23) 适用于编辑导致的拆组，提交前说明影响；[Q-TR26 A](08-Track-Properties-Decisions.md#q-tr26) 适用于文件中已经存在的单成员组开关，打开成功后提示，不要求用户再确认一次。

1. **打开前提：** 先按 [§16.7.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) 校验视图。只对校验通过的监听数据，按同一 Usage / Auto Root / Fixed Root 实际绑定的轨道计数。无 Segment、静音或不相邻的成员也计入；同一 Definition 下不同 Usage 不合并。组存在但只有一轨不等于引用损坏。失效引用仍走既有隔离规则。
2. **首次播放前：** 忽略单成员组已开启的组静音、组独奏，不转给该轨，不删除 Usage / Root。各轨自己的 M/S、所有多成员组的 M/S（包括分散的 Fixed）及其他有效视图照常恢复。打开成功后用一条汇总提示列明受影响的轨道（同名时按轨道顺序区分）、忽略的开关及可能的听感变化：忽略组静音可能使本轨发声；忽略组独奏可能使其他轨恢复发声，实际仍受保留的开关影响。没有忽略项则不为此提示或标记变化。
3. **显式保存：** 只把整理后的监听记入独立视图变更，不加音乐星号、不进 Undo、不自动写盘。按 [B2](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md) 的保存规则，普通 Save 写回当前视图；取消或失败不清待保存状态。Save Copy 只写副本，不改变当前文件的保存基线。保留既有视图预算、遗漏提示和旧格式迁移保护。

**实现与验证建议（未实施）：** [恢复入口](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.WorkspaceState.cs) 目前按组 ID 是否存在恢复，且可能尚无播放控制器。建议只遍历轨道和监听记录，在首次下发前统一桌面集合和 [视图会话](../../src/midora-core/Midora.Application/ProjectPresentationSessionV3.cs) 的有效值，不扫描音符、不改变底层组独奏优先级。验证切 Tab、重复播放、重建 Worker、再向组内加轨都不会恢复被忽略的开关或重复提示。

### W7c　副本与完整剪贴板

1. [Q-TR05](05-Decisions.md#q-tr05)：同实例、跨实例，同/异 TPQN，单类或逻辑与 MIDI 混合整轨。Copy/Cut 只取选中真实轨，不把拖排序的补全组套到复制上。保留全局相对次序、完整段与裁剪外内容、颜色、未绑定空壳、必要依赖与共享子集。选同一 Usage 的两条加一独立轨，前两条只携一份共有依赖，不带同组未选第三条。保节拍和保 Tick 的既有投影/损失审查照旧。
2. [Q-TR06](05-Decisions.md#q-tr06)：多轨载荷只插入一批，在主项完整块之后，无主项则末尾。目标只给位置，不给身份，不对每条目标轨重复粘。新 Usage/Auto 与原组独立、内部保留来源子集共享；仅可证明同一源会话才按原规则沿用 Definition，Fixed 有同地址同模式则加入，无则建根，冲突不偷改其他成员。跨项目或原项目关闭重开后不能仅凭同路径/同名推断同一会话，按既有规则重建依赖、建新 Auto，不借目标同地址路由。单轨载荷走既有单轨合同。
3. [Q-TR07](05-Decisions.md#q-tr07)：跨项目 Fixed→Auto 若来源 `X1 Y X2` 不能连续，先预览 `X1 X2 Y` ，确认后才插入。按第一次出现的来源身份稳定收拢、同组内保序，已有目标轨彼此顺序不变；不扩大到同项目可分散的 Fixed。保留 [交错子集拒绝用例](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Arrangement.cs) 的未确认保护，另测确认后的新路径。
4. [Q-TR08](05-Decisions.md#q-tr08)：普通多轨 Duplicate 克隆所选共享关系；同一来源 Usage 或 Auto 的副本之间共享新身份，不与源共享。不同来源即便乐器相同也不合并。Fixed 保原 Root，空壳仍空。单轨原行为不改：普通逻辑副本独立，单轨 Auto 副本仍加入原 Auto。
5. 预演后统一校验依赖、投影、包能力、命名、块连续性与资源上限。不能把混合批次拆成 N 次单轨命令或只贴一类。发布失败保源；Cut 已复制但删除失败清楚报告。删除/剪切后最后成员清空要清掉对应 Usage 或 Root，不能删用户的 Definition；Undo 恢复，Redo 不读新槽。复制不入音乐历史，删除、移动、粘贴、建副本分别一个原子命令；不保留悬空 ID，不隐式重置未涉及的监听状态。
<a id="duplicate-positions"></a>

**副本落位对照。** [Q-TR15](06-Follow-up-Decisions.md#q-tr15) 选择 A+B，快捷键用 B。例：原顺序 `[A1 A2 A3] X B Y`，选 A1、A3、B，均为已绑定逻辑轨。每次只选中新副本、一次撤销。

| 操作 | 结果顺序 | 共享关系 |
|---|---|---|
| 普通副本 · A 集中 | `[A1 A2 A3] X B [A1′ A3′] B′ Y` | 最后一个选中源所在完整块后插一批；两个 A 副本用新 Usage |
| 普通副本 · B 就近（Ctrl+D） | `[A1 A2 A3] [A1′ A3′] X B B′ Y` | 各自完整源块后插入，不能把 A2 或原组拆开；与 A 的身份规则相同 |
| Duplicate and Share State | `[A1 A1′ A2 A3 A3′] X [B B′] Y` | 仅全为已绑定逻辑轨。每个副本紧随源轨，加入各自的原 Usage，不分配 Ctrl+D |

粘贴不是第三种普通副本落位：若主项 A1 且粘贴这三条的多轨快照，整批在 A 组之后、X 之前。主项改为 B 会改变粘贴位置，不改变上述三项。

<a id="w7d"></a>

### W7d　批量换绑：先定影响范围，再改乐器或 MIDI Route

**已确认新增（[Q-TR10](06-Follow-up-Decisions.md#q-tr10)）：** 选了组内的一部分，有两种合法结果时必须先问换整个组还是把这部分拿出来换。若只能改全组（如原 Fixed 地址改模式），明确列出影响并求确认，不提供虚假的拆分选项。不得把多条轨循环交给现成单轨命令；第二条看到的组可能已经变了。按原始身份列出各源组、选中数/总数及将受影响的未选者。取消不改变任何组、顺序或选择。

| 入口 | 查到的现状 / 约束 | 对批量的影响 |
|---|---|---|
| 更换乐器 | [BindLogicalTrack](../../src/midora-core/Midora.Application/ProjectDomainEditCommands.cs) 更换某个成员的 Definition 会脱组；[RebindEventInstrumentUsage](../../src/midora-core/Midora.Application/ProjectFlatArrangementEditCommands.cs) 修改整个 Usage。§20.7.10.2 文字只写了当前 Usage | 要区分换同一个乐器与共用同一份状态。同一 Definition 可有多个独立 Usage；“共享”才指定现有目标轨。无内容空壳可绑定，有段不能直接解绑 |
| 更换 MIDI 路由 | [ConfigurePureMidiTrackRoute](../../src/midora-core/Midora.Application/ProjectPureMidiEditCommands.cs) 与 [主窗口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的 ShowMidiRouteSettings：同 Fixed 地址改模式涉及所有成员；改到其他已有地址且模式冲突会拒绝 | 即使没有 brace 也要列出共享该地址的分散成员。不能在原地址为选中者另造相反模式；分离须换地址或转 Auto。Fixed→共享 Auto 必要的收拢要预览确认；Auto→Fixed 不主动收拢分散轨道 |
| 更换后旧参数 | [§11.3.2、§11.19](../Midora-SRS-Initial-Release-v0.1/11-Logical-Tracks-Segments-and-Arrangement-Semantics.md) 要保留旧段及 Lane，允许参数变为断裂/不适用，不能按同名自动改接 | 列出影响和后续修复入口。不能以“能保存”为由忽略断裂，也不能把所有可修复的诊断都当结构损坏 |

**归并后的规则（修订 3、4 已答）：**

1. [Q-TR16 A](07-Remaining-Decisions.md#q-tr16) — 一次预览中按原组分别选，可一键统一但不默认扩大。例：A 组全换、B 只迁出所选、独立 C 正常换。单行改绑也要看同伴，含不相邻的 Fixed；选全组、独立轨或明确点组菜单，不重复询问范围。范围选择不能代替改共享模式、重排或参数失效的确认。混选逻辑和 MIDI 禁止批量换绑。
2. [Q-TR17 A](07-Remaining-Decisions.md#q-tr17) — 迁出的同组子集彼此仍共享，不同源组不因改成相同乐器或 Auto 而合并。`[A1 A2 A3 A4] B` 选 A2、A3、B 换 Piano，仅迁出所选 → `[A1 A4] [A2 A3] B`。新旧块都能原位连续就不挪；否则迁出者保序放在剩余原组后。分散 Fixed 转共享 Auto 时在首个参与位置收拢，先预览确认。同一 Fixed 地址例外：必须共用唯一 Root。
3. [Q-TR18 B](07-Remaining-Decisions.md#q-tr18) — 包括 A 的所有统一设置，另有连续分配、单改 Port 或 Channel、字段独立启用与 Restore。见下表。
4. [Q-TR19 A](07-Remaining-Decisions.md#q-tr19) — 换乐器和显式共享都按 §11.23.4 区分：能修复的断裂先列轨、段、参数、数量和听感影响，确认后保留原引用及点，产生 Warning，失效 Lane 不参与编译，绝不按同名猜接；不能保留内容、缺必需依赖或结构非法才整批拒绝。

| MIDI 操作 | 计算和确认规则 |
|---|---|
| 仅改 Melodic / Percussion | 保留路由。同一 Fixed 地址只有一个模式；多成员先说明全部影响并确认，不造第二个 Root |
| 统一转 Auto | 按各源组及已确认子集分别处理，不强制共用同一个 Auto；显式共享是另一条命令 |
| 指定同一 Fixed 地址 | 同址必须合并；迁入已有地址显示目标模式，有冲突需明确接受该模式或换目标，不能顺带改其他成员的模式。新合并组若保留各自模式会矛盾，先要求指定唯一合法模式 |
| 只改 Port 或只改 Channel | [Q-TR21 A](08-Track-Properties-Decisions.md#q-tr21)：仅全 Fixed 时可用，逐轨保留另一分量。P1.Ch3、P2.Ch5 只改到 P4 → P4.Ch3、P4.Ch5。含 Auto 时说明原因，不能读取历史编译地址或跳过它；转 Fixed 必须指定完整地址或连续起点。仅改模式、统一 Auto 不受限 |
| 单分量修改意外同址 | [Q-TR22 A](08-Track-Properties-Decisions.md#q-tr22)：例如 P1.Ch3、P2.Ch3 只改到 P4 → 都到 P4.Ch3。逐个新合并地址列出原成员、移入者、模式及共享音色/CC 的影响，显式确认后合并。按“指定同一 Fixed 地址”的模式冲突规则处理。无新合并不另问合并；拒绝任何一项则整批不变 |
| 从选定 P.Ch 连续分配 | 范围确定后，一个原共享子集或一条独立轨占一格，按各自第一条参与轨的原全局顺序。三组从 P1.Ch16 起 → P1.Ch16、P2.Ch1、P2.Ch2；不得逐成员递增。越过 P16.Ch16 或命中非本批占用，整批不执行，不回绕、不跳号、不借“同模式可合并”继续 |

**连续分配的占用判例（由 [Q-TR18 B](07-Remaining-Decisions.md#q-tr18) 推导）：** 两个完整源组在轨道顺序上分别占 P1.Ch2 和 P1.Ch1，从 P1.Ch1 连排，只是交换地址；按整批最终占用校验，不因中间写入顺序报已占用，也不把两组合并。反例：若只迁出第二组的部分成员，P1.Ch1 还有一位非本批成员留在原处，该地址没有腾空，本批不能占用。组身份不是 Port.Channel 数字，组监听不能随地址串给另一组；整组、拆组与合组对照见 [组监听](#group-monitoring)。

**实现建议：** 冻结原选轨、各组成员和路由表，基于同一份原始数据计算目标关系。逐组展示新增、离组、合并、实际重排、同刻顺序和发声变化；未选同伴即便不改绑，也可能因参与发声的成员变化而受影响。确认后一次校验最终状态；保留 Track、Segment、内容身份，清掉确实空出的 Usage / Root，不删除 Definition。

<a id="w7e"></a>

### W7e　EP-30：统一轨道 Properties 和单行设置按钮

**EP-30 追加原文：**

> 对MIDI轨道，我想合并现在的Properties和MIDI Route Settings，合并成一个新Properties。点击轨道头的Route Tag仍然进入现在的Route Settings。只是右键菜单不再显示MIDI Route Settings。
>
> 对逻辑轨道，我想在Properties额外加一个事件乐器绑定选项，这里也可以换绑。
>
> 对这些轨道，轨道头的M/S左边加一个设置按钮，点击即弹出该轨道的Properties。多选时点击仍进入对应一个轨道的Properties。

**入口和目标。** 两处都做：Arrangement 轨头及逻辑 / MIDI Segment 页的 Track 侧栏。这里的“多选”是 W7a 操作选轨，不是音符、段、洋葱皮来源或 MIDI Channel 的成员集合。

| 入口 | 打开什么 | 作用范围 |
|---|---|---|
| 真实轨行的设置按钮，紧靠 M/S 左边 | 统一 Properties | 永远只打开被点的那一轨，无论它在不在多选内。不替换多选、主项或 Shift 锚点，不兼作选轨、拖动或 M/S |
| 轨头右键 `Properties…` / 轨头焦点下 Ctrl+P | 同一个 Properties，按目标显示字段 | 依 W7a 取得单轨或整批；不从当前 Segment 反推，不借用下方音符选区 |
| MIDI 轨头 Route Tag | 原有 MIDI Route Settings，仍是路由专用快入口 | 被点行起步，走 W7d；行和标签的右键菜单均不再列 `MIDI Route Settings…`。不删除 Route Tag，不让它改开综合窗 |
| 逻辑轨头乐器标签 / `Edit Event Instrument…` | 仍打开已绑乐器的编辑器 | 不改绑。新增属性字段也能换绑，不移除现有单轨 `Change Event Instrument…` |
| 大括号菜单 | 仍保留整组 `MIDI Channel Settings…` 或 `Change Event Instrument for Shared Group…` | 整组，不借多选；大括号、Conductor、损坏占位行及空白不加单轨设置按钮 |

**容易遗漏的右键路径：** [Arrangement](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 的 `TryGetArrangementSharedGroupHeaderTarget` 与 [侧栏](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/SegmentTrackHeaders.cs) 的 `Part.Chip` 分支还会把没有大括号的标签作为组命令目标。例如多条 Fixed 不相邻，右击标签仍有按组设置和组 M/S；左击才是本行的路由快入口。验收按实际命令对象区分 `MIDI Channel Settings…` 和被移除的 `MIDI Route Settings…`，不能为删重复项而删掉合法的整组操作，或把组入口改成编辑当前多选。

**字段和提交。**

- 名称、颜色是共同字段，批量提供 W7b 已确认的命名与分色方式。纯逻辑轨另有事件乐器绑定、继承乐器色/清覆盖；纯 MIDI 轨另有路由方式、Port、Channel、Channel Mode 和 W7d 分配方式。跨类型多选只提供安全共同操作，不把“不适用”伪装为 Mixed。选择 Definition 不自动加入别人正在使用的组。乐器绑定按正式引用处理；同名项须能区分，不以名称匹配或显示内部 ID。
- 按 [Q-TR18](07-Remaining-Decisions.md#q-tr18)，批量每个字段独立决定“保持各自原值”或点 `+` 显式编辑；同值也不能因默认填充被写回。Restore 只撤销该项意图，恢复打开时的同值或禁用的 Mixed，不是清空或改为第一项。未改色时保留继承/覆盖的区别：换绑后继承色跟随新乐器，显式覆盖不变；不把当前看到的颜色写成覆盖。连续分配与手填分量不能同时生效。
- **直接目标与受影响成员分开。** 例：A、B 共享，正选中 A、B、C。点 A 的设置改名并换乐器，Properties 里只有 A。若 W7d 确认整组换，B 只跟换乐器，不写它的名称和颜色字段（若继承乐器色，显示会跟着变），C 完全不动。不改绑定时不询问组范围。若从多选 Properties 进入，名称、颜色也只写当初直接选中的轨。
- 遵循 [§17.4.2～5](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)：编辑、切换、预览、失焦都只改草稿。OK 一次提交全部字段、组关系和必要顺序变化，一次 Undo；Redo 重用已确认的顺序、绑定和实际颜色。无实际差异不改工程。任一项无效、拒绝或计划过期不得部分生效；校验错误留窗说明，取消不改工程。只读时不能编辑或借快捷入口写入，也不穿透模态任务。
- **解绑（[Q-TR25 A](08-Track-Properties-Decisions.md#q-tr25)）：** 逻辑轨明确提供“解除绑定”。它是一次编辑，不是 Restore。按影响范围检查每一条实际要解绑的轨：必须零 Segment，空 Segment 也会阻止；不得顺手删段、跳过不合法轨或仅提交其他字段。若只迁出所选空轨合法而整组不合法，不把整组列为可执行选项。解绑后各自为未绑定空壳，仍不能添加音乐内容，保留轨、名称、显式颜色及 Definition；原组尚有成员就保留，不能留下空 Usage。未设覆盖时按 [现有颜色规则](../../src/midora-core/Midora.Application/ProjectTrackColorPolicy.cs) 显示回退色，不能固化旧乐器色。

<a id="combined-preview"></a>

**组合预览的计算顺序（[Q-TR24 A](08-Track-Properties-Decisions.md#q-tr24) 与 W7d）：**

1. 固定直接目标及其原始顺序，确定各组换绑范围。设置键永远只有一个直接目标。连续路由从原始首轨顺序算；其他字段不能反过来改变地址分配。
2. 先得出最终绑定、共享关系和必要的轨道顺序。按组随机色取最终的 Definition / Fixed 地址 / Auto Root，未绑定轨仍各自独立。两轨从不同乐器换到 Piano，按乐器只抽一次颜色，不因此合并 Usage。
3. 在最终全局顺序中只给直接目标编号。原顺序 X1、Y、X2，三轨均选，X1、X2 从同一 Fixed 转共享 Auto 后变成 X1、X2、Y，从 01 编号时分别得 01、02、03。如果 Y 只是被跨过而未直接选中，就不赋名、不占号。
4. 修改分组、顺序或 Restore 相关字段后重新展示受影响结果。提交和 Redo 复用最终确认的名字、实际颜色、绑定与顺序；随机颜色不能在提交、重绘或重做时重抽。不改色时沿用上面的继承规则。

**现状与实施检查点（非本次实施）：**

1. [现有属性窗](../../src/midora-desktop/Midora.Desktop/TrackPropertiesDialog.xaml.cs) 只收名称、颜色；[路由窗](../../src/midora-desktop/Midora.Desktop/MidiChannelRootSettingsDialog.xaml.cs) 独立提交。[名称和颜色命令](../../src/midora-core/Midora.Application/ProjectMetadataAndDisplayEditCommands.cs) 与 W7d 的命令也各自独立。建议与 Route Tag 共用路由校验、影响预览和计划，不在 Properties 内嵌一个能先提交的子窗。按真实变化区分显示刷新、编译失效和组重排，纯调色不能触发音乐重编译。
2. [菜单及目标票据](../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs)、[主窗属性与快捷键](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs)、[Segment 侧栏委托](../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentTracks.cs) 要同时区分单行、集合、组，校验原工程、修订和稳定目标；不能先临时单选再恢复。UI 不显示内部 ID。
3. 两栏共用 [轨头绘制](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TrackHeaderPainter.cs)，但 [Arrangement](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 和 [Segment 侧栏](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/SegmentTrackHeaders.cs) 独立命中。建议同一份几何计算给绘制、悬停和点击；为设置键留出独立空间，先收短摘要与名称，不覆盖 M/S、眼睛或大括号，不给每行新建一棵控件树。
4. **规格差异：** [§20.7.10.2.1](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 现明确要求普通 MIDI 菜单含路由项；实施时须区分“移除右键项”和“保留路由能力”。连同 §18.1.3、§18.2.11、§20.7.10.2、§20.12、§24.5～7 及索引复核菜单、标签、按钮、快捷键、选区与组范围。仅记差异，不视为规格已改。

<a id="uat-ep-08"></a>

### UAT-EP-08　多轨验收（人工验收通过）

- a Ctrl/Shift/组合、两栏切焦点、brace、子按钮、全选/取消、删除后主项与撤销。
- b W7b 六种拖动；对照同一选择“排序补整组 / 共享只取所选 / 换绑先问”，再验倒序和取消。
- c 改名预览、三种调色和清覆盖、四种监听动作、组开关不变、随机色撤销后 Redo 与原预览一致；按 [副本落位对照](#duplicate-positions) 验普通副本两种落位、Ctrl+D、共享副本。
- d 同/异实例、同/异 TPQN、同类/混合整轨、Fixed 交错的拒绝与确认、空壳、剪切最后成员、原项目关闭重开后粘贴。
- e 混合部分组、完整组及独立轨，一组整换、一组只迁出；核对迁出子集仍共享、未合并同乐器的独立轨、Fixed 收拢预览。旧参数断裂确认后保留、提示 Warning 且失效 Lane 不参与编译，硬错误不提交。
- f 两栏都在 A、B 多选时分别点 A 和未选的 C 设置，核对单行目标、关闭后多选及锚点不变；右键 Properties 与 Ctrl+P 改选中轨，混选只见共同字段。最窄宽度、低行高、高 DPI 下与 M/S、眼睛、标签、拖动互不抢占。
- g 普通 MIDI 菜单没有 `MIDI Route Settings…`，Route Tag 仍开路由窗；逻辑轨标签仍开乐器、Properties 能换绑，组菜单仍作用整组。只改名不询问换绑；设置键同意整组换绑不扩张名称/颜色目标。逻辑空轨可解绑，实际解绑对象中有一个空 Segment 也必须拒绝整批；部分组只迁出无段成员时原组仍保留，Restore 撤回解绑。
- h 同值、Mixed、继承与显式同色，逐项 `+` / Restore。含 Auto 禁止单改 Port 或 Channel，允许仅改模式、统一 Auto、给齐 Fixed 或连续分配；全 Fixed 核对保留另一分量。P1.Ch3 与 P2.Ch3 改到 P4，分别验目标空/已有成员、合并确认/取消及模式冲突。连续跨 Ch16 和本批换位可行，连续分配的目标地址仍有非本批成员占用，或越过 P16.Ch16，均整批拒绝。
- i 按 [组合预览](#combined-preview) 验 Piano 同色不共享、收拢后 X2 得 02；取消、非法字段、目标过期、只读、提交失败均无部分修改。一次撤销、重做、保存重开。按 [组监听对照](#group-monitoring) 验保留、清除、新建及并入，含分散 Fixed、重新播放、重置、手动修改后再 Undo。
  - [旧项目](#saved-monitoring)：同一文件含单成员组静音、另一单成员组独奏、单轨自己的开关和分散的多成员 Fixed。首次打开合并提示一次，对照首播和重建 Worker 后的可听轨道；另用无其他过滤的样本分别验证忽略组 M、组 S 的效果。
  - 验证仅视图待保存。Save Copy 后重开副本无旧开关提示；未写回的原件重开仍应提示。取消或失败原件不变；普通 Save 成功且监听分区已写入后，重开不再提示。另测单成员无组开关与真正的坏引用，前者无额外变化，后者按既有规则隔离。

自动复用 [单轨与共享组测试](../../src/midora-core/Midora.Application.Tests/ProjectFlatArrangementEditCommandsTests.cs)，小规模穷举顺序与路由图，对照 Full/Incremental、保存重开、跨实例拒绝与故障回滚；百轨百万内容复测内存/磁盘上限及取消。

[侧栏 WPF 测试](../../src/midora-desktop/Midora.Desktop.Tests/SegmentTracksWpfTests.cs) 现断言普通 MIDI 菜单路由项可用；实施时改为断言不再列出，同时补 Route Tag 仍能进入、设置键与快捷键目标隔离。扩展 [轨头命中](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/SegmentTrackHeaderTests.cs) 和 [属性提交](../../src/midora-core/Midora.Application.Tests/ProjectMetadataAndDisplayEditCommandsTests.cs) 的回归覆盖。
