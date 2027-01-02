# 编辑正确性验证包

独立入口：[Test-EditCorrectness.ps1](Test-EditCorrectness.ps1)。判断编辑后的**音乐数据、有效选择、下一条命令、撤销/重做**是否一致。与 [批量编辑性能包](BulkEditPerformance.md) 和 [编辑后性能包](PostEditPerformance.md) 分工：本包不按耗时判定，性能包跑完也不能替代正确性断言。

## 运行

Windows x64、PowerShell 7.2+、仓库指定的 .NET SDK 及正常的 Desktop Release 构建前置条件。在仓库根目录运行，每次选择以下一条：

~~~powershell
# Quick：日常变更；无私有样本依赖
pwsh -NoProfile -File eng/Testing/Test-EditCorrectness.ps1

# Full：编辑、选择、历史、分页、剪贴板、属性、事件或呈现层大改后
pwsh -NoProfile -File eng/Testing/Test-EditCorrectness.ps1 -Suite Full

# 可将固定大样本附加到任一套件；在独立子进程内执行
pwsh -NoProfile -File eng/Testing/Test-EditCorrectness.ps1 -Suite Full -Midi 'D:\MIDI\Huge MIDIs\9KX2 18 Million Notes.mid'

# 需要重复排除时序波动时，按次串行，范围 1–20
pwsh -NoProfile -File eng/Testing/Test-EditCorrectness.ps1 -Repeat 2
~~~

- 全部静默。脚本显式禁用交互、实时音频测试；没有实窗、系统输入或系统剪贴板操作，不写入发布目录。测试使用桌面会话、离屏模型或 Dispatcher，不是屏幕像素或物理按键验收。
- 未提供 `-Midi` 时明确不跑私有样本；提供后必须存在且 SHA-256 精确匹配，不允许替换为任意同名 MIDI。普通 Quick、Full 不依赖这个文件。没有项目里的 SoundFont 依赖。
- 自动构建 Release，再以 `--no-build` 运行筛选测试。核对桌面测试及可选探针所用关键程序集与实际 Release 输出相同。若 Midora 正在运行并锁定输出，应先关闭后再执行，不接受旧 DLL 的结果。不要与其他会改写同一构建输出的测试并行。

## 覆盖矩阵

