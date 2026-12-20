# TRACK-b｜Segment 侧栏轨道管理与第一轮联验

2026-12-19 · 基线 `aed395c` 加工作区的 [TRACK-a](05c-TRACK-a-Implementation.md)。[05b §2](05b-TRACK-Delivery-and-Acceptance.md#track-b)、[05a §4](05a-Segment-Tracks-TRACK.md#track-b) 及 D-TRACK01.c／d、04.d／e。本文记录实现选择与验证，不替代 SRS。

## 输入、输出与失败保护

- 两类 Segment 的 Tracks 是第二个轨头宿主，不是 Arrangement 内容画布，不借切页选段。共享操作选轨，卷帘及下方 Lane／List 选择仍属原 Workspace。按 §17.3、§18.1～2、§20.2／5～7、§24.3／5～9、INV-058～060、073／074：轨道、组、Conductor、损坏项、空白分开解析，菜单绑定本次目标，键盘只按可见命令区及当前选择执行；关闭、改绑、失效后不重放。
- 轨头仅依据行描述和当前项目稳定身份，不读预览。两处共用拖放判定、反馈和正式命令。按 §20.5 阈值与取消规则和 §24.7 确定边缘、组内、加入、脱离、整体及跨类型；跨乐器先确认。文件拖入仍由 OPEN 处理，不引入系统拖放数据格式。
- 整轨快照、跨项目及跨 TPQN 仍走 §20.6 和 INV-127～129。剪贴上下文校验文档、页面、修订、选区和明确的轨头，结果只选轨。剪切发布成功才可删源。取消或失败不改变音乐或关页；失败保留原诊断及现有可读提示。
- 监听沿用运行时及 B2 明确批准的初值存储；以 §24.9、INV-060 为准，不按 §13.10 的旧单轨描述去掉组开关。失败还原，不进音乐 Undo／Modified。编辑锁不妨碍导航及允许的监听。删除生效才回收失效真实页与懒页；Undo 不重开。沿用 B1～B3／INV-123～124，仍写 presentation 4，外层 Format 4。
- 不改音频链、编译器、音乐剪贴协议和文件格式；不加上方段条、跨页选段菜单或侧栏特有快捷键。实窗与真实音频需另行授权。
- 大选区：后台发布会替换 Track／Segment 外壳，未编辑的分页快照仍共用同一根。为 LogicalNoteQuerySnapshot、CurvePointQuerySnapshot 提供只比较不可变值根引用的 SharesStorageWith；它只是进程内复用证明，不导出指纹、不暴露底层容器。仅同一根可免逐项核对；移除点、换根、换裁剪区或选区修订变化不能沿用过期几何。

## 实施前基线

Release win-x64，默认静默。Desktop 的轨道命令、区域、剪贴、导航与文件拖放选集 71 通过；Presentation 侧栏等选集 4 通过；Application 的 ProjectFlatArrangementEditCommandsTests 17 通过。未运行真实窗口。

## 实施对应

- **T-TRACK-01e** ｜[公共轨头菜单](../../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs)和[侧栏分派](../../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentTracks.cs)使用同一个会话轨头状态。行、组、次标签、M/S、洋葱皮列、空白互斥；菜单执行前重新验证会话、发布修订、页、区域、选轨版本和行身份。空白创建三种轨道；无需强切 Arrangement，新建乐器的原编辑入口保留。Conductor 只有 Open；两条对整轨 Segment 建立选区的命令只在 Arrangement。F2、Ctrl+P、Ctrl+D、剪贴和 Delete 以操作区域为准；组不借成员焦点。
- **T-TRACK-01f** ｜[上下文](../../../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs)、[前端](../../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs)和[正式事务](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.MusicClipboard.cs)共同校验来源，侧栏不能凭一个 Track ID 直接借用 Segment 编辑器。保留 C3 的依赖、时基及槽代次检查；剪切先发布，再验证并尝试删源。新轨只改变轨头目标，原页的内容选区独立。若命令开始后当前窗口失去原目标，则取消，已发布时只算复制。
- **T-TRACK-01g** ｜[轨头拖放判定及绘制](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TrackHeaderDrag.cs)、[落点转命令](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.TrackCommands.cs)共用。边界预览与释放用同一规则；本组首尾脱离时先算原顺序的缝隙，再扣来源，避免越过相邻轨。整组不拆其他组；跨乐器加入先确认，确认回来再校验。两侧各自滚动，不启动系统文件拖放。结束、Esc、切页／锁定或失捕获释放手势和计时器。
- **T-TRACK-02c** ｜[会话](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs)在监听成功后只更新共用开关，组状态由组菜单读取，不写成员。按身份刷新标题、所属和选轨；先清除失效非活动页，再处理当前页，避免连带激活已删除的懒页。保留无关编辑器，Undo 不复活关掉的页。

## 从反例到修复

1. **删除整轨后旧段仍可定位。** 旧索引只看子列表是否包含段及其位置。Undo 持有整棵子树时两者都仍成立。新[索引](../../../src/midora-core/Midora.Domain/ProjectSegmentIndex.cs)在命中时另验父轨仍在当前目录相应位置，目录更替时重建。原地移除后补另一轨（总数相同）在修复前可以查回旧段，修复后为空；重插、重排及 10,000 轨上 20,000 次热查找也通过。
2. **轨头编辑触发重新解析大选区。** 编辑发布后包装对象更换不表示音符改了。修复前，16,384 个选中音符只换外壳就发生 32,768 次测试源读取、6,146,080 B 当前线程分配，一次测得 87.353 ms。现在以[不可变根及 ID 索引](../../../src/midora-core/Midora.Domain/PagedTimelineCollections.cs)验证未变数据；换根后以新的 ID 成员关系清理，选择几何只复用齐全、同修订、同裁剪、同根的纯音符选区。实验也覆盖删除参数点、移动及等量替换音符必须失效。
3. **损坏轨道仍有排列位置。** 仅用 Arrangement 顺序检查会接受损坏占位的复制／粘贴上下文。两轨型修复前均可复现，现另查真实可承载段的行，不能视同空白追加。组上下移的菜单状态通过轻量行找边界再与正式排列核对，不再对每一行重新搜索轨道目录。

## 数据与自动验证

- [离屏桌面](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTracksWpfTests.cs)：实际主窗口资源及两类编辑页 BAML，含宽度、菜单模型、快捷键资格、保留音符选择、过期操作、空白创建、组监听。测试由 `ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry` 入口调用；未展开任何菜单。
- [拖放](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TrackHeaderDragTests.cs)与[命令](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTrackCommandsTests.cs)：边界滞回、预览／释放、标签、滚动、取消与锁定。三个宿主的组内／组外操作、跨乐器拒绝、移走最后一个 Auto／Fixed 成员与历史。模拟后端对单轨／组的 Mute 和 Solo 分别拒绝正反切换并重试，验证开关回滚、原快照仍在且不重建工作区。
- [隔离槽](../../../src/midora-desktop/Midora.Desktop.Tests/ClipboardSelectionRoutingTests.Tracks.cs)：同会话、不同会话 480 → 960，两种轨的保留节拍／保留 Tick，发布前切选再切回、发布后收起、换槽、无来源、占位及剪切关页。不是两个进程的实窗测试。
- [验收工程](../../../src/midora-desktop/Midora.Desktop.Tests/TrackAcceptanceSampleTests.cs)：Format 4 写入无省略，冷打开检查活动 A、左裁、步长及默认音长；分别以 288、576 定位到 M1。14 条音乐轨，编译 38 个 Note On、0 诊断。在内存中将 Y 重新绑定到 Shared L1／L2，四次检查（提交、撤销、重做、再撤销）选轨、A 的所属轨与音符选择。比对会话当前编译和独立全编译的指纹、分配、SMF 轨描述与有序事件；不将这几步实验另存回样本。

## 可复测的性能观察

合成数据，Release x64，默认静默；测试方法与 [a](05c-TRACK-a-Implementation.md) 相同。没有在 WPF 计时中混入实窗、系统输入、真实设备或工程导入。下表滚动每组 3 轮 × 64 帧，215 × 174 DIP，离屏位图；范围是轮均值，最长列是本次样本内单帧最大值，不是交互帧率。

| 混排轨／DPI | b 前 ms／帧 | b 后 ms／帧 | b 后最长 ms | b 后 B／帧 | b 后命中 μs／次 |
|---|---:|---:|---:|---:|---:|
| 50／100% | 3.869～4.534 | 3.083～3.591 | 6.906 | 70,375～70,381 | 1.220～1.269 |
| 200／125% | 4.725～17.904 | 3.692～4.226 | 14.496 | 70,375～70,379 | 1.168～10.873 |
| 400／150% | 5.718～6.496 | 4.128～5.171 | 9.649 | 70,381～70,410 | 1.171～2.002 |

- 命中每轮 2,000 次，当前线程均摊 4 B，与之前相同。200 轨基线有一帧 644.066 ms；不能据此声称已消除系统抖动。400 轨首先初始化，首次布局 445.002 → 465.868 ms，200 轨 149.800 → 182.498，50 轨 149.715 → 154.933。各一次，包含控件初始化，不是首帧呈现；不从单次冷启动判断回退或加速。
- 另起 3 次测试宿主，每次每组 3 轮，末轨一万段，首段五万分页音符。400 轨每轮构建 20 次轨头，均次 0.609～1.163 ms；定位 100 次，均次 0.202～0.349 ms，均摊 0 B；轨头与定位前后分页命中、未命中和缓存字节均不变。显式捕获该轨洋葱皮另计，400 轨 87.889～105.551 ms，不计入滚动。
- 每次另测逻辑轨替换外壳后保留当前选区，三次 16,384 音符 0.541～0.583 ms，1,100,000 音符 0.240～0.266 ms、45,776 B，读取数均为 0。断言旧选择快照及压缩 ID 集仍是同一对象。仅计重建与刷新，不计初次生成选择、整轨剪贴、历史和编译。
- 100 轮收展、双向跳转、重开和关闭后换工程。原入口组合 33.21 ms，本次同筛选 39.62 ms，另两次导航及恢复组合 41.92／38.86 ms。仅跑性能子集、进程内预热不同则为 105.29～113.73 ms；不能混为同条件提速或退化。每轮断言订阅、页数、行与快照引用，换工程后订阅归零。自动化未测真实首帧、桌面输入延迟、GPU 呈现、整进程峰值／GC 或音频设备；后续 c～g 的大内容联合性能门不以此替代。

## 复验命令与交接

仓库根，SDK 10.0.404，.NET 10.0.16，Release win-x64。先构建再用 `--no-build` 复测。末条只在需要重新制作样本时单独执行，路径换成本机仓库下 **尚不存在** 的专用目录。常规测试在临时目录自检后回收，不在工作区生成样本。

```powershell
dotnet test src/midora-desktop/midora-desktop.slnx -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 -m:1
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ProjectSegmentIndexTests|FullyQualifiedName~ProjectFlatArrangementEditCommandsTests|FullyQualifiedName~PagedTimelineSharedRootTests|FullyQualifiedName~PagedTimelineCollectionTests|FullyQualifiedName~PagedSelectionAndEditTransactionTests|FullyQualifiedName~ProjectTimelineOwnerRootReplacementTests|FullyQualifiedName~ProjectTrackColorPolicyTests|FullyQualifiedName~ProjectTimelineOwnerRevisionGateTests|FullyQualifiedName~ProjectMixedArrangementSegmentEditCommandsTests|FullyQualifiedName~ProjectTimelineSelectionReaderTests|FullyQualifiedName~ProjectTimelineReadPreparationTests|FullyQualifiedName~ProjectStage4TimelineChangeSetTests)"
dotnet test src/midora-desktop/Midora.Desktop.Presentation.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~SegmentTracksHave|FullyQualifiedName~TrackHeaderDrop|FullyQualifiedName~SegmentTracksDrag)" --no-build --logger "console;verbosity=detailed"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~RebuildingTrackShell|FullyQualifiedName~HeaderProjectionAndRangeLookup|FullyQualifiedName~RepeatedNavigationDoesNotAccumulateTabs)" --no-build --logger "console;verbosity=detailed"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~TrackAcceptanceSampleTests)" --no-build --logger "console;verbosity=detailed" -e MIDORA_TRACK_UAT_DIRECTORY=D:\Programing\midora\.tmp\uat\track-b-recheck
```

- 最终静默结果：Presentation 598 通过、6 跳过；Desktop 707 通过、4 跳过；Application 专项 137 通过。合计 1,442 通过、0 失败、10 项实窗相关测试未执行。未启动交互式窗口、使用系统剪贴板或测试真实音频。
- 工作区普通版 `src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64/Midora.exe`，不是 C2 或 dist。第一轮交付位于 `.tmp/uat/track-b/`，`TRACK-b.midora` 与 `TRACK-b-clean.midora` 的 SHA-256 同为 `49A44E76020243873D2CBB8E6A7FC2718E7DCCB4F8BEB56B66469C2EB4F92E13`。只标识本次未改的本地两份，不作为重新制作的二进制基准，目录由 Git 忽略。
- 2026-12-20 用户确认 [第一轮 8 项](05b-TRACK-Delivery-and-Acceptance.md#uat-1) 全部验收通过。

<a id="track-sidebar-polish"></a>
## 第一轮追加｜2026-12-20 · 两处轨头和布局

- 输入与输出：Segment Tracks 的 Ctrl+滚轮和按钮只缩放侧栏，沿用 Arrangement 行高与限制；新增轨道、重置监听复用正式命令。两处共用柔和图标和 M/S（边框 1 device pixel），侧栏行间无横线。眼睛表示手选来源，圆眼只标所属轨，实际来源与操作选轨独立。
- 布局：Tracks 和 Arrangement 轨头与 List 使用同款分隔条。拖动只显示预览，完成才提交宽度；取消、窄窗、滚动条和时间轴命中不得互相干扰。
- 边界：不更改段归属、播放锁、监听、剪贴、编译或音频语义。仍由既有命令校验并报告失败；布局和缩放不产生项目诊断、不标脏、不进 Undo。沿用 Tracks 会话宽度；本轮不新增持久化字段或更改 SRS，不提前实施 TRACK-c～g。

### 实现与回归范围

- 两个入口使用 [同一工具条模板](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 和 [同一组新建命令](../../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs)。按宿主和当前页面复核命令目标。Segment 的缩放不改钢琴键高和 Arrangement 行高；在项目会话内共享 Tracks 行高，宽度仍按实际轨道区分，Arrangement 轨头宽度独立。
- [两处轨头](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TrackHeaderPainter.cs) 共用 M/S 绘制、布局和图标。Arrangement 仅对左侧图标缓存抗锯齿图像，不改变内容区或预览的渲染模式。[侧栏](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/SegmentTrackHeaders.cs) 用两份现有 `Toggle.TrackState` 主题按钮外观复用到可见行，不为每轨建立控件树。切换到 Previous／Next 时眼睛仍表示手选，绿点才表示实际来源。
- [宽度与命令路由](../../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentTracks.cs)：使用 List 的 GridSplitter 样式及预览，拖动结束才回写有效宿主，取消则丢弃预览。Tracks 的滚动条原受系统最小宽度影响，实际 17 而布局只留 12，现独占实际 12 宽，分隔条另占 5。Arrangement 的内容、命中和播放指针以分隔条右边为起点，轨头绘制和按钮止于其左侧。

### 追加工程检查

- 按上方第一条命令，以最终 Release 代码重跑桌面解决方案：Presentation 603 项通过、6 项跳过；Desktop 707 项通过、4 项跳过；合计 **1,310 项通过，0 失败，10 项需要真实界面的用例跳过**。未启动真实窗口、打开系统菜单或验证音频，实机验收单列如下。
- [离屏 BAML 联测](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTracksWpfTests.cs)：用正式资源、真实模板、未打开的菜单和预览层验证两种 Segment、Arrangement。覆盖 List／Lanes 收展、宽窄布局、最窄时显示 `Previous`、滚动条边界、拖动只预览、提交／取消、分隔条两侧命中与播放线起点。验证两处新建菜单一致、新建与撤销、单轨与组 M/S 重置、眼睛开关和操作选轨互斥。
- [绘制与输入](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/SegmentTrackHeaderTests.cs)：Ctrl+滚轮与按钮共用 28～112 行高范围；普通滚轮仍滚动，缩到边界复核滚动上限和命中。100%、125%、150%、200% 离屏核对三类左图标抗锯齿、M/S 单物理像素边框、无行间线。另测眼睛开、关、所属轨和实际来源。
- 本机抽测：`SegmentTracksHaveIndependentScrollAndMutuallyExclusiveTargets`，215×174 逻辑像素，3 轮各 64 次，50／200／400 轨分别用 100%／125%／150% DPI。滚动与离屏位图渲染每轮均帧时间 3.607～4.177／3.988～5.233／4.855～6.136 ms，当前线程分配约 63.7 KB／帧。独立绘制测试加载图标、使用无宿主的眼睛图形路径；带主题按钮的布局与像素另在 BAML 联测中验证。不同 DPI、宿主和预热条件的数据不直接比较；不是实窗滚动帧率。

### 第一轮追加复验通过

沿用 [第一轮入口及工程](05b-TRACK-Delivery-and-Acceptance.md#uat-1)，不需要重新导入或重测原八项。2026-12-20 用户确认两轮追加细节均通过。

- [x] **补验 1｜工具条。** 在逻辑段 A 和 MIDI 段 M1 的 Tracks 上分别试 Ctrl+滚轮、右上放大／缩小，核对普通滚轮只滚侧栏、钢琴键高不变。对照 Arrangement 的按钮大小、样式；左上 + 可新建，右上扬声器重置单轨和组的 M/S。
- [x] **补验 2｜调宽。** List 关闭和打开时各拖一次 Tracks 边界，再拖 Arrangement 轨头。拖动中只有预览线移动，松开才改宽；Tracks 滚动条能完整拖动。检查 Arrangement 调宽后的 S 按钮、轨头链接和右侧时间尺落点。
- [x] **补验 3｜轨头。** 两处对照 M/S、左图标和行间留白。逻辑段 A 的侧栏所属轨 L 为蓝色圆眼且不可点，其他轨可用眼睛开关切换手选，绿点标记实际显示；试一次 Show Previous 后再手选，不误改操作选轨。

### 第二次追加｜焦点边界与 Arrangement 底部布局

- 输入是 Tracks 整栏、轨头分隔条、实际内容区与滚动条的布局及指针位置。焦点角标包住整个 Tracks（包括右侧垂直滚动条），不改键盘命令归属；M/S 使用箭头，摘要与洋葱皮开关保留手形。
- 本次明确调整 SRS §18.1.1 布局示意中 [G] 的横向范围：仅 Arrangement 将水平滚动与概览移至内容下方，轨头及分隔条延至底部。下沿仍能命中对应轨头；概览不得成为 Segment 编辑目标，右侧末行可完整滚入视口。钢琴卷帘布局不变。记录本轮差异，不改 SRS 原文。
- 沿用 §20.1／2、§24.6／9，布局未就绪时不得错误命中或抛错。仅视图与命中，不新增音乐命令、诊断、持久化或后台任务，不改监听、编译、导航和快捷键语义。

验证记录（Release，静默）：

- [模板联测](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTracksWpfTests.cs) 检查逻辑／MIDI 的焦点附着和滚动条宽度、List／Lanes 收展、Arrangement 轨头调宽／取消、开关乐器栏后的概览对齐和实际命中。[轨头测试](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/SegmentTrackHeaderTests.cs) 检查 M/S 指针、100%／125%／150%／200% 下底部轨头绘制与插入命中、概览不响应内容操作、末轨完整可达。
- 第一轮桌面解决方案中 Desktop 707 通过、4 跳过；Presentation 的原钢琴缩放断言有 1 项受新测试 DPI 顺序影响（首个根视觉为 150% 时复现，单跑通过）。仅调整离屏用例的初始 DPI，保留原断言。相同顺序 12 项组合通过，完整重跑 Presentation 607 通过、6 跳过。最终两套合计 **1,314 通过、0 失败、10 项交互测试跳过**。未运行实窗或实时音频。

2026-12-20 用户确认第二次追加验收通过，第一轮收尾：

- [x] 点击逻辑和 MIDI Segment 的 Tracks：右上、右下角标在滚动条外缘，未跨过分隔条；从链接或眼睛移到 M/S 后恢复箭头。
- [x] 拖宽、缩窄 Arrangement 轨头，开关 Event Instruments，检查概览左端始终与内容左端对齐。试点底部露出的轨头、拖动右侧概览，再垂直滚到底，末轨内容不应被遮挡。
