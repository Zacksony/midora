# C3h｜完整逻辑轨与乐器依赖的跨 TPQN 粘贴

2026-12-17 · R01 / T-MI-14 · **方向已同意，待 [D-MI11.a～g](../04-Decisions-and-Preparation.md#c3h-questions) 裁决。未实施、未验收。** [C3f 验收记录](06e-Complex-Clipboard-and-TPQN-C3.md#c3-accepted) → [C3g](06f-Command-Focus-and-Region-Highlight-C3g.md) → 本页 → C4。返回 [专题计划](06-Multi-Instance-and-Clipboard.md)。

## 1. 规格边界与目标

**用户目标：** 在 A-480 复制一条绑定了事件乐器的逻辑轨，关闭 A 后，在 C-960 粘贴得到独立、可继续编辑的逻辑轨、片段、参数和配套乐器。默认尽可能保持拍数，也能保留原 Tick。不是先编译成 MIDI 再反推源对象。

- **已验收的旧合同：** D-MI04.b、[D-MI09.a](../04-Decisions-and-Preparation.md#d-mi09-a)、[SRS §20.6.11](../../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 限制复杂逻辑依赖只在相同 TPQN 粘贴。跨 TPQN 的 Pure MIDI 整轨、裸音符及适用独立点等已有路径，不要另写第二套。C3-02 在旧合同下通过；不得把拒绝当作当时的回归。
- **本次拟替代范围：** 整条逻辑轨及随行依赖；独立入口是否一并放开见 11.a、11.b。既有 [C3 §3](06e-Complex-Clipboard-and-TPQN-C3.md#matrix-c3)、[§7](06e-Complex-Clipboard-and-TPQN-C3.md#tpqn-c3) 的同次共享、两次独立、边界取整、段裁剪和目标选择仍适用。原答不改写。
- **实施前置条件：** 先归并本轮原答，列明取代的对象矩阵行、时间与损失语义，核对 [§9](../../Midora-SRS-Initial-Release-v0.1/09-Curves-Logical-Parameters-and-Mapping.md)、[§10](../../Midora-SRS-Initial-Release-v0.1/10-Instance-Lifecycle-Loop-Envelope-and-Overlap.md)、§18、§20.6、§24、[跨系统不变量](../../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 与 [协调 ADR](../../Midora-C1-Coordination-ADR-2026-12-14.md)。既有 §10.14.5 与 §20.6 的 SubVoice 差异见 C3 §13。涉及正式规格的变更取得授权、记录设计依据后才进入实现；本页不替代 SRS。
- **非目标：** 不改源工程、目标 TPQN／Tempo、编译器、ABI、音频、MIDI 导出语义或 .midora 格式。不转译表达式或用户字面量，不因同名合并，不承诺相同秒数、采样结果或可听无损。不为此引入另一套槽、拖放或多轨头选择。

## 2. 源码调查与需求追踪

| 输入／现状 | 计划的正式输出与边界 |
|---|---|
| [MusicTiming](../../../src/midora-core/Midora.Application/MusicClipboard/MusicTiming.cs) 的 Check 限制结构类型；[Arrangement 投影](../../../src/midora-core/Midora.Application/MusicClipboard/MusicProjection.Arrangement.cs) 读取后还拒绝逻辑整轨、乐器和参数（含空 Lane），在 KeepTicks 返回之前执行。 | 入口资格、正文真实类型、每项依赖和最终目标分开校验，菜单与执行共用资格表。仅移除一处拒绝或提前返回原 Tick 都不成立。 |
| 当前投影判断 `direct` 时，只要 `source.Whole` 为真就按 MIDI 轨处理，因为过去跨 TPQN 只有纯 MIDI 整轨。 | 整轨按被复制轨的真实类型确定语义，片段按目标轨类型。不能让逻辑整轨误走 Direct，误删参数或转换音符。 |
| [捕获](../../../src/midora-core/Midora.Application/ProjectMusicArrangementCapture.cs)、[资源](../../../src/midora-core/Midora.Application/MusicClipboard/MusicStructureCodec.Resources.cs)、[声部](../../../src/midora-core/Midora.Application/MusicClipboard/MusicStructureCodec.Voices.cs) 已携带源时间和资源引用。 | 原槽不可变。在 Paste 准备阶段形成独立换算计划，完整性检查在前，换算后重新统计所需长度、时间范围、引用、包装和预算。依赖按快照内身份转换一次，禁止修改原槽。 |
| [整轨与片段事务](../../../src/midora-core/Midora.Application/ProjectMusicArrangementPaste.cs)、[结构事务](../../../src/midora-core/Midora.Application/ProjectMusicStructurePaste.cs) | 目标仅一次正式命令；出现错误、取消、过期或超预算均不改选择、项目、ID 分配器、Undo/Redo 或槽。跨窗口已成功的源 Cut 是独立事务，目标失败不能代撤销。 |
| [MappingSource](../../../src/midora-core/Midora.Domain/Mapping.cs)、[MappingEngine](../../../src/midora-core/Midora.Compiler/MappingEngine.cs)、[表达式校验](../../../src/midora-core/Midora.Compiler/MappingExpressionCompiler.cs) | 时间不只来自表达式。检查普通 Step 和 ABI v3 的正式依赖，不看名字猜，不运行函数。结果及损失只属于本次 Paste，不写编译诊断、项目偏好或音频缓存。 |

## 3. 对象覆盖与时间规则（按推荐 A 展开）

| [原矩阵](06e-Complex-Clipboard-and-TPQN-C3.md#matrix-c3) | 接收规则 |
|---|---|
| 13 LogicalTrack（必做） | 空壳、已绑定轨、完整片段及参数、Usage 与 Definition 的必要闭包。保留轨名、颜色覆盖、先后及原有共享子集；同次共享同一份副本，不与目标同名资源合并。包含乐器拥有但当前未用的资源。 |
| 10、12 含参数逻辑片段及混合选择 | [11.a](../04-Decisions-and-Preparation.md#d-mi11-a) 通过后，空 Lane、参数定义引用、显隐内容均按已有目标配对规则；不把整件乐器强塞给目标轨。跨类型按 [11.b](../04-Decisions-and-Preparation.md#d-mi11-b)，损失确认前不得删字段。混合目标只要一项失败，整批不写。 |
| 15～16 完整 Definition／独立 SubVoice | 在整轨内始终覆盖。独立复制按 11.a。乐器本身不带使用者；单个声部只带原有依赖，不反向带外部参数路由，保留原省略说明。对照 [11.g](../04-Decisions-and-Preparation.md#d-mi11-g) 检查现有目标模板。 |
| 17～23 参数定义、参数映射、Chain、Step、Function、曲线、包络 | 作为上述对象的依赖必做，独立入口按 11.a。保留原有新增／插入／替换、宿主、隔离、缺失引用和覆盖确认规则。只换算语义明确的时间字段。 |
| 01～09、11、14 以及原本可换算的 10／12 | 回归对照；不改变独立音符／事件、已有时间线值、参数点与整 Lane、包装、MIDI 片段／整轨。不能因某个目标已有乐器就自动转换该乐器。 |

### 3.1 一份源，一次舍入

- 保节拍按 `Q(x) = RoundAwayFromZero(x × 目标 TPQN / 源 TPQN)`（最近整数，正负半值远离零），用受检宽整数商余数。保留原 Tick 时 `Q(x) = x`，仍做全部目标校验。目标落点不缩放，不取 Snap，不对已舍入的结果再乘比率。相同分辨率原路直通，不弹异 TPQN 提示。
- 整轨以 Project 0 为锚，片段集合以最早起点为锚。段相对起止 s、e，内容原点 o = s − ContentOffsetTick 可负。新段从落点 + Q(s) 开始，长度 Q(e) − Q(s)，内容偏移 Q(s) − Q(o)，局部边界 u 变为 Q(o + u) − Q(o)。隐藏数据也参与。音符按转换后起止相减、Gate 至少 1，再查真实终点、碰撞与越界。参数 Step 点保留数值；按原正式顺序处理取整后的同目标碰撞。
- Template Length、Loop Start／End、Pre-Roll、整件乐器或整声部内的 Note 起止、非音符、曲线点均从模板 0 计算，不因每个触发音符或 Segment 再缩放。Pre-Roll 是提前量，不改写逻辑 Gate 起点；实例 origin 仍由正式编译规则求出。同一时间的 Inst. 成员共用投影，保持原有顺序与显式关联。独立曲线内容沿原相对锚；不改插值类型。
- [Envelope](../../../src/midora-core/Midora.Domain/Instruments.cs) 的 Delay、Attack、Hold、Decay 按累计端点 Q 后相减；Release 自实际释放边界独立计长，不添加到模板尾。值、枚举、力度、音高、初始状态、映射系数、曲线纵坐标均不按 TPQN 缩放。阶段消失见 [11.c](../04-Decisions-and-Preparation.md#d-mi11-c)。

### 3.2 可直接粘贴、需确认与必须拒绝

1. **可直接粘贴。** 目标明确、转换有效、无须确认的改动。默认 Ctrl+V／Paste 保节拍；允许的异 TPQN 入口旁列 Keep Original Ticks，两者沿用原落点。无时间字段的资源仍按原目标语义粘贴，不弹无意义的换算选择。
2. **可表示但语义可能变化。** 已有 D-MI09.b B 的段显隐／截断变化、可合法延至 1 Tick 的零长段、跨类型丢失等继续汇总确认。新增短包络、循环内外归属、提前量归零及时间依赖按 [11.c～f](../04-Decisions-and-Preparation.md#d-mi11-c)。同次操作给出模式、两侧 TPQN、变化总数、少量可定位样例和影响对象，不逐点弹窗。非空覆盖、参数配对、既有缺失引用确认也不能跳过。
3. **不可表示。** 溢出、段重叠、模板变零长、完整 Loop 压扁、非法边界、包装损坏、歧义依赖、目标不兼容等全批拒绝，指出首处原因。仅缺单侧 Loop 的原有合法草稿保留缺项，检查存在的边界，不补另一端或掩盖原编译诊断。新模板碰撞按 [11.d](../04-Decisions-and-Preparation.md#d-mi11-d)；不得静默删除原有合法重叠。按 11.g A，独立声部超过宿主边界时给出实际所需长度，不改宿主。以上不改变同文档局部编辑的自动扩长。
4. **风险识别。** 普通 Step 检查实际读取的 GateLength、TemplateTick、ProjectTick；表达式复用 [ABI v3 静态检查](../../../src/midora-core/Midora.Compiler/CSharpMappingDraftCompiler.cs)，还包括 SegmentLocalTick。按来源图关系追踪上游步骤，不把下游只写 value 当作整条链无时间依赖；区分启用、禁用及未被引用的预设。按依赖去重，不扫描目标工程无关乐器。任意常数的意图不可判定；“未发现明确时间读取”不等于保证无差异。
5. **重试。** 只在保留原 Tick 可能有帮助时提供建议，不自动降级。换模式从原始快照重新准备；不得沿用第一次的损失确认。提交时复验目标版本、槽代、选区、工作区及权限。Redo 重放已确认结果，不重读剪贴板或重新换算。

## 4. 增量、交付与验证

| 任务 | 内容与退出证据 |
|---|---|
| T-MI-14a 规格与入口 | 固定问卷答案及范围差异表，先为原拒绝和误判 direct 建反例。同步 [菜单策略](../../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelinePolicy.cs)、[请求](../../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs) 和正文校验。菜单只读轻量信息，不能在 UI 完整解码。旧槽头信息不足时必须在正文复验；若真需协议升级，另列版本与不兼容拒绝方案，不默改格式。 |
| T-MI-14b 片段与参数 | 完成带 Lane 的整轨内片段、相对布局、负内容原点、隐藏内容、空 Lane、参数引用和正式顺序。独立片段按 11.a／b；先校验再配对，拒绝因重名误连。 |
| T-MI-14c 模板与资源 | 按依赖去重投影乐器、声部、参数路由、包络、曲线、显式 Inst. 与原始成员。检查值域、端点、时间依赖和包装顺序。每种独立入口按已答范围复用同一投影或明确拒绝。 |
| T-MI-14d 整轨集成 | 从 [正式捕获](../../../src/midora-core/Midora.Application/ProjectMusicArrangementCapture.cs) 经传输到新轨，重建引用；共享 Usage 子集、同名异物、两次粘贴、源关窗、剪切后重开和清槽后撤销重做。目标原轨／原乐器保持不变。 |
| T-MI-14e 预审与路由 | 接 C3g 键盘／Edit／局部菜单；换算与确认在同一计划内。校验点击取消、延迟回调、目标切换、播放锁及错误恢复。只选中新建根或正式返回的幸存对象，不把附带依赖混入选区。 |
| T-MI-14f 回归与交付 | 交付对照数据、风险样本、复位方式、工程结果和下列短清单。扩展 C3 E06～15；E16 与 C1 准入条件不变，不切换普通入口。 |

### 4.1 必测向量与保护线

| 自动检查（未来实施） | 判定依据 |
|---|---|
| [原时间测试](../../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Timing.cs) 与新增精确对照 | 1↔32,767、480↔960、非整比、半 Tick、负中间量、接近 long.MaxValue 与跨页，用独立任意精度整数对照。旧“逻辑一律拒绝”按获批矩阵拆成正反例，保留损坏、缺目标、不可转换、无权限等负例。 |
| 960→480，模板足够长 | Loop [1,2) → [1,1) 整批拒绝；[0,2) → [0,1) 且原 Tick 1 的点变为结束点，按 11.e。Pre-Roll 1 在此比例为 1，改 960→240 才是 0。Delay/Attack 各 1 → 1/0。另验单端草稿、曲线同点、跨 Loop Note、同时发生的程序切换。 |
| 作用域与依赖 | 同一函数被两个路由共用、同名不同体、禁用及未引用依赖、普通时间源和间接读取、非时间常数。原文逐字相同，无误绑。核对两种模式、等 TPQN、空轨、整件与独立声部目标长度恰够／少 1、空参数 Lane、部分目标不足和跨类损失取消。 |
| 一致性与失败隔离 | 和手工构造的等价**目标工程**对照，比较源字段、Full／增量正式结果、来源定位和 SMF 事件顺序；保存重开、Undo／Redo 后重比。不要求两个 TPQN 不同的工程逐字节相同。关源后粘贴、读旧代、取消、过期、损坏、配额不足均检查无部分提交、资源释放和原历史。 |
| 有界性能 | 复用 [C3 §9.1](06e-Complex-Clipboard-and-TPQN-C3.md#budget-c3) 及 [负载探针](../../../eng/CoordinationProbe/MusicArrangementProbe.cs)。0／1／4,095／4,096／4,097／40 万／百万，稀疏、密集、多片段、高共享各测。比较同一数据同 TPQN、升／降采样和重复粘贴；分报准备、提交、取消、分配、存活、工作集、私有字节、spill 与撤销释放。不得按触发音符展开整份乐器或在 UI 遍历全轨。 |

单次编辑共享预算：4,096 条／页，每 256 条检查取消，working 与 resident staging 各 64 MiB，owned spill 16 GiB，候选／结果各至多一亿条；协议字节上限独立。自建探针进程树工作集或私有字节合计触及 6 GiB、系统可用物理内存低于 2 GiB 或持续异常增长即停止本次探针并记录，不影响用户进程。按仓库静默要求显式关闭交互与实时音频测试，不用真实桌面或播放作自动断言。

<a id="uat-c3h"></a>

## 5. UAT-C3h｜一轮三项，待实施后执行

前两项沿用 [三份工程与复位方法](06e-Complex-Clipboard-and-TPQN-C3.md#c3f-uat) 和 [样例源值](../../../eng/CoordinationProbe/MusicSamples.cs)。实施时另交付第 03 项带风险的可重建工程和对应位置，不让用户手造边界。按答案修订预期后再勾选。

- [ ] **UAT-C3h-01｜整轨默认保拍。** A-480 轨头复制 A-480 Orbit，关闭 A，在 C-960 轨头区 Ctrl+V。新增独立逻辑轨和乐器。下表保拍列全部符合；目标同名原件根音 48 不变。清槽后 Undo／Redo 仍有效，另存副本重开。
- [ ] **UAT-C3h-02｜保留原 Tick。** 复位并重新复制同轨，在 C 选择 Keep Original Ticks，核对下表原 Tick 列。重复粘贴后修改其中一件乐器，另一次副本不受影响。若 11.a 通过，再在事件乐器栏独立粘贴 Orbit，确认只新增乐器、不加轨。
- [ ] **UAT-C3h-03｜风险与失败。** 从另备的 960 样例向 480 贴入含时间映射、可合法转换的轨道，读提示后取消，重试确认并检查原表达式未改。再复制 Loop [1,2) 的轨，保拍被明确拒绝、未产生半条轨／多余乐器或消耗重做。对仍合法的同一份原始数据改用原 Tick 可贴入。

| A-480 Orbit 的核对项 | 默认粘至 C-960 | 保留原 Tick |
|---|---|---|
| Segment 起点、长度 | 0、3,840 | 0、1,920 |
| 逻辑音符 Key 60 的 Gate | 1,440 | 720 |
| Expression 点 Tick、值 | 96、100 | 48、100 |
| Loop 区间、SubVoice 音符 Gate | [240,720)、720 | [120,360)、360 |
| 新乐器根音、Dynamics | 60、`value * 0.9` | 60、`value * 0.9` |

交付时分别登记已测、未测和停止项；交叉对象全矩阵由工程测试承担，不要求用户逐类重测 C3a～f。
