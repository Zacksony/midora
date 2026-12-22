# EP 批次 IV｜同一条时间轴上的三种操作

2026-12-22 · 基线 `1ddf9b4` · [工作台](README.md) · [W6 与命中约定](02-Rendering-and-Navigation.md#w6)

## 需求追踪与设计决定

采用 [Q-NAV01、02 与 Q-RANGE01、02](05-Decisions.md#q-nav01) 的已确认答案和 [W0a 循环来源规则](09-Batch-I-Implementation.md)。对应 SRS §13.6～7、§16.7.5、§18.2、§18.7、§18.11、§20.1～3、§24.11。只改工作区交互，不改 SRS、文件格式、音乐命令、编译、音频调度或后续批次。

| 输入 | 正式输出与归属 | 边界、拒绝与取消 |
|---|---|---|
| W6a / EP-29：Segments 可见绝对区间、当前段身份与裁剪窗口 | 交集中心或最近有效 Tick 换算到下栏，单次平移共享水平轴。保留原正向 Locate | 右端排除；无有效投影时禁用。不切段、不改缩放、上栏、音高、选区、编辑线或播放线 |
| W6b / EP-26：各时间轴概览的按下位置、原视口、音乐范围、显示条柄 | 冻结按下时几何，由对边确定新起点与跨度；中间平移。沿用各宿主的共享轴和视图记忆 | 最小柄留中部；无余量不假拖。Esc、失捕恢复原视口；不得写到复用后的编辑器。普通列表滚动条不变 |
| W6c / EP-14：原本支持 Time Range 的标尺、区间和当前轴吸附 | 仅下带展示；拖端或整体移动只预览，松开经原 SetTimeRange 一次提交，循环复用现有控制器 | 半开、至少一 Tick，不反转、平移保长；取消保留旧区间与循环。同 X 保留上方定位和独立段尾手柄。不改对象和指针，不给其他标尺增加入口 |

导航沿用原 presentation 归属；手势和 Time Range 仅在运行时存在，不进入 Project Modified 或音乐 Undo。失效操作不发布；正式提交失败沿用工作区错误提示，不引入编译诊断。

## 实施（已完成，人工验收通过）

1. **W6a：** 在 [Segments 工具区](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 的 Locate 下放两颗箭头。↑ 保留原正向入口；↓ 将上方与本段的交集中心换算为本地 Tick，完全在左／右时分别取段头／末尾前一 Tick。[投影计算](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/SegmentStripGuide.cs)只读当前裁剪窗口；[入口](../../src/midora-desktop/Midora.Desktop/SegmentStrip.cs)检查当前段身份。不遍历音符、切 Tab 或持续联动。
2. **W6b：** [概览控件](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineOverviewSurface.cs)统一接入 Arrangement、两种 Segment、SubVoice、Segments、All Tracks、Conductor。[按下时的布局](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/OverviewLayout.cs)冻结对边、跨度、总范围、指针和条柄尺寸。正常宽度下最小柄 18 DIP，中间至少 8 DIP；拖中部按可移动距离平移，拖边按实际音乐轴变焦，跨度 16～2⁵⁰ Tick。短项目允许从满宽收窄后再拖回；有效内容不因每次拖动而重扫。SubVoice 概览不再固定为 3072 Tick，纳入模板和实际内容。
3. [共享水平轴](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/OverviewAxis.cs)一起更新起点与跨度；预览驱动显示，档案和视图记忆只读取正式值。拖到一半切换工作区、切换 SubVoice 或丢失捕获不把半成品带入其他编辑器。保留顶部 Segments 独立视口和下方主卷帘／Lane 同轴。Follow Playback 拖动期间让位，放开后按原策略恢复。
4. **W6c：** [时间范围](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.TimeRange.cs)改在标尺底部 7 DIP 窄带；刻度数字和标记盖在色带上而非被手柄挡住。真实段尾手柄单独占中层。绘制与命中共用[裁剪几何](../../src/midora-desktop/Midora.Desktop.Presentation/Interaction/TimeRangeEditing.cs)，1 Tick 也能区分两端与中部，屏外端点不伪装成屏边手柄。按下冻结网格、拖动侧和原区间；保留对象选择，显示与提交使用同一结果。相同吸附结果不重复要求重绘，回到起点不误建范围。播放中的行为复用 [SetLoop](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.Loop.cs)；不增加实时重启或连续 Seek。

## 静默验证与性能记录

Windows x64，Release，SDK 10.0.404，运行时 10.0.16；测试进程显式关闭交互测试与实时音频。以下分组有重叠，不合计为独立测试数。

- W6a：[SegmentStripTests](../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripTests.cs) 覆盖段首已裁、无交集、部分交集、极限 Tick、下栏比段宽、选区与两条指针；离屏实际模板点击双向按钮。40 万／110 万音符，MIDI 和逻辑段分别跑三轮，每轮 100 次含打开、平移、定位、选择和收起的组合操作，0.449～4.390 ms／轮，新增音符页读取 0。非端到端屏幕耗时。
- W6b：[概览手势](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineRenderingTests.OverviewNavigation.cs) 5,000 组有符号 64 位时间轴边界、反向拖动、短项目、最小柄、中部与两端；40 次离屏拖动重绘，概览源仅累计一次。[档案隔离](../../src/midora-desktop/Midora.Desktop.Tests/OverviewAxisTests.cs) 检查取消不覆盖其他段、同轨共享缩放但不共享水平起点、换 SubVoice 回滚。[实际模板离屏联动](../../src/midora-desktop/Midora.Desktop.Tests/OverviewAxisIntegrationTests.cs) 覆盖各宿主及 Vel. 与 Event／Parameter 的切换；顶部独立条另在 SegmentStripWpfTests 中验证。
- W6c：[范围交互](../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineA3GestureTests.TimeRange.cs) 覆盖三类标尺和禁用入口、四档位图 DPI（96/120/144/192）、数字遮挡、1 Tick、变拍、屏外端、同 X 三种目标、按下冻结、松开坐标晚于最后一次移动事件、回到原点、Esc／失捕／换源、同一吸附格不重复重绘、5,000 组独立整数参考值；实际模板连接循环控制器，断言取消 0 次、提交 1 次。一次专项运行各 100 万次纯计算：概览边缘 328.79 ms、范围平移 215.81 ms，测量线程循环内均 0 B 托管分配；不含事件路由、布局、绘制。
- [编辑正确性包 EC-16](../../eng/Testing/EditCorrectness.md)：初跑 Full + 9KX2（MIDI Out #23）1,304 项通过，另有一次受限进程命令链通过，进程树峰值私有内存约 293 MiB。补充边界和绘制检查后复跑常规 Full：1,303/1,303 项通过（表现层 134、桌面 404、应用层 759、编译器 6），无失败或跳过。两次计数差异为新增 4 项常规检查、末次未重复附加的 5 项 9KX2 分页视图检查。
- Release 各测试项目的常规全套：表现层 718 项通过、6 项实窗跳过；桌面端 848 项通过、4 项实窗跳过；播放层 167 项通过。其后加入刻度数字遮挡用例及 Lane 切页联动，分别离屏复测 8/8、1/1 通过。常规套件未指定额外专用样本的入口不作实测成绩；未运行真实窗口和实时音频。

### 概览回归对照

按 [SegmentPreview 复用包](../../eng/Testing/SegmentPreviewPerformance.md) 的 `-StableJit -Repeat 3 -FailOnRegression` 运行，采用同机、同一探针源码、每版三个独立进程。比较了隔离构建的批次 III 末版 `1ddf9b4`、批次 II 留存二进制和批次 IV 候选。9 个输入 + 27 个稳定画面摘要在这三组**当次复跑**中逐一一致，回访没有新增块，候选相对两个参照均为 0 项性能告警。下表为三轮中位数，时间指离屏绘制至空闲，不是帧率或鼠标延迟：

| 项目 | 批次 III | 批次 IV |
|---|---:|---:|
| Arrangement 混合事件冷区 | 58.11 ms | 58.76 ms |
| Arrangement 导航冷启动 | 100.34 ms | 95.67 ms |
| Arrangement 冷区平移 | 43.87 ms | 43.21 ms |
| 顶部 Segments 冷启动 | 8.41 ms | 7.93 ms |
| 顶部 Segments 放大 / 第二次回访 | 3.17 / 3.29 ms | 7.28 / 6.25 ms |
| 进程树峰值私有内存 | 140.7 MiB | 137.0 MiB |

**历史对照的限制：** 直接比较仓库中的 `SegmentPreview-EP07.json` 未通过。9 个输入一致，27 幅旧画面的整图摘要与当次不同，红色像素计数不变。复查批次 II 原件的 6 个产品 DLL 与历史报告散列全部相同；用这些原件在当前环境复跑，也出现相同的 27 个差异。说明这个差异不依赖批次 IV 的代码，尚未确定具体环境因素。未改写历史基线或放宽断言。少数顶部缩放耗时有毫秒级波动，不能把通过告警门理解成各项都更快。

<a id="uat"></a>

## UAT-EP-07｜人工验收（全部通过）

2026-12-23，用户确认 UAT-EP-07.a～d 四项全部通过，覆盖双向 Locate、概览横条拖边缩放与平移、Time Range 编辑与循环、同一 Tick 下的定位与手柄命中。批次 IV 验收完成，以下保留原验收步骤。

使用普通 Release 的 `Midora.exe`。准备同轨两个分开的 Segment，其中一个从左侧裁剪过；下方放几个音符和事件，选择部分对象，留好蓝线位置。建议先关 Follow Playback 做定位对照，最后再开循环播放。

| 编号 | 操作与预期 |
|---|---|
| UAT-EP-07.a | 分别在 MIDI 和逻辑 Segment 展开顶部 Segments。将上栏平移到本段中部、部分相交、整段以左／以右，点 **Locate ↓** ：下方尽量居中到交集中心、段头或最后有效 Tick，裁剪偏移正确。不会开别段或改缩放、音高、选区、指针。再动上栏不联动；**↑** 仍能找回下方视口。 |
| UAT-EP-07.b | 在 Arrangement、MIDI／逻辑／SubVoice 卷帘、顶部 Segments、All Tracks、Conductor 试横条。拖左端固定右侧 Tick，拖右端固定左侧 Tick，中部平移。看最短柄、短项目满宽时缩窄后拖回、拖到一半按 Esc；Vel.／事件与主卷帘、Tempo 与 Meta 同轴，垂直不变。顶部 Segments 独立。松手后按原有视图记忆规则恢复，取消不记入。 |
| UAT-EP-07.c | 在 Arrangement、两种 Segment 主标尺及 Conductor 的 Meta 标尺空处拖出范围，拖两端、拖中间、开关 Snap、拖出屏再 Esc，最后用 `Clear Time Range`。应只改标尺窄带，平移保长，手柄不翻转；对象、蓝线不跟着移动。开循环播放后再拖：过程中沿用原范围，取消不变；松开到达／超过新终点才回新起点，在新起点之前则继续向前。清掉来源范围后循环关闭。 |
| UAT-EP-07.d | 让范围端点和本段末尾对齐，同一 X 在标尺最上方单击定位播放、Ctrl+单击定位蓝线、中间拖段尾、最下方拖范围。确认短区间仍可分辨两端和中间，范围部分出屏不出现假端点，刻度数字可读。SubVoice、底部 Lane、辅助 Segments、只读 All Tracks 及 Tempo 不新增范围拖选。 |
