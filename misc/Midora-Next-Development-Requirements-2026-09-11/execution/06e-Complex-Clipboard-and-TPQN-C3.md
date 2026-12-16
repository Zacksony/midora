# C3｜复杂音乐对象、跨 TPQN 与统一粘贴入口

细化日期：2026-12-14。源码基线：`5aae1e2`。**状态：C3a 已实施，见 [§11 工程记录](#c3a-report)；C3b～f 待实施，人工验收尚未开始。** 承接 R01（P2）及 T-MI-09～11。普通入口仍是单实例；两项 [C2 人工验收](06d-Multi-Instance-and-Basic-Clipboard-C2.md#uat-c2) 仅代表隔离候选。

[总计划](00-Execution-Plan.md) · [父任务](06-Multi-Instance-and-Clipboard.md) · [原需求 §2](../03-Multi-Instance-and-Workspace-State.md) · [C1～C2 设计与交接](../../Midora-C1-Coordination-ADR-2026-12-14.md) · [R27 包装](02-Instrument-Changes.md)

> **用户入口：** [04 §17，C3 修订 1 共 8 题](../04-Decisions-and-Preparation.md#c3-questions) 已逐题确认。C3f 后只安排 [一次人工验收，两项主检查](#uat-c3)，不用逐类验证 23 个枚举。C3a 无单独人工验收。

## 1. 交付目标与边界

从 A 复制完整轨道、乐器或几条事件，关闭 A 后，B 仍能从同一安装目录的音乐槽得到可独立编辑的副本。复制片段和复制整轨是两件事：前者服从已有目标，后者可带走乐器或路由结构。跨 TPQN 仅换算可表达的时间，不翻译乐器程序。

| 追踪 | 输入 → 正式结果 | 不变条件与失败后态 |
|---|---|---|
| T-MI-09；D-MI03.a～e；§7、§8.55、§9、§11、§20.6、§23～24 | 一次冻结的选择、必要依赖与来源顺序 → 完整不可变快照 → 目标项目新对象和重映射 | 同一次粘贴内共享引用不重复建；两次粘贴互相独立。既有目标不改绑，不凭数字 ID、名称、乐器索引或音色号自动配对 |
| T-MI-10；D-MI04.a～c；§4、§20.6.11/14 | 源／目标 TPQN、明确落点、模式 → 全部边界、碰撞幸存者与损失清单 | 先判断资格再换算，不依赖 BPM、Snap、缩放或屏幕像素。含不支持项、越界或无法合法放置时不贴任何子集 |
| T-MI-11；D-MI03.f、05～07；§3.3、§16.34～35、§19、§20 | 活动编辑器、选择、所见代、用户确认 → 可靠发布、独立的源 Cut 和目标 Paste，各至多一次 Undo | Copy 不修改项目。源发布不明不删源；目标失败不回滚源 Cut。取消、过期、损坏、磁盘／资源不足是操作结果，不伪造成编译诊断 |
| 项目与运行时归属；INV-003～004、019、059～061、093、095～096、103、119～128 | 成功编辑只提交正式音乐源及变更范围，按现有 Format 4 保存。正式编译与消费者仍走原链 | 不携带对方的设置、SoundFont、缓存、Undo、编译结果、视图／导航／Mute/Solo 或进程对象。目标视图随普通编辑更新；不承诺不同项目音色或听感相同 |

依据：[SRS 目录](../../Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md) · [不变量](../../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) · [剪贴板与有界事务](../../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) · [Mapping](../../Midora-SRS-Initial-Release-v0.1/09-Curves-Logical-Parameters-and-Mapping.md) · [Arrangement](../../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)。本计划不是规格修订；涉及新的工作流、时间语义、并发或协议，在相应实施前按确认结果先补 ADR／规格记录。未授权不改 SRS 或仓库约束。

**已确认的分歧（原答以 [04 §17](../04-Decisions-and-Preparation.md#c3-questions) 为准）：** D-MI08.a～e 均 A，D-MI09.a、c 选 A，D-MI09.b 选 B。以下各项分别在所属增量接入，不等于 C3a 已提供全部功能。

**非目标：** 不增加整项目导入、独立乐器文件、轨道多选、跨窗口拖放、同窗多项目、剪贴板历史、跨目录／跨用户传输或共享播放。Duplicate、Ctrl+拖动、原地 Move、文本／代码剪贴板不是音乐槽写入。C4 负责最终组合压力；文件拖入、Open With 属 R04／OPEN。

## 2. 交接、顺序与决策门

| 内部增量 | 父任务细分 | 可独立复验的交付 | 前置／已确认决策 | 工程门 |
|---|---|---|---|---|
| C3a 快照、身份与命令合同 | T-MI-09a～c | 以普通 Marker 跑通首个新增类型的跨进程收发；复验旧槽与非时间线选择结果 | C2；[08.d](../04-Decisions-and-Preparation.md#d-mi08-d) A，保留合法缺失身份，不放过损坏引用 | E01～03 |
| C3b 独立事件与参数 | T-MI-09d～f | Conductor、opaque、原始消息、Inst.、整 Lane 和点，三宿主按原能力接收 | C3a；[08.c](../04-Decisions-and-Preparation.md#d-mi08-c)、[08.e](../04-Decisions-and-Preparation.md#d-mi08-e) | E04～06 |
| C3c 乐器与内部结构 | T-MI-09g～i | Definition、SubVoice、映射、表达式、曲线及资源跨项目独立 | C3a；复用 C3b 包装；[08.b](../04-Decisions-and-Preparation.md#d-mi08-b) | E07～08 |
| C3d Segment 与整轨 | T-MI-09j～l | 同 TPQN 完整内容、混合放置、路由与绑定；覆盖无轨目标 | C3b/c；[08.a](../04-Decisions-and-Preparation.md#d-mi08-a) | E09～10 |
| C3e 时间换算 | T-MI-10a～d | 两种模式、换算后检查、损失预审、同 TPQN 回归 | C3a 后可先做纯数学测试；集成依赖 b～d；[09.a～c](../04-Decisions-and-Preparation.md#d-mi09-a) | E11～12 |
| C3f 全入口和切换 | T-MI-11a～d | 隔离目录全命令联调，准备验收样本；按 §10 单次切换普通入口 | a～e、C1 关键门、工作约束一致 | E13～16、UAT-C3 |

每步提交给下一步的是可复验的正式命令和样本，不是仅能序列化的 DTO。每步都要执行 §9 的事务、预算和相关回归；C3f 不集中补写前五步的正确性测试。按 [D-MI07.a A](../04-Decisions-and-Preparation.md#d-mi07-a)，完成前只在隔离开发宿主接线，不给普通程序加临时开关，不轮流用两个槽。

### 2.1 实施前源码核对（5aae1e2）：不能只放开菜单

| 基线入口 | 已确认的限制 → 任务 |
|---|---|
| [能力表与上限](../../../src/midora-core/Midora.Application/MusicClipboard/MusicContract.cs)、[策略](../../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelinePolicy.cs)、[固定布局](../../../src/midora-core/Midora.Application/MusicClipboard/MusicTimeline.cs) | 23 类中仅 4 类有 C2 适配器，`HasTimelineAdapter` 依赖阶段字符串；`MusicCurrent.Timeline` 不是通用对象图。改成按实际种类／子类／目标／版本的明确能力，不能批量改成 C2 |
| [旧对象入口](../../../src/midora-core/Midora.Application/ProjectObjectClipboard.cs)、[文档会话](../../../src/midora-core/Midora.Application/ProjectDocumentSession.cs)、[Segment 转换](../../../src/midora-core/Midora.Application/SegmentConversionService.cs) | 本地 payload 依赖对象会话引用；整条 Logical Track 快照只存来源 Definition ID 等，不含 Definition 内容。跨项目既不能移除旧检查，也不能把读取的来源冒充本地会话 |
| [粘贴请求](../../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs)、[结果选择](../../../src/midora-core/Midora.Application/ProjectClipboardCreatedSelection.cs) | 当前只分派四类时间线，并要求 `PreparedSelection`。结构替换可能保留目标 owner 而非返回音符 ID；不能用伪造的空音符选择来满足检查 |
| [窗口路由](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs)、[候选菜单](../../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs)、[命令快照](../../../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs)、[Inst. 专门入口](../../../src/midora-desktop/Midora.Desktop/MainWindow.InstrumentChangeEditing.cs) | 旧入口用 `_projectClipboard`／`_clipboardDocument`；候选有 `DisableStructureClipboard`、`RejectStructureClipboard` 和仅时间线的 Capture。两套入口要按意图汇合，不能把禁用删掉后继续读旧值 |
| [App](../../../src/midora-desktop/Midora.Desktop/App.xaml.cs)、[隔离入口](../../../eng/C2Candidate/Program.cs) | 当前 `_independentWindows` 影响启动和剪贴板分派。切换必须连同配置、项目写资格、窗口定位、退出清理一起验证；不只删除单实例互斥 |

<a id="matrix-c3"></a>

## 3. 23 类对象矩阵

这是按 [本地枚举](../../../src/midora-core/Midora.Application/ProjectObjectClipboard.cs) 核对的任务清单，不是已实现列表。**每行** 均验 Copy、允许的 Cut、合法／不合法 Paste、重复粘贴、Undo/Redo、取消、换项目及重开；没有独立 UI 的行验旧 API 和共用路由。禁止的操作要能解释原因。列末“可”指 C3e 接入后可用两种时间模式，仍须满足目标校验；“同”指只限同 TPQN，包括选择保留原 Tick 时。

| # | `ProjectObjectClipboardKind` | 来源 → 既有接收语义及必须验证的字段 | 接入／不同 TPQN |
|---|---|---|---|
| 01 | `LogicalNotes` | 逻辑 → 逻辑／Direct；相对起止、Key、力度；转 Direct 的释放力度为 0 | C2 回归／可 |
| 02 | `DirectMidiNotes` | Direct → Direct 保留释放力度和适用顺序；转逻辑只取共同字段，非零释放力度损失沿用确认 | C2 回归／可 |
| 03 | `DirectMidiEvents` | MIDI → MIDI；CC、两种压力、PB、PC 等按 Kind、选择号、数据与顺序。独立 raw Note message 不伪造 Gate；包装成员见 09 | C2＋b／可，部分成员按 08.e A |
| 04 | `SubVoiceTimelineEvents` | 模板音符或独立事件 → 合法 SubVoice；音高跟随、Gate、Bank 两分量及存在标志、RPN/NRPN、Bend Range 等；不跨成 Segment 音符 | C2＋b／独立值可 |
| 05 | `OpaqueMidiEvents` | 原有列表／选择 → MIDI；Meta 类型、SysEx 形态、原始字节、相对时间与 order；不是数值 Lane | b／仅换外层 Tick |
| 06 | `ConductorEvents` | Tempo、拍号、调号、普通 Marker → Conductor；不含 Project End；特殊起点保护 | a＋b／可 |
| 07 | `LogicalParameterLaneContent` | 点 → 明确已有 Lane；保留 Step、原值和相对时间，不创建或替换参数定义 | b／明确配对后可（09.a A） |
| 08 | `LogicalParameterLane` | 整 Lane → 已绑定的逻辑 Segment；含空 Lane，禁止覆盖已存在的同参数 Lane | b／明确配对后可（09.a A） |
| 09 | `InstrumentChanges` | 完整 Inst. → MIDI 或 SubVoice；显式组与成员对应，同宿主和跨宿主分别验 | b／完整值可 |
| 10 | `Segments` | 旧逻辑 Segment 载荷 → 统一放置；隐藏值、空／断裂 Lane 不丢 | d／无参数 Lane 才可（09.a A） |
| 11 | `MidiSegments` | 旧 MIDI Segment 载荷 → 统一放置；双 Note order、raw、opaque、显式包装和尾空白 | d／可 |
| 12 | `ArrangementSegments` | Arrangement 实际混合入口 → 主轨、相对轨距、最早时间锚，逐目标调用同一损失审查 | d／全部来源合格才可 |
| 13 | `LogicalTrack` | 整轨 → 新轨；名称、ColorOverride、Usage、Definition、参数引用、全部片段；允许合法空壳 | d／同 |
| 14 | `PureMidiTrack` | 整轨 → 新轨；名称、颜色、Root 子集、Channel Mode、完整有序内容，可为空轨 | d／可 |
| 15 | `EventInstrument` | Event Instruments → 新 Definition；包括未引用的自有对象，不附带 Usage／Track | c／同 |
| 16 | `SubVoice` | 选定乐器 → 目标乐器的新声部；音符、事件、映射、曲线、初始状态、显式包装、必要依赖；不反向附带外部路由（08.b A） | c／同 |
| 17 | `LogicalParameterDefinition` | 目标乐器新增定义；类型、合法／显示范围、默认值、Enum 模式及明细；不收集所有使用者 | c／同 |
| 18 | `LogicalParameterMapping` | 选定目标 Mapping → 替换配置与步骤；保留目标参数、SubVoice 和 MIDI 路由，不冒充创建一条路由 | c／同 |
| 19 | `MappingChain` | 替换明确目标链，保留目标 owner；步骤顺序、启用状态、引用；不能 Cut 强制 owner | c／同 |
| 20 | `MappingStep` | 在目标链指定位置插入一步，保留设置和依赖；不是替换整链 | c／同 |
| 21 | `MappingFunction` | 目标乐器新增唯一命名函数；ABI v3、表达式、复核依赖；不重绑已有引用 | c／同 |
| 22 | `ValueCurveContent` | 曲线点 → 明确相同 MIDI target 的目标曲线；时间、值、插值类型，不转成离散参数 | c／同 |
| 23 | `EnvelopePreset` | 目标乐器新增；所有阶段时长、数值及 Release，检查 Per-Note Instance Isolation | c／同 |

<a id="c3a"></a>

## 4. C3a｜从时间线值扩展到完整音乐快照

1. **T-MI-09a 能力与对照。** 固定 [C2b §2 的 2/2/2 字节向量](../../Midora-C2b-Music-Verification-2026-12-14.md)、[C2c 事务](../../Midora-C2c-Clipboard-Transactions-Verification-2026-12-14.md)、[C2d §3～4 的未测项和性能条件](../../Midora-C2d-Candidate-Verification-2026-12-14.md)。给 §3 每行登记来源入口、可剪切条件、目标、坐标系、内容版本、确认请求、选择结果及拒绝理由；新增枚举漏登记即测试失败。区分有入口、仅旧 API、可解析但目标非法。先以两进程复制同 Tick 的两个不同普通 Marker，关源、粘贴、清槽、撤销重做，贯通第五种载荷。
2. **T-MI-09b 独立版本与资源。** 在 [单槽](../../../src/midora-core/Midora.Application/MusicClipboard/MusicSlot.cs)、[编解码](../../../src/midora-core/Midora.Application/MusicClipboard/MusicCodec.cs)、[额度](../../../src/midora-core/Midora.Application/MusicClipboard/MusicStorageBudget.cs) 上扩展，不新建索引或借用 `.midora` 整包。先增补 ADR：协议／数值／能力三轴、摘要头、稳定类型码、根和依赖目录、各节顺序／计数／字节长度／页摘要、字符串规范、数值域、引用与版本拒绝矩阵。C2 基础内容能用原布局就保持原字节，新能力显式区分；旧版不懂新代时拒绝而不是降级或自动删文件。C1 合成图不是正式格式。记录新旧读写、Clear、覆盖已知不兼容和未知文件保留的测试证据。
3. **T-MI-09c 有界重建。** 先建按正式来源次序排列的根、所属关系和必要引用表；后写分页内容及变长字节。对象身份以来源会话内的类型／owner／稳定 ID 去重，线上引用用受检的代内键，不以名称、集合枚举顺序或 CLR 序号作协议。先验证类型、所属、唯一性、边界、计数、完整性和可达性，再按目标分配次序生成新 ID 并回填引用。合法断裂标记和坏链接不能混同（08.d）。不接受文件路径、任意反序列化对象、可执行代码或目标分配器指令。不将百万事件全放字典；连续区间和分页映射分开处理，非连续关联使用有界排序／归并。
4. **结果合同。** 同一活动文档才可依据可验证的本地来源沿用允许的外部引用；同进程换项目、重开同路径、Save Copy 后另开、另一实例 ID 恰好相同都按外来快照。磁盘中的会话号不能单独授权访问本地对象。区分新增根、替换现有对象、时间线幸存集合、无变化；结构命令不强制伪造 `PreparedSelection`，时间线仍严格核对选择。禁止在正式 Apply 时首次读取共享文件或再分配未预检的大对象图。

**退出条件：** 新旧版本固定字节、跨进程 Marker、恶意／损坏尾页、目标 ID 不足、旧代读取中清空、取消及原有四类对照均有可复跑结果。其余类型不因通用格式建立而显示可用。

## 5. C3b／C3c｜独立事件、参数与乐器

<a id="c3b"></a>

### 5.1 C3b｜不需要整件乐器的编辑

- **T-MI-09d 普通事件。** 对照 [Conductor 与参数](../../../src/midora-core/Midora.Application/ProjectObjectClipboardAdditional.cs)、[Pure MIDI](../../../src/midora-core/Midora.Application/ProjectObjectClipboardPureMidi.cs) 和 [冻结器](../../../src/midora-core/Midora.Application/MusicClipboard/FrozenMusic.cs)。普通 Marker 可同名同 Tick 共存；Tempo、拍号、调号的同类冲突按正式编辑顺序解决；Tick 0 Tempo／拍号不得被 Cut 删除，混入 End 不可忽略。opaque 保留二进制，不解析或重写内部时间；单条跨页按总预算校验，不能按声明长度先分配。逐类覆盖未配对的 raw Note message 和复合事件，区分独立编辑能力与父对象保真，不能提升为配对音符。保留 PB、偏移 CC、Bank 部分字段的存储域及空值；禁止靠显示文本还原。
- **T-MI-09e 包装。** 对照 [专用命令](../../../src/midora-core/Midora.Application/ProjectObjectClipboardInstrumentChanges.cs) 和 §8.55、§16.35。独立组按既有命令在目标建立新组，Direct 是 CC0→CC32→PC，SubVoice 是完整 Bank→Program；先于该 Track 同 Tick NoteOn。父对象快照只携带一份 raw 和显式关联，重映射成员，不再合成一套消息。校验成员同 owner、同 Tick、目标、唯一归属；只在最终态判碰撞和解组。目标已有组被 raw 部分替换时不删幸存成员。导入未包装消息不得推断成组。来源部分选择依 08.e；混选保留 For Notes／Events／Instrument Changes 的明确分区。
- **T-MI-09f 参数配对。** 同项目独立参数仍按 exact target，整 Lane 与点集合分流。跨项目先列来源参数、类型和实际值域，按源参数及目标 Definition 去重，要求明确选择目标；同名同号也不预选。依 08.c 判断可接受值域，取消、缺项、重复占用及目标结构变动均不提交。复用到 C3d 含参数的片段；不把保留的断裂数据视作正常配对。Logical Parameter 仍只允许 Step；Value Curve 不受此约束。未决定加强的历史 Linear 底层约束不在此处顺便改写。

**退出条件：** 逐宿主对比普通点、复合组、父对象包含的成员；确认一条消息不被复制两次。跨项目模板独立值仍遵守 [C2b 目标模板限制](../../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelinePolicy.cs)，同文档原命令的自动扩长和 Undo 不回退；对照 §18.4.4 明确适用范围，新增宿主规则若需改变此边界先记录差异。

### 5.2 C3c｜按复制的根决定带走什么

- **T-MI-09g 依赖资源。** 先实现参数定义及枚举项、Envelope、Mapping Function 的独立副本；从 [结构命令](../../../src/midora-core/Midora.Application/ProjectObjectClipboardInstrumentStructure.cs) 提取可复用的值与校验。名称按原规则处理，唯一约束生成合法副本名，重名不代表同一对象。ABI v3 在接收端重新核对白名单、8,192 scalar／512 node／64 depth 与推导出的 Context；旧自由代码、伪造依赖或超限均不得激活。读取阶段不执行表达式、加载外部程序集或复用源编译委托。
- **T-MI-09h 局部结构。** 依 [Chain 和曲线命令](../../../src/midora-core/Midora.Application/ProjectObjectClipboardSubVoice.cs)，单独粘贴 Parameter Mapping 保留目标路由，只替换舍入、溢出和步骤；替换非空链／映射须先确认。单步为插入。跨项目步骤引用参数、Envelope、Function 时带必要的独立副本；不把源路由当作步骤依赖。保留禁用步骤、顺序和可选 owner 的缺省状态。§9.1.5 允许的目标语义不兼容仍交编译诊断；不可把“项目暂时编译失败”等同于传输损坏。强制映射不可剪掉；可选 Mapping 的 Cut 只删除正式命令允许的 owner。
- **T-MI-09i 容器。** [整 SubVoice](../../../src/midora-core/Midora.Application/ProjectObjectClipboardSubVoiceDefinition.cs) 复制自己的 Note、事件、曲线、映射、Initial State、覆盖值、包装与被引用资源；不反向附带外部 Parameter Mapping，摘要列出未随行路由数（08.b A）。不能因导入而替用户打开隔离、改 Root Note、Loop、Pre-Roll 或删除其他声部。[整 Definition](../../../src/midora-core/Midora.Application/ProjectObjectClipboardEventInstrument.cs) 复制包括未被引用资源、全部 SubVoice、参数与完整路由、生命周期、颜色在内的自有内容，不带 Track/Usage。整轨所需 Definition 复用此计划。不能把当前给本地复制用的临时 Project 当传输模型。

**退出条件：** A 的两条映射共同引用一个函数，B 已有同名函数。一次粘贴只新增一份共同函数，修改副本只影响本次引用；再次粘贴再建独立一份。检验被引用对象删除限制、已有损坏引用（08.d）、隔离关闭、CC91/93 禁入 SubVoice、取消替换和重开后的 ID／引用。

## 6. C3d｜Segment 与整轨

**T-MI-09j 统一片段快照。** [现有准备逻辑](../../../src/midora-core/Midora.Application/SegmentConversionService.cs) 已接收 `Segments`、`MidiSegments`、`ArrangementSegments`，实际 Arrangement 用最后一种。把外来快照适配为已验证值，不绕过旧会话检查，不给另外两种旧 API 补造菜单。记录最早 start、主源 Track、相对全局轨距、每段的 start／length／content offset、所有隐藏内容、空 Lane 和尾空白。主对象不是最早对象也要对齐正确。最早 start 对齐编辑线或 Paste Here，目标轨道不够、越界、未绑定却接收内容、段间或与既有段重叠，一项失败则整次不变；不找别的位置。

**T-MI-09k 按目标处理。**

| 操作 | 目标和内容 |
|---|---|
| 同类型 Segment → 现有 Track | 沿用目标绑定。跨项目逻辑参数依 08.c/d，既有不适用数据单独验证；MIDI 保留导入重复、不同起点同 Key、NoteOn/Off 独立顺序、释放力度、raw／opaque 与包装 |
| 跨类型或混合 Segment | 复用 [损失审查](../../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentConversion.cs) 与 §20.6.14；全选区一次汇总空 Lane、参数点、Channel Event、opaque、非零释放力度、转换精确碰撞和受影响包装。包装数单列，不把成员再计为新事件。转成逻辑不编译源，转成 MIDI 不展开乐器；共同音符包括裁剪外部分。拒绝或修订过期不发布 |
| 同一会话完整轨道 | §24.8 既有显式 Usage／Root、空白独立和 Fixed 匹配行为保持；不能以跨项目一律新建覆盖本地规则。未绑定空壳不得借粘贴引入内容 |
| 跨项目完整逻辑轨 | 非空轨重建 Usage→Definition，带所有片段及引用；共享同一 Definition 的两个不同 Usage 不能合并。复制共享组中一轨不顺带复制兄弟。未绑定空壳仍无绑定 |
| 跨项目完整 MIDI 轨 | 每个被复制的源 Root 默认对应一个新 Auto Root，保留 Channel Mode、轨道色和顺序；不同来源 Root 即使同名也不能合并，不隐式加入同 Port.Channel。整轨从项目 0 保持布局，不把首段移到编辑线 |

**T-MI-09l 位置与身份。** [轨道头](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的 `CopyArrangementHeader` 取单个 Track，逻辑头可走 `CreatePasteLogicalTrackIntoUsageCommand`，MIDI 头会把目标 Root 传入，不能直接拿来做跨项目默认路由。按 08.a 处理位置、空项目和显式目标。保留唯一全局顺序、Usage／Auto 连续块；不能为满足连续性擅自重排已有轨。中途失败不得留下孤立 Definition、空 Usage、空 Root 或多余历史。

**退出条件：** 覆盖空目标、主轨之前的负相对轨距、跨类型损失取消、同名同号误配防护、单轨与共享子集。现有 UI 不假设能框选多个轨道头；以工程根集合验证 A/B 同 Usage、C 独立 Usage 共用同 Definition，以及同 Root 取两条漏一条时的关系。源 Fixed 成员不相邻且转 Auto 后无法兼顾全局次序的集合，不得静默重排；若未来新增多轨入口另定规则。

<a id="tpqn-c3"></a>

## 7. C3e｜跨 TPQN 的时间合同

**T-MI-10a 资格和入口。** 先按整份内容检查 §3 矩阵，不能只看最外层类型或先删字段。等 TPQN 走原路径，不重排、不弹换算提示。不同 TPQN 默认保节拍，可明确保原 Tick，仅在可换算且 TPQN 不同时提供相邻的保留原 Tick 变体，不记忆模式（09.c A）。包含完整乐器、SubVoice、Mapping、Loop、Pre-Roll、Envelope 等复杂依赖时，两种模式都整次拒绝并说明可改复制裸音符。逻辑片段及参数裁定见 09.a。旧 [策略](../../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelinePolicy.cs) 有直接比较 TPQN 和原 span 的检查；把源范围合法性与换算后目标范围拆开，不能用尚未换算的跨度错误拒绝或授权。

**T-MI-10b 精确算术。** 设源／目标 TPQN 为 S、D（当前均为 1～32,767），定义 `Q(x) = RoundAwayFromZero(x × D / S)`，仅半值远离 0，其余取最近整数；原 Tick 模式为恒等。用宽整数商余数处理负中间量和边界，单独用任意精度整数做测试对照。先减锚再换算，不用浮点累计，不对已换算的 Gate、时长、相邻 delta 或目标光标再取整。对每个边界和最终加法、结束 Tick、分配器与顺序号做受检运算。

- 独立点取最早源 Tick 为 0；目标时间为 `落点 + Q(相对时间)`。音符先换算 start、end，再取 `max(1, end′ − start′)`；重验实际终点与宿主边界。越界不能靠截断、整数回绕或丢对象解决。
- 整轨以 Project 0 为锚，片段集合以最早 start 为锚。**统一时间点投影：** 令 s 为相对段起点，e 为相对段终点，o = s − ContentOffsetTick（可负，仅作中间值）。新段位置为落点 + Q(s)，长度 Q(e) − Q(s)，新内容偏移 Q(s) − Q(o)。内容局部边界 u 投影成 Q(o + u) − Q(o)。同一绝对位置只计算一次；不能分别缩放偏移、长度和局部 Tick 后再相加。检查实际 crop 前后归属、Note 跨界与相邻段关系，按 09.b B：显隐变化列明数量、明确确认后才允许；零长段仅在不会重叠或越界时确认后延至 1 Tick，不推移邻段；其余冲突拒绝。
- opaque 只调整外层 Tick。Conductor 不缩放 BPM、拍号分母、调号或文本。完整 Inst. 的所有成员共用一个落点；原始数据以及表达式内部数字不作为时间重写。

**T-MI-10c 碰撞。** 固定来源正式顺序作为取整后同 Tick 的先后依据，跨页结果与单页一致。裸音符同 start＋key 已有占位优先、后来者删除；事件按正式目标后来者覆盖；普通 Marker、opaque 和原始非标量消息不能误套标量去重。整段／整轨同型复制保留原有导入重叠，只有换算新造成的不同源时间冲突才按规则处理：先区分原本同时间的记录组，再按源次序裁决新冲突，保留胜出组内原顺序；跨类型转换按 §20.6.14 单列损失。先算最终幸存 raw，再校验包装。若遇既有规则未定义的混合顺序或可听歧义，先留对照样本、记录规格差异，不静默拍板。

**T-MI-10d 预审。** 显示两侧 TPQN、模式、有效落点，交易内复用同一份换算与损失摘要；需要确认时一次给出总量和少量定位样例，绝不为每个碰撞弹窗。用户换模式后按原数据重算，不能按上次结果反推。确认后同一目标修订只提交一次，Redo 不再询问或换算。

| 可复算测试（独立音符的相对坐标含 0 锚） | 预期 |
|---|---|
| 480→960，落点 1,000，音符 [0,120)、[240,300) | 保节拍 [1000,1240)、[1480,1600)；原 Tick [1000,1120)、[1240,1300) |
| 960→480，音符 [1,4) | [1,2)，Gate 1；若单独舍入 Gate 3 会错误得到 2 |
| 960→480，音符 [1,2)，无目标占位 | start 和 end 同为 1，最小 Gate 1；与整个 Segment 缩成零长度的情况分开验证 |
| 960→480，Tick 1 与 2 各一条同 Key 音符／同目标 CC（分两次操作） | 均投影到 Tick 1。无旧占位时留先音符、后 CC；不同 Key、不同 CC、两个普通 Marker 不应相互覆盖 |
| 960→480，段 s=1、e=7、offset=2，局部点 u=2 | 按上述投影 o=−1，Q(o)=−1，新段 [1,4)、offset=2，点仍在内容窗口起点；单独换 offset 会算成 1 |
| 32,767↔1、接近 long.MaxValue、跨 4,096 页边界、前后相邻段 | 合法值与整数对照相同；越界或结构冲突全批不变，不能只交付前几页 |

## 8. C3f｜把全部命令接到同一个槽

- **T-MI-11a 上下文。** 对照 [主窗口](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml)、[命令](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs)、[目标](../../../src/midora-core/Midora.Application/ProjectClipboardPasteTarget.cs) 和 [工作区事务](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.MusicClipboard.cs)。查所有读写旧 payload、写系统文本摘要、候选硬禁用和绕过入口。Edit、Ctrl+C/X/V、右键、Paste Here、浮动工具、对象列表、Inst.、轨道头／空处、乐器栏／结构列表及 Conductor 走同一能力判定。保留常规文本、代码、只读信息、只读 All Tracks 的边界。不能仅按主选中项过滤异类，分区命令只作用于明示类型。播放期间允许 Copy，不允许 Cut／Paste。
- **T-MI-11b 查询和确认。** 菜单只异步查固定头与轻量上下文，不取大租约、遍历百万项或让悬停触发 I/O 风暴。冻结来源或目标会话、发布修订、选择修订、活动工作区、owner、Lane、插入索引、未吸附的原落点、所见代和模式。菜单过期不擅自使用新内容；接收已取得正确代后，换代／清空不打断已开始的粘贴。确认框不持协调锁，返回时复验上下文。
- **T-MI-11c 提交和反馈。** 复用 [复制请求](../../../src/midora-core/Midora.Application/MusicClipboard/MusicCopyRequest.cs) 的一次性语义；对真正有变化的目标用一次正式命令连同依赖、选择和失效范围交付。新根选中新副本，不顺带选自动依赖；替换保留合法目标，Undo 恢复原选择，Redo 只读已提交结果。进度区分读取、配对／准备、提交、刷新。弹窗与状态说明出错对象、阶段、是否已复制／已删除／已粘贴及可行下一步，不展示内部 ID。
- **T-MI-11d 交付。** 在独立根生成三份可丢弃样例和重建说明，按 §9 逐项核销后再按 §10 决定普通入口切换。清理旧 UI 读写路径不等于删除本地事务、Duplicate 或拖动仍依赖的内部工具。禁止“共享失败就退到本机上一份”。

### 8.1 每个增量共用的失败矩阵

| 时机／故障 | 必须能观察到的结果 |
|---|---|
| Copy／Cut 选区混入非法对象、引用或删除条件不合法；冻结、预算、写页、回验、切换前取消或源已变 | 不删源，不发布残缺代，不改源历史；本操作不替换当前槽，不覆盖其他实例的新写入 |
| 原子发布结果不确定 | 先按现有协议核实；仍不确定则明确告知，不删源、不盲目重试、不宣称旧槽必然还在 |
| 已确认发布后删源失败、源关闭或已变 | 报“已复制，未剪切”，不回滚公共槽，不对后来修订执行原删除；成功 Cut 的 Undo 独立且不写槽 |
| 尚未取得所见代即被替换、版本不兼容、尾页损坏、依赖冲突、用户取消 | 不改目标、分配器、选择和历史；刷新说明后由用户重试。不得自动重读最新代或撤销他窗 Cut |
| 已持有旧代，另一进程 Clear／Copy、退出或异常终止 | 已开始的接收按原代完成或由本任务取消；仅非当前且无人使用的已知代可回收，释放后历史可独立重做 |
| 确认期间换 Tab／目标变更、工作文件不足、最后一页溢出、后端准备异常 | 丢弃本次暂存，不出现半条轨、空 owner、断组或部分选择；释放此次租约、预约及临时文件 |
| 合法碰撞导致无变化；或已提交后 UI 刷新失败 | 无变化不造空 Undo；提交后刷新失败需说明已提交，重建目标投影而非重放命令 |

<a id="gates-c3"></a>

## 9. 工程验证与预算

遵守 [共同验证门 §5](00-Execution-Plan.md) 和 [测试分组](../../../eng/Testing/README.md)。**下表是验证要求，实测范围另见 [§11](#c3a-report)。** 每步运行对应 Release 构建、单测、负例和独立进程收发；跨进程用真实 ProgramRoot、独立文档和正式命令，不伪造同会话。WPF／音频相关测试显式传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。不弹窗口、菜单、写系统剪贴板、发按键或播放；实窗／真实音频单列，须当次另获授权。已跳过、未测及基线异常不能记为通过。

| 工程门 | 必测样本／断言 | 建议扩展位置 |
|---|---|---|
| E01 | 枚举 23/23，所有旧 Copy、Cut、Paste、禁用原因，命令查询不读页；同文档、换项目、重开、另一实例同号 ID | MusicTimelineTests、ProjectClipboardPasteTargetTests |
| E02 | C1 fixture 拒绝、C2 旧正式向量、C3 固定向量和版本组合；未知类型、重复目录、越界偏移、截尾、伪造摘要后非法引用／顺序均失败 | MusicCodecTests、MusicSlotTests |
| E03 | Marker 纵切；两个写者用不同值、读者持旧代、逐发布屏障终止／取消、超额保旧、失效清空、权限及异根隔离 | [进程探针](../../../eng/CoordinationProbe/MusicProbe.cs) |
| E04 | 四种 Conductor、起点、End、同 Tick Marker；raw 未配对消息、CC／PB 极值、长 opaque 零字节／跨页／尾部取消、旧重复不受影响 | ProjectObjectClipboardPureMidiTests、ConductorPagedContentTests |
| E05 | 2↔3 成员包装两方向、被替换／部分选择、重映射后无重复、顺序及幸存集合、保存重开和 Undo | InstrumentChangeTests、InstrumentChangesPersistenceTests |
| E06 | 整 Lane／点／空 Lane、值域不兼容、断裂、同名异义、取消手动配对、不同宿主、不能用 ID 猜目标 | ProjectObjectClipboardTests、ClipboardSelectionRoutingTests |
| E07 | 同名不同资源、两处引用去重、第二次 Paste 隔离、非空替换取消、强制链禁止剪切；旧 ABI 和越界语法拒绝 | ProjectObjectClipboardTests、Mapping Function 既有白名单门 |
| E08 | 单声部 vs 整乐器、显式包装和未用资源、初始状态、Loop／Pre-Roll、隔离与依赖限制，断裂不误连 | ProjectObjectClipboardTests、ProjectMappingFunctionEditCommandsTests |
| E09 | 混合轨距、主轨非最早、目标不足、裁剪与隐藏、重叠、单次损失确认、放弃和历史 | SegmentConversionServiceTests、SegmentConversionPlacementAndHistoryTests |
| E10 | 同源共享／非共享、Auto／Fixed／同通道路由、空壳、空目标、非连续 Fixed、颜色、全局顺序、删除末成员与重做 | ProjectObjectClipboardPureMidiTests、ProjectObjectClipboardTests |
| E11 | §7 全部向量、精确整数随机对照、同 TPQN 等价、不同分母、零长、隐藏及溢出；拒绝项在原 Tick 下仍拒绝 | 新增时间换算与结构投影测试 |
| E12 | 换算后同键碰撞、原重复和新冲突并存、正式顺序、跨页、多次操作结果、最小 Gate、不同 BPM、任一失败不部分提交 | MusicTimelineTests、InstrumentChangeTests、SegmentConversionServiceTests |
| E13 | 全部入口同一能力；焦点、菜单代、选区快照、分类子命令、模态与播放门、文本隔离、历史独立、重复打开定位不回退 | MusicCandidateIntegrationTests、ClipboardSelectionRoutingTests、SegmentConversionRoutingTests |
| E14 | 正式 40 万／百万、页边界、结构深度、共享依赖高扇出、长字段和并发取消；时间／内存／磁盘与释放 | [负载](../../../eng/CoordinationProbe/MusicLoadProbe.cs)、InstrumentChangesA2bPerformanceTests、SegmentConversionPerformanceTests |
| E15 | 目标保存／重开、Undo/Redo、Full/Incremental、source trace、同 Tick MIDI 与 SMF 顺序；比较等价目标手工构造结果，不拿不同项目音色比字节 | Application、Persistence、Compiler、MIDI 相关套件 |
| E16 | 普通入口与隔离候选差异、启动所有权、系统前台定位退路、实例退出、旧本地复制回归及 C1 各门复核 | MusicCandidateSampleTests、Desktop 原回归、C2a §1、C2d §3 |

### 9.1 性能和停止条件

- 区分三种预算。[现有音乐槽常量](../../../src/midora-core/Midora.Application/MusicClipboard/MusicContract.cs) 为页上限 1 MiB、最多 524,288 页、快照 16 GiB、共享配额 32 GiB、余量 64 MiB；不能据此声称复杂图已实测到上限。单次编辑按 INV-096：4,096 记录／页、每 256 条检查取消，working 和 resident staging 各 64 MiB，owned spill 16 GiB，候选和结果各不超过一亿条。新目录、引用、字节串、排序和校验均独立计账并纳入总量，不能每个子对象重置预算。正式额度调整须先有证据。
- 已发布音乐槽及索引在 `Data/SharedClipboard`，传输准备区在 `.tmp/SharedClipboard`，编辑 spill 在 `.tmp/CompilerRuns` 自有 run。测试用独立根；菜单关闭、任务结束、异常、释放历史和关窗后分别核对资源。当前快照和被读者锁定的旧代不是垃圾。
- [C2d §4 基线](../../Midora-C2d-Candidate-Verification-2026-12-14.md)：百万共享 Paste 完整读到 284～342 ms，至目标准备累计 18.50～22.28 s；采样进程树私有字节峰值 4,330 MiB。不是 UI 延迟，也不是 C3 合格阈值。保留四类原路径对照；规模 0/1/4,095/4,096/4,097/40 万/百万，分稀疏、密集、重叠、空段、多轨、复杂引用分别测。比较同数据同进程数的首轮和重复轮，报告阶段耗时、样本数和尾延迟、分配／存活、工作集／私有字节、句柄、峰值 spill、取消响应和关闭释放。未测真实 UI 就不填 UI 耗时。
- 实验沿用更严的 C2d 保护：所有参与进程同时采样，工作集或私有字节合计触及 6 GiB、系统可用物理内存低于 2 GiB，或持续异常增长时提前停止**自建探针** ，保留中止证据；不要等到仓库 9 GiB 警戒线。工程负载不能关闭用户进程、消耗真实磁盘到满或擅自重启／注销。

## 10. 交付门与人工验收

### 10.1 普通入口的单次切换

1. C3a～e 始终保留普通入口的原行为。C3f 先在独立可丢弃 ProgramRoot 验完 23 类路由、老能力无回退、全阶段故障矩阵和正式预算，确认无旧内存槽旁路。交付前在本页逐项记录 E01～16 的通过／失败／未测、证据链接、影响和处理。
2. 对照 [C1 §10.3](06c-Multi-Instance-Foundation-C1.md)、[C2a §1](../../Midora-C2a-Window-Verification-2026-12-14.md) 及 [C2d §3](../../Midora-C2d-Candidate-Verification-2026-12-14.md) 补核 14 门。同文件写保护、活动数据隔离、完整发布、额度或回收有关键缺口，不切换。区分历史 schema 哈希两项、时序波动、未实际盘满／跨账号／重启／原地换版与本轮新增失败；未授权环境不自动豁免。核对 AGENTS 单实例及目录白名单和 SRS 分阶段要求，需变更仓库约束时先获明确授权。
3. 按 D-MI07.a，只有正式全对象能力就绪、前置门和约束已满足时，才把普通启动与音乐命令一并接入；复测同文件定位、New Window、切项目、旧项目保存、退出和两个窗口的同一槽。不能放行时只交隔离候选，注明阻塞，不能把候选验收写成普通入口验收。C4 再做长会话、系统重启、历史版本和多进程极限组合，不接收 C3 已知错粘／丢数／超预算。普通入口接线不等于发布到 dist。

<a id="uat-c3"></a>

### 10.2 UAT-C3｜一轮两项（待实施后提供样例）

交付时提供明确的构建入口、可丢弃的 `A-480`、`B-480`、`C-960` 三份项目、预置选择位置、预期名称／数量和复位方法。两窗口即可：先 A→B，再将目标换成 C。避免要求手造复杂依赖、配置音色库、查看内部 ID、开多个安装根或人为触发系统故障。下列按已答路径准备，交付样例后才交验。

- [ ] **UAT-C3-01｜同 TPQN 的整轨与依赖。** A、B 中预置同名但不同内容的乐器、相同 Fixed 通道。① 在 A 复制有绑定的逻辑轨，B 粘贴两次，编辑第一次副本的乐器，观察 A、B 的同名原件和第二次副本都不随动；副本内部两处引用仍共同指向本次复制的资源。② 粘贴一条 A 的 Fixed MIDI 轨，检查保留颜色和通道模式、默认独立 Auto，现有 Fixed 轨不变；Inst. 仍显示一行。③ 复制一件 Definition 或单个 SubVoice，关源再粘贴；检查不增加轨道。清槽后 Undo／Redo，保存到样例副本并重开。多根共享子集由 E10 自动验，不要求多选轨道头。
- [ ] **UAT-C3-02｜跨 TPQN 与失败原子性。** 重开 A，在两窗口 A→C 使用 §7 第一组相对起止，目标落点 1,000，无 Snap 干扰。① 默认粘贴，核对起点 1,000／1,480、长度 240／120。② Undo 后按保留原 Tick 再贴，核对起点 1,000／1,240、长度 120／60。③ 换成带 Loop、映射的完整逻辑轨，确认明确拒绝、没有新增轨道或乐器，也没有消耗目标 Undo；同一快照仍能贴到 B。

**记录模板：** 每个增量追加基线、完成／未完成任务、构建与复跑命令、样本、性能、工程门证据、用户原反馈和下一步。返修只重验失败项及受影响邻项。未运行的自动用例和上述两个未勾选项均不得代签。

<a id="c3a-report"></a>

## 11. C3a 实施与工程验证（2026-12-14～15）

**交付边界：** 基线 `5aae1e2`，落实 T-MI-09a～c。[04 §17](../04-Decisions-and-Preparation.md#c3-questions) 8 项原答已归并，未更改用户原文。输入是同一文档修订的一组普通 Marker、同 TPQN 的目标 Conductor 和绝对粘贴点。结果是一份独立快照及各文档自己的编辑／历史；失败是本次命令结果，不进编译诊断。项目格式、普通启动、系统文本剪贴板、编译和音频不变。**这里是应用命令收发；候选窗口未开放 Conductor 菜单，普通入口没有切换。**

### 11.1 工程门与实现

| 门 | 本轮完成及证据 | 不代表 |
|---|---|---|
| E01 | [能力清单](../../../src/midora-core/Midora.Application/MusicClipboard/MusicCapability.cs) 逐项登记 23/23；缺项即测试失败。旧四类与普通 Marker 可收发；非 Marker 的 Conductor、Project End、混选、非法目标和其他未接类拒绝。[事务](../../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs) 区分无变化、时间线幸存者、新增根和保留 owner；全碰撞仍投影空选择，不造 Undo。查询只读索引与固定头。 | 23 类全部可用，或结构类已接入真实菜单。 |
| E02 | [ADR §13](../../Midora-C1-Coordination-ADR-2026-12-14.md)、[对象编解码](../../../src/midora-core/Midora.Application/MusicClipboard/MusicObjectCodec.cs) 与 [字节负例](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Markers.cs)：新旧正式代共用一个槽；C1 只限显式试验。错误版本、未知类型、目录错位／重复、非法归属、错误顺序、坏 UTF-8、截尾、重新计算摘要仍非法的内容均被拒绝。已知但目标不兼容的代可由新 Copy 替换；未知代不清空、不覆盖、不回收。 | 已用历史发布的 exe 做原地换版。 |
| E03 | [进程场景](../../../eng/CoordinationProbe/MarkerProbe.cs) 使用同 Tick 不同文本、倒序选择和独立文档。关源再贴、清槽后撤销重做、剪切源历史、两写者不同内容、持旧代跨替换和清空均通过。9 个屏障逐点终止自建子进程：Reserved 至 BeforeSwitch 的 6 处保旧，Switched 保新；Reading／ReadComplete 终止读者不破坏并发发布。取消、超额、目标 ID 耗尽、失效清空、尾页错误另有应用测试。 | 已覆盖所有操作系统故障或 C1 全部签收门。 |

- **字节基线。** [C2b §2](../../Midora-C2b-Music-Verification-2026-12-14.md) 2/2/2 的 1,152 B Direct 向量不变。3/3/3 的 0x3001 对照沿用相同固定 scope、代、会话和 TPQN，Tick 11 的 A、B 共 1,280 B，文件 SHA-256 为 `8ED79D0D3712B8DA67BE11F28CEE86313C61928D551F0145A9D6D4D7B414412D`。节 6 单一根区间、节 7 空引用、节 8 分页正文；短文本支持空名、重名、前后空格和跨页非 BMP 字符。点可落在 `long.MaxValue`，不虚构一 Tick 时长。
- **身份与失效。** [槽](../../../src/midora-core/Midora.Application/MusicClipboard/MusicSlot.cs) 用活动文档对象关联的进程内发布凭据识别本地来源；文件中的路径、同号 ID 或会话号都不能单独证明来源。按所见变化号、代和头摘要取得租约或清空，不自动改用新代。重开同路径／副本、伪造来源、重算摘要后重放旧命令按 [身份用例](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Identity.cs) 验证。
- **内存与依赖。** [Marker 冻结和暂存](../../../src/midora-core/Midora.Application/MusicClipboard/MusicMarkers.cs) 对密集选择直接扫有序源，少量选择按 ordinal 排序；不为所有 Marker 建常驻身份字典。暂存复用编辑预算，校验完成后释放共享读租约、独立准备 Conductor 命令，提交和历史不再访问槽。按正式次序分配新 ID 并逐一核对。[结构目录](../../../src/midora-core/Midora.Application/MusicClipboard/MusicObjectGraph.cs) 和 [稀疏身份归并](../../../src/midora-core/Midora.Application/MusicClipboard/MusicIdentityIndex.cs) 已有基础验证；合法缺失与损坏引用分离，缺失号不创建占位对象。结构引用仍是内部合同测试，Marker 文件禁止任何依赖；D-MI08.d 的真实来源证明、提示和取消随 C3b～d 接入。

### 11.2 Marker 负载与复跑

[负载入口](../../../eng/CoordinationProbe/MusicLoadProbe.cs) 以独立 ProgramRoot 和真实文档执行；不显示窗口、不访问系统剪贴板、不播放。TPQN 480；密集 Tick = `i / 128` 向下取整，稀疏 Tick = `i × 480`，名称轮换音符表情、Marker B、空名，目标落点 7。0 拒绝，1／4,095／4,096／4,097／40 万／百万两种分布均通过；4,097 用 4 个子进程，40 万用 2 个，其他用 1 个。每种各两轮 Copy→Paste 以及一次单写者 Cut；检查目标逐条内容、历史计数、清槽及临时文件回收。

| 数量与分布 | Copy 首轮→重复（ms） | Paste 首轮→重复（ms） | Cut（ms） | 进程树采样峰值：私有／工作集（MiB） |
|---|---:|---:|---:|---:|
| 40 万密集 | 1058～1082 → 533～538 | 3339 → 1740～1775 | 3528 | 459／535 |
| 40 万稀疏 | 345～367 → 455～470 | 1615～1647 → 1673～1717 | 2890 | 440／521 |
| 百万密集 | 1456 → 762 | 5694 → 4382 | 7729 | 407／444 |
| 百万稀疏 | 745 → 699 | 4173 → 4054 | 6406 | 431／473 |

- 40 万和百万快照分别为 12,808,976、32,020,736 B。时间是命令开始到完成，不含造样、创建初始选区、UI 或后台编译；区间是两个并发子进程各自的值，不是百分位。每约 40 ms 采样父进程及全部参与者，未触及 6 GiB／系统可用 2 GiB 保护线。样本少，不能外推极端文本、用户硬件或复杂依赖。
- 百万 Paste 的四次累计读完时间 217～245 ms，准备完成 4054～5688 ms；主要成本在目标编辑准备。Copy／Paste／Cut 的工作预算峰值 1／7／6 MiB，临时溢写峰值 0／278／125 MiB。命令及适用的 Undo/Redo 累计托管分配约 78／2386～2387／1995 MiB，强制 GC 后进程托管存活约 101／93／117 MiB，句柄 281～291。累计分配不是常驻峰值；存活数包含仍在使用的文档与历史。采样为本轮阶段读数，后续所见代复核与进度报告收紧后另跑事务回归，未重新计时。

```powershell
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~ClipboardSelectionRoutingTests"
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --transactions
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --timeline
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --music
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --marker-load
```

### 11.3 结果与交接

- Release 应用层全套 **1,429／1,429**（4 分 3 秒），桌面剪贴板路由专项 **39／39**（31 秒），均无失败或跳过。包括 [原槽 ACL、异根及在读保护](../../../src/midora-core/Midora.Application.Tests/MusicSlotTests.cs)、短选区、65,537 次跨排序分块的稀疏身份复用和释放、相同可见摘要下的旧命令拒绝。桌面不是全套，也未做可见窗口验收。
- 首次应用全套 1,425 通过、1 失败：`BusySourceDuringFinalCheckCannotBlockOrPublish` 在测试屏障等待模拟编辑线程 10 秒超时，尚未进入产品的最终修订检查。将测试里的并发编辑改成独立长任务，不依赖线程池恰有空闲，超时、预期拒绝和保旧断言不变；补入三项边界测试后重跑得到上述全套结果。桌面回归发现的全碰撞空选择刷新遗漏也已修复并复验。
- 四个探针命令均退出 0。`--transactions` 同时覆盖 Marker 和 C2 历史；`--timeline` 验 Direct／Logical／Channel／模板音符／模板点关源收发；`--music` 是 **C1 合成对照**（含四进程 100 轮竞争），不能代替正式对象压力数据。参与者被按计划终止属于故障注入，不是正常退出证据。
- **未测／后续：** 没有物理填满磁盘、写满 16 GiB 音乐槽快照、跨真实用户或重启、旧发布版本换装、真实窗口及音频验证。未签收 C1 全门或 C3 整体。下一步 [C3b](#c3b) 接 Conductor 其余类型、独立消息／包装和参数；结构依赖、跨 TPQN、统一入口按 C3c～f 推进。C3a 无单独人工清单，§10.2 两项留到 C3f。
