# C3｜复杂音乐对象、跨 TPQN 与统一粘贴入口

细化日期：2026-12-14。源码基线：`5aae1e2`。**状态：[C3a](#c3a-report)、[C3b](#c3b-report)、[C3c](#c3c-report)、[C3d](#c3d-report)、[C3e](#c3e-report) 已实施；[C3f](#c3f-report) 已完成隔离候选、交付样例；[UAT-C3-01／02 均通过](#c3-accepted)，普通入口不切换。** 承接 R01（P2）及 T-MI-09～11。普通入口仍是单实例；两项 [C2 人工验收](06d-Multi-Instance-and-Basic-Clipboard-C2.md#uat-c2) 仅代表隔离候选。

[总计划](00-Execution-Plan.md) · [父任务](06-Multi-Instance-and-Clipboard.md) · [原需求 §2](../03-Multi-Instance-and-Workspace-State.md) · [C1～C2 设计与交接](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md) · [R27 包装](02-Instrument-Changes.md)

> **用户入口：** [04 §17，C3 修订 1 共 8 题](../04-Decisions-and-Preparation.md#c3-questions) 已逐题确认。C3a～f 已合并完成 [一次人工验收，两项主检查](#uat-c3)，不用逐类验证 23 个枚举。追加任务和问卷见 [§17](#c3-accepted)。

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
| [App](../../../src/midora-desktop/Midora.Desktop/App.xaml.cs)、当时的隔离入口（`5aae1e2:eng/C2Candidate/Program.cs`） | 当时 `_independentWindows` 影响启动和剪贴板分派。切换必须连同配置、项目写资格、窗口定位、退出清理一起验证；不只删除单实例互斥 |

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

1. **T-MI-09a 能力与对照。** 固定 [C2b §2 的 2/2/2 字节向量](../../coordination/Midora-C2b-Music-Verification-2026-12-14.md)、[C2c 事务](../../coordination/Midora-C2c-Clipboard-Transactions-Verification-2026-12-14.md)、[C2d §3～4 的未测项和性能条件](../../coordination/Midora-C2d-Candidate-Verification-2026-12-14.md)。给 §3 每行登记来源入口、可剪切条件、目标、坐标系、内容版本、确认请求、选择结果及拒绝理由；新增枚举漏登记即测试失败。区分有入口、仅旧 API、可解析但目标非法。先以两进程复制同 Tick 的两个不同普通 Marker，关源、粘贴、清槽、撤销重做，贯通第五种载荷。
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

遵守 [共同验证门 §5](00-Execution-Plan.md) 和 [测试分组](../../../eng/Testing/README.md)。**下表是验证要求，实测范围另见 [§11](#c3a-report)、[§12](#c3b-report)、[§13](#c3c-report)、[§14](#c3d-report)、[§15](#c3e-report)、[§16](#c3f-report)。** 每步运行对应 Release 构建、单测、负例和独立进程收发；跨进程用真实 ProgramRoot、独立文档和正式命令，不伪造同会话。WPF／音频相关测试显式传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。不弹窗口、菜单、写系统剪贴板、发按键或播放；实窗／真实音频单列，须当次另获授权。已跳过、未测及基线异常不能记为通过。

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

<a id="budget-c3"></a>

### 9.1 性能和停止条件

- 区分三种预算。[现有音乐槽常量](../../../src/midora-core/Midora.Application/MusicClipboard/MusicContract.cs) 为页上限 1 MiB、最多 524,288 页、快照 16 GiB、共享配额 32 GiB、余量 64 MiB；不能据此声称复杂图已实测到上限。单次编辑按 INV-096：4,096 记录／页、每 256 条检查取消，working 和 resident staging 各 64 MiB，owned spill 16 GiB，候选和结果各不超过一亿条。新目录、引用、字节串、排序和校验均独立计账并纳入总量，不能每个子对象重置预算。正式额度调整须先有证据。
- 已发布音乐槽及索引在 `Data/SharedClipboard`，传输准备区在 `.tmp/SharedClipboard`，编辑 spill 在 `.tmp/CompilerRuns` 自有 run。测试用独立根；菜单关闭、任务结束、异常、释放历史和关窗后分别核对资源。当前快照和被读者锁定的旧代不是垃圾。
- [C2d §4 基线](../../coordination/Midora-C2d-Candidate-Verification-2026-12-14.md)：百万共享 Paste 完整读到 284～342 ms，至目标准备累计 18.50～22.28 s；采样进程树私有字节峰值 4,330 MiB。不是 UI 延迟，也不是 C3 合格阈值。保留四类原路径对照；规模 0/1/4,095/4,096/4,097/40 万/百万，分稀疏、密集、重叠、空段、多轨、复杂引用分别测。比较同数据同进程数的首轮和重复轮，报告阶段耗时、样本数和尾延迟、分配／存活、工作集／私有字节、句柄、峰值 spill、取消响应和关闭释放。未测真实 UI 就不填 UI 耗时。
- 实验沿用更严的 C2d 保护：所有参与进程同时采样，工作集或私有字节合计触及 6 GiB、系统可用物理内存低于 2 GiB，或持续异常增长时提前停止**自建探针** ，保留中止证据；不要等到仓库 9 GiB 警戒线。工程负载不能关闭用户进程、消耗真实磁盘到满或擅自重启／注销。

## 10. 交付门与人工验收

### 10.1 普通入口的单次切换

1. C3a～e 始终保留普通入口的原行为。C3f 先在独立可丢弃 ProgramRoot 验完 23 类路由、老能力无回退、全阶段故障矩阵和正式预算，确认无旧内存槽旁路。交付前在本页逐项记录 E01～16 的通过／失败／未测、证据链接、影响和处理。
2. 对照 [C1 §10.3](06c-Multi-Instance-Foundation-C1.md)、[C2a §1](../../coordination/Midora-C2a-Window-Verification-2026-12-14.md) 及 [C2d §3](../../coordination/Midora-C2d-Candidate-Verification-2026-12-14.md) 补核 14 门。同文件写保护、活动数据隔离、完整发布、额度或回收有关键缺口，不切换。区分历史 schema 哈希两项、时序波动、未实际盘满／跨账号／重启／原地换版与本轮新增失败；未授权环境不自动豁免。核对 AGENTS 单实例及目录白名单和 SRS 分阶段要求，需变更仓库约束时先获明确授权。
3. 按 D-MI07.a，只有正式全对象能力就绪、前置门和约束已满足时，才把普通启动与音乐命令一并接入；复测同文件定位、New Window、切项目、旧项目保存、退出和两个窗口的同一槽。不能放行时只交隔离候选，注明阻塞，不能把候选验收写成普通入口验收。C4 再做长会话、系统重启、历史版本和多进程极限组合，不接收 C3 已知错粘／丢数／超预算。普通入口接线不等于发布到 dist。

<a id="uat-c3"></a>

### 10.2 UAT-C3｜一轮两项（隔离候选，2026-12-17 用户确认两项均通过）

[启动、样例和复位步骤见 §16.1](#c3f-uat)。复验使用同一目录的 `Midora.exe` 和 File → New Window；两窗口先 A→B，再将目标换成 C。不使用 dist，不需音色库。自动验证不替代以下两项。

- [x] **UAT-C3-01｜同 TPQN 的整轨与依赖。** A、B 中预置同名但不同内容的乐器、相同 Fixed 通道。① 在 A 复制有绑定的逻辑轨，B 粘贴两次，编辑第一次副本的乐器，观察 A、B 的同名原件和第二次副本都不随动；副本内部两处引用仍共同指向本次复制的资源。② 粘贴一条 A 的 Fixed MIDI 轨，检查保留颜色和通道模式、默认独立 Auto，现有 Fixed 轨不变；Inst. 仍显示一行。③ 复制一件 Definition 或单个 SubVoice，关源再粘贴；检查不增加轨道。清槽后 Undo／Redo，保存到样例副本并重开。多根共享子集由 E10 自动验，不要求多选轨道头。
- [x] **UAT-C3-02｜跨 TPQN 与失败原子性。** 重开 A，在两窗口 A→C 使用 §7 第一组相对起止，目标落点 1,000，无 Snap 干扰。① 默认粘贴，核对起点 1,000／1,480、长度 240／120。② Undo 后按保留原 Tick 再贴，核对起点 1,000／1,240、长度 120／60。③ 换成带 Loop、映射的完整逻辑轨，确认明确拒绝、没有新增轨道或乐器，也没有消耗目标 Undo；同一快照仍能贴到 B。

**记录模板：** 每个增量追加基线、完成／未完成任务、构建与复跑命令、样本、性能、工程门证据、用户原反馈和下一步。返修只重验失败项及受影响邻项。未运行的自动用例、未经用户确认的人工项不得代签。

<a id="c3a-report"></a>

## 11. C3a 实施与工程验证（2026-12-14～15）

**交付边界：** 基线 `5aae1e2`，落实 T-MI-09a～c。[04 §17](../04-Decisions-and-Preparation.md#c3-questions) 8 项原答已归并，未更改用户原文。输入是同一文档修订的一组普通 Marker、同 TPQN 的目标 Conductor 和绝对粘贴点。结果是一份独立快照及各文档自己的编辑／历史；失败是本次命令结果，不进编译诊断。项目格式、普通启动、系统文本剪贴板、编译和音频不变。**这里是应用命令收发；候选窗口未开放 Conductor 菜单，普通入口没有切换。**

### 11.1 工程门与实现

| 门 | 本轮完成及证据 | 不代表 |
|---|---|---|
| E01 | [能力清单](../../../src/midora-core/Midora.Application/MusicClipboard/MusicCapability.cs) 逐项登记 23/23；缺项即测试失败。旧四类与普通 Marker 可收发；非 Marker 的 Conductor、Project End、混选、非法目标和其他未接类拒绝。[事务](../../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs) 区分无变化、时间线幸存者、新增根和保留 owner；全碰撞仍投影空选择，不造 Undo。查询只读索引与固定头。 | 23 类全部可用，或结构类已接入真实菜单。 |
| E02 | [ADR §13](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md)、[对象编解码](../../../src/midora-core/Midora.Application/MusicClipboard/MusicObjectCodec.cs) 与 [字节负例](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Markers.cs)：新旧正式代共用一个槽；C1 只限显式试验。错误版本、未知类型、目录错位／重复、非法归属、错误顺序、坏 UTF-8、截尾、重新计算摘要仍非法的内容均被拒绝。已知但目标不兼容的代可由新 Copy 替换；未知代不清空、不覆盖、不回收。 | 已用历史发布的 exe 做原地换版。 |
| E03 | [进程场景](../../../eng/CoordinationProbe/MarkerProbe.cs) 使用同 Tick 不同文本、倒序选择和独立文档。关源再贴、清槽后撤销重做、剪切源历史、两写者不同内容、持旧代跨替换和清空均通过。9 个屏障逐点终止自建子进程：Reserved 至 BeforeSwitch 的 6 处保旧，Switched 保新；Reading／ReadComplete 终止读者不破坏并发发布。取消、超额、目标 ID 耗尽、失效清空、尾页错误另有应用测试。 | 已覆盖所有操作系统故障或 C1 全部签收门。 |

- **字节基线。** [C2b §2](../../coordination/Midora-C2b-Music-Verification-2026-12-14.md) 2/2/2 的 1,152 B Direct 向量不变。3/3/3 的 0x3001 对照沿用相同固定 scope、代、会话和 TPQN，Tick 11 的 A、B 共 1,280 B，文件 SHA-256 为 `8ED79D0D3712B8DA67BE11F28CEE86313C61928D551F0145A9D6D4D7B414412D`。节 6 单一根区间、节 7 空引用、节 8 分页正文；短文本支持空名、重名、前后空格和跨页非 BMP 字符。点可落在 `long.MaxValue`，不虚构一 Tick 时长。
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

<a id="c3b-report"></a>

## 12. C3b｜独立事件、Inst. 与逻辑参数（2026-12-16）

**交付边界：** 基线 `ae268b6`，落实 [T-MI-09d～f](#c3b)、[D-MI08.c](../04-Decisions-and-Preparation.md#d-mi08-c)／[08.d](../04-Decisions-and-Preparation.md#d-mi08-d)／[08.e](../04-Decisions-and-Preparation.md#d-mi08-e) 及 [ADR §14](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md)。对象矩阵 01～09 已有同 TPQN 应用命令。普通入口不变；隔离的 C2 桌面只允许原时间线命令，不能剪切本窗口还不能粘贴的内容。配对由回调实际决定，未冒充已交付弹窗；C3f 统一接线后再做 §10.2 的人工验收。

### 12.1 工程门

| 门 | 实现与边界 | 证据 |
|---|---|---|
| E04 | 纯 Marker 沿用原 v3，混合 Conductor 按相对时间、种类及源顺序冻结；保留 decimal Tempo、同 Tick 重名 Marker，拒绝 End 与剪掉必需起点。未配对 On／Off 和同选 Channel 数据仍是 raw，不能变成 Gate。opaque 保持类型、原始字节、order，跨页接收到有界存储后按块写最终数据，不按来路长度直接分配数组。修复编辑 opaque 时丢失无关 Inst. 关联。 | [各类事件](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Events.cs)、[重签非法长度、尾页损坏、取消与回收](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.EventGuards.cs) |
| E05 | 完整组为独立值，按目标重建 CC0→CC32→PC 或完整 Bank→Program，验证同 Tick NoteOn 前序、再次粘贴与最终幸存成员。部分选择只传原始行，Cut 后解组、不删除其他行；完整组与散点混选须分区。父对象复用 raw 序号映射，检查来源、成员目标／时间及唯一归属；坏关联不静默跳过。完整 Inst. 不要求同一源 Definition，同文档允许扩长和 Undo；跨文档不得扩长。普通模板值仍走 C2b。 | [独立组和父对象](../../../src/midora-core/Midora.Application.Tests/InstrumentChangeTests.cs)、[父对象关联](../../../src/midora-core/Midora.Application/InstrumentChangeCopies.cs)、[Format 4 两类包装保存、重开和 Full Compile](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.EventGuards.cs) |
| E06 | 整 Lane 含空 Lane，禁止覆盖；点只入明确的已有 Lane。同文档精确参数，跨文档即使同名同号且只有一个候选也不自动选。按类型、实际值、完整数值／标签表筛选，不 Clamp；同一来源参数和目标 Definition 只问一次、不能合并来源。仅接受 Step，独立参数断裂时拒绝；完整结构的可修复缺失留 C3c/d。 | [配对](../../../src/midora-core/Midora.Application/MusicClipboard/MusicParameters.cs)、[取消、目标修订、配对期间清槽、撤销重做](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Pairing.cs) |

[冻结](../../../src/midora-core/Midora.Application/MusicClipboard/MusicEventWriter.cs) 与 [暂存](../../../src/midora-core/Midora.Application/MusicClipboard/MusicEventStaging.cs) 共用本次编辑预算。传输先验整代，再释放租约、配对、准备原命令、复核文档修订。只有提交产生历史；失败不写编译诊断。父对象本轮核对既有复制与关联重建，不代表整 SubVoice／Segment 已跨项目接通。

### 12.2 静默复验

- Release 应用层全套 **1,454／1,454**（4 分 13 秒，含新增专项 25 项），桌面剪贴板路由 **39／39**，包装持久化 **11／11**。均无失败、无跳过。未执行可见窗口或音频测试。
- [进程探针](../../../eng/CoordinationProbe/MusicEventProbe.cs) 新增 Conductor、opaque、raw、两种 Inst.、点和整 Lane 七组跨进程收发。每组覆盖源剪切、撤销重做、关源、目标粘贴、清槽后撤销重做。`--transactions` 同时复跑原 Marker 及 C2、九个读写屏障故障注入；`--timeline` 复跑原四类五场景；`--music` 为 C1 的合成竞争对照。三个命令均退出 0。

```powershell
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~ClipboardSelectionRoutingTests|FullyQualifiedName~MusicCandidateIntegrationTests|FullyQualifiedName~MusicCandidateSampleTests"
dotnet test src/midora-core/Midora.Persistence.Tests/Midora.Persistence.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~InstrumentChangesPersistenceTests"
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --transactions
dotnet run --project eng/CoordinationProbe -c Release --no-build --no-restore -- --timeline
dotnet run --project eng/CoordinationProbe -c Release --no-build --no-restore -- --music
dotnet run --project eng/CoordinationProbe -c Release --no-build --no-restore -- --parameter-load
```

### 12.3 参数点负载

[负载入口](../../../eng/CoordinationProbe/MusicLoadProbe.cs) 与 §11.2 同一保护和采样方式。TPQN 480，密集 Tick = i，稀疏 Tick = i × 480，值为 i % 128，粘贴落点 7。0 点拒绝；1、4,095、4,096、4,097、40 万、百万两种分布均测。4,097 用 4 个参与者、40 万用 2 个、其他用 1 个；两次复制／粘贴及一次单写者剪切。计时不含造样及初始选区。每次核对历史数量，粘贴后逐点比对时间、值和 Step，复制后检查暂存释放、每种分布清槽回收。区间为并发进程各自的测值，不是百分位。

| 数量与分布 | Copy 首轮→重复（ms） | Paste 首轮→重复（ms） | Cut（ms） | 进程树采样峰值：私有／工作集（MiB） |
|---|---:|---:|---:|---:|
| 40 万密集 | 1087～1219 → 419～512 | 5279～5281 → 2723～2892 | 5447 | 784／870 |
| 40 万稀疏 | 348～358 → 316～318 | 2334～2418 → 2445～2490 | 4361 | 779／856 |
| 百万密集 | 1420 → 919 | 8323 → 5450 | 12376 | 748／774 |
| 百万稀疏 | 1071 → 700 | 5969 → 5538 | 11333 | 716／739 |

- 上表取最终单独复跑，退出 0。40 万与百万快照分别为 12,809,040／32,020,800 B。百万点四次 Paste 自命令开始到读完为 167～314 ms，到准备完成为 5,450～8,313 ms；主要耗时在读完之后的目标编辑准备。Cut 在槽提交前还需准备源端整批删除。不是只计共享文件 I/O，也不是实际窗口延迟。未触发 §9.1 停止条件。
- 百万 Copy／Paste／Cut 的工作预算峰值 3／8／3 MiB，临时溢写峰值 0／386／203 MiB；含适用的撤销重做累计托管分配 102／1,033～1,040／681～688 MiB，强制 GC 后进程托管存活约 127～208／107／176 MiB，句柄 288～305。分配量不是峰值；存活包含项目、选区及适用历史。最初 1 点 Copy 的资源断言发现选取路径保留了索引，已让小来源、整 Lane 和密集选择顺序读取；稀疏大源仍使用有界索引。另将粘贴的枚举定义校验移到每批一次，逐点查有序表。
- 样本是百万整数 Step 点，不代表百万包装、极长 opaque、真实磁盘满、极端结构图、实际音频、所有 SMF 导出或各窗口体验。未写满 16 GiB，也未签收 C1 全部安全门或 C3 整体。下一步 **C3c｜乐器与内部结构**，含依赖去重、表达式与映射、完整 SubVoice／Definition；C3d 实施 Segment 与整轨，C3e 处理跨 TPQN。

<a id="c3c-report"></a>

## 13. C3c｜乐器及内部结构（2026-12-16）

### 13.1 实现与边界

已接通 **T-MI-09g～i，矩阵 15～23** 的同 TPQN 应用命令。沿用共享音乐槽，不接系统剪贴板，不开放普通多实例，未把新结构提前交给只能处理基础载荷的 C2 桌面候选。未改 Project 格式、音频或编译输出规则。详见 [ADR §15～15.1](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md)、[来源冻结](../../../src/midora-core/Midora.Application/ProjectMusicStructureCapture.cs)、[目标事务](../../../src/midora-core/Midora.Application/ProjectMusicStructurePaste.cs)。

| 入口 | 结果和拒绝条件 |
|---|---|
| Event Instrument、SubVoice | 整件复制包含所有自有资源、路由、配置、显式包装，不带 Track 或 Usage；声部只带自身与实际引用（含禁用步骤），摘要给出未随行的外部路由数。跨项目按实际内容边界检查目标模板，不裁剪、不改隔离或模板。 |
| 参数定义、Envelope、Mapping Function | 枚举项重建；独立 Envelope 需要隔离。函数复制及接收均按 ABI v3 解析和推导 Context，旧 ABI、伪造依赖、超限或非法表达式拒绝；[仅检查](../../../src/midora-core/Midora.Compiler/CSharpMappingDraftCompiler.cs) 不生成、缓存或运行委托。 |
| Parameter Mapping、Mapping Chain、Mapping Step | 替换映射不换目标参数、声部及 MIDI 路由；替换链不换所属对象；步骤在指定位置插入。非空替换须确认，强制映射不可剪切。跨项目同次粘贴共享一份依赖，重复粘贴另建，不能靠同号、同名自动绑定。 |
| Value Curve 内容 | 目标一致才可粘贴，保留 Step／Linear 与相对时间；同文档继续校验来源乐器，跨项目不自动扩模板。按正式曲线命令返回幸存点。 |

确认由应用回调承担：非空替换、缺失引用和省略路由不默认批准。合法缺失按类型保留共享关系、分配不被占用的新号，不造占位对象；传输损坏仍拒绝。先查页与依赖，再在独立目录准备，提交时一次替换，失败不消耗正式 ID。仅克隆待编辑的乐器，新建 Definition 时不复制已有乐器或轨道。短系列共用元数据预算，长事件、曲线、包装使用有界页；[包装](../../../src/midora-core/Midora.Application/MusicClipboard/MusicStructureCodec.Voices.cs) 以成员序号验证原值，不能重复生成消息。

**规格差异：** §10.14.5 旧文仍不支持跨乐器复制 SubVoice；按 §20.6 及用户已确认的 D-MI08.b 提供上述受限独立副本。本轮只记差异，未改 SRS。

### 13.2 静默工程证据

- E07／08：[整件与声部](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Structure.cs)、[路由和依赖](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.StructureCommands.cs)、[负例](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.StructureGuards.cs)、[预算与边界](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.StructureLimits.cs) 共 **29／29**。含修改后重签页摘要的非法正文，禁用步骤，4,097 个步骤引用同一函数、128 条短曲线，已有包装与重开，声部恰好容纳与越界 1 Tick，取消、临时预算不足和分配中途 ID 耗尽回滚。绑定轨道的单声部样本在粘贴前／后、Undo、Redo 分别得到 1／2／1／2 个 Note On，正式会话与 Full 指纹、事件数组一致。
- Release 应用层全套运行 **1,480／1,480**，之后增加枚举项校验及最后 3 个用例，改后另跑剪贴板及相关回归 **312／312**（含上述 29 项）。编译器全套 **576／576**、桌面路由 **39／39**、包装持久化 **11／11**。分批统计，不累加。各批无失败、无跳过。
- [独立进程](../../../eng/CoordinationProbe/MusicStructureProbe.cs) 九类均经源 Cut／Undo／Redo、退出源进程、目标 Paste、清槽、Undo／Redo；`--transactions` 同时复验旧类型、Marker 竞争及故障屏障。`--music`、`--timeline`、`--transactions` 均退出 0。沿用 §12.2 的 Release 命令，另加：

```powershell
dotnet test src/midora-core/Midora.Compiler.Tests/Midora.Compiler.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter FullyQualifiedName~MusicTimelineTests.Structure
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --no-build --filter "FullyQualifiedName~Clipboard|FullyQualifiedName~MusicTimelineTests|FullyQualifiedName~MusicSlot|FullyQualifiedName~MusicCodec|FullyQualifiedName~ProjectMappingFunctionEditCommandsTests|FullyQualifiedName~InstrumentChangeTests"
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --structure-load
```

### 13.3 E14 的整件乐器负载子集

[负载驱动](../../../eng/CoordinationProbe/MusicLoadProbe.cs) 独立复测，真实同 TPQN 共享槽。单声部 Note Gate 120，Key 循环，密集间距 1 Tick、稀疏间距 480 Ticks。0 为拒绝空选，另有 1、4,095、4,096、4,097（4 个参与进程）、40 万（2 个）、100 万（1 个）。每种非空规模依次 Copy→Paste→Copy→Paste→Cut；同轮 Cut 只有 1 个工作进程。Paste 重做后逐条对照 Tick、Key、Velocity、Gate；各组清槽回收后检查工作目录与代文件。未触发 6 GiB／可用不足 2 GiB 保护线。

| 音符／分布 | Copy 首／再 | Paste 首／再 | Cut | 进程树私有／工作集峰值 MiB |
|---|---:|---:|---:|---:|
| 40 万密集 | 1,238／660 | 2,163／1,103 | 528 | 309／410 |
| 40 万稀疏 | 570／474 | 895／859 | 522 | 313／420 |
| 百万密集 | 1,703／1,032 | 3,312／2,106 | 867 | 330／387 |
| 百万稀疏 | 963／903 | 1,869／1,974 | 931 | 343／402 |

时间为毫秒，命令起至完成；双进程取每轮较慢者。每种仅两轮，稀疏复用同一组进程，非全冷启动或统计分位数。百万快照 32,021,024 B；四次 Paste 至完整读取 446～491 ms，至准备完成 1,869～3,306 ms，之后提交约 0～6.1 ms，单次命令 Undo／Redo 各 ≤1 ms（计时分辨率 0.1 ms）。单进程累计托管分配 455～456 MiB，不等于峰值或泄漏；进程 GC 后 55 MiB，句柄 292～293，编辑 spill／working 计账峰值 134／5 MiB。进程树为协调者加参与者约 40 ms 间隔采样，非完整 Desktop。并行回归期间另一次百万密集首贴约 4.24 s，不能把独立复测时间当作上限。

未测百万异构依赖、真实磁盘写满、16 GiB 极限、WPF 实窗、音频或全面 SMF 逐字节对照。未签收 C1 全门或 C3 整体。下一步 **C3d｜同 TPQN Segment 与整轨**；C3e 处理允许的跨 TPQN 值，C3f 接统一入口后再做 §10.2 两项人工检查。

<a id="c3d-report"></a>

## 14. C3d｜同 TPQN 的片段与整轨（2026-12-16）

### 14.1 交付边界

依据 §6 T-MI-09j～l、D-MI08.a/c/d、SRS §20.6、§24.8 和 [ADR §16](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md)。本轮接通共享音乐槽的应用命令。**23 类均有应用层适配器，不等于桌面入口全部开放** 。不改项目格式、编译规则和音频。候选窗口仍不能剪切本轮才支持的类型；跨 TPQN 留 C3e，窗口、快捷键与确认流程统一留 C3f。

| 范围 | 已实现行为 |
|---|---|
| [三种 Segment](../../../src/midora-core/Midora.Application/ProjectMusicArrangementCapture.cs) | 最早起点对齐指定 Tick；以主段所在轨确定有符号轨距。保留段长度、裁剪偏移、隐藏内容、空 Lane、原始 MIDI 重复、Note On／Off 各自顺序与释放力度、opaque 原始字节和显式包装。目标不足、未绑定、重叠、越界均整批拒绝。 |
| [参数与转换](../../../src/midora-core/Midora.Application/ProjectMusicArrangementPaste.cs) | 跨文档单段依来源参数与目标 Definition 显式配对；按全部实际点值及完整 Enum 数值／标签表筛选，不据同名同号推断。明确缺失的参数保留断裂关系，不能误连。两类段互转只迁移共同音符，合并预审损失；包装单列，成员不重复计数。 |
| [完整 Track](../../../src/midora-core/Midora.Application/MusicClipboard/MusicArrangement.cs) | 以项目 0 为基准，按全局顺序复制所选子集。跨文档只借轨道头定位，插入连续组之后；空白追加，也可粘入空项目。分别重建 Definition、Usage；MIDI 每个源 Root 新建一个 Auto，保留颜色与 Channel Mode。不连续而不能无损转 Auto 的 Fixed 集合拒绝。原会话保持原有明确共享、空白与 Fixed 规则。 |
| [事务](../../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs) | 单次选择一个根，复用有界分页和不可变历史；目录和配对顺序跟随源轨、片段与 Lane。目标在私有状态准备，确认后仍复核修订。剪切先冻结并验证，发布成功后才允许删除。拒绝、取消不占用目标 ID、不留空组；来源退出、清槽后仍能撤销和重做。 |

### 14.2 正确性及复验

- [E09／E10 专项](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Arrangement.cs) **23／23**。包括主段非最早与负轨距、空目标、裁剪外点、整组转换损失与过期确认、同名同号与重复粘贴、同一 Definition 不同 Usage、共享子集、空壳、Fixed 冲突与非连续集合、断裂参数和同会话凭据。4,097 音符下取消、溢写预算不足及 ID 分配中途耗尽，均检查资源和目标回滚。已覆盖重算摘要后损坏的正文、非法枚举中间值拒绝剪切、存盘重开；逻辑和 MIDI 整轨粘贴前／后、Undo、Redo 各与 Full 对照正式事件和指纹。
- 应用层首次全套 1,501 通过、2 失败：项目定位回调 2 次而非 3 次（ProjectFileCoordinationTests），以及 SubVoice 复制测试结束删除临时锁失败（NoteCopyPitchBoundaryTests）。未改这两个类及断言；单独复跑两类 **34／34**，增加同名乐器用例后不与其他套件并跑的全套 **1,504／1,504**（3 分 57 秒），未再复现。没有确证根因。最后补参数流式校验与两条负例后，另跑应用层剪贴板／转换等相关回归 **356／356**（含上述专项）。编译器全套 **576／576**，桌面剪贴板及转换路由 **49／49**，包装持久化 **11／11**。分批且有重叠，不累加；这些测试均无跳过。
- [进程探针](../../../eng/CoordinationProbe/MusicArrangementProbe.cs)：`--transactions` 44 条 PASS，其中新增 5 类分别走独立进程 Cut、Undo、Redo、源退出、目标 Paste、清槽、Undo、Redo。旧 `--music`、`--timeline` 分别 16、5 条 PASS。中断注入只针对自建子进程，探针使用隔离目录，不触碰系统剪贴板。

```powershell
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~Clipboard|FullyQualifiedName~MusicTimelineTests|FullyQualifiedName~MusicSlot|FullyQualifiedName~MusicCodec|FullyQualifiedName~SegmentConversion|FullyQualifiedName~InstrumentChangeTests"
dotnet test src/midora-core/Midora.Compiler.Tests/Midora.Compiler.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Persistence.Tests/Midora.Persistence.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~InstrumentChangesPersistenceTests"
dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~ClipboardSelectionRoutingTests|FullyQualifiedName~MusicCandidateIntegrationTests|FullyQualifiedName~MusicCandidateSampleTests|FullyQualifiedName~SegmentConversionRoutingTests"
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --transactions
dotnet run --project eng/CoordinationProbe -c Release --no-build --no-restore -- --music
dotnet run --project eng/CoordinationProbe -c Release --no-build --no-restore -- --timeline
dotnet run --project eng/CoordinationProbe -c Release --no-build --no-restore -- --arrangement-load
```

### 14.3 整轨负载

[独立进程负载](../../../eng/CoordinationProbe/MusicArrangementProbe.cs)：空选择拒绝，加 1、4,095、4,096、4,097、40 万、百万音符 × 密／疏 × 两轮 Copy、两轮 Paste、一轮 Cut，共 61 轮。4,097 条时四个参与者，40 万两个，百万一个；Cut 单写者。单 MIDI 轨、单段、480 TPQN，Tick = i / 128 取整或 i × 480，Key = i % 128，Gate 2，力度 99、释放力度 73。初测 4,095 条时探针误把空间索引顺序当作正式顺序，已改为按正式序号逐条核对，同时独立验证空间查询无漏无重；未改变被测模型的顺序。

| 音符与布局 | Copy 1／2 (ms) | Paste 1／2 (ms) | Cut (ms) | 进程树峰值 private／WS (MiB) |
|---|---:|---:|---:|---:|
| 40 万密 | 1,256.2／591.3 | 3,996.2／2,270.0 | 443.1 | 2,944／2,878 |
| 40 万疏 | 512.9／527.3 | 2,164.6／2,083.2 | 400.3 | 3,328／3,273 |
| 百万密 | 1,828.4／1,052.9 | 6,677.8／5,149.3 | 1,261.4 | 3,464／3,462 |
| 百万疏 | 1,019.3／1,007.0 | 4,904.5／4,907.2 | 1,164.9 | 3,223／3,245 |

- 命令至完成，非应用冷启动或 UI 响应时间。并发取每轮较慢参与者；不含构造样本、撤销重做、事后遍历和 GC。进程树峰值是采样合计，包含源工程、参与者及协调者，不是单次额外分配。未触发 6 GiB／系统剩余 2 GiB 保护。数量有限，不作分位数或耗时上限。
- 百万快照 35,022,736 B。四次 Paste 至完整读入累计 399.8～472.0 ms，至准备完成 4,904.3～6,671.6 ms，主要时间在目标准备；命令提交后至 Undo、Redo 两步完成合计最多约 1.0 ms。Copy／Paste／Cut 的 working 峰值分别为 1／6／1 MiB，spill 峰值 56／615／56 MiB。计入适用历史操作的累计托管分配约 175～176／193／175 MiB；强制 GC 后进程托管存活约 1,347／121／1,347 MiB，含打开文档、源数据及历史，句柄 288～300。负载采样后又收紧了共享块、目录顺序和参数点校验，计时未据此重写。
- 不是百万复杂乐器、百万大 payload、物理磁盘写满、16 GiB 极限、全部 SMF 字节等价或实窗与音频证据。未签收 C1 或 C3 整体；**下一步 C3e**，C3f 之后才做 [两项人工检查](#uat-c3)。

<a id="c3e-report"></a>

## 15. C3e｜跨 TPQN 时间换算与预审（2026-12-16）

### 15.1 实现和适用范围

按 [§7](#tpqn-c3) T-MI-10a～d、[D-MI09.a～c](../04-Decisions-and-Preparation.md#d-mi09-a)、SRS §4.1、11.8、20.6.11/14、23.4.2、23.6、[ADR §17](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md) 落实。只提供共享音乐槽的应用命令；同 TPQN 不改变落点、顺序、交互和结果。**C3f 之前不在桌面开放跨 TPQN** 。不改 Project 格式、编译、音频或系统剪贴板。

| 门 | 实施及核对 |
|---|---|
| E11 资格 | 独立音符、事件、Conductor、明确配对的独立参数、Inst.、无 Lane 片段与完整 MIDI 轨可跨 TPQN。整条逻辑轨（包括空壳）、含 Lane 的任一片段（包括空 Lane）和乐器结构在两种模式均拒绝。新写入 0x3306、0x3307 表明有 Lane。旧来源按原布局读入，正文有 Lane 时不能通过跨类型丢弃绕过。 |
| E11 时间域 | [换算](../../../src/midora-core/Midora.Application/MusicClipboard/MusicTiming.cs) 以带符号 Int128 处理锚、负原点及超 Int64 的中间量，读取原始时间而非上次粘贴结果。[窗口](../../../src/midora-core/Midora.Application/MusicClipboard/MusicProjection.Arrangement.cs) 用相同的绝对边界投影，检查最小 Gate 的实际终点，整轨从 0 起。零长段补 1 之前验证合法性，不平移邻居。 |
| E12 碰撞 | 裸值用原编辑规划器，非标量 raw 不合并；整段缩小时以[有界排序及归并](../../../src/midora-core/Midora.Application/MusicClipboard/MusicProjection.Collisions.cs) 区分已存在的重复组与新冲突。MIDI 同类型按源 Tick 选先音符组、后标量组，未配对消息、opaque 字节和显式顺序保留。按最终事件重映射包装；部分成员损失不删除幸存 raw。跨类型按 §20.6.14 统计损失。 |
| E12 事务 | [请求与审查](../../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs) 交付两侧 TPQN、模式、有效落点、计数及最多 8 例。无需为单纯取整或通常碰撞确认。显隐、可见音符截断关系、补长、解组和跨类型损失一次审查；拒绝或目标过期不装入。已提交的 Undo/Redo 不再读槽、换算或确认。 |

### 15.2 负载

复用 §14.3 同一正式整轨样本和保护门，[独立进程负载](../../../eng/CoordinationProbe/MusicArrangementProbe.cs) 增加 `--timing-load`。复制／剪切端 480 TPQN，粘贴端 240，Gate 从 2 变为 1；稀疏间隔 480→240，密集每 128 个同 Tick，保留第 0 行和各对中先到的奇数行。按独立公式检查每个幸存音符的正式顺序、空间索引、起点、Gate、Key、两端力度和 order。0、1、4,095、4,096、4,097、40 万、百万共 61 轮通过，含清槽与工作文件回收。

| 音符量及分布 | Copy 两轮 ms | Paste 两轮 ms | Cut ms | 采样进程树峰值私有／工作集 MiB |
|---|---:|---:|---:|---:|
| 40 万密 | 1,210.3／823.4 | 3,522.0／3,123.1 | 532.6 | 2,743／2,698 |
| 40 万疏 | 538.5／596.3 | 2,612.8／2,607.4 | 594.7 | 3,268／3,213 |
| 百万密 | 1,658.0／1,012.8 | 5,432.4／3,617.0 | 1,902.9 | 3,469／3,467 |
| 百万疏 | 1,361.3／979.9 | 6,366.3／5,651.5 | 1,712.7 | 3,371／3,376 |

- 4,097 条时 4 个参与者、40 万 2 个、百万 1 个；Cut 单写者，并发计较慢者。峰值含源项目和协调者，不是额外内存；未触发 6 GiB 或系统可用不足 2 GiB 保护。造样、事后遍历、GC 及 Undo/Redo 不计入表中时间。取样时有部分其他测试并发运行，不能当作性能上限或 UI 延迟。
- 百万快照 35,022,736 B，四次 Paste 累计至读完 404.5～464.1 ms、至准备完成 3,616.9～6,366.2 ms；Undo 加 Redo 最多约 1.5 ms。Paste 累计托管分配 317～334 MiB，强制回收后进程托管存活 120～121 MiB，句柄 298～300，working 峰值 6 MiB，spill 峰值 335～668 MiB。密集样本存在碰撞，不能把其与同 TPQN 不减量的总时间直接当作换算成本。采样后还调整了预审顺序、进度与入口守卫，不把旧测值写成最终版本重测。

### 15.3 正确性及复验

- [E11／E12 跨 TPQN 专项](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Timing.cs) 26 项，另加已有选区读取器 3 项，一起复跑 **29／29** 。用独立 BigInteger 对照 20,000 组宽整数算术，涵盖正负半值、1↔32,767、超 Int64 中间量；通过正式准备／提交验证跨 4,096 条边界、最小 Gate、原始顺序和新旧碰撞、BPM／拍号／调号、包装成员、负原点、两种模式、旧摘要、拒绝与过期、撤销重做、保存重开。
- 首次相关回归暴露取消检查点被内部写盘进度挤掉，第一次修复又让普通复制漏报写盘阶段（应用层 1,531 通过、1 失败）。现将选区读取与写盘汇报分开：仅内部解码、换算临时页不占用外层写盘进度。未降低原断言。4,097 音符强制溢写、换算后取消，检查页和临时额度归零、目标 ID／历史和槽代未变。
- 桌面剪贴板与转换路由静默回归 **49／49** 。独立进程 `--transactions` **44 条 PASS** ，含来源退出、剪切与粘贴、清槽后 Undo／Redo 和不同阶段的故意中止／恢复；这是事务回归，不把它列为 44 种跨分辨率样本。进程探针在最终进度及入口守卫调整前运行。
- 最终应用层 Release 全套 **1,532／1,532** （4 分 47 秒），含上述 29 项，不重复累加。应用层和桌面测试均 0 失败、0 跳过。未验证实窗、音频、物理磁盘满、16 GiB 极限、跨用户及重启，未签收 C1 或 C3 总门。**下一步 C3f** 统一桌面命令与预审界面，之后再做[两项人工验收](#uat-c3)。
- 复跑应用层全套、桌面回归、事务探针的命令同 §14.2；本节另用：

```powershell
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --no-build --filter "FullyQualifiedName~MusicTimelineTests.Timing|FullyQualifiedName~ProjectTimelineSelectionReaderTests.Clipboard"
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --timing-load
```

<a id="c3f-report"></a>

## 16. C3f｜统一桌面入口与交付记录（2026-12-16）

> §16 留存交付当时的工程证据和复现基线；随后两项用户实测与新增需求见 [§17](#c3-accepted)。

**结论：交付独立候选，不切换普通入口。** 按 [§8](#gates-c3) T-MI-11a～d、§10、[ADR §18](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md) 实施。下列真实进程指协调／正式传输命令探针，不是两次实窗验收。候选仍沿用 C2 的宿主名，不新增第三个入口，不修改 `.midora`、编译、音频和发布格式。

<a id="c3f-uat"></a>

### 16.1 一轮两项｜操作入口和复位

1. 在仓库根执行 `dotnet build src/midora-desktop/Midora.Desktop -c Release`，启动 `src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64/Midora.exe`。原独立候选已退役，原始验收结果保留。
2. 运行 `dotnet run --project eng/CoordinationProbe -c Release -- --c3-samples`。每次在 Probe 输出目录新建唯一子目录，打印三行 `Verified:` 绝对路径；可直接打开。复位时先关旧样例且不保存，不清理日常音乐剪贴板或使用中的 Data／.tmp。无需音色库或播放。
3. **[UAT-C3-01](#uat-c3)** ：打开 A-480，File → New Window 打开 B-480。在 Arrangement 轨道头复制 `A-480 Orbit`，到 B 轨道头下方空白处粘贴两次。B 应有 4 轨、3 件乐器。原 Orbit 根音 48、Dynamics 为 `value * 0.5`，两个新副本根音 60、Dynamics 为 `value * 0.9`。进副本检查 Velocity 与 Expression → CC11 两个映射共用本副本的一份 Dynamics。可改第一份的根音验证独立性。再复制 A 的蓝色 `A-480 Fixed`，粘贴后 B 共 5 轨；新轨保留颜色、Melodic 及 Tick 600 的一项 Inst.，使用 Auto；原 Fixed P.1 Ch.1 保持。最后在 A 的 Event Instruments 栏复制 Orbit，关闭 A，再在 B 的乐器栏粘贴。B 应为 5 轨、4 件乐器。清槽后撤销再重做，数量 4→3→4 件，另存副本重开。
4. **[UAT-C3-02](#uat-c3)** ：重新打开 A，另一个窗口打开 C-960。切到已备好的 MIDI Segment 页。A 框选两条音符（Key 60、64，不选 Inst.）。C 已关闭 Snap，Key 55 的音符左端是 Tick 1,000 的定位参照，不能把它删掉或也选进去。按坐标提示设置编辑线到 1,000，或在该 X 的空白键位用 Paste Here。默认得到 Key 60／64 的起点 1,000／1,480，Gate 240／120。撤销，选对应的 **Keep Original Ticks** 项，起点为 1,000／1,240，Gate 120／60。再次撤销。换到 A 的逻辑轨头复制整轨，在 C 轨头空白处检查禁用原因或按 Ctrl+V，需明确拒绝且仍可重做刚才的粘贴。目标窗口换回干净 B，直接粘贴同一份应成功。
5. 两个核对框在 [§10.2](#uat-c3)。测试不要求观察内部 ID、手造依赖、模拟故障或对所有 23 类逐条操作。自动化不代用户勾选。

### 16.2 接线与实际边界

- [上下文](../../../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs) 与 [窗口路由](../../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs)：键盘和 Edit 共用焦点判断，右键／工具传显式目标。菜单在打开时异步读取槽头，只持代号、轻量上下文及弱引用；过期拒绝，不自动改贴新内容。Paste Here 取原局部 Tick，Arrangement 另取命中轨；异 TPQN 默认保拍，可接受原 Tick 的类别加相邻选项。纯文本保留 WPF 命令，All Tracks 只读，已撤掉的旧树不是新入口。普通编排和 Duplicate／拖放仍用原有工具；候选不能用失败的共享请求回退本地。
- 音符、非音符、Inst. 混选不默认截取一类，分类命令只操作显式分区。普通事件 Lane 按目标过滤，参数区分整 Lane 与 Lane 内容，曲线点保留对应曲线，结构区区分新增和覆盖。没有独立窗口的旧 Segment 载荷按 §3 验证命令服务，不另做假菜单。
- [工作区事务](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.MusicClipboard.cs) 和 [准备](../../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs)：后台准备、UI 配对和损失审查、复验、封闭取消、单次提交、刷新。结构剪切先确认；已经发布但未完成删除不报告为已剪切。轨道头和乐器栏用独立选择历史，不把它们混进 Segment 选区；替换项、新根和时间线幸存对象分开投影，依赖不混选。编辑历史不持有音乐槽。复用共享服务，不改变 Windows 文本剪贴板。
- [候选集成测试](../../../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateIntegrationTests.cs) 只建未展示的 WPF 模型，覆盖菜单代、Paste Here、跨 TPQN 选项、乐器栏及轨道头到空白处。[三份样例](../../../eng/CoordinationProbe/MusicSamples.cs) 使用正式写包、重开；[桌面事务](../../../src/midora-desktop/Midora.Desktop.Tests/ClipboardSelectionRoutingTests.C3.cs) 另验播放门、混选分区、未选中结构目标、关闭来源、两份副本私有依赖、原选择、包装、整 Lane 和点、取消配对、映射替换、清槽、历史、保存重开和两种换算导出。未启动真实候选窗口。

### 16.3 E01～E16 交付复核

范围是 §11～15 的专项证据和此次静默回归的并集；“通过”限表内已测路径，并不表示每个类型和全部故障的笛卡尔积都跑过。

| 门 | 结果和限制 |
|---|---|
| E01 | 应用层 23/23 类型和独立文档事务通过，详见 §11～15 与本次 `--transactions`。所有按钮、键盘及跨焦点组合没有逐个实窗演练，另见 E13。 |
| E02 | 协议、版本、摘要、截尾及非法输入按 §11～15 通过 Application 回归；未实装两个历史发布版本互操作。 |
| E03 | 读写与代完整性通过；**即刻回收一次失败**，末尾复测通过，见 §16.4。 |
| E04 | Conductor、raw、opaque、取消及拒绝按 §11～12 通过，另跑独立进程 Cut→退出→Paste→Clear→Redo。 |
| E05 | 2／3 成员包装、冲突和保存历史回归通过，样例实际整轨带入 Inst.。 |
| E06 | 整 Lane／点、跨项目显式配对、取消不建 Lane、目标取值和选择恢复通过；真实对话框待验。 |
| E07 | 依赖重映射、同名隔离、两次独立粘贴、非空替换取消与表达式限制通过，见 §13 和样例。 |
| E08 | 九类结构独立进程收发通过，含整乐器、单声部、曲线及映射结构；无实声验证。 |
| E09 | 片段放置、转换、冲突和原子历史按 §14～15 通过，三个 Segment 族均有真实进程测试。 |
| E10 | 共享子集、末成员、Auto／Fixed 和整轨按 §14 通过；另验同名同路由、颜色、重复粘贴及清槽历史。 |
| E11 | §15 两种模式、宽整数及禁用矩阵回归通过，样例的完整逻辑轨在两种模式都被拒绝。 |
| E12 | §15 碰撞、Gate、跨页、保序及失败回滚通过，另见 E15。 |
| E13 | **部分**：Desktop 静默套件、菜单模型及事务已过。真实焦点、弹窗、菜单开关、播放中的双窗及 §10.2 待验。 |
| E14 | **部分**：§11～15 分类型负载、本次跨 TPQN 百万整轨和四进程竞争见 §16.4。不是所有类型百万组合或 16 GiB 极限验证。 |
| E15 | **部分**：保存重开、历史前后 Full／增量比较见 §12、14；本轮 A→C 两种换算各自与手工建同值音符的 C 副本比较，含 Tick 1,000 原有音符，正式 SMF 整文件字节相同。非所有结构逐项 source trace／字节等价；Persistence 两项旧哈希失败。 |
| E16 | **未放行**：普通和隔离入口继续分开。前置复核、未测系统条件及工作约束见 §16.5。 |

### 16.4 本轮工程证据

- Release，桌面与相关测试均传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。候选构建 0 警告／0 错误。Application 1,532/1,532；Compiler 576/576；MidiExport 88/88。Desktop 静默全套 582 通过／4 个真实窗口用例跳过／0 失败（2 分 10 秒）。随后补强 SMF 手工对照、增加混选／播放门／未选中结构目标测试，单跑 C3 桌面事务 4/4，不和全套重复相加。Persistence 283/285，失败为已有 V3/V4 schema 文件换行哈希，见 §16.5。
- [协调探针](../../../eng/CoordinationProbe/Program.cs) 无参 22 个 PASS；`--resources` 3 个 PASS；`--timeline` 5 个 PASS；`--transactions` 44 个 PASS（含 7 次主动终止对端）。`--music` 首轮 Switched 后读到新内容正确，但即刻回收返回 1/1 而非 1/0（1 份正式快照，准备区另有 1 个文件）。未放宽断言，增加失败时记录扩展名及真实维护后的计数。原代码复跑一次、补日志后四次均 16 PASS，未再触发，**首个残留的种类及原因未确定**，不能据此保证任意终止瞬间都已回收。最后三轮每轮四进程竞争 100 次，屏障后含 IPC p95 分别 15.57／15.53／20.43 ms。较早一轮满依赖表写读 1,111 ms，长字段取消到释放 2.83 ms，4 进程工作集峰值求和上界 238,153,728 B。
- [跨 TPQN 整轨负载](../../../eng/CoordinationProbe/MusicArrangementProbe.cs) `--timing-load`：480→240，0／1／4,095／4,096／4,097／40 万／百万，密集与稀疏，含重复、Cut、历史及逐条核验。61 组均 OK；4,097 条用 4 进程，40 万用 2 进程，百万用 1 个工作进程，Cut 仅一个。全矩阵采样进程树私有内存／工作集最大 3,651／3,660 MiB，没有触及 §9.1 停止线。
- 40 万的 8 个 Paste 累计至提交 1,486～3,337 ms。百万 4 次 Copy 1,022～1,609 ms，2 次 Cut 1,021～1,226 ms；4 次 Paste 读完 406～1,045 ms，至准备好 3,326～6,443 ms，至提交密集首／次 5,630／3,326 ms、稀疏首／次 6,443／5,594 ms。百万各次累计托管分配 175～334 MiB、采样时强制 GC 后存活 120～1,347 MiB、句柄 267～279、工作区峰值 6 MiB、spill 峰值 668 MiB。数据是命令内分段计时，不含实窗、后台正式编译耗时；小样本报范围不外推 p99。与 C2d 的独立音符 Paste 不同负载，不声称倍数提升。
- 复跑：在根目录用 `dotnet run --project eng/CoordinationProbe -c Release -- --transactions`，替换最后一个选项为以上各组（无参时去掉 `--` 和其后参数）。`dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`，仅验样例可加 `--filter "FullyQualifiedName~ClipboardSelectionRoutingTests.C3"`。不自动启动窗口。

### 16.5 C1 的 14 门与放行决定

沿用 [C1 §10.3](06c-Multi-Instance-Foundation-C1.md)、[C2a §1](../../coordination/Midora-C2a-Window-Verification-2026-12-14.md)、[C2d §3](../../coordination/Midora-C2d-Candidate-Verification-2026-12-14.md)。表中复核不是撤销原未测项。

| EG-C1 | 本轮复核 |
|---|---|
| 01 | 无参真实争用、别名、三种定位结果和死亡释放过；未重做实窗前台行为。 |
| 02 | 无参互开、不转移所有权、不可用与 Desktop 取消路径通过。 |
| 03 | 创建、Save Copy、覆盖替换的新旧身份和路径保护通过。 |
| 04 | 正常事务回归过；未真实写满磁盘，哈希失败见 14。 |
| 05 | 双根旧草稿、扫描、自动更新和 MRU 通过。 |
| 06 | 四进程清理及预约持有者退出通过；音乐槽见 10。 |
| 07 | 沿用 C2a 独立 Worker 证据，没有在本轮启动实窗或播放声音。 |
| 08 | 100 轮 600+300+300 争 1,000，含 IPC p95 16.97 ms，通过。 |
| 09 | Application 及读写真实进程回归通过，范围见 §16.3。 |
| 10 | 七个写入中断点均按切换界线读到正确代，首次即刻清理异常仍单列。 |
| 11 | 持旧代、替换、清空与读者死亡复测通过；没有扩大回收权限。 |
| 12 | 全部进程退出后独立重读过；未实测跨账号、注销重启、换版和历史版本并行。 |
| 13 | 缩额边界、四进程竞争、表达式与依赖、百万级正式路径按 §11～16 复核；未实填 16/32 GiB。 |
| 14 | 旧单实例回归通过；PersistenceContractV2Tests 的 V3、V4 JsonSchemaSetIsStrictAndHasFrozenHashes 仍为既有 CRLF 差异（预期 8aea8413…、实际 883605e5…）。未改 schema 或放宽门。 |

**仍阻塞普通入口。** 仓库单实例及正式／临时目录白名单没有解除，且上述回收观察和系统环境未全签收。应先核对未测门、处理回收复现及取得相应约束变更授权，再按 §10.1 同次切换，不能先让普通版只剪不贴。未修改 SRS、AGENTS、dist，未提交或推送。后续用户验收见下节。

<a id="c3-accepted"></a>

## 17. 2026-12-17｜隔离候选人工验收及追加任务

**用户原答：** “UAT-C3-01、UAT-C3-02 均验收通过。”

| 验收项 | 已验收范围 | 后续处理 |
|---|---|---|
| UAT-C3-01 通过 | 同 TPQN 整轨、依赖独立、乐器等代表性对象及历史。目标乐器栏空白处右键 Paste 可用。 | 用户同时报告：点击 B 的事件乐器栏后 Ctrl+V 未贴入。不能据此把键盘路径也记为通过。按 [C3g](06f-Command-Focus-and-Region-Highlight-C3g.md) 补验，并统一显示命令作用区域。 |
| UAT-C3-02 通过 | 基础音符两种跨 TPQN 模式，携带依赖的整条逻辑轨按当时规格明确拒绝且不部分粘贴。 | 用户希望整条逻辑轨也能换算。这是 [C3h](06g-Logical-Clipboard-Time-Conversion-C3h.md) 的新增范围，不是 C3f 实现错误。将另建正向验收和拒绝反例，不改写原答案或历史预期。 |

本次只登记用户结果并细化后续工作，[追加问卷](../04-Decisions-and-Preparation.md#c3gh-questions) 未答。两项通过不等于 E13 所有实窗组合或 E16 放行；§16.3～16.5 的回收观察、旧哈希失败、系统条件和 C1 前置门仍独立跟踪。没有重跑测试或切换普通入口。
