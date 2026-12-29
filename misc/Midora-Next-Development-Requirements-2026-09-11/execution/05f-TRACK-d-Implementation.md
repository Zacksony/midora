# R30 · TRACK-d｜同轨段条直接编辑与本段结束手柄

## 实施前追踪

承接 [TRACK-c](05e-TRACK-c-Implementation.md)。依据 [05a §12.2、§15](05a-Segment-Tracks-TRACK.md#track-strip)、[05b T-TRACK-02l～n](05b-TRACK-Delivery-and-Acceptance.md#track-d)、已确认的 D-TRACK04.e～g／07.a／08.b、d、g，核对 SRS §11、§18.1～2、§20.1／3～4、§24、INV-063／083／095／097～099。

- 输入：本页 Logical／MIDI Segment、实际 Track 稳定身份、修订绑定的段区间、上下独立选择、按下位置与修饰键、主卷帘有效步长、Arrangement 默认段长。上方按全曲时间；下方只认当前段本地时间，不借上方选择或侧栏高亮行。
- 正式输出：复用建段、擦除、移动／复制、裁剪窗口命令。创建和拖拽在松开时提交有效结果，擦除沿用按下命中；每次成功操作一笔历史。移动带内容，调边不移动内容。Ctrl 拖主体成功只选副本。刷新所有相关页和撤销书签，不隐式进入结果段。
- 特例：SRS §18.1.5 普通重叠拒绝在原 Arrangement 不变。新增段条建段可截到正空隙；仅上方单段右界和下方本段手柄可精确贴同轨下一段，含空段。原始增量到达或吸附越过均贴边。以原长与有效步长较小者保底；全曲和本地端点均不得溢出。多段、左界、复制、移动仍按普通重叠规则整笔检查。段条工具仅手动显示。
- 失败与运行时：预览不改源、不逐帧读段内容。失捕获、Esc、切页、收起上方正在进行的手势、锁定、选择或修订失效、无变化均不得误提交。非法目标显示反馈，命令拒绝不部分写入，不制造编译诊断。下方手柄在段条隐藏时独立可用。
- 持久化和非目标：只有正式音乐改动进入 Project；预览、选择及手势不写项目。无新文件格式、音频或编译语义。整段菜单变换／切割、剪贴和视图持久化分别归 e／f／g，不在本步扩展。

## 实施内容

- **T-TRACK-02l** · [两种模板入口](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 共用 [段条与本地手柄交互](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.SegmentEdits.cs)。Draw 点空位按 Arrangement 默认段长创建，拖动使用卷帘网格，止于正空隙；Erase 只擦命中段。Select 单击最初使用按下的半开区间与修饰键（已由[追加调整](#strip-polish)改为定位蓝线），过拖动阈值才框选。Draw 多选按下不收敛，直接拖主体整组移动，Ctrl 拖复制，Alt 忽略边缘强制拖主体；Ctrl 拖手柄仍只裁剪。手动工具也能移、复制、调左右界。段体过窄（小于 6 DIP）时保留主体，用工具精确调边或先放大；其余手柄朝各自段内命中。Draw 双击手柄不跳页。
- **T-TRACK-02m** · [窗口算术](../../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/SegmentEditGeometry.cs) 和 [拖动计划](../../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/SegmentDragPlan.cs) 共享按下时的网格，Bar 按全曲拍号。主卷帘时间尺不论工具均可拖本段尾部，不要求段条展开。受限时显示实际增量、长度和 `Next Segment`，两个画布共享同一次右界预览。无效多段目标显示 `Invalid`，松开不发布。Esc、解除捕获、切工具、禁编、换页、换修订或选区失效会撤掉预览。沿用 SubVoice 末端帽外观；SubVoice、Vel. 和 Lane 不接这个手柄。
- **T-TRACK-02n** · [单轨命令](../../../src/midora-desktop/Midora.Desktop/SegmentStripEditCommand.cs) 只接受当前实际轨的稳定 ID 与区间；准备阶段重验成员和邻段，正式变更复用 [Arrangement 的同类型命令](../../../src/midora-desktop/Midora.Desktop/ArrangementGestureEditCommand.cs)。发布前再核对页、投影、选区及发布修订。单段右端可贴边，但移动、复制、左裁及多选调边不挤开相邻段。左侧扩到裁剪原点以外时由既有命令调整本地坐标，音符的全曲位置不挪。
- **结果与生命周期** · [主窗口](../../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentStrip.cs) 复用可取消的准备及一次性发布。建段和复制以本轨提交前后的根身份差定位结果，不猜子音符分配占用的 ID。只改变上方结果选择，不另扫下方的选中音符。历史在结果选择发布后采集；投影还未换代时延后核对新 ID，兼容 Dispatcher 尚未刷新就撤销。删除正在看的段按既有生命周期关页，不因 Undo 擅自重开。
- **成本边界** · [单轨投影](../../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRenderSnapshot.SegmentStrip.cs) 借用已排序区间；单点／稀疏移动用索引，密集移动按两个有序游标检查，全选整轨平移没有静止障碍。按下时计算限制；重复同一有效增量不重算冲突。保留按可见范围查预览的路径。不缓存段内音符，不在移动帧创建新项目或编译。实际复制内容的代价仍由原有正式命令承担。

### 追加设计 · 关闭与已进入的刷新

Quick 的 4,097 音符回滚用例在断言完成后的会话销毁阶段曾失败（本地 `.tmp/EditCorrectness/2adb766dddcc424f8060d1873c339c98/run-1/Desktop.trx`）。编译线程沿 `OnCompilationChanged → DrainPendingModelRefresh → RefreshChanged → UpdatePlaybackCursor` 读到空 Project。对照基线 `d30d1ae` 亦有这两个时间窗口：没有 Dispatcher 时，入队与取走分属两个临界区，可能由编译通知代领内容工作；关闭／切项目先清空上下文，再等已经进入的刷新结束。不能断言正式窗口也复现。

沿用 [阶段 6 的关闭顺序](../../memory/Midora-Memory-Stage6-Cleanup-Design.md)。运行时输入是来自同一上下文的通知、已进入刷新计数和关闭／切换请求。无 Dispatcher 的通知应在入队锁内认领自己的工作、在锁外投影，不让编译线程代领编辑的内容与选区更新；WPF 继续按原优先级合并通知。关闭时先封住入口、取消未进入的通知，已进入者应能一直使用原项目；最后一次退出才允许清空、清理工作区并接管新项目。不得在锁内等待线程、忽略刷新异常、降级撤销断言，或让迟到通知更新下一项目。仅改桌面刷新协调，不改编译、发布或文件语义。

[修复与验证](../../../src/midora-desktop/Midora.Desktop.Tests/DesktopSessionControllerTests.cs)：在 Snapshot 通知里暂停内容刷新（不暂停事务、不持有编译器锁），修复前关闭、换项目两例都在 `UpdatePlaybackCursor` 稳定复现原异常。修复后两例及同时拦住内容与编译回调、分别先释放其中一个的两例均通过。桌面控制器将「接收新工作」与「保留供已进入的刷新读取」分离，等待期间拒绝普通及已准备好的编辑，不让任务锁例外绕过。迟到的编译通知在等待期和新项目接管后均不能触发刷新。没有修改原失败用例或吞掉清理错误。

## 验证记录 · 2026-12-20 UTC

在 `d30d1ae` + 未提交的 TRACK-c 工作区继续。Windows x64、SDK 10.0.404、Release；无实窗、系统输入、可听播放或外部样本访问。正式交付是普通版候选，不生成 dist。

- 改动前筛选集：Presentation 105、Desktop 15 通过。应用层段、批量、分页、跨类型及索引选集另测 84 项通过。
- 桌面全套（最终按项目重建 Release 后 `--no-build -m:1`，详见复验命令）：Presentation 652、Desktop 736 通过，合计 **1,388 通过，0 失败，10 项需实窗的用例跳过**（分别为 6、4）。与此前解决方案直接构建那一轮结果相同；另核对普通版输出与 Desktop.Tests 目录的 21 个 `Midora*.dll` 哈希全部相同。任务结束、晚到通知、关闭与回滚专题 27 项另跑通过，含上述四种并发次序。各选集有交集，不叠加。
- [编辑正确性 Quick](../../../eng/Testing/EditCorrectness.md)：关闭次序修复后连跑 3 轮（273 项次）；再补任务锁下的编辑保护和测试后，最终 91 项全部通过。结果分别在 `.tmp/EditCorrectness/541a7effcdab491a81d86e66596a8516/results.json`、`.tmp/EditCorrectness/15c7eb5719dc432ab04c47feea5b7479/results.json`。未传 `-Midi`。
- [整数与区间](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/SegmentEditGeometryTests.cs)：4 种选择密度 × 769 个增量 × 移动／复制，共 6,152 次与独立逐对区间相交判定对照。另测增量在半步两侧、原始到达或吸附越过、Snap 关、变拍号、邻接空段、共享组异轨更近、最短原长、不同段各自饱和、极端全曲及本地端点。
- [离屏手势](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineA3GestureTests.SegmentStrip.cs) 与 [BAML](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripWpfTests.cs)：两宿主折叠与展开、双向预览读数、同一次按下先选后拖、段体与边缘、正空隙、释放还原、无效化与工具组。Select 点击冻结按下目标，Ctrl／Shift、空白、共边及 Draw 双击手柄分别断言。修正复测中发现的原画布拖动捕获分支干扰，未放宽已有断言。
- [两类正式段命令](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripEditTests.cs) 核对创建、擦除、移动、复制、左裁和右裁、整组冲突、变更邻段、关闭已删除段、后台准备后失效、取消。另用短段 48 + 长段 300、步长 96 分别调左右界；短段保持 48，长段变为 108。切回已开兄弟页核对选区、隐藏音符与裁剪窗口，Undo／Redo 同验。对比当前编译与独立全编译的 fingerprint、分配、SMF Track 和完整事件序列。[选择生命周期测试](../../../src/midora-desktop/Midora.Desktop.Tests/SelectionPresentationLifecycleTests.cs) 覆盖后台准备复制后在刷新前、后分别撤销和重做。
- [样本生成与冷打开](../../../src/midora-desktop/Midora.Desktop.Tests/TrackAcceptanceSampleTests.cs)：14 轨，38 Note On，诊断 0。已实际在重开的测试会话中让 A 的右界贴 B、复制 B+C（增量 2304，副本起点 3850 与 4608，C 的参数值仍为 80）、在 3072 与 3840 建段并逐项撤销。测试不把改动保存进副本。验收项目和复位副本字节一致（SHA-256：`114FDA0917B4F2704FFADD6865D2FCA97B51BE5D799FC76DB2C27C6CDE504598`）。

### 段条规模与成本

沿用 [TRACK-c 的布局选集](05e-TRACK-c-Implementation.md)，同机串行运行 3 个测试宿主，每轮 21 项通过；此轮在末端连接线复用画笔、补充兄弟页和切工具回归之前。耗时列是主机间或轮间的观测范围，包含首次调用，不推断尾百分位。

| 混排轨数 | 投影创建 ms | 可见查询 µs／次 | 选 10,000 段：准备 ms；更新 µs／次 | 隔段选 5,000：准备 ms；更新 µs／次 |
|---:|---:|---:|---:|---:|
| 50 | 0.029～0.043 | 1.853～2.357 | 2.182～2.728；0.36～0.547 | 1.244～1.87；27.595～41.481 |
| 200 | 0.019～0.045 | 1.685～6.342 | 2.356～3.929；0.236～0.454 | 1.336～2.01；31.119～37.759 |
| 400 | 0.031～3.462 | 2.013～4.197 | 6.82～8.053；25.227～34.269 | 1.128～1.731；45.104～56.849 |

[万段测试](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTrackNavigationTests.cs) 每宿主每档 3 轮 × 2,000 次查 5 段，查询轮总分配 0～2,216 B。移动计划各测一次按下和 128 个不同增量，整轨小范围移动、隔段远移至无冲突区，另检验有冲突的增量。此处的更新仅为计算位置与判定能否移动，不含绘图、复制内容或发布。每 128 次均测得本线程分配 0 B，首段 50,000 颗分页音符的命中、未命中及解码字节均无变化。初版逐个遍历所选段时全选更新 1,283～5,598 µs／次、隔段 325～1,752 µs／次，每组分配 31,744 B，遂改用整轨平移特例和有序扫描。

| 下方已选 | 展开／平移／全选段条／收起 100 轮 ms | 100 轮线程分配 B | 本段右界 10,000 次 ms |
|---|---:|---:|---:|
| MIDI 40 万 | 0.38～7.322 | 1124000 | 0.736～1.279 |
| MIDI 110 万 | 1.426～6.942 | 1152800 | 2.008～41.536 |
| Logical 40 万 | 0.405～5.036 | 1124000 | 0.73～2.008 |
| Logical 110 万 | 0.967～14.452 | 1152800 | 0.773～2.233 |

[下方已有大选区](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripTests.cs)，每种 9 轮，验证引用相同、读取下方音符源次数不增加。右界列是独立的 1 万次长度运算，累计分配 0 B；MIDI 110 万每个新宿主首轮 28.589～41.536 ms，随后 2.008～4.846 ms。这里并非实际提交 1 万次编辑。

### 布局、绘制与对照

[离屏 WPF 探针](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripWpfTests.cs) 沿用 c 的 1400×680 DIP、300 颗 MIDI 音符、跨 1,024 Tick、相同面板顺序和步长。每宿主每组合新模板 1 次，3 轮 × 8 次下方平移。总计含 RenderTargetBitmap，布局不含位图。分配仅计当前线程。

| DPI | 开关 | 首次 ms | 布局 ms／步 | 总计 ms／步 | 最长单步 ms | 分配 B／步 |
|---|---|---:|---:|---:|---:|---:|
| 100% | 全关 | 491.117～520.08 | 3.744～5.912 | 61.917～74.222 | 107.086 | 274689～308130 |
| 100% | 仅 Tracks | 475.777～507.89 | 3.504～4.92 | 57.918～65.449 | 73.641 | 245199～261715 |
| 100% | 仅段条 | 313.657～409.047 | 5.023～7.175 | 58.762～69.442 | 87.1 | 291854～302765 |
| 100% | 两者 | 276.329～319.276 | 4.223～8.241 | 52.937～72.923 | 122.478 | 269065～277417 |
| 125% | 全关 | 338.835～375.629 | 2.773～10.585 | 93.653～109.377 | 137.677 | 274645～288683 |
| 125% | 仅 Tracks | 219.062～291.543 | 2.171～3.385 | 80.087～89.326 | 104.438 | 245195～251715 |
| 125% | 仅段条 | 246.898～261.713 | 2.356～3.917 | 88.951～97.432 | 107.515 | 288618～302561 |
| 125% | 两者 | 174.536～190.003 | 2.42～2.848 | 69.576～85.912 | 92.291 | 265825～277113 |
| 150% | 全关 | 235.568～284.319 | 1.721～3.213 | 109.371～133.195 | 142.563 | 271137～285355 |
| 150% | 仅 Tracks | 204.225～267.447 | 1.448～2.004 | 86.812～114.566 | 137.013 | 241603～248447 |
| 150% | 仅段条 | 235.127～384.131 | 1.886～3.66 | 99.494～110.381 | 133.918 | 288042～298909 |
| 150% | 两者 | 254.678～261.57 | 1.809～2.976 | 83.335～97.182 | 120.989 | 265169～273749 |


108 轮计时段的 Gen0／1／2 回收次数合计 44／13／4；轮末测试宿主私有字节抽样 573～833 MiB。宿主也执行其他用例，这不是产品峰值或段条独占内存。与 c 的历史采样相比，100% 全关总计从 47.022～53.823 增至 61.917～74.222 ms／步，其他面板组合也有上升。此时视野从 0 开始平移，当前段的末端并不在画面内。两次测试不是在同一进程交替跑 c 和 d，不能据此断定新增手柄是原因，也不能据此排除整体回退。

**手柄对照。** 另在 100%、面板全关、末端实际可见时，在同一模板实例上只切下方画布的编辑上下文。视野从末端前 896 Tick 开始，每步右移 64，共 8 步。各预热开和关一次，再按关、开、开、关跑两遍，三个独立宿主均通过。首次对照发现额外画笔分配，已改用既有主题画笔。下表给调整后每种状态的 12 组均值的中位数、范围与平均线程分配。

| 本地手柄 | 布局中位数 ms／步 | 含位图中位数 ms／步 | 含位图范围 ms／步 | 平均 B／步 |
|---|---:|---:|---:|---:|
| 关 | 3.914 | 61.277 | 51.639～68.498 | 217,320 |
| 开 | 3.872 | 61.326 | 52.399～65.765 | 217,321 |

手柄切换的中位数相差 0.049 ms／步，小于本轮波动，不足以解释跨批次差值。对照仅隔离手柄路径，无法替代完整版本对照；计时包含离屏软件位图，不等同于合成后的实际滚动帧率。

### 复验

在已还原依赖的仓库根目录运行。桌面解决方案自身只列桌面工程，本机用解决方案直接生成时，日志显示部分外部 ProjectReference 取了 Debug。因此以下先由 Quick 分项目构建 Release、校验程序与测试的关键程序集一致，再用 `--no-build` 跑桌面全套。最后两条为可选离屏计时；复验表格时各自串行运行三次，不并发跑其他负载。前者输出 `TRACK-c WPF`、段条规模与 `TRACK-d` 记录；后者输出 `TRACK-d end`，不打开窗口。

```powershell
pwsh -NoProfile -File eng/Testing/Test-EditCorrectness.ps1 -Suite Quick -Repeat 3
dotnet test src/midora-desktop/midora-desktop.slnx -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --no-build -m:1
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ProjectMixedArrangementSegmentEditCommandsTests|FullyQualifiedName~BoundedDirectMidiSegmentTransformTests|FullyQualifiedName~BoundedLogicalNoteCommandTests|FullyQualifiedName~ProjectBatchTimelineEditCommandsTests|FullyQualifiedName~ProjectFlatArrangementEditCommandsTests|FullyQualifiedName~ProjectSegmentIndexTests)"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry|FullyQualifiedName~SegmentStripTests|FullyQualifiedName~HeaderProjectionAndRangeLookupNeverReadPagedNotes|FullyQualifiedName~RebuildingTrackShellDoesNotResolveOrDiscardAnUnchangedNoteSelection|FullyQualifiedName~RepeatedNavigationDoesNotAccumulate)" --no-build -e MIDORA_TEST_TRACK_LAYOUT_PERF=1 --logger "console;verbosity=detailed"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry)" --no-build -e MIDORA_TEST_TRACK_END_PERF=1 --logger "console;verbosity=detailed"
```

重做人工验收副本时，先选一个**尚不存在的绝对目录**。测试仅在显式指定输出位置时写出 `TRACK-d.midora` 和 `TRACK-d-clean.midora`，拒绝覆盖旧目录。示例：

```powershell
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~TrackAcceptanceSampleTests)" --no-build -e MIDORA_TRACK_STRIP_UAT_DIRECTORY=D:\Programing\midora\.tmp\uat\track-d-repeat
```

**人工验收。** 2026-12-20 UTC，用户确认 [UAT-TRACK-03.a～f](05b-TRACK-Delivery-and-Acceptance.md#uat-2) 全部通过。此结论覆盖上面的 c、d 基线；不代替下列追加调整的复核。

<a id="strip-polish"></a>
## 03 验收后的段条调整 · 需求追踪

- 输入：当前页所属轨道的段边界投影、独立的上层视口、指针、Select 工具与钢琴卷帘 Snap；仅适用于 Logical / MIDI Segment 上方的 `Segments`。
- 输出：底部复用 Arrangement 水平概览条，每段起点一次，不数段内音符或其他轨道。Select 在内容区未拖动单击只定位上层蓝线，不点选段，拖动仍框选。移出清悬停；当前段仅用绿色轮廓识别，不再叠加白顶线或悬停短竖线。双击另一段进入目标页后，自动展开上层并 Locate。
- 边界：保持上下视口、编辑线、选择隔离，保持原投影指示、尺上播放定位、调边命中与双击定位下层的规则。取消手势或失效目标不得提交或导航；沿用原导航失败提示，不新增音乐诊断。仅运行时与既有视图状态，不改格式、工程内容、撤销栈、编译或播放语义；不进入 TRACK-e。

### 追加实现与验证

- **滚动条。** [共用模板](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 在逻辑段与 MIDI 段的上层画布下复用 [Arrangement 滚动条](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineOverviewSurface.cs)，另占 22 DIP，画布仍为 64～240 DIP，默认 96 DIP。仅双向绑定上方起点；跨度、视野、上方蓝线与全曲播放位置独立显示。点击条柄以外、拖动、滚轮沿用原控件。按下后键盘命令仍归段条。
- **计数和精度。** [单轨投影](../../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRenderSnapshot.SegmentStrip.cs) 在后台按同轨区间起点统计，空段也计入，落在同列的多个段按密度显示；不读音符、事件或预览位图。沿用取消和修订检查，切轨不沿用旧起点。样本测试先复现了 10,000 Tick 对 10,000 列时 Tick 768 的计数为 0：先除再乘会变成 767.999…。[密度映射](../../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRenderModel.cs) 改为先乘、后整除，极端 Tick 用 Int128 中间值。覆盖精确整列、同列重叠、末列截断与极大范围。L 轨整段复制和撤销按精确起点复查 5 → 7 → 5。
- **单击、悬停、定位。** Select 只在未达框选阈值时按鼠标按下时的位置设置上方蓝线。修复段条未参与移出重绘的问题；离屏对比段体、空隙移出后的像素与初始画面。仅去掉白顶线和悬停短竖线，不去掉下层视口的投影或左右调边命中。[双击导航](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.SegmentTracks.cs) 先按点击位置定位下层，再展开目标段条并按其缩放 Locate。重用已开页、延迟加载页均适用；菜单 Open Segment 不强制展开。
- **负载。** 40 万和 110 万音符的逻辑段与 MIDI 段，准备大选区后单独统计滚动条密度，100 轮展开、平移、全选本轨段、收起以及 1 万次右界计划均未新增底层音符源读取。离屏布局复验覆盖 100%／125%／150% 与 Tracks、Segments 四种开关组合。以上不等价于实窗帧率或真人操作。

**2026-12-20 UTC 静默复验。** 按上节命令运行 Release 编辑正确性 Quick 一轮：91 通过。桌面两程序集全套：Desktop 736 通过、4 跳过；Presentation 增补 [切轨像素回归](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineRenderingTests.cs) 后重跑，656 通过、6 跳过。合计 1,392 通过、10 项交互测试跳过、0 失败；Quick 与专项不重复计入。Release 主程序与测试目录的 21 个同名 Midora 程序集逐个核对一致。切轨像素、移出清屏和 Select 单击三例另跑三个独立宿主，均通过。像素例固定总宽与范围，逻辑轨只画 113、350 列，换到 MIDI 轨及快速切回再切走后只画 480 列。未操作真实桌面、音频设备或外部大样本。[追加人工复核 03.g～i](05b-TRACK-Delivery-and-Acceptance.md#strip-polish) 已由用户确认全部通过。

<a id="strip-viewport"></a>

## 03.g～i 验收后的视野调整 · 需求追踪

- 依据本次反馈、§4.9、§18.1～2、§20.1.5、§24.11、INV-041／063／069／123～124。输入为正式拍号图、当前段和内容偏移、主卷帘的真实视口。Arrangement 和首次展开的 Segments 默认横向至少 8 小节，4/4 时至少 32 拍。已有视图的缩放、后续手动缩放与 Locate 规则保留，不扩大主卷帘或其他编辑器的默认跨度。
- 移除绿色段框。用一个蓝色矩形投影主卷帘的可见时间与音高范围，允许贴满段界。时间交集按原有半开区间和裁剪偏移计算；只看段外内容仍指示方向，不占邻段。音高自上向下对应 Key 127～0，排除尺、滚动条与事件区，限于实际 128 键。
- 运行时视图调整。无效或尚未完成布局时不虚构视野；极端 Tick 必须安全。投影不取音符、不得更改选区、编辑线、播放和已有控制项命中，不新增音乐诊断或写入工程格式，不进入 TRACK-e。
- 由下方 TimelineSurface 在尺寸、DPI、首行或行高变化时发布只读的可见键行区间；上方同一模板中的段条单向绑定该值，仅重绘。行区间含不完整行，按 128 个键的物理顺序映射，不用选择集或概览位图推断位置。

### 实现与验证

- [初始跨度](../../../src/midora-desktop/Midora.Desktop/PresentationModels.cs) 只用于 Arrangement 初始化／重置与 [Segments 首次展开](../../../src/midora-desktop/Midora.Desktop/SegmentStrip.cs)。按[项目小节边界](../../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/SegmentStripGuide.cs)计算，若沿用居中规则会把首尾小节截断，额外留出两端所需的跨度。低 TPQN 或短小节按原有默认跨度保底；手动缩放不受此限制。重置设置后仍绑定项目拍号图。
- [段条绘制](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.SegmentStrip.cs) 使用投影范围而非固定内边距。上下边对应下方键行起止，左右边对应段内有效视野；只在段条上露出矩形的一部分时，让不可见边保持在裁剪区外。一个方向窄到不足以区分两条边时，用同色细条。未读取音符或改变段预览缓存。
- [离屏绘制](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineA3GestureTests.SegmentStrip.cs) 逐边核对合成像素及轮廓，覆盖局部、顶键、底键、不完整键行、窄视野及只看段外；[主窗口模板](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripWpfTests.cs) 核对逻辑与 MIDI、折叠事件区、缩放、滚动和尺寸变化；[视野测试](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripTests.cs) 覆盖低 TPQN、短拍号、4/4、6/8、5/4、极大拍号、换拍和 Tick 上限，另有已保存 Arrangement 缩放往返。

**2026-12-20 UTC · 静默复验。** Release 编辑正确性 Quick 91 通过。桌面全套第二轮 Presentation 657 通过、6 跳过，Desktop 743 通过、4 跳过，共 1,400 通过、10 个交互用例跳过；专项、重跑与 Quick 不重复计入。另以 `MIDORA_TEST_TRACK_LAYOUT_PERF=1` 验证 100%、125%、150% 三档 DPI × 侧栏及段条四种布局的离屏模板。主程序和测试目录下 21 对 Midora 程序集哈希一致。未操作真实桌面、音频或外部项目。用户确认 [03.j～k](05b-TRACK-Delivery-and-Acceptance.md#strip-viewport) 全部验收通过，至此 03.a～k 均通过。暂不进入 TRACK-e。

<a id="shared-store-repro"></a>

### 回归中发现的独立风险 · 逻辑音符分页缓存（TRACK-d 提交未改领域代码）

- 首轮桌面全套 1,399 通过、1 失败、10 跳过。[OccupiedAndOutOfRangeInOneMove](../../../src/midora-desktop/Midora.Desktop.Tests/EditSelectionCorrectnessTests.cs) 的 LogicalNote、4096、immediate=false 在 Undo 后读取音符，异常为 [SharedStore.Register 第 521 行](../../../src/midora-core/Midora.Domain/PagedTimelineSharedRoots.cs) 的 IndexOutOfRangeException。同组 9 项单独重跑均通过；两轮全套之间未修改正式代码和测试。
- 复现不需要界面或本次视图修改。临时控制台仅引用原有 Domain 及依赖。建 4,096 个逻辑音符（起点 2i、键 i % 128、长度 1），每轮新建段、Notes.AdoptSnapshot 复用同一初始快照。一个任务逐个下标读音符，读到索引 1024 + (轮次 % 5) × 400 时通知另一个任务；另一个任务最多连续 6 次 GC.Collect(0) 后 CreateQuerySnapshot。串行对照 40 轮通过；并发压力 120 轮，120 次在 FlushAll 第 573 行枚举时集合变化，其中 47 轮还在 Register 第 521 行复现相同越界。两个任务均可失败，次数不能相加；强制 GC 只模拟清理时机，比例不代表真实使用频率。
- [编译快照](../../../src/midora-core/Midora.Domain/ProjectCompilationRevisionCapture.cs) 可走 [CreateQuerySnapshot → CreateSnapshot](../../../src/midora-core/Midora.Domain/PagedTimelineCollections.cs)，它在发布锁中调用 FlushAll，后者遇到 GC 会清理、缩容弱引用表；逐项读音符却能在该锁外登记对象。探针已证实这两条路径自身有竞争；首轮失败未采集另一线程堆栈，不能确定当时是否就是编译线程。建议 TRACK-e 前单独处理：隔离或同步登记和清扫，验证对象身份、Undo/Redo、并发快照正确性、弱引用回收和大选区吞吐，不宜靠重试或取消清理规避。

<a id="shared-store-fix"></a>

### 后续独立修复 · 分页读并发（不属于 TRACK-e）

- [ADR-PAGED-007](../../composition/Midora-Paged-Selection-and-Edit-Transaction-Architecture-Decisions.md#adr-paged-007同一已提交版本的对象读取与快照发布) 记录边界。对 `7708859` 复跑上述 120 轮，观察到集合变动 119 次、数组越界 59 次、缩容参数异常 1 次；新写的自动用例在修前同样于 `FlushAll` 失败。强制回收用于暴露竞争，不表示真实崩溃率。
- 现在 [SharedStore](../../../src/midora-core/Midora.Domain/PagedTimelineSharedRoots.cs) 和 [快照发布](../../../src/midora-core/Midora.Domain/PagedTimelineCollections.cs) 复用集合级门。弱引用命中、物化、登记与 GC/容量触发的清理不再交错；清理在原字典执行，不再另造存活对象字典。批量按 ID 取同一不可变目录和序列，跳过缺失 ID、去重并按正式序号排序。外部页和冷目录查询在锁外，枚举交出对象时也不持锁。并发保证只适用于已提交版本的读者，不开放任意并发写。
- 修后核心程序集与 Release 一致。原探针 10 个独立进程各 120 轮并发，另有 40 轮串行；逐项位置、数量和异常计数检查均通过。[EC-10](../../../eng/Testing/EditCorrectness.md) 将 GC 清理、并发身份、结构变动后尾页、弱引用回收、编译镜像、外部冷页和暂停枚举纳入长期静默门。
- 静默复验：Release 定向 152 项通过，后台编译会话与缓存 19 项通过；编辑正确性 Full 带 9KX2 通过 1,077 项（含 5 项离屏分页视图），另有独立进程完成 17 项操作、84 个保留对象，进程树峰值工作集 418,877,440 B。随后补充仅缓存读取边界，EC-10 共 8 项单跑通过，并随 Quick 连跑两轮，每轮 99 项全过。桌面 Release 全套 1,400 通过、0 失败，10 项交互测试按静默规则跳过。各套件有重叠，不能相加作为唯一用例数。未启用实窗、系统剪贴板和实时音频。

**局部性能复核**（本机 Release，非整次编辑延迟或发布阈值）。同一测试程序交替加载修复前后 Domain，各 4 个进程，每进程先预热 4 轮、保留 9 轮，取每组 36 次中位数。10 万条逻辑音符，起点 2i、键 i % 128、长度 2、力度 121。每轮新集合采用同一快照，初读后保留引用，热读取 5 遍平均值；按对象查序号、顺序枚举、逆序 ID 批量解析都校验位置或引用。

| 每 10 万条 | 修前 | 修后 |
|---|---:|---:|
| 下标首次读取 | 55.00 ms | 47.07 ms |
| 下标热读 | 7.17 ms | 8.69 ms |
| IndexOf 热查 | 3.05 ms | 4.99 ms |
| 顺序枚举 | 6.65 ms | 6.79 ms |
| 逆序 ID 批量读取并恢复顺序 | 42.86 ms | 31.00 ms |
| 初读线程分配 | 32,948,624 B | 21,281,736 B |
| 热读线程分配 | 0 B | 0 B |

读缓存的短临界区有固定成本；不能把批量收益外推到所有访问模式或用户操作。分配量不是常驻内存。
