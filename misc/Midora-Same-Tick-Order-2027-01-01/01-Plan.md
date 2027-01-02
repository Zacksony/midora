# ORD｜分步实施计划与影响面

[专题入口](README.md) · [决策单](02-Decisions.md#start) · [验证与验收](03-Verification.md#gates) · [规格衔接](../alignment.md#srs-pending) · [实现与实测](04-Implementation.md)

本页保留开工时的实施方案与验收条件。标注“改前”的代码证据来自 `84d2743`；链接用于定位当前文件，不代表旧分支仍在执行。最终行为以各主管 SRS 和 [17 项决定](02-Decisions.md#start)为准。

<a id="steps"></a>

## 先区分三种“顺序”

| 问题 | 负责的层 | 不能拿什么替代 |
|---|---|---|
| 两颗音挤在同位置，留谁？一个目标被多次覆盖，留谁？ | 编辑命令以冻结的原输入和正式碰撞规则决定结果 | 新分配的顺序号、List 行号、页面到达先后 |
| 已经留下的消息，在本轨这个 Tick 内怎样执行？ | 纯 MIDI 源对象的端点及消息显式顺序。编辑负责写入，编译负责保真 | Stable ID 的大小、音符/非音符固定大类、某次播放缓冲状态 |
| List 用一行表示一颗音或一组 Inst.，行排在哪？ | 当前 Segment / SubVoice 源数据的只读投影 | 执行日志、隐藏的 NoteOff 行、全工程跨轨混排 |

**输入与输出。** 输入是被冻结的源修订、实际动作、原对象身份与先后、换算和碰撞后的目标对象。输出是同一编辑事务中的最小顺序变更、准确失效范围和结果选择。只有源改动进入项目、历史、正式编译与缓存；List 排序和页目录不是音乐数据。失败、取消、版本失配不得留下部分改写。纯 MIDI 的局部插入针对同一 Midi Segment 的内容 Tick，不靠挪动一个 Tick 改变执行先后。

**范围界限。** 纯 MIDI 仅对本轨被编辑的位置安排新顺序。不同轨道同 Root 仍先按 Arrangement 轨道序；后轨的 PC 即使排在自己最前，也不能让前轨同刻的音换音色。段边界、生命周期、恢复、生成初始化和导出专用前缀按既有规则，不作为可重新定位的旧对象。纯 MIDI 不折叠为逻辑目标；不改逻辑映射、预滚、Loop、监听或 BASS，不新建全局排序开关。

下列是开工时的操作清单，原始代码入口对照 `042a15e`，不代表最终类划分。已按确认答复连续实施，详见[分阶段结果和复核](04-Implementation.md)。

<a id="review"></a>

## 两轮决策合并与交叉核对 · 2027-01-01

以下以[首轮 01～12](02-Decisions.md#round1)、[补充 13～16](02-Decisions.md#round2)和[实测补决 17](02-Decisions.md#q-ord17)的逐题原答为准。下文保留开工时的静态核对（代码链接定位到同名文件，实施前内容以 `84d2743` 为准）；[可执行预期](03-Verification.md#cases)对应[实现与实测](04-Implementation.md)。没有新增待答项。

| 顺序 | 判断 | 处理与边界 |
|---|---|---|
| 1 · 冻结 | 这次操作要改谁，碰撞后谁还在？ | 按命令原有规则先冻结选择、目标、表达式、随机输入及碰撞的比较依据。按身份指定某行和按坐标写入未指定行的动作分开。被淘汰的项不占位置。没有专门赢家规则的直接编辑，两名新来者按[命令前实际先后](02-Decisions.md#q-ord17)比较，音符留先、点留后。不得用新序号反选赢家（[16](02-Decisions.md#q-ord16)）。 |
| 2 · 分流 | 结构整体搬运，还是独立新落点？ | 结构走 09，保留旧演奏；普通对象看 04、05，音符两端分别看最终 Tick。完整 Inst. 另走 07；换 Tick 且关联完整才重新定位已有整组，成员留在原位只改值不重排。 |
| 3 · 留位 | 旧位置不变，是否有多个同目标？ | 直接点名的值编辑不产生新位置。未指定身份的坐标盖写按 [14](02-Decisions.md#q-ord14) 占第一条旧消息的**执行位置**，对命中的重复只保留一个结果；拖入、换目标、外来粘贴不继承旧位置。 |
| 4 · 排新组 | 多条独立消息同时到达？ | 08 先保同一来源时刻一起搬来的内部顺序，再处理不同原 Tick 的依赖。若要求形成环，[15](02-Decisions.md#q-ord15) 仅将冲突部分按原 Tick、原序作为整体安放；不倒置旧反序，也不把整批退回时间排序。 |
| 5 · 找空隙 | 目标已有消息，能否在第一颗普通音前安全插入？ | 在不动旧消息、满足 05～07 硬条件的前提下按 02、03 找位置。[13](02-Decisions.md#q-ord13) 允许相对既有普通控制的位置不完美，旧 Mod 在 Bank 前不是降级理由。15 的冲突组本身也不等于无安全位置。确无安全位置才用 06 的追加提示或硬性拒绝。 |
| 6 · 写回 | 音乐位置确定，现有序号够用吗？ | 缺空号时局部保序腾位，不能为省改号改变听感。撤销和重做都包含序号；下一次独立命令按 [16](02-Decisions.md#q-ord16) 读取已提交状态。三种 List 最后才投影结果，不参与上述决策。 |

**交错示例（由 03、13 与 §12.4.3 推得，非新增选项）。** 原有 `Mod → 高位 5 → 甲` 时新增 PC27，位置在 5 后、甲前；原有 `甲 → 高位 5 → 乙` 时，既有高位 5 是甲之后的写入，不提前借用。若进入时 Bank 为 0.0，按服务第一颗音得到 `PC27 → 甲 → 高位 5 → 乙`，甲乙均用 0.0 的 27，高位 5 留给后续 PC。两例都没有移动原有 Bank 或补写任何缺项。若目标已存在 PC，先判断是改值还是替换，不能径直套用“新增”。

**14 的改前代码证据。** [小路径](../../src/midora-core/Midora.Application/ProjectPureMidiTimelineEditCommands.cs)用 `existingByTick.TryAdd` 留下查询先返回的对象，直接改值；[精确碰撞](../../src/midora-core/Midora.Application/ExactTimelineCollisionPolicy.cs)的 `ResolveTargetedDirectMidiEvents` 在没有新 ID 进入原目标时跳过归并。[有界路径](../../src/midora-core/Midora.Application/BoundedDirectMidiEventEdits.cs)的 `PrepareBoundedDirectMidiEventLine` 先按存储位置取旧点，再以 `Overwrite` 让编辑项胜过其余候选。两路都不能以“恰好读到第一条”代替原执行序。ORD0 要对同一输入实际核对**剩余条数、位置、ID**，不将静态差异写成已复现的 UI 故障。另查 `SetDirectMidiEventValues`、`AdjustDirectMidiEventPointsCore` 的原地值调整：[已有测试](../../src/midora-core/Midora.Application.Tests/BoundedDirectMidiEventEditTests.cs)只证明未命中处的重复被保留，不能证明点名编辑不会误删同位置的另一条。

**07 与 14 不能共用默认行为。** [新建或编辑包装](../../src/midora-core/Midora.Application/ProjectInstrumentSelectionCommands.cs)内部也调用画线写入和显式成员排序；[批量移动等操作](../../src/midora-core/Midora.Application/ProjectInstrumentChangeBatchCommands.cs)则经成员变换。以实际动作、完整成员和事务最终态为准，不让坐标盖写的“第一条”覆盖完整 Inst. 的起音前保证，亦不把直接编辑单个原始成员意外升级为移动整组。

**16 的代码证据。** 改前 `ProjectInstrumentChangeOrdering.cs` 的完整 Inst. 腾位（现已并入[局部落位](../../src/midora-core/Midora.Application/DirectMidiPlacement.cs)）在普通情形给旧序号加 3，极端边界改用保序排名。[量化](../../src/midora-core/Midora.Application/ProjectTimelineQuantizeEditCommands.cs)和[高级编辑](../../src/midora-core/Midora.Application/ProjectAdvancedNoteEditCommands.cs)中，纯 MIDI 的 `AdvancedFormalOrder` 比较显式序号、再比较 ID；`CreateHumanizeRandom` 也使用这些输入。[现有测试](../../src/midora-core/Midora.Application.Tests/ProjectAdvancedTimelineEditCommandsTests.cs)的 `DirectNoteQuantizeComparesMoverAndStationaryIncumbentInBothFormalDirections` 已覆盖较晚 Tick 的音因序号更早而获胜。不能把碰撞改成按时间排序来掩盖此差别。§20.4.14、17 的本次冻结、按类型归并与 §20.6.8.3 的跨 Lane 取舍仍各管各的。

<a id="ord0"></a>

## ORD0 · 复现、冻结预期、规格先行

- **0a 原样对照。** 提炼 [768 样本和反例](03-Verification.md#baseline)为自包含数据。固定四层证据：源对象（含两个端点的原序）、编译和导出投影、每颗音起音瞬间的活动音色与待用 Bank、List 行及其实际对象。先证明原有状态恢复没有把 PC 吞掉。
- **0b 操作与预期对照表。** 每种操作标记为原样保留、原位改值、独立端点重新落位、整组插入或结构保留。每格写明赢家、幸存 ID、精确先后和不得拆开的组。成功只记一笔可撤销的修改，失败不产生新历史。标注哪些格原先就应通过、哪些是新增行为。用手写期望和独立顺序解释器做判定，不能调用待测排序器生成期望。
- **0c 规格与设计。** 获实施指令后，按[两轮决定](02-Decisions.md#start)、[交叉表](#review)和[条款清单](#srs)先修订主管规格与 ADR。技术探针若另证明确有无法兼容的情形，附最小反例回到原决策页，不默改契约。

**完成条件：** 能在未修改版本重现“先画音和先画 PC 导致不同结果”及“List 掩盖区别”，同时有至少一个必须保留两种音色的反例；列出实施后哪些期望必须改变、哪些一律不许变。

<a id="ord1"></a>

## ORD1 · 本轨同刻的局部写入（01～06、13、14、16）

**改前分支调查。** [普通创建](../../src/midora-core/Midora.Application/ProjectPureMidiEditCommands.cs)的 `CreateDirectMidiNote` 用 ID 派生一对序号，`CreateDirectMidiChannelEvent` 有显式传入和默认分配两路。前者默认用 `2 × ID` 和下一号，后者的默认值来自分配器下一号，两把尺子并不相同。因此后来创建的控制不保证先于或晚于原音，反之亦然。[点画与线画](../../src/midora-core/Midora.Application/ProjectPureMidiTimelineEditCommands.cs)的 `UpsertDirectMidiEventPoints` 又分新增与覆盖，超过 4096 的分支要单测（输入点数或原有事件数任一超过）。[创建完整 Inst.](../../src/midora-core/Midora.Application/ProjectInstrumentSelectionCommands.cs)原有预留三个位置（`ProjectInstrumentChangeOrdering.cs`）的做法，但固定前插并不适用于所有消息。须区分编辑器的默认写入与已经给定正式原序的加载、导入、历史还原，不允许一律重算。

1. **1a 共用顺序规划。** 冻结旧修订；完成现有编辑合法性、越界、碰撞和包装成员判定后，以 owner + 本地 Tick 合并未动端点、保留原位的对象与新落点。读取本时刻的起音、**从更早处延续过来且在此关音的端点**、原始通道消息、Opaque；不能只查开始于此的矩形或可见 Lane。移走对象不占新序列的旧位置；同一对象两端分别判定。
2. **1b 新增和原位。** 分别覆盖先写音后写 CC0、CC32、PC、普通 CC、Bend、通道压力，以及反向创建；普通新增按“关音 → CC0 → CC32 → PC → 普通 CC / 弯音 / 通道压力 → 起音”找位置，不重排整组。同类已有在前、新到追加，不按编号排。交错时新 Bank 赶在首个相关 PC 和首个普通起音前；普通控制服务首个普通起音，新起音在末尾。只写用户请求的目标，不自动补缺失 Bank 或 PC；仅旧普通控制反序按 13-A 正常插入。未动起音的改力度、改 Key、仅拖右侧、刷新显示、吸附回原位不搬起音；改 Gate 后确实换 Tick 的关音按 05。属性、原地调值或画线盖写已有单点保留旧位置；外来拖入、复制、粘贴即使值相同也按新落点处理，同 Tick 改目标亦然。坐标盖写命中多个同目标旧点按 14-A 只留第一处写入结果，即使新值恰与旧值相同也要核对其余重复与关联。不加旧音修正入口，不迁移或清洗样本。
3. **1c 必须保护的序列。** 列明普通控制与特殊消息边界：CC6/38、96～101 的原始参数选择/写入/解除，CC120～127、未配对 On/Off、按键压力、模式切换及未知 SysEx/Meta 不能盲目按编号或“非音符在前”排序。原始 CC 可跨 Tick 配合；不凭同刻邻接发明关联，不补发、不跨 Tick 移动。这些特殊消息新到时按来源先后追加，原位改值不搬。找不到安全位置的普通新组按 06 整组放到原序末尾，集中提示位置、总数及可能赶不上本次起音；不逐条弹窗。普通关音无法安全排在应接续的同键起音前，或完整 Inst. 无法安全成组置于普通起音前，均明确拒绝整笔，不能用末尾追加绕过。
4. **1d 写回与撤销。** 优先使用合法空隙；序号相邻、相同、顶到上限时，仅对确有必要的同刻局部做保序腾位，保留旧消息之间的实际先后；不需要拆开的并列保持原比较结果，必须在并列项间插入时把旧先后明确写出。物理空隙不足不等于音乐上没有插入位置。禁止通过制造新平局让 ID 决定听感；检查算术与容量边界。旧 Tick 仅删除不洗牌。为腾位而改号的未选对象也要进入差异、失效与 Undo，不能进入新选区。重做复用冻结结果。

**完成条件：** 在无碰撞的普通场景，先建音或先设音色应得到相同的起音音色，分配过多少无关 ID 不影响结果；用正反例验证原曲中有意义的先后得以保留；加载、删除和无实质改变的操作不触发整理。单笔和大批量路径共同使用同一套优先关系。

<a id="ord2"></a>

## ORD2 · 变换、复制与大规模事务（07～09、15～17）

**2a 入口矩阵。** 按操作最终实际落点判断，不能按“调用了哪个界面”或“ID 是否新分配”判断。以下是实施时逐行勾销的清单，不开放目前不支持的操作。

| 入口族 | 必须核对 | 主要读取/写入方 |
|---|---|---|
| 拖动、Ctrl / Alt 组合、左右边缘、浮动工具、Properties、画线 | 平移两端；仅一端改变则另一端原序不动。复制保留原件；与旧目标重合按 04；预览不写项目 | [时间线编辑](../../src/midora-core/Midora.Application/ProjectPureMidiTimelineEditCommands.cs)、[选择变换](../../src/midora-core/Midora.Application/ProjectPureMidiSelectionTransformEditCommands.cs) |
| 水平/垂直翻转、Scale、移调、Batch Edit、Humanize、Quantize、Batch Create | 只改值/音高与改变 Tick 分开。冻结原遍历、表达式、种子和碰撞输入；先取碰撞赢家；同刻一起搬的幸存者保原内部顺序，不同原 Tick 合流按 02 找位置、同类按原时间和原序，有环只将冲突部分按 15-A 保留源时间和内部顺序 | [高级编辑](../../src/midora-core/Midora.Application/ProjectAdvancedNoteEditCommands.cs)、[生成](../../src/midora-core/Midora.Application/ProjectTimelineGenerationCommands.cs)、[跨 owner](../../src/midora-core/Midora.Application/ProjectMultiOwnerAdvancedEditCommands.cs) |
| Split / Join | 保留原外端点的来源及力度。分割新切口先关再开，遇控制按 05；合并按原首音和最大终点，最后一条关音力度与决定最大终点的音可能不同。被碰撞筛掉的半片不产生幽灵事件 | [分割合并](../../src/midora-core/Midora.Application/BoundedDirectMidiSplitJoinCommands.cs)、[端点既有断言](../../src/midora-core/Midora.Application.Tests/DirectBulkEditTests.Split.cs) |
| Inst.、成员局部编辑、解除/破坏关联 | 已有包装的成员整体换 Tick 后保留身份，按 CC0 → CC32 → PC 成组排到普通起音前；改值、吸附返回原位不搬。Flip / Scale 碰撞仍拒绝；变一成员、部分剪切、完整粘贴、覆盖原成员均按事务最终状态判定，不中途解组，不把裸 Bank/PC 猜成包装 | [Inst. 编辑](../../src/midora-core/Midora.Application/ProjectInstrumentSelectionCommands.cs)、[关联解析](../../src/midora-core/Midora.Domain/InstrumentChangeResolver.cs) |
| 普通/定位粘贴、剪切后粘贴、跨 Lane、跨项目/实例、跨 TPQN、逻辑音符转 MIDI | 区分独立对象与完整结构；相对位置、精度换算、NoteOff velocity、现有同目标/同音高碰撞与幸存选区不变；剪贴板只读，目标侧安排落位 | [直接剪贴板](../../src/midora-core/Midora.Application/ProjectObjectClipboardPureMidi.cs)、[跨类型点](../../src/midora-core/Midora.Application/MusicClipboard/MusicPointPaste.cs)、[对象载荷](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelineCodec.cs) |
| 整段、整轨、多轨、段分割/合并、跨类转换、裁剪/偏移 | 搬完整结构不重排内部；跨精度合流按换算前时间再按原执行序，不按新散点类别抢先。转换到 MIDI 只对新造的内容应用相应规则。改轨序、共享关系、边界不清洗原内容 | [结构投影](../../src/midora-core/Midora.Application/MusicClipboard/MusicProjection.Arrangement.cs)、[段变换](../../src/midora-core/Midora.Application/BoundedDirectMidiSegmentTransforms.cs)、[跨类](../../src/midora-core/Midora.Application/SegmentConversionService.cs) |

**2b 小编辑和大编辑共用语义。** 对比[分页音符](../../src/midora-core/Midora.Application/BoundedDirectMidiNoteEdits.cs)与[分页事件](../../src/midora-core/Midora.Application/BoundedDirectMidiEventEdits.cs)、普通命令和批量入口实际走的分支。避免按每个候选反查全段、为每次插入搬动同刻整组或为全部对象常驻字典。建议按受影响 Tick 去重，批读端点，使用有界排序/归并与顺序补丁；空位置有快路径，高密度位置可分页。不得为新顺序破坏原 P3～P5 的选区、端点和变更范围优化。

**15 的实现约束。** 先用小规模独立对照检查保留来源内部顺序与跨来源类别依赖是否成环。只合并互相依赖的部分，不把仅排在它前后或同 Tick 到达的其他控制一并退回时间排序（见[四点例](03-Verification.md#cases)）。实际批量路径不能为同 Tick 的任意两条消息都建一条依赖边；按来源顺序及有限类别压缩关系或以等效方式归并。复测大量同刻关音、多类控制、相邻多个合流点和取消，记录最大同刻组、工作集、临时存储和耗时，防止平方级增长。

**2c 事务与依赖。** 不把内部腾位当成第二次音乐编辑；一次提交和一次撤销，包含需要调整的未选对象，保留既有成功/失败的 ID 高水位约定。16-A 不另存旧排名。给后续编辑留下的序号也是可观察结果：等价输入通过小编辑与有界路径时，除了相对顺序，还要比较实际写回的序号。核对随机种子消费、批量表达式遍历、碰撞先后、合并同键音、按下松开配对。现有 Split 测试包含确切序号、被筛掉的半片和溢出零发布；保留仍成立的数值约束，规则必须变动处先写明替代依据、补对照，不能删断言过关。

**2d 结构复制的隐含风险。** 改前[结构投影](../../src/midora-core/Midora.Application/MusicClipboard/MusicProjection.Arrangement.cs)的 `Midi` / `MidiNotes` 分流转换音符、通道及 Opaque，直接 MIDI 路径保留旧序号。不同原 Tick 的序号并不保证递增，仅换算 Tick 不足以证明 09。例如旧起音在 766（序号 40），PC 在 767（序号 2），压到同一时刻仍须起音在前。按原时刻与原执行序合并**幸存端点**，包括单独投影的关音、正 Gate 最小长度修正与保留的不透明消息；不挪动无关 Tick。

**并列次序不可依赖新 ID。** [并列比较](../../src/midora-core/Midora.Compiler/PureMidiCompilation.cs)与[对应测试](../../src/midora-core/Midora.Compiler.Tests/PagedPureMidiCompilationTests.cs)表明，现有 Direct 消息可有相同 Tick 和显式序号；同序时先看关音类别，再有旧身份兜底。[整段／整轨捕获](../../src/midora-core/Midora.Application/ProjectMusicArrangementCapture.cs)经 [SnapshotMidiSegment](../../src/midora-core/Midora.Application/ProjectObjectClipboardPureMidi.cs) 分别冻结音符、通道与 Opaque。[结构载荷](../../src/midora-core/Midora.Application/MusicClipboard/MusicStructureCodec.Midi.cs)有两端和消息的序号、包装成员位置，却没有足以重建所有跨类并列先后的原始对象 ID。

例如同刻同号的一条 PC 和一个普通起音，原来谁的 ID 较小，谁就先执行。对调原 ID，两个独立序列里的音乐字段可以完全相同，听感却不同。目标重新分配身份后，仅看这两列无法反推原序。该反例已补入[同精度、跨精度、复制和剪切验证](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.SameTick.cs)。

- **新捕获：** 在源身份尚在时固定实际先后，仅对需要消除歧义的并列在快照内写出等价顺序，不改源数据或协议。普通不冲突的顺序字段保持原值。投影时另处理 09 的时间合并，不能误把原本不同 Tick 的同号当作旧快照缺失。
- **已有快照：** 同目录升级按 [D-MI06.b](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#q2-d-mi06-b) 与 §20.6.3～4 核验：能证明兼容就沿用。只在确实需要且无法恢复原先后的不兼容情形，明确提示重新复制，不清槽、不猜、不回读源窗口。不是看到两个序号相同就拒绝。未知协议阻止写入时仍须提示使用兼容版本，不能要求用户做无法完成的重新复制。若验证发现必须改格式或扩大拒绝范围，再带证据请示。

**完成条件：** 等价输入走不同入口、不同记录数阈值和不同分页布局，幸存者、正式顺序、选择、Undo/Redo、保存重开一致。仅影响点的变更不迫使百万对象重排。整批溢出、取消、换工程、过期结果零误写。

<a id="ord3"></a>

## ORD3 · List 三种来源，一套分页契约（10～12）

**改前的行排序。** [TimelineObjectListSource](../../src/midora-desktop/Midora.Desktop/TimelineObjectListSource.cs) 的 `RowComparer` 先看 Tick，再按“音符、其他事件、Opaque”分组，最后才看 Order 和 ID。MIDI 行已有源 Order，却在类别之后才用；逻辑音符、参数点及普通模板行未传入对应源次序。仅把 Order 提到 Rank 前面不能同时修好三种视图。

| 步骤 | 读什么 | 应证明什么 |
|---|---|---|
| **3a MIDI** | 普通 Note 取 NoteOnOrder；Channel（含未配对消息）与 Opaque 各按显式顺序。核对[既有并列规则](../../src/midora-core/Midora.Compiler/Contracts.cs)中 DirectEndpointOrder、OpaqueBeforeChannel 和同序兜底，不能新造一套 ID 优先级 | 旧音在 PC 前，新音在 PC 后；相同原序值不因分页或装载次序翻转。完整 Inst. 在 PC 位置合并，成员不连续或内部不按 CC0 → CC32 → PC 时加标记，悬停解释行位置和各成员在原 Tick 的相对位置；不自动包装裸消息 |
| **3b Logical** | 参数先于普通逻辑音符，参数间按本段 Lane 源次序，不按定义次序或 Tab 排列，音符间用本段正式源次序。缺失定义、未启用映射、多个参数共同影响一个目标仍保留各自源行 | 不把映射输出、预滚后的实例时间或其他 Usage 的消息塞入列表；换底部 Tab 不改顺序 |
| **3c SubVoice** | Bank（含 CC0 / CC32）→ PC 或完整 Inst. → 弯音范围 / RPN / NRPN → 其余 CC → 弯音 → 音符；同类按模板源序，不按编号、音高或 ID | Bank/Program、参数、CC、弯音、音符读法明确；不是把一次模板播放展开，Loop、初始化、自动关音、恢复均不补行 |

**3d 冷热一致。** 在只读快照上提取稳定的行排序键；[分页候选](../../src/midora-core/Midora.Domain/PagedTimelineCollections.cs)不能以裁剪后枚举的局部下标代替正式源位置。核对 `Wrap`、首屏 `ReadFirstPage` 的有界前缀/Top-K 与 `BuildDirectoryAsync` 的完整目录、筛选结果、排名和反查统一使用同一比较规则。相同 Tick 跨页、首屏边界和多次分块归并不跳行。异常提示以未筛选的冻结源为准，不为每行重新扫全段。

**3e 交互和生命周期。** [列表投影与位置](../../src/midora-desktop/Midora.Desktop/TimelineObjectListView.cs)、[列表交互](../../src/midora-desktop/Midora.Desktop/TimelineObjectListPane.cs)、[主窗路由](../../src/midora-desktop/Midora.Desktop/MainWindow.TimelineObjectList.cs)复核：屏上相邻范围遵从新行序；定位、属性、右键、快捷键仍针对冻结对象；筛选不挪相对次序、隐藏选择不误删。状态相等判定覆盖仅顺序/包装改变，迟到的后台目录、定位和选择不得覆盖新版本。隐藏不扫描、不保活；保存的行位置按原标量语义安全恢复，不新存排序表或选择。

**完成条件：** [List 测试](../../src/midora-desktop/Midora.Desktop.Tests/TimelineObjectListTests.cs)中按旧行号写死的预期逐条核实，用“对象身份＋类型＋次序”验证新契约，保留原有值域、行数、冷页、取消和释放断言。隐藏 List 与打开、筛选之后对同一组有效对象执行同一命令，音乐结果一致。

<a id="ord4"></a>

## ORD4 · 合验与解除阻塞

- 运行[跨层对照和性能门](03-Verification.md#gates)，尤其验证“只改变先后、相同 Tick/Key/Value”的编辑确实让该失效的编译与 PCM 缓存失效。不因一次 List 刷新触发重新编译。
- 产出可重建的匿名工装与分项结果，解释“为什么打开原件听起来仍旧”。按[两组人工验收](03-Verification.md#uat)一次交付，记录每项首次结果与补测。按[放行条件](README.md#order)决定何时更新交接并回 CW。

<a id="srs"></a>

## 实施前规格对照（实际修订见实现记录）

| 去向 | 已有约束与需要补齐的界限 |
|---|---|
| [§23.4.2、23.6、23.9.3、23.14.3 纯 MIDI](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) | 正式顺序是绝对 Tick → 全局轨序 → 显式顺序，保留重复、原始消息和 FIFO。新增“编辑生成顺序”主管规则，与不重新解释导入/既有原序并列。核对 §23.7、§23.12.7、§23.15、§23.18～19 的范围、警告、持久化和性能门 |
| [§8.55.4 显式关联、§8.60 声部排序](../Midora-SRS-Initial-Release-v0.1/08-SubVoice-and-MIDI-Event-Editing.md) · [原答 D-IN02.a～c](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md) | 原位仅改值和包装身份继续保留，07-A 只替代已有纯 MIDI 包装确实换 Tick 时的顺序例外，不移植到 SubVoice；Q-ORD06 不得暗改新包装保证。SubVoice 排序作为 List 依据，不改编译 |
| [§20.4.11、14～19、20.6 编辑和剪贴板](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) · [§24.10](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md) | 保留 §20.4.14、17 的命令前冻结和原有取舍，注明 16-A 对下一笔编辑的影响，明确 §20.4.17 “只改 Tick”的适用边界：新落点所需顺序维护与未移动的原事件、值、目标、载荷分开；对照分割的形式序、量化碰撞、结构复制和跨类型转换 |
| [§18.2.7～8 变体与对象列表](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) · [§11.11、17.7、18 逻辑顺序](../Midora-SRS-Initial-Release-v0.1/11-Logical-Tracks-Segments-and-Arrangement-Semantics.md) | 按 14-A 与 §23.14.3 一并明确多条同目标按坐标盖写的位置，区分点名修改。现行“确定性同刻顺序”不足以唯一确定三种显示键。写清起音行、包装行、同刻并列、源对象与实际触发的区别，并核对 §20.1.4、20.3 |
| [§12.4.3、12.11.7 编译](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) · [§13 播放](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) · [§14.12 导出](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md) · [§15 渲染](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md) · [§16 持久化](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) | 复核既有读取方，无产品含义变化则不改。只用现有端点、消息序号与成员身份；不新存来源标签、UI 排序或编译快照。若现有载荷无法满足决定，先拿最小反例再确认，不能私改格式 |

**ORD0 留痕。** 依原答和[维护清单](../maintenance/README.md#srs-sync)补主管条款、[00 文控](../Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md)和[22.1～2 不变量/主题索引](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。重点对照 INV-040、050、077、096、112、119～120；回归 INV-033、051、053、055、061、071，不因增加索引就重写未变约束。对照 [ADR-PMIDI-004/005/010/011](../midi/Midora-Pure-MIDI-Tracks-and-SMF-Import-Architecture-Decisions.md)、[ADR-CORE-044](../compiler/Midora-Core-Architecture-Decisions.md)、[有界事务](../composition/Midora-Paged-Selection-and-Edit-Transaction-Architecture-Decisions.md)和[桌面 ADR](../desktop/Midora-WPF-UI-Architecture-Decisions.md)，记录为什么选择在写入时安放、如何保留旧序和分页成本、何时明确失败。同步后在[衔接页](../alignment.md#srs-pending)注明去处，和工程验收分开。