| 编号 | 入口 | 必须验证的结果 |
|---|---|---|
| EC-01 | Quick / [压缩选择集合](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/CompressedMidoraIdSetTests.cs) | 与普通集合比对；稀疏/稠密页、48/49 分界、重复或不存在的 ID、跨页、空结果、取消及百万连续 ID。分配断言只约束被测构建过程，不等于整个进程的内存上限。 |
| EC-02 | Quick / [桌面命令链](../../src/midora-desktop/Midora.Desktop.Tests/EditSelectionCorrectnessTests.cs) | Direct MIDI、Logical、SubVoice；原对象占位与 Key 越界叠加；全部、小部分或仅一项存活；4095/4096/4097 附近路径、6144 个移动者中间 2048 个撞上原占位者；主选项、锚点、来源、撤销重做一致。 |
| EC-03 | Quick / 同上 | 既有导入重复不得被顺带清理；音符+事件混选保留未编辑类型；同 Tick CC11 后来者胜，CC7 不被影响；逻辑参数点和 SubVoice 事件分别核对普通、分页路径的值与稳定 ID。明确给出的新选区与原选区裁剪要分开测试。 |
| EC-04 | Quick / 同上 | 三个固定种子各 24 步，按独立模型推导目标 Tick、Key、Gate、力度、占位和淘汰 ID；连续操作、中途 Undo/Redo 与分叉；收缩后立即 Split、Join，核对实际片段及结果选区。 |
| EC-05 | Quick / 同上 | 准备被取消、放弃、选区已变、提交前故障、进入发布段后迟到的取消、跨项目相同数值 ID 的重入隔离。真正错误的 owner/ID 仍要拒绝。 |
| EC-06 | Quick / [延迟刷新](../../src/midora-desktop/Midora.Desktop.Tests/SelectionPresentationLifecycleTests.cs) | Dispatcher 下，编辑后钢琴卷帘、力度层同步；旧框选结果不得回写。无关 Marker 命令不替换 6 万 / 100 万选区；调度器刷新前正式选择先更新，刷新后快照与历史一致。另执行应用层精确碰撞与混选测试。 |
| EC-07 | Full | 在 Quick 上增加有界编辑、跨页写入、变更集、属性与事件路由、生成、跨类型转换、剪贴板、历史、持久化往返、手势和视图选择等测试；分组以脚本为准，非整个解决方案的全量测试。 |
| EC-08 | 可选 9KX2 / [独立探针](../EditCorrectnessProbe/Program.cs) | 复现实际 Release 命令、属性和后续操作，见下。不用性能探针中的结果选择包装来代替普通桌面移动。 |
| EC-09 | Full 且显式指定 9KX2 / PagedViews | 固定运行 5 项离屏视图测试：WPF 源瓦片、原视口百万音符框选上色、翻转后的小选区、跨缓存的大框选、Arrangement 与编辑器分页对象。未指定样本的测试组排除 OptIn，避免缺少样本时提前返回被误计为成功。 |
| EC-10 | Quick / [分页对象与编译快照并发](../../src/midora-core/Midora.Application.Tests/PagedTimelineCacheConcurrencyTests.cs) | 模拟 Undo 恢复共享根后首次读与 GC 清扫重叠；对比下标、ID、枚举及结构移位后的序号；检查不足一页的追加只发布一次、弱引用可回收、逻辑音符/SubVoice/曲线的编译镜像不被后续编辑改写。暂停枚举及外部页读取时，另一线程仍可取得快照；缓存未命中保持 Pending，不得读盘、返回伪空集合或登记对象。 |
| EC-11 | Quick / [上方段条命令](../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripCommandTests.cs)；Full 另测手势及 MIDI 包装 | 蓝线与命中切点、上下层独立选择、精确右段与历史、跨页越界修剪、同代包装边界、第二次扫描取消后重试及撤销，逻辑密集与稀疏选区按所有者校验，段条命令最低 11 项。 |
| EC-12 | Quick / [上方整段剪贴](../../src/midora-desktop/Midora.Desktop.Tests/ClipboardSelectionRoutingTests.SegmentStrip.cs)；Full 另测实际多轨、剪切、过期与前缀读取 | 独立蓝线和原始位置、上下选区、保拍和原 Tick、损失取消、同代复验。隔离音乐槽不更改系统剪贴板。实窗门另见 [--verify-track](README.md)。 |
| EC-13 | Quick / [同轨多页与冷恢复](../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripPersistenceTests.cs)；Full 另测导航与上方段条 | 同轨侧栏与水平缩放共享、段条独立、冷页另存不覆盖最新值；验证重开 canonical、SMF、监听与原件。视图格式损坏、预算及旧版互读另见 [TRACK-g](../../misc/Midora-Next-Development-Requirements-2026-09-11/execution/05i-TRACK-g-Implementation.md) |
| EC-14 | Full / [多段编译目录](../../src/midora-core/Midora.Compiler.Tests/PureMidiSegmentDirectoryTests.cs) | 非相接、首尾相接、同 Root 多轨、区间裁剪和起点还原；校验分页／内存、全量／增量、事件顺序和片段来源，最低 6 项。 |
| EC-15 | Full / [独立点投影](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.PointPaste.cs)、[筛选目录](../../src/midora-desktop/Midora.Desktop.Tests/TimelineObjectFilterTests.cs)、[List 编辑](../../src/midora-desktop/Midora.Desktop.Tests/ClipboardSelectionRoutingTests.ListFilter.cs) | 三种宿主九向、原始值与界面值、半值、同刻组、覆盖和确认；List 按稳定对象反查、百万行命中与取消、隐藏选择和碰撞、不同 owner 与会话隔离。离屏菜单和控件经 WpfInteractionRegressionTests 同步执行；不使用真实剪贴板。 |
| EC-16 | Full / [双向定位](../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripTests.cs)、[概览横轴](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineRenderingTests.OverviewNavigation.cs)、[范围手势](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineA3GestureTests.TimeRange.cs) | 检查裁剪、极限 Tick、最小柄、对边锚定、取消与视图记忆。离屏 WPF 检查概览绑定、四档 DPI 下的窄带、循环来源与单次提交。覆盖工作区操作和状态，不替代真实播放听测。 |
| EC-17 | Quick / [旧序、重建和落点](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.cs)、[列表与历史](../../src/midora-desktop/Midora.Desktop.Tests/TimelineObjectListTests.OrderHistory.cs) | 每颗起音锁存的 Bank、Program，不能只看 Tick 末状态。原位编辑、创建先后、起播、腾位后下一笔量化、隐藏／打开／筛选 List 执行同一动作、撤销及重做。 |
| EC-18 | Full / [密集归并](../../src/midora-core/Midora.Application.Tests/DirectMidiPlacementScaleTests.cs)、[百万音符单点冷页](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderLocalityTests.cs)、[交叉来源](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.SameTick.cs)、[三类 List](../../src/midora-desktop/Midora.Desktop.Tests/TimelineObjectListTests.Ordering.cs) | [ORD 工程门](../../misc/Midora-Same-Tick-Order-2027-01-01/03-Verification.md#gates)中的旧链、跨精度（含整轨换算后上一排关音晚于下一排起音）、并列、端点、失败与取消、同刻多页源位置、异常包装、筛选和跨页选择。含[桌面提交后才汇总提示](../../src/midora-desktop/Midora.Desktop.Tests/EditingFeedbackTests.cs)、[无序源与内存取消](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Budgets.cs)、[完整 Inst. 三种入口拒绝与回滚](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Instrument.cs)、[多 owner 回滚和再编辑](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Continuity.cs)、[原始消息与过零](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Raw.cs)、[密集与宽跨度同一碰撞规则](../../src/midora-core/Midora.Application.Tests/DirectBulkEditTests.Order.cs)、[多轮有界归并](../../src/midora-core/Midora.Application.Tests/BoundedEditSortAdaptiveBufferTests.cs)、[选择逆序及远端无关数据](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Equivalent.cs)、[命令前先后与竞争落点](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Competition.cs)、[跨页同键定位](../../src/midora-core/Midora.Application.Tests/PureMidiContentPackTests.cs)、[原序与新消息交错](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.OldAndNew.cs)、[索引授权目录与额度独立释放](../../src/midora-core/Midora.Application.Tests/BoundedEditStorageTests.cs)。另锁定[逐笔创建的所有排列](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Insertion.cs)（单点画入和创建各 120 种）、[镜像试算与警告保留](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Equivalent.cs)、[独立索引有序性](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.EventIndex.cs)（在尾页单独打乱一类顺序，对照有历史覆盖的通用路径）。时间采样另在同机串行复测，不拿并发单测墙钟替代。 |
| EC-19 | Full / [跨层](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Consumers.cs)与[匿名工程](../../src/midora-core/Midora.Application.Tests/DirectMidiOrderTests.Fixtures.cs) | 只改变先后，核对 Full、增量、切入、缓存键、音色预取、SMF 编码与两类导入、包往返和跨轨。既有音不重触。只验证离线计划与消息，不打开设备或自动发布工程。 |

### EC-08：固定样本与判据

1. 只读加载 `9KX2 18 Million Notes.mid`（SHA-256 `948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249`）。在 MIDI Out #23 的 `[168960,169088)` 中取前 128 个不同的起点/键。预先查目标占位，再将选择移动 +30000、−29744。预期 44 个被筛掉，84 个保留，轨道内音符 1,824,636 → 1,824,592。逐个比较幸存 ID 及字段，不以计数相同代替身份相同。ORD 后，169216～169219 四个 Tick 各有原关音 24、原起音 24，连续序号无空位。以原首号 897065、每刻 48 个旧号为锚，分别加入关音 0/32/32/20、起音 32/32/20/0；期望原关音 → 移入关音 → 原起音 → 移入起音，各组内部保序。按此手写规则核对落点前后一刻及覆盖此区间的**所有**音符（包括没选中的）的每个字段和两端准确序号；再查撤销后整片还原。不能假设跨位置移动后显式序号也必须等于源值。
2. 对原始、空白、碰撞、Undo、Redo 和后续还原状态，严格读取所有 owner 成员与属性投影，校验主项、锚点以及 Start、Length、Key、Note On/Off Velocity 五个可编辑字段。
3. 从相同的碰撞后选区分别执行复制、剪切、删除、Scale、水平/垂直翻转、移调、Batch Edit、类人化、Split、Join、量化、属性修改、左/右边界、移动和复制拖动。每次检查结果、可读性及撤销还原（只读或无效操作不撤销）。本样本以 2 tick 切割应为无变化；实际产生新片段的场景由 EC-04 另测。
4. 再经桌面复制、剪切、粘贴事务，把 84 个幸存者粘到 tick 210000。核对相对起点、音高、长度、两种力度、新旧 ID 不相交和撤销。使用独立的临时音乐剪贴板槽，不访问用户剪贴板。探针复用已有 Job 守卫，进程树私有提交硬上限 6144 MiB，每 100 ms 检查工作集及系统可用内存（预留 3072 MiB）；只约束样本子进程，不是构建与 xUnit 的预算。

## 判定与扩展

输出目录为 `.tmp/EditCorrectness/<唯一批次>/`。查看命令退出码及 `results.json` 的 `Complete`，两者都成功才算通过。报告含 Git 基线、工作区变更列表、SDK、产品程序集哈希、分组计数、样本运行次数；各 `run-N` 中有 TRX（EC-09 为 `PagedViews.trx`），样本另有 `9KX2/child.stdout.log`、`child.stderr.log`、`guard.jsonl`。取证时不要只复制控制台最后一行。未选择样本时 `FixtureRuns = 0`，不能声称做过 EC-08/09。重复次数累加的是执行数，不是不同的用例数。

- 构建失败、程序集不一致、无 TRX、测试失败、意外跳过、缺少指定测试组、低于必需用例数、样本指纹错误、进程被守卫停止或结果不完整均不通过。参数预检失败可早于报告创建；中途进程被外部终止且没有完整报告时也不算通过。
- 新缺陷先添加最小重现，最好在修复前留下错误值；给出独立期望而非用待测函数为自身计算答案。避免只测已显式替换结果选择的包装器。新命令同时验证碰撞键、保留项、丢弃项、未触及项、后续命令与历史；普通编辑和分页分支分别覆盖。
- 在脚本的 `Required` / `Full` 登记类名或 `类名.方法名`，核心组用 `minimums` 防止筛选条件改坏导致静默漏测。调整固定样本或黄金值必须记录原因，不能为了通过直接更新数字。高成本或需要私人文件的用例独立开关；实窗、系统剪贴板和真实音频不得混入此包。
- 本次缺陷证据与人工复验步骤见 [修复记录](../../misc/editing/Midora-Edit-Selection-Correctness-2026-12-18.md)。
