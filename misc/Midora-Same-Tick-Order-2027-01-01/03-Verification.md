# ORD｜证据、工程复测与两组人工验收

[专题入口](README.md) · [步骤与代码](01-Plan.md#steps) · [决策单](02-Decisions.md#start) · [直接看手验](#uat)

<a id="baseline"></a>

## 既有调查：为什么相同位置重建后换了音色

**上次排查的离线记录，基线 `042a15e`，非本轮复测。** 用户项目 `270101.midora` 的一个 MIDI Segment，段起点和内容偏移均为 0，长度 3072，11 个音符、3 条独立事件，没有显式 Inst. 包装。旧音 Gate 192、Velocity 100。此前通过 Release 的打开、实际编辑命令、播放编译、48 kHz 渲染计划与 List 读行进行核对，不依赖试听猜测。下表只列相关消息，序号既不是音高也不是毫秒。

| 工程状态 | 768 的相关消息实际先后 | 从头 / 从 768 开始，该起音所用 Program | 下一颗 960 |
|---|---|---|---|
| 原件 | CC1=127（8）→ 起音（12）→ CC0=0（72）→ PC27（73） | 0 / 0 | 27 |
| 删除原音再在原位创建同样音符 | CC1=127 → CC0=0 → PC27 → 起音（152） | 27 / 27 | 27 |
| 撤销创建、再撤销删除，随后重做这两步 | 原序恢复，重做回后一序列 | 撤销后 0，重做后 27 | 27 |
| 从原件另测创建完整 Inst. 0.0 / 27 | CC0=0 → CC32=0 → PC27 → CC1=127 → 起音 | 已采用 27（明确补写 CC32） | — |

**旧版 List 却没有显示两者的差别**：原音和重新创建的音都列在 PC 前。程序执行分别遵循两个源序，区别不是音色库丢消息。只取 768 处理完毕时的 Program，两份都得到 27，**这样的断言完全检不出问题**。必须观察每一个 NoteOn 发生时的状态，并区分已用音色与下一次 PC 待用的 Bank。

此前另以合成逻辑工程组合隔离开关、模板/映射、激活/中段、四种重建情况和两个起播点，得到 64 组全量与增量对照，观察到 Bank 2.3 → PC27 → CC1=127 → 起音；没有复现本例纯 MIDI 的创建次序问题。它不证明 List 正确，也不涵盖全部逻辑组合。此前两组相关编译测试分别为 52、19 项通过，均是旧基线，不能当作 ORD 已通过。

<details>
<summary>此前编译器测试的复查命令（仓库根目录、对应 Release 已构建）</summary>

```powershell
dotnet test src/midora-core/Midora.Compiler.Tests/Midora.Compiler.Tests.csproj -c Release --no-build --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter 'FullyQualifiedName~CanonicalOrderingAndFoldingTests|FullyQualifiedName~EffectiveParameterTests.ExplicitComponentsOverrideOnlyTheirTargetAndPrecedeTheWinningProgram|FullyQualifiedName~EffectiveParameterTests.ProgramDependsOnBothBankComponentsEvenWhenTheirSourcesHaveDifferentPriority|FullyQualifiedName~EffectiveParameterTests.SharedTracksWithIdenticalLocalSequenceNumbersKeepOnlyTheWinningBankAndParameterGroup|FullyQualifiedName~EffectiveParameterTests.LogicalProgramAdoptsOnlyTheBankActiveAtExecution|FullyQualifiedName~EffectiveParameterTests.RepeatedProgramRequiresAnExplicitTemplatePc|FullyQualifiedName~CompilationTests.RangeStartRestoresStateWithoutRetriggeringEarlierNote|FullyQualifiedName~MappingAndLifecycleTests.LogicalParameterMappingComposesFromRawSubVoiceStateAndWinsSameTickConflict'
dotnet test src/midora-core/Midora.Compiler.Tests/Midora.Compiler.Tests.csproj -c Release --no-restore --no-build -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter 'FullyQualifiedName~PureMidiCompilationTests.RootMergesChildTracksInExplicitOrderAndKeepsDirectDuplicates|FullyQualifiedName~PureMidiCompilationTests.MidiExportAggregatesCrossTrackSameTickCompatibilityWarningsPerRoot|FullyQualifiedName~ChannelStateRecoveryTests.SharedBankAndRepeatedPcUseTheirExecutionTimeSnapshots|FullyQualifiedName~ChannelStateRecoveryTests.RestoreDoesNotAdoptTheLatestBankAtTheProjectBaselineOrInventAProgram|FullyQualifiedName~ChannelStateRecoveryTests.RootBankDefaultsRespectEitherSpellingAndNeverReorderRawDuplicates|FullyQualifiedName~PureMidiRangeInfrastructureTests.RawPrefixBuildIsLimitedToActualInteractions|FullyQualifiedName~PureMidiBoundaryProjectionTests.PresetIndexMatchesEveryOnsetIncludingSameTickOrderOffsetsAndOverlays'
```

这两条是旧测试筛选，不包含临时样本探针。此前探针用 `MidoraProjectPackageV1.OpenAsync`、`ProjectCompilationSession.CompileForPlayback`、`GetOrCreateRealtimeRenderPlan`、`TimelineObjectListSource.ReadRowsAsync` 和正式删除/创建/历史命令。实施时应做成可复用自包含测试，不依赖旧临时程序或用户原文件。

</details>

### 最小复现与保护样本（工程矩阵；手验子集见下）

- **F1 旧序与新序。** 自造一轨一段，设进入 768 时 Program 0，按上表原序放入一个正长音和三条原始消息；960 再放一颗音，另造一份只让 768 的起音在 PC 后。保留 CC32 缺省。断言打开、只看 List、另存重开不“修复”原序。再从空白分别用正式命令先建音和先建状态，不能把这两个编辑用例偷换成直接指定 Order。
- **F2 刻意交错。** 同刻 `PC12 → A → PC27 → B` 必须听到两个程序；全体控制抢先会让 A 也变成 27。另备只在目标处有 `A → PC12` 的独立样本，前态为 0，供原位改值与从后方拖入替换对比。再造 `PC12 → Bank5 → A`，进入时 Bank 0；A 用 Bank 0 的 12，后续 PC 才采用 5。对照原始 `On → Off`，不能套用普通端点规则倒转后留下悬挂音。
- **F3 三列表。** 带包装和未包装两组、同刻 Opaque、不同来源次序和控制编号、反向 ID、断裂参数、同刻多音。另造大量同刻对象跨首屏和多页的版本，留有可快速定位的特征值。
- **F4 结构与范围。** 两轨共享 Root，同刻 PC 与音分属不同轨；另建非零段起点/偏移、含段外事件、连续相接段、跨 TPQN 结构粘贴及逻辑多映射对照。

<a id="gates"></a>

## 工程门（[分阶段结果与首次失败](04-Implementation.md)）

每步先运行对应定向用例，再在 ORD4 联跑。各行须记录基线、构建身份、命令、输入规模、实际结果、失败与复测。预期按回答冻结；涉及可听差异的例子先用离线事件/状态证明，再供人核听。默认遵守[静默验证](../../eng/Testing/README.md)，不启动用户工程、真实窗口或音频设备。

| 编号 | 对照 | 失败判据 |
|---|---|---|
| ORD-T01 · 0/1 | F1/F2，已有工程、SMF 内存/流式导入、分页源与编辑覆盖层；顺序相等、相邻、靠近上限。旧 ID 仅作身份，额外创建无关对象改变分配高水位 | 仅导入、打开、查看、保存就改了原序；同条件新操作因 ID 不同而改变音色；升版或多存一份排序 |
| ORD-T02 · 1 | Q01～04：先画普通音后逐条加控制，反向、穿插、多音不同 Key、只补部分 Bank、原位改值、同位置画线、删重建、从外面拖入。用既有包装新建与原始 Lane 分别测试 | 原音被无关修改搬动；Bank 被误当作 PC 即时生效；给裸事件自动补 PC、补 Bank 或组装 Inst.；未触及重复被删除 |
| ORD-T03 · 1/2 | Q05～06：改 Gate 只动尾端、拖左缘只动起端、上下移 Key、切口、踏板上下、旧同键重叠及 FIFO、NoteOn 0、原始 On/Off、按键压力、CC120/123、RPN/NRPN 交错与跨 Tick、模式与未知 SysEx、Meta 移动/删除 | 倒转旧端点、插断原始序列、改写未知 payload、误造清理、漏读跨页关音或缺少已选分支的例外反馈 |
| ORD-T04 · 2 | 按[操作矩阵](01-Plan.md#ord2)逐入口执行，Q07～09 比同 Tick 搬运与不同 Tick 合流；覆盖同目标碰撞、保持原值的覆盖、同键重叠、包装成员部分改动、列外隐藏对象，分割后仅一半幸存、Join 嵌套长度 | 赢家、力度、ID、命令后有效选择、显式关联或跨工具下一步错误；改变整段而非受影响落点；新增不兼容的载荷 |
| ORD-T05 · 2 | 分阶段注入取消、资源耗尽、受检算术溢出、临时盘错误、修订过期；多 owner 有一项失败；成功时 Undo、Redo、另存重开，重新执行正式操作 | 崩溃、部分写入、错误 Undo、溢出回绕、残留临时页、失败后选择改变；Redo 重新抽签或依当前排序再计算 |
| ORD-T06 · 3 | Q10～12，F3，冷读与完整排序前 256 行逐行一致；跨边界同刻组、筛选前后、快速切 Tab/关列表、重开、撤销后重新定位。验证包装及单成员、锁定目标和隐藏选择 | 相同对象跳位、丢/重复行、相同成员计数错误、旧请求回填、筛选改源顺序、隐藏仍建目录；打开或筛选触发 Modified、Undo 或编译 |
| ORD-T07 · 4 | F1～F4，Full 对 Incremental、内存对分页、一次读对多窗口拼接、冷/热/Undo/Redo；从 0、767、768、769、960 起播或跳转，比较边界前后、跨轨同 Root、监听、使用音色索引与 SMF 每轨真实顺序 | 切入时重复执行 768 事件、769 补触旧音、沿用过时的音色/缓存、切点错位、轨序被局部排序压过、吞掉导出警告 |
| ORD-T08 · 0～4 | [补充反例和连续命令](#cases)，按 13～17 已确认结果分步执行 | 两条实现路径答案不同；用最终状态掩盖第一颗音的差异；碰撞赢家由本次新序号决定；改变了未命中的重复 |

<a id="cases"></a>

### 联合反例与后续命令（ORD-T08）

以下是**工程用例**，不额外增加人工批次。起点和内容偏移均设 0，除非另注，进入时使用 Bank 0.0、Program 0。用独立样本分别走小编辑、有界路径及保存后重开，读每颗音起音瞬间的状态，不能只比较该 Tick 结束时的值。

| 规则 | 输入与动作 | 固定预期 |
|---|---|---|
| [13](02-Decisions.md#q-ord13) | 给 `Mod → 高位5 → 甲` 加 PC27。对照 `高位5 → Mod → 甲` 和 `甲 → 高位5 → 乙` | 第一组 `Mod → 高位5 → PC27 → 甲`，第二组 `高位5 → PC27 → Mod → 甲`，甲均用 5.0 的 27，不为 Mod 提示。第三组新 PC 在甲前，甲乙均用 0.0 的 27，下一次 PC 才用 5.0。旧消息相对位置不变 |
| 05、06、13 对照 | 已有 `甲起音 → 旧音关音`，新写踏板。另测能正常插入但第一条序号已是 0、完整 Inst. 无法安全提前、普通关音无法排在应接续的同键起音前 | 踏板只能追加并汇总提示；仅缺空号则腾位正常插入，不提示“赶不上”。两项硬性冲突分别整笔拒绝，多目标无部分提交 |
| [14](02-Decisions.md#q-ord14) | F2 的 `PC12 → 甲 → PC27 → 乙`，未指定 ID 从右向左画线写 40，在该 Tick 收笔。故意反转容器次序与执行顺序，再用同编号 CC 复测 | 只留 `PC40 → 甲 → 乙`，两颗都用 40。撤销恢复两条 PC 和原身份。另测第一条已是 40：仍须归并。独立改变段事件数和一次画线点数到 4095/4096/4097，幸存身份、位置、完整关联和 Undo 均一致 |
| 04、07、14 对照 | 每次重置 F2。明确指定第二条 PC 改为 40；从外部贴入一条 40；只改另一 Tick；另用完整 Inst. 在同处创建 | 点名后是 `PC12 → 甲 → PC40 → 乙`；外来替换按新落点，甲乙用 40；未触及仍为 12、27。完整 Inst. 独立按 CC0 → CC32 → PC 成组放在起音前，不能借用画线第一处留位 |
| [15](02-Decisions.md#q-ord15) | 766 同刻 `PC27 → 高位5`，767 低位9，按 8 Tick 网格量化到 768 的甲处。另测仅 766 PC27、767 高位5 | 冲突例为 `PC27 → 高位5 → 低位9 → 甲`，甲用 0.0 的 27，待用 5.9，下一次 PC 才采用。无环对照为 `高位5 → PC27 → 甲`，甲用 5.0 的 27。换选择枚举顺序不变，无关位置仍按普通规则 |
| 08、15 局部冲突 | 上一行冲突例另加 **765 的 Mod**，四点都按同一 8 Tick 网格量化到 768 | `PC27 → 高位5 → 低位9 → Mod → 甲`。Mod 不在冲突内，按普通类别放在音色准备后。若把四点一律按原时间排，Mod 会错误地排在 PC 前；若把四点一律按类别排，甲会错误地用 5.9 |
| [16](02-Decisions.md#q-ord16) | 同键甲乙在 768/769，各长 2 Tick，起音序号 0/1、力度 40/100。直接按 4 Tick 网格只量化起点，或先在 768 分两笔插 CC1 和 CC11 再量化 | 直接量化留甲（40）；甲为腾位顺延到 2 或更大且乙仍为 1 时留乙（100）。对照原有空号足够时不改旧序号。撤销量化回到插入后，继续撤销两次回到插入前；重做逐步恢复，另存重开后重新执行与相同源状态一致 |
| [17](02-Decisions.md#q-ord17) | 让同位置 PC 依次执行 27、12，同键起音依次为力度 22、111，ID 先后均与执行相反。分别移动、Ctrl 复制，反转选择顺序，分别补 4097 条远处音符、CC、两者或都不补 | 到达处仅 PC12、力度 22；原位未选项不动。另测跨源 Tick、同号原始关音、已有占位、密集和稀疏路径及 Undo/Redo。量化照第 16 项，碰撞不能用落位后的新序号裁定 |
| 16 连续操作 | 同目标事件量化、固定种子 Humanize、另设一组命令开始前序号相等的合法输入。改变分页、缓存与选择枚举顺序 | 按每笔开始时的正式顺序独立求值；事件碰撞按原形式序留后。相同输入和种子的抽样一致；必要改号后允许抽样改变，不要求结果必然不同。不能由本笔排序反选赢家；Redo 不重抽 |
| 09、10 对照 | 整段从 TPQN 480 贴到 96；原 766 起音序号 40、767 PC 序号 2，同映射到 153（段起点和偏移为 0）；另置同序号、异类型及重分 ID 的样本 | 正长音在 PC 前。检查起音、关音、通道与 Opaque 合并保序，不可只排音符数组；定位与筛选不改相对位置。夹在包装成员间的行即使被筛掉，异常提示仍在 |
| 09、16 并列快照 | 同 Tick 同序号的 PC27 和普通起音甲，交换两者原 ID 造出两份旧序。分别新复制、剪切整段及含该段的混合整轨，同实例和跨实例粘贴；再单测旧快照 | 两份各保留原有的 `PC27 → 甲`、`甲 → PC27`，不能由新 ID 决定。旧快照能证明先后的仍成功；确属不兼容且无法恢复原序的，明确提示重新复制，不清槽、不改目标。另测同号关音类别可定序、不同原 Tick 同号的情况；区分已知旧快照与阻止写入的未知协议（后者按 §20.6 提示兼容版本）。不能仅凭同号拒绝 |

**改前断言与复查。** [跨 TPQN 结构用例](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Timing.cs) `TimingSegmentResolvesOnlyNewGroupsAndPreservesImportedOrdersAndMembers` 的两组音从原 Tick 1、2 汇到目标 Tick 1。`84d2743` 的断言会核对排好序的序号集合 `12、19、23` 和 `关音序号 = 起音序号 + 500`，却不能证明原 Tick 1 的两颗音仍先于原 Tick 2 幸存的另一键。按 09 独立核对每个幸存端点来自哪里、目标实际先后以及跨类消息，不能只看数值集合。此例原 Tick 1 的起音 19、23 不动；后到的 Key 62 原起音号 12 不能排到它们之前，在共同投影中放到 50，其不同刻的关音仍为 512。保留淘汰数、成员与力度断言；另见[按来源逐个比对的跨类反例](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.SameTick.cs)。

**独立读取校验。** 扫描[正式编译顺序](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs)、[分页输出](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs)、[音色切点](../../src/midora-core/Midora.Compiler/PureMidiPresetProjection.cs)和[边界恢复](../../src/midora-core/Midora.Compiler/PureMidiRangeBoundaries.cs)。比较起音之前、恰在起音、同刻全部处理之后三种读数；同一瞬间两颗音也要单独记。让测试里的小型顺序解释器逐条消费并与手写结果对照，不复用产品的比较函数。SMF 重新解码核对原始轨内相对顺序，明确扣除规定的文件专用初始化和必要清理；不要求导出与源文件逐字节相同，不承诺外部播放器能遵循跨 MTrk 的总序。

### 时间、内存与复用

- **规模与形状。** 短段、首屏 255/256/257、编辑页 4095/4096/4097、端点页 16383/16384/16385，另用十万/百万级稀疏与单 Tick 极密数据。极密组使用合法导入重复、不同类原始消息或大量旧音同刻结束，不假设新绘制可以无视 128 键和碰撞规则。
- **编辑。** 在巨大但仅局部触及的工程测一次插入、已有点改值、移动含关音的范围、拆分、密集 CC 粘贴、批量量化及 Undo/Redo。记录各类页读取、触及时刻/对象数、重编号量、命令耗时、撤销、峰值、保留量、临时页与取消回收。禁止按“对象数 × 同刻组长度”反复全扫；大编辑继续执行 INV-096（4096 记录页、每 256 条检查取消、工作区和驻留暂存各 64 MiB、自有临时盘 16 GiB、候选/结果 1 亿条）。这些不是整个应用进程的内存上限。
- **List。** 分开计首屏、目录完成、跳末尾、筛选、定位、跨页选择、隐藏与关闭释放。稀疏首屏不得等待全排序；首 Tick 百万项也要有界可取消。不能用全对象数组或百万 WPF 行换速度。
- **复用。** 先补[正确性包](../../eng/Testing/EditCorrectness.md)中缺少的先后和连续命令断言，再接入[批量性能](../../eng/Testing/BulkEditPerformance.md)、[范围对照](../../eng/PureMidiRangeProbe/README.md)及适用的[编辑后回归](../../eng/Testing/PostEditPerformance.md)。按工具原门槛、同机同样本串行对照，正式比较至少三轮，保留失败。若新规则有意改变摘要，先给逐对象语义差异和新基线依据，另设结果不变的可比组；不关掉指纹检查。实曲、9KX2、实窗或实时音频按实施当次授权单列，未跑不写通过。

<a id="uat"></a>

## 人工验收｜同一版本，一次交付

**统一验收：[8 项全部通过](#uat-results)。** 使用本轮 Release 桌面版和仓库根目录 `outputs/ORD-20270101/` 下的 7 个独立 `.midora` 工程。不是安装包；无需改动原件、导入外部 MIDI 或另开实例。以下均用**段内相对 Tick、从 0 计的 Program**，每拍 192。01 选支持 Bank 0.0、Program 0 / 12 / 27 且容易听出区别的音色库；每个独立操作前撤销或不保存重开。打开旧谱不自动挪音；看不到音色差别时可对照 List，但不要把缺音色当作听感通过。02 只需看列表，不必听音。13～17 的极端组合由工程门检查。

**如何再生成。** [工装测试](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Fixtures.cs)默认只写入独立临时目录，验证后清理。在仓库根目录执行以下命令才会另外拷到 `outputs/`；同名目录已存在则换一个新的 `ORD-…`，不会覆盖先前的验收文件。

```powershell
dotnet test src/midora-core/Midora.Application.Tests -c Release --filter "FullyQualifiedName~AcceptanceFixturesCompileAndPreserve" -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 -e MIDORA_ORD_UAT_NAME=ORD-20270101
```

<a id="uat-ord-01"></a>

### UAT-ORD-01 · 听感、编辑与兼容

| 项 | 操作 | 预期 |
|---|---|---|
| 01.a 原序 | `F1a-original`，Piano，从头、从 768 播；改 768 处旧音的力度或右边界。对比 `F1b-rebuilt` | 原版 768 的 Key 60 用 0，960 的 Key 63 用 27；仅力度或尾端变更不搬起音。重建版两音都用 27 |
| 01.b 新作 | `F1c-draw` 的 Piano 有两段，各在段内 768 操作。第一段先画音再画 Bank 0.0、PC27，第二段反过来；再加一个同刻不同 Key。回 `F1a-original`，把 Key 60 拖到空处松手，再拖回 | 两段普通新作都用 27。旧音移出再回也用 27；撤销两笔还原为 0，重做恢复 27 |
| 01.c 换位 | `F2a-replace`，Piano。768 的 PC12 在原地改成 27；还原后把 1536 的 PC27 拖入 768 替换。另将 2304 的完整 Inst. 拖到 1920，撤销再 Ctrl 拖一份；也试量化或粘贴 | 原位改值仍在旧音之后，旧音用 0；外来替换则用 27。1920 的 Key 64 从 27 变为 12，移动或复制均整组在它前。每次只撤销一笔，无关位置不乱 |
| 01.d 原曲保护 | `F2b-interleaved`，Piano，另存重开，768 画 Mod 后加不同 Key 同刻音。再开 `F4-shared` 比较 Piano 和 PC 27 两轨 | 交错两音 Key 48、72 分别用 12、27，另存不变。Mod 在第一颗音前，新音用 27。共享两轨中晚轨的 PC 不能抢在早轨起音前，768、960 仍分别用 0、27 |

<a id="uat-ord-02"></a>

### UAT-ORD-02 · 三种钢琴卷帘 List

| 项 | 操作 | 预期 |
|---|---|---|
| 02.a MIDI | 对比 F1a、F1b 的 768。再开 `F3-lists` → MIDI - Inst. + CC1：定位 384 的普通 PC、768 的包装和其中一个成员；对比 960 | 原版音在 PC 前，重建版在后。384 为裸 PC，768 的 Inst. 仅在 PC 位置列一行（在 Key 62 后），悬停可读三个位置 1、3、4，有交错标记；960 连续则无标记。只定位一个成员不会误选其余 |
| 02.b 逻辑 | 同一 F3 → Logical - B before A，观察 768；换 Lane Tab 次序、隐藏再打开 List | B=80 → A=40 → Key 60，仍按本段 Lane 源序，不因定义顺序或 Tab 改变，无虚构的映射结果行 |
| 02.c SubVoice | 同一 F3 → 事件乐器 List source → 第一条 SubVoice，观察 192，筛选一种类型后清空 | Bank → Program → CC11 → CC1 → 弯音 → 两颗模板音（67、60）；一音一行，不列关音或循环展开对象 |
| 02.d 冷热与选区 | 同一 F3 → MIDI - Inst. + CC1，从 1536 起每 2 Tick 一条 CC1，共 8,200 条。刚打开和目录完成后各试 Locate、跨页 Shift 选择；筛选后改值、撤销、清筛选 | 位置不跳，可到末条 17934，操作对象与看到的一致，隐藏选择未误改，撤销还原。只看 List 不会把工程标为已修改 |

<a id="uat-results"></a>

### 2027-01-02 · 用户人工验收结果

> UAT-ORD-01.a～d、UAT-ORD-02.a～d 验收通过。

| 批次 | 确认范围 | 结果 |
|---|---|---|
| [UAT-ORD-01](#uat-ord-01) | a 原序、b 新作、c 换位、d 原曲保护 | 4/4 通过 |
| [UAT-ORD-02](#uat-ord-02) | a MIDI、b 逻辑、c SubVoice、d 冷热与选区 | 4/4 通过 |

[工程实测与复查](04-Implementation.md#final-validation)单列。本轮 7 个验收工程已生成并逐个回读，标准目录 Release 主库 `95BF13EA3FC0`、Application `184541FE73E7`（SHA-256 前 12 位）。

ORD 对 CW 的前置阻塞已解除，CW 仍按原计划另行确认开工。**SRS 同步：** [ORD 实施已同步规格与 ADR](README.md#sync)；本次仅记录验收，未改变需求，无需新增修订。
