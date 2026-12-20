# R30 · TRACK-c｜Segment 页的同轨段条

## 需求追踪与实现边界

基线为 `d30d1ae`（TRACK-a／b 已验收）。依据 [05a §15](05a-Segment-Tracks-TRACK.md#track-final)、[05b T-TRACK-02i～k](05b-TRACK-Delivery-and-Acceptance.md)、D-TRACK05.a／06.a／07.a／08.b、c、g、i；核对 SRS §18.1～2、§20.1／3～4、§24 及 INV-063／083／095／097～099。新增交互仅限两类 Segment 页上方；不是新 Track 编辑器，不改原 Arrangement 或 SubVoice 的交互约定。

- 输入：当前 Segment 和实际所属 Track 的稳定身份、现有 Arrangement 段区间与预览源、Conductor、下方本地视野和编辑线。上方投影用全曲时间与半开区间，不取 Tracks 高亮行或共享组，不复制音符。按可见区间查段，复用现有概览和有界缓存。
- 输出：独立可调视野、当前段与下方视野标识、独立全曲编辑线、选区和命令区域。首次蓝线只借下方编辑线，缺失取段首；定位按钮只平移。显式双击按全曲位置开段，菜单打开恢复原视野。尺上普通单击沿用项目播放定位，Ctrl+单击只设上方蓝线。
- 边界与失败：裁剪区、同轨共边、零和极端 Tick 按饱和运算；过期页、目标换轨或消失、收起、关闭、迟到缓存请求不得误导航、回写或借用下方选择。不可用入口禁用，不制造编译诊断。
- 运行时与持久化：每段会话内独立保留段条布局和视野。上方选择单独纳入编辑历史的选择书签；收起失效，不单独产生历史、Modified 或编译。仅活动且展开时有可视订阅。不改 Project、音频、文件格式或现行 presentation writer。跨项目重开归 TRACK-g。
- 非目标：建段、移动、调边、擦除归 d，分割和结构编辑、剪贴归后续步骤。按 05b 本步仅过工程门，第二轮人工验收与 d 一起进行。

## 行为和实现

1. **入口与布局。** [MainWindow.xaml](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 在 Tracks 和 List 之间放 `Segments`。默认关闭，按当前页展开，在卷帘上方生成一行；段条画布初始高 96 DIP，可调 64～240 DIP（[03 追加调整](05f-TRACK-d-Implementation.md#strip-polish) 在画布下另设 22 DIP 水平滚动条），分隔条预览后松开提交。窄窗临时限高不覆盖偏好，拖动取消或切页不提交。左侧 Locate 和正负缩放只作用于段条；在段条滚轮平移、Ctrl+滚轮围绕指针缩放、中键拖动。原卷帘和上方没有相互滚动绑定。
2. **定位。** [SegmentStripGuide](../../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/SegmentStripGuide.cs) 使用 Int128 中间值。初版用段首亮条标出当前页所属段（[03 复验修改](05f-TRACK-d-Implementation.md#strip-polish) 改为绿色边框，[03.g～i 验收后](05f-TRACK-d-Implementation.md#strip-viewport) 取消）；下方可见的有效部分在上方显示时间 × 琴键的蓝框，只有左裁或右裁内容时只在相应边界向外指示，不把邻段涂成当前视野。能容下整段时 Locate 居中该段；容不下则居中交集或对应边界。上方独立播放指针使用全曲 Tick。[同轨导航](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.SegmentTracks.cs) 再核对当前页、投影、同轨身份、区间及项目修订，复用现有页签和导航历史。显式落点在恢复共享缩放后生效，菜单不提供落点。
3. **数据与失效。** [单行投影](../../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRenderSnapshot.SegmentStrip.cs) 在现有按行排序的段区间增加稳定 ID，借用 Arrangement 的预览和字典。页上只生成一个画布；查找跳过结束点不晚于视野起点的段，按时间访问可见区间，复杂度 O(log N + K)。[段条命中与绘制](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.SegmentStrip.cs) 按实际坐标查半开区间，不从图片反推。复用原有粗图、细图及事件叠加；不再为新视图启动全工程预热或邻域读页。收起、替换及卸载取消本画布请求，不能取消别的消费者。
4. **独立选择。** [SegmentStrip](../../../src/midora-desktop/Midora.Desktop/SegmentStrip.cs) 拥有自己的 WorkspaceSelection。[会话](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 在历史里另存压缩 ID 集、主项、锚点和本次展开标识；只换上方选择也会更新书签。恢复在重建前取回 ID、重建后按当前轨验证幸存项；同页挂起释放投影但保留选区，折叠、关闭、换轨及换项目使旧书签失效。[视图绑定](../../../src/midora-desktop/Midora.Desktop/EditorWorkspaceStateBinding.cs) 只把上方高度、开关、起点、跨度及独立编辑线附在每段会话视图上；[registry](../../../src/midora-desktop/Midora.Desktop/WorkspaceStateRegistry.cs) 沿用每个普通本地视图 192 B 的保守计费，仅存在段条记录时追加 64 B；预算仍为 64 MiB／131,072 条。
5. **交互隔离。** [段条事件与菜单](../../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentStrip.cs)、[焦点区域](../../../src/midora-desktop/Midora.Desktop/MainWindow.CommandRegions.cs)、[命令分派](../../../src/midora-desktop/Midora.Desktop/MainWindow.RegionCommands.cs) 使用独立目标。Draw／Select 双击只在无拖动的段体生效，进入另一段时自动展开目标页段条并 Locate。Select 单击只定位上层蓝线，不点选段；拖框、右拖、修饰键沿用时间线选择规则。菜单有 Open Segment、Select All、Deselect All；菜单打开后失效的目标不可执行。Ctrl+A 只选本轨段，Ctrl+Shift+A 只清上方。A 与卷帘共用 Snap，Lane 独立；上方工具用 T 或 Selection Tools 手动唤出。这里只开选择与导航，不会误执行下方未授权的音乐编辑。

## 工程验证 · 2026-12-20 UTC

- `d30d1ae` 后开工前选集：Presentation 47、Desktop 89 项通过。候选在同一台 Windows x64／SDK 10.0.404 上使用 Release，静默开关见文末。只构建及测试，不发布。
- **最终桌面解决方案：1,336 通过、0 失败、10 个交互测试跳过。** Presentation.Tests 615 通过／6 跳过；Desktop.Tests 721 通过／4 跳过。包含两个收尾补测，合计不重复计入专项轮次。
- [会话与历史](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripTests.cs)：两种段、左裁、零值和空蓝线、页内及跨页定位、原轨和侧栏选轨不同、相邻共边、后退／前进、懒页显式导航和菜单恢复、重开、删除相邻段再撤销、折叠／关闭后历史失效、100 轮双页来回和切换项目。只改视野不改变 Modified 或发布修订。
- **复现后修正。** 只改 Conductor 拍号时，既有 Segment 页没有重建，初版测试见 TPQN 192、第二小节改 3/4 后仍持有最短小节 768 Tick，而项目已为 576。改为仅在拍号映射变化时刷新已物化页的时间设置；复测修改与撤销时的时间尺、Lane、挂起页、下方音符快照对象及段选择。段条记录另测预算不足不覆盖、转移与释放、坏记录原子拒绝。
- [离屏 BAML](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripWpfTests.cs)：实际模板的展开／收起、拖动调高预览及取消、1600×460 和 1600×840 布局、同时开 Tracks／List／Lanes、焦点路由、共享按钮、上方与卷帘共用 Snap、Lane 独立、选区和浮动工具、旧菜单及延迟目标失效。只调用未显示的菜单模型和释放阶段的手势，不操作系统输入。
- [极端坐标](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/ExtremeTickTimelineTests.cs) 与 [投影](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/SegmentStripProjectionTests.cs)：接近 Int64 上限的相邻段在 511.9 与 512 DIP 分属不同目标，Erase 不打开；裁剪方向、共享组不同成员、选区状态和空隙独立验证。
- [可视订阅](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/TimelineRasterSubscriptionTests.cs)：三档 DPI 各用受控阻塞的冷预览，替换时旧订阅取消，不提交旧事件层；新数据从后台到达；同轨相邻段和异轨读取数为零。每档再卸载／重载 100 轮，检查请求令牌和当前帧回收，不创建全项目预热计划。

### 规模与时间

同机串行三次独立测试宿主，每次专项选集 19 项通过（拍号和局部视图计费补测前）。下表只覆盖段条变更，不把原项目构造、编译或首次造选区算进面板操作。

| 混排轨数 | 创建投影 ms | 查询轮均 µs／次 | 2,000 次查询合计分配 B |
|---:|---:|---:|---:|
| 50 | 0.013～0.040 | 1.742～2.871 | 0～1,248 |
| 200 | 0.014～0.036 | 1.870～2.157 | 0 |
| 400 | 0.016～1.794 | 1.751～3.026 | 0～2,216 |

[万段样本](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTrackNavigationTests.cs) 每个宿主每档 3 轮，末轨 10,000 段，第一段含 50,000 颗分页音符。借用已构好的 Arrangement 快照；每轮查 2,000 个位置，各返回连续 5 段并核对身份。命中页、未命中页、解码字节数均不变。这是区间查询，不包含打开页签、画位图或全选整轨。

| 下方已选择音符 | 100 轮开关、平移、全选上方合计 ms | 100 轮线程分配 B | 新增下方音符源读取 |
|---|---:|---:|---:|
| MIDI 40 万 | 0.336～3.833 | 1,124,000 | 0 |
| MIDI 110 万 | 1.171～18.203 | 1,152,800 | 0 |
| 逻辑 40 万 | 0.355～5.692 | 1,124,000～1,152,800 | 0 |
| 逻辑 110 万 | 0.823～12.064 | 1,152,800 | 0 |

每宿主每种 3 轮，统计含首次执行。这里上方仅一个段，下方是 MIDI 分页源或逻辑索引测试源，另断言下方选择快照对象未换。不能据此推断全选百万段、重绘百万音符或音乐编辑的开销。

### 同一候选的布局对照

1400×680 DIP 离屏 MIDI Segment，TPQN 192、300 颗音符，List 和 Lanes 关，上下跨度 1,024 Tick。每宿主每档每布局新模板 1 次，依次全关、仅 Tracks、仅段条、同时展开；平移下方各 3 轮 × 8 步，上方不动。首次从挂 DataContext 到布局、Dispatcher 泵和首张位图返回；布局列是写下方 StartTick 到 UpdateLayout 返回，总计列再含整张 RenderTargetBitmap 写出。每步分配为当前线程，最长单步含位图。每格范围取 3 次首次值或 9 轮均值，不报尾百分位。

| DPI | 开关 | 首次 ms | 布局 ms／步 | 总计 ms／步 | 最长单步 ms | 分配 B／步 |
|---|---|---:|---:|---:|---:|---:|
| 100% | 全关 | 381.14～396.773 | 2.926～3.699 | 47.022～53.823 | 64.794 | 274657～307147 |
| 100% | 仅 Tracks | 328.418～372.072 | 2.727～4.488 | 43.516～48.585 | 58.938 | 245167～261753 |
| 100% | 仅段条 | 268.134～280.823 | 3.601～4.332 | 47.063～50.979 | 67.476 | 292130～302733 |
| 100% | 两者 | 218.004～231.768 | 3.557～7.502 | 42.4～50.539 | 78.255 | 269229～277417 |
| 125% | 全关 | 281.793～299.07 | 2.589～7.368 | 68.696～94.139 | 112.318 | 274645～288711 |
| 125% | 仅 Tracks | 203.906～266.204 | 1.722～4.877 | 62.583～92.819 | 125.626 | 245195～251747 |
| 125% | 仅段条 | 193.096～231.456 | 2.031～2.958 | 63.797～92.983 | 111.001 | 290628～302731 |
| 125% | 两者 | 158.343～180.815 | 1.973～2.707 | 58.538～90.704 | 101.768 | 265825～277245 |
| 150% | 全关 | 202.894～217.844 | 1.326～2.686 | 91.639～122.467 | 143.641 | 271377～285807 |
| 150% | 仅 Tracks | 173.242～187.122 | 1.188～1.511 | 79.547～92.971 | 121.01 | 241862～248415 |
| 150% | 仅段条 | 195.576～244.255 | 1.593～2.111 | 87.595～92.236 | 106.064 | 288002～298941 |
| 150% | 两者 | 185.31～231.864 | 1.591～2.109 | 76.705～94.12 | 117.816 | 265209～273429 |

108 轮计时区间累计观察到 Gen0／1／2 计数变化 41／10／1，轮末宿主私有字节抽样 552～781 MiB。宿主还跑其他测试；这不是产品峰值或段条独占内存。重复位图输出占大头；面板开关也会改变卷帘实际面积，固定执行顺序会受 JIT 和缓存冷热影响。不能把它换算为实窗帧率或断言开启面板会加速。全关为本次候选对照，a／b 的单轨头探针不是同一负载，不能当作旧版整窗对照。

### 复测

仓库根目录，已完成 restore 后。正常回归包含功能和三档 DPI 布局断言，不要求启动实窗；额外设置单条命令的 `MIDORA_TEST_TRACK_LAYOUT_PERF=1` 才执行离屏整帧计时。复刻规模对照时把第二条单独串行运行 3 次，统计每个测试宿主详细输出的 `TRACK-c` 行。

```powershell
dotnet test src/midora-desktop/midora-desktop.slnx -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 -m:1
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry|FullyQualifiedName~SegmentStripTests|FullyQualifiedName~HeaderProjectionAndRangeLookupNeverReadPagedNotes|FullyQualifiedName~RebuildingTrackShellDoesNotResolveOrDiscardAnUnchangedNoteSelection|FullyQualifiedName~RepeatedNavigationDoesNotAccumulate)" --no-build -e MIDORA_TEST_TRACK_LAYOUT_PERF=1 --logger "console;verbosity=detailed"
```

**未测范围。** 未用真实桌面、鼠标捕获、实际菜单及音频设备，未访问外部 9KX2 样本。真实滚动手感、菜单显示、播放操作和焦点切换以 [UAT-TRACK-03](05b-TRACK-Delivery-and-Acceptance.md#uat-2) 为准；c／d 基线已由用户验收，追加改动另见 [03.g～i](05b-TRACK-Delivery-and-Acceptance.md#strip-polish)。
