# 02｜视图渲染、标尺与导航

[工作台](README.md) · [首轮答复](05-Decisions.md#view) · [W3 人工验收通过（UAT-EP-04）](10-Batch-II-Implementation.md#uat)，其中 [EP-07 性能修复后复验通过](11-EP07-Preview-Performance.md#uat)；[W6 人工验收通过（UAT-EP-07.a～d）](13-Batch-IV-Implementation.md#uat)。下文保留实施前调查与验收依据。对照 [SRS 18.2](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)、[20.1～3](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[24.11](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)。

<a id="w3"></a>

## W3a　小节数字与双指针

### EP-18　确实存在跨段稀释

只读解析两个原文件的 MThd、MTrk 和 FF 58，保留实际 Tick 及分子分母；两者拍号均在轨 0。用这些拍号构造 `ProjectTimeSignatureMap`，直接调用工作区已有 Release 程序集的 `BuildBarRulerLines`，不是实窗截图，也不要求用户恰好处于以下缩放。只使用元数据，不随文档提交 MIDI。

| 样本 | Format / MTrk / TPQN | 拍号与影响 | 取样的 4/4 区起点 |
|---|---|---|---:|
| `D:\MIDI\MIDIs\メドレーに命をかけて.mid` | 1 / 18 / 480 | 14 处；1,118,040 的 3/8 令全局最短整小节为 720 ticks，1,118,760 已恢复 4/4 | 125,640 |
| `D:\MIDI\Huge MIDIs\tau2.5.9.mid` | 1 / 61 / 960 | 17 处；仅开头的 1/8 就令最短整小节为 480 ticks，Tick 480 已切 4/4 | 123,360 |

固定可绘宽 1600 DIP、偏移 0，最小间隔按 `ceil(88 × 视口 ticks / 1600)`；表内是**实际输出的小节号与相邻数字间距** 。对照为相同 TPQN、从 0 开始的纯 4/4 合成拍号图，不是修改原文件。

| 视窗跨度（四分音符数） | メドレー | tau2.5.9 | 纯 4/4 对照（两种 TPQN） |
|---:|---|---|---|
| 32 | 77、79、81、83；400 DIP | 37、41；800 DIP | 8 个；200 DIP |
| 64 | 77、81、85、89；400 DIP | 41、49；800 DIP | 16 个；100 DIP |
| 128 | 81、89、97、105；400 DIP | 49、65；800 DIP | 16 个；100 DIP |

[TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 提供间距；[TimelineGridPresentation](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineGridPresentation.cs) 约 29～54 行用**全曲** 最短整小节决定全局二次幂步长，目的是平移稳定；最短值来自 [ProjectMusicalTime](../../src/midora-core/Midora.Domain/ProjectMusicalTime.cs)。例如第二首 32 拍视窗，最小间隔 1690 ticks，按 480 算需跳 4 小节，实际每小节却是 3840 ticks，故只在 x=600、1400 处标数。这个机制足以解释空档，不能因此说所有标尺现象均已复现。

**拟改：** 只调标注密度，不改拍号、网格、Snap 或小节编号。按连续拍号段的实际小节长选最小可容纳字号的步长，仍以绝对小节序号为锚。边界两侧留一段固定查询余量，短截小节、紧邻变拍、五位以上数字按真实文字宽度确定性避碰；不能用“当前窗口第一个小节”重置或按可见最短拍号重排。稀疏视窗跳过不可见段；密集变拍按像素桶和拍号索引跳查，保留超大 Tick 的宽整数、中间乘积和终止保护。验收同一 Tick 的标注平移不跳号，两样本普通段能容纳时 32 拍窗显示 8 个；跨变拍、Segment 非整小节偏移、极端 TPQN 和接近 long 上限无越界。

### EP-25　编辑线露在播放线上方

[主窗口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 把播放线放在独立 [Overlay](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelinePlaybackCursorOverlay.cs)；编辑线在 Surface 内绘制，仅调 Surface 里的顺序不够。[Overview](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineOverviewSurface.cs) 约 209～210 行已先画播放再画编辑，保留。建议双线在同一轻量坐标系统按播放实线→编辑虚线合成，重合时缝隙露出播放色，不让播放使内容瓦片失效。查 Arrangement、段条、主卷帘、各 Lane、Conductor、Inst. 和缩略条，仅覆盖本就有两线的位置；相同 Tick、同像素不同 Tick、分离、出界、DPI 都测。

## W3b　辅助线与红色预览线

### EP-05、06　先区分缓存命中与真正重算

[阶梯线入口](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.StepSignal.cs) 约 65～88 行：准备指纹的 key 含 SemanticRevision，完成位图的 key 用投影、目标、范围指纹、缩放、坐标、DPI、样式等，线按普通优先级请求。[摘要](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineStepSignal.cs) 已有有界缓存与前驱查询。[源适配](../../src/midora-desktop/Midora.Desktop/EventStepSignalSources.cs) 的 Direct 源按具体目标查询，但指纹用事件快照的范围接口。不能由“改音符后 UI 重绘”直接推出“所有线位图都重建”。Tempo 有独立投影和末尾延续规则，用户说它可能更快，尚未对照计时。

1. 同一分布生成 CC、参数、SubVoice、Tempo（同点数、同可见密度、相同纵向窗口比例）。测 10、1 万、百万点，稀疏长前驱、同 Tick 重复、密集屏幕列、连续平移/缩放。记录点和第一条正确线、完整可见线的时间差；拆开快照替换、指纹、前驱、排队、栅格、提交和过期丢弃计数。比较冷/热、空闲/繁忙、开启/关闭 Lines，**不能靠拖慢点来缩短差值** 。
2. 固定视口、源版本可证明等价、热缓存未逐出时，编辑音符、Vel、选择、同段别种 CC、另一轨及撤销，目标是已显示线无空帧、无新增线栅格工作；分别核对是否仍重复做昂贵准备。不能把 WPF 合法重绘次数算作失败。
3. 若证实修订过宽，按 owner 身份、目标、有效事件页和最近前驱、正式顺序修订复用，保留跨项目隔离。改点、删点、改前驱、同 Tick 次序改变须更新直至下一个有效点；改裁剪、换目标、换 DPI、关闭辅助线、卸载仍应失效。若慢在排队，合并重复请求、优先可见列并公平调度，不让点/选择饿死；若慢在查询，复用有界摘要。不得把音符编辑一概忽略，若它实际改变 owner 或边界仍须更新。
4. 按 §18.2.10 保留显式点与所在 Lane 的前驱、同 Tick 顺序、模板尾、段外弱化、opaque 固定 y 和 Appearance 总开关；不从初始值或相邻轨“补线”。Vel./Inst. 不加线，绝不改变音频插值。

### EP-07　验的是最终设备列

[固定概览栅格](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRasterCache.cs) 约 1103～1212 行中每个事件落到一个**源列** ，同列取最高值，用 50% 透明度叠在音符上；[绘制](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 约 5933～5974 行对缺口粗图和细图分别 DrawImage。源图一列不等于显示一列。已验证其中一种漏列机制，仍须排除其他接缝问题。

**可复用的离屏反例（本次只读探针）：** `TimelineSurface` 约 5743、5886～5895 行使用 warmup 层作 fallback，若 `displayLod >= fallback.Lod` 直接绘制粗图并返回；缩小时不会再等来该范围更合适的目标图。§24.11 允许临时显示缩小粗图，但不能让单列信息长期丢失。本次调用已有 Release 的 `RasterizeFixedPreviewTile` 和 `GetSegmentPreviewTileDestination`，用 PowerShell 的 .NET 11 WPF 宿主、96 DPI、NearestNeighbor、离屏 RenderTargetBitmap 验证缩放；不等于已在 .NET 10 正式主窗口截图复现。

- TPQN 480、段长 960 ticks，仅有 12 个满高红色事件，Tick 依次为 20、85、190、270、365、460、555、610、695、770、830、910。源宽 192 px、高 64 px，目标高 40 px。观察中间扫描线，合并相邻着色像素按连续红线计数；这些事件在下表所有目标宽度都能彼此分开。
- 对照只换栅格层，仍用现有的固定 LOD 和同一显示矩形；证明存在保留这些线的可行路径，不代表可直接对所有音符改缓存策略。

| 显示宽 px | 192 px 粗图缩放后可分辨红线 | 目标 LOD / 源宽 px | 目标图可分辨红线 |
|---:|---:|---:|---:|
| 192 | 12 | 0 / 192 | 12 |
| 80 | 6 | 3 / 68 | 12 |
| 64 | 5 | 4 / 48 | 12 |
| 48 | 6 | 4 / 48 | 12 |

优先验证在缩小分支保留常驻粗图，同时用固定目标层或设备列最大值补足事件覆盖；不让准确图等待期间变空，不把任意缩放写进缓存键。另核对 §24.11 的独立事件层和 fallback 分辨率要求与当前共用位图路径的差异，避免把历史实现细节当新规格。

- 先做单事件扫描：把事件逐 Tick 穿越接缝，比较访问源、源位图及最终合成像素；另测值最小/最大、纯事件段、混合音符、分数位置、100/125/150/200% DPI、段首尾、极端缩小和粗→细替换。若源中已缺列，先修范围；若缩放吃列，则将事件覆盖按最终可见设备列作保守汇聚或按列绘制，避免仅加粗源图。
- 保持现有粗图跨缩放复用、细图按层、同位置不叠两份、后台有界。最终相交可见列至少一像素，同列允许合并且不能重复加深，不能在无事件区涂满或退回 UI 遍历百万对象。Arrangement 和顶部 Segments 的 MIDI、逻辑段都测，**不是** 底部滚动条。

<a id="velocity-light"></a>

## W3c　EP-27 力度着色

现有 [钢琴瓦片](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRasterCache.cs) 有逐项与密集聚合路径；[概览音符](../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRenderModel.cs) 只有起止与音高，不能假定任一缩放层都有独立力度。先查三个普通钢琴卷帘的输入值/摘要/局部指纹，不能只改当前缩放的填色代码。

- **[Q-VIS01](05-Decisions.md#q-vis01) 已定：** MIDI Segment、逻辑 Segment 和 SubVoice 三种可编辑钢琴卷帘默认开启，Appearance 设总开关。普通音符的填充、边框、极短音符最小亮线都随力度变；红色选择不变。洋葱皮、All Tracks、Arrangement 与顶部 Segments 的 Segment 缩略图均不改。只读原始音符力度，不用 NoteOff velocity 或编译后的力度。
- **亮度标尺：** 默认先试 36%～100%，对力度 1～127 线性取值 `Lmin + (v−1) × (Lmax−Lmin) / 126`，即 1 / 64 / 127 对应 36% / 68% / 100%。分别对原填充和边框色处理，不能把边框与填充压成同色。保留最小像素、警告、选态和命中规则。若性能允许，再开放 10%～100% 内的上下限调节；总开关不以调节功能能否提供为前提。
- **待性能实验，不按旧推荐直接落地：** 同格取最大力度与现有绘制顺序的低成本确定性方案对照；比较边界辨识、缩放稳定性、耗时和内存。优先查表，按主题与有限亮度配置复用；不逐音符建画刷、不按 127 档复制整层缓存、不扫描屏幕外。只改力度要能失效相交瓦片，切开关/范围后不能混用旧图。
- 测同音高不同力度、重叠/贴边、选中、改 Vel 后返回旧缩放、Undo/Redo、段外、主题色与 9KX2 密集段。以关闭时与既有图像对照，开关实验比较相同镜头下的首屏、瓦片生成、拖动帧时间、峰值和分配；结果退化明显先回到候选方案讨论，不接纳丢边框、漏更新或关掉旧优化的版本。

**UAT-EP-04：** a 两首 MIDI 横拖和缩放看数字；b 蓝虚线重合；c 点线首次出现及改音符；d 两处概览多次缩放；e 三种卷帘改力度、看选态、极短音和总开关，对照洋葱/All Tracks/两处缩略图不受影响。

<a id="w6"></a>

## W6　同一条时间轴上的三种操作

| 子任务 | 当前入口 | 已选行为 |
|---|---|---|
| W6a · EP-29 | [SegmentStrip.Locate / UpdateGuide](../../src/midora-desktop/Midora.Desktop/SegmentStrip.cs) 目前读下方视口，移动上栏 | 加反向按钮，取上方绝对坐标，按本段真实起点及裁剪偏移转换为局部坐标，移动下方共享水平视口；不暗改上方或蓝线 |
| W6b · EP-26 | [Overview](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineOverviewSurface.cs) 有 thumb 平移与捕获 | 边缘拖拽改变可见 tick 跨度，固定对边的音乐位置，主体继续平移。由现有轴服务同步底部事件、标尺和滚动条，不改变垂直缩放 |
| W6c · EP-14 | [视图状态](../../src/midora-desktop/Midora.Desktop/PresentationModels.cs) 内 TimeRange 与内容裁剪 Range、对象选择不同 | 改的是 Time Range，不是 Segment 尾、Project End Marker、框选或 SubVoice Loop。显示范围条和独立两端手柄，整体拖动只改变区间 |

1. [Q-NAV01](05-Decisions.md#q-nav01)：反向入口是一次定位，不持续联动。上栏可见范围与当前段有交集时取交集中心；完全在左取段头，完全在右取最后有效 Tick（右端排除）。按 `局部 = ContentOffsetTick + 绝对 − 段起点` 换算并尽量居中。下栏宽于段或轴到尽头时只夹视口。保留当前 Tab、缩放、音高、选择和编辑/播放指针，不改上栏；无有效当前段禁用。用稳定身份，覆盖跨变拍和裁剪，不暗中切段。
2. [Q-NAV02](05-Decisions.md#q-nav02) 选 C：覆盖 Arrangement、两种 Segment 主卷帘、SubVoice、顶部 Segments、[All Tracks](../../src/midora-desktop/Midora.Desktop/AllTracksView.xaml) 和 [Conductor](../../src/midora-desktop/Midora.Desktop/ConductorWorkspaceView.xaml) 的时间轴概览横条，不是所有普通列表滚动条。共享轴跟随，不给底部 Lane 加第二套缩放。起点与跨度须一起交回各自视口，不能只写条柄位置。缩放在按下时冻结音乐范围、实际 thumb 与最小显示宽度的差异、拖动侧和可视跨度。避免拖动时按变化中的 extent 反复反推产生跳动。最短 thumb 仍给中间拖动区，左右热区不重叠；无可缩放余量时不得假拖。限制极端 Tick、轴范围和最小跨度，失捕和 Esc 安全恢复，松开时按已有规则记视口。水平条焦点服从 W1。
3. [Q-RANGE01](05-Decisions.md#q-range01) 确认“轨道头”指时间轴。范围在顶部标尺窄带显示，不再铺满工作区。保持 `[start,end)`、至少 1 tick；当前轴 Snap 作用于拖动 delta，整体移动保长、越界整体夹至合法位置，拖端不翻转。[Q-RANGE02](05-Decisions.md#q-range02) 确认只预览，松开提交一次，失捕或 Esc 不改旧范围和循环；来源段另经移动、裁剪、Undo 时，按 [Q-LOOP02](06-Follow-up-Decisions.md#q-loop02) 保留局部锚并重算交集。播放行为见 [W0](04-Playback-and-Defaults.md#w0)。
4. 不在原不支持的 ruler 开新入口，包括 SubVoice、下部 Vel/事件/参数、辅助段条。保持既有范围使用者按原始 Tick 取值，不能因取消全高填充而不再生效。对象选择、播放指针和蓝线继续独立，不进入音乐 Undo 或 Project Modified。

<a id="range-hit"></a>

**同一个 Tick 既有手柄又想放播放线怎么办？** 把手柄和区间条都限制在标尺下方的矮带里，标尺上方留出贯穿全宽的点击通道。鼠标往上移一点，横坐标不变，即可按原手势定位播放线；不加右键项。视觉高度和实际命中框一起缩，不能在上面留透明拦截区。保留单击、Ctrl+单击、播放中 Seek 及右键原分工。

**命中回归：** 下带空处仍可建范围，端点改边界，内部平移；极短范围端点挤在一起时，用可辨认的左右抓取区，不能占上方通道。遇 Segment 尾等已有专用手柄，先在布局上错开而非互相覆盖；在同一 X 分别测定位、改段尾、改范围、范围部分出屏和高 DPI。

**UAT-EP-07：** a 先改变上方视口再反向定位，在交叠/分离、段头裁剪下检查，验证原正向 Locate；b 逐一检查上述概览条的两端缩放、拖中部、最短柄、事件轴同步；c 新建范围、改两端、整体移、清空、取消、开循环后再改范围，确认音符和蓝线没被移走；d 在两端手柄正上方同 X 放播放线。
