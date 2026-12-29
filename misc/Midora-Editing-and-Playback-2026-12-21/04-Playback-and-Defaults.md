# 04｜播放状态、默认值和性能专项

[工作台](README.md) · [首轮答复](05-Decisions.md#play) · [W0 人工验收通过（UAT-EP-01.a）](09-Batch-I-Implementation.md#uat)；下文保留实施前调查。[W8、W9 的复现、对照、归因与可行性报告](15-Batch-VI-Investigation.md#results)已另列；[VI-a1 停止接收](22-Batch-VI-a1.md)、[VI-a2 异步停止](23-Batch-VI-a2.md)已实施。对照 [SRS 13](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 与 [SRS 18](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)。

**实施依据与进度：** [修订 6 已确认 11/11](18-Batch-VI-Decisions.md) · [修订 7 已确认 7/7](20-Batch-VI-Follow-up.md#questions) · [修订 8 已确认 1/1](20-Batch-VI-Follow-up.md#q-aud20) · [修订 9 已确认 4/4](24-Batch-VI-d0-Startup.md#questions) · [修订 10 已确认 4/4](24-Batch-VI-d0-Startup.md#follow-up) · [修订 11 已确认 3/3](24-Batch-VI-d0-Startup.md#preview-questions) · [实施顺序与退出条件](17-Batch-VI-Implementation-Plan.md#order) · [复测与人工验收](19-Batch-VI-Verification.md#uat)。以下 W8、W9 保留调查背景，现行实施取舍以第 17～20、24 篇为准，不是已实现行为。 自然收尾与主动停止的最新实现与证据见[VI-b1 端点排尽](25-Batch-VI-b1.md)。 任务帧数、短片段和分页终结见[VI-b2 采样边界](26-Batch-VI-b2.md)。[VI-c 主窗提示](27-Batch-VI-c.md)已实施、[VI-d0 起播与试听](28-Batch-VI-d0.md)、[VI-d 冷播](29-Batch-VI-d.md)、[VI-e 热播](30-Batch-VI-e.md)已实施。

<a id="w0"></a>

## W0　两个正确性问题

### W0a · EP-16　无有效循环范围时不能显示已开启

**实施前核对的链路：**

1. [XAML](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 约 1577 行 OneWay 绑定 IsLoopEnabled，按钮可用性看 HasProject。[会话](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 从当前 Playback.LoopRange 取值，SetLoopRange 调 RefreshProperties，但对 IsLoopEnabled 的明确通知在 UpdatePlaybackCore；[主窗口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 约 846 行非播放时会提前返回。项目换成新会话并不等价于 UI 收到这一属性的变更。
2. `OnLoopClick` 无范围时还会直接写 `toggle.IsChecked = false`，要验证后续绑定是否仍在。标尺拖选会更新启用中的循环，而 `OnSetTimeRangeFromObjectsClick` 和 `OnClearTimeRangeClick` 只直接改工作区范围，并非同一条更新链路。
3. 因而存在**显示滞后** 和**有效范围未更新** 两种不同可能。未实测不能声称新项目的 Worker 真的在循环。复现时同帧记录项目会话代次、范围 owner/局部与绝对范围、Playback.LoopRange、绑定属性、控件及实际播放终点，不能仅检查按钮颜色。

**[Q-LOOP01](05-Decisions.md#q-loop01) 已定：** 只有当前工程有合法、有效的循环来源才能开启。新建、打开、导入、拖放或最近项目**成功接管后** 置关并通知界面，关闭同样清空；接管前失败/取消保留旧工程。若新工程已提交但音频预热失败，也不回流旧循环。旧回调按会话代次作废，未播放也必须同步。

- 按 [现行坐标换算](../../src/midora-desktop/Midora.Desktop/PresentationModels.cs)，段内局部 Tick 先夹到有效内容边界，再按 `工程起点 + (局部 − 内容偏移)` 转换。循环由工程播放会话持有，显示来源与绝对区间。只切 Tab 或改变焦点不关；另一页显式设新范围可接管。仅清除非来源页的范围不干扰当前循环；清除、关闭、删除当前来源或来源范围失效就关。不是每次切页都拿新页空范围覆盖。
- [Q-RANGE02](05-Decisions.md#q-range02)：标尺新建、改端点、平移与从对象设置使用同一更新入口；拖动中只给预览，取消不改，松手一次提交。[播放控制器 SetLoop](../../src/midora-core/Midora.Playback/PlaybackController.cs) 当前会在播放中对变化后的范围调用 RestartAt；“继续前行”指起播 Tick，不代表换范围时已经能无缝供帧。已开循环且没有待播跳转时，若播放位置已到或超过新右端，回新起点；在新起点之前则继续前行。批次 VI 引入异步交接时，有待播跳转的组合按 [Q-AUD20](20-Batch-VI-Follow-up.md#handoff) 判断。按 §13.6.2，Project End Marker 是默认终点，不是显式范围硬上限。区分项目循环、预览键盘、SubVoice 模板 Loop。
- [Q-LOOP02 已选 A](06-Follow-up-Decisions.md#q-loop02)：段内来源跟随**原段、原局部范围** ，工程标尺的绝对范围不跟段走。仅在编辑、Undo、Redo 正式生效时，把原区间与当前有效内容区间取交集，再投影为工程时间。只裁去一部分时不要把临时交集覆盖回原锚；若来源消失或交集为空（包括恰好端点相接），关循环并解除来源。Undo 不自动重开或抢回已交给另一页的来源。
- **复算例：** 段起点 1000、内容偏移 100，局部 [120,220) → 工程 [1020,1120)。整体移到 2000 → [2020,2120)；再裁去左侧 70 Tick（新起点 2070、内容偏移 170）→ [2070,2120)。此时撤销裁剪还原 [2020,2120)；若裁到偏移 220 已关闭，则撤销也保持关。超大 Tick 沿用既有安全换算，不把空区间补成一 Tick。

### W0b · EP-19　只改需要内置 CC74 缺省的分支

- [目录](../../src/midora-core/Midora.Domain/MidiControlChangeCatalog.cs) 把 CC74 标为 Filter Cutoff Frequency，并非新增一种独立 MIDI 事件。[MidiValueTargetDefaults](../../src/midora-core/Midora.Domain/MidiValueTargetDefaults.cs) 实施前仅对 7、10、11 设例外，其他返回 0。只读调用现有 Release 的 `GetControllerDefaultValue(74)` 返回 **raw 0** 。按 §18.2.9 和 INV-121，原默认分支相当于界面 −64；目标中值 raw 64 在界面恰好是 **0** 。用户工程内已显式输入的显示 0 不能被加第二遍 64。
- [MidoraCompiler](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs) 的 `BuiltInControllerReset` 委托到该函数（约 2841 行），有缺省回退；[快捷绑定](../../src/midora-core/Midora.Application/ProjectLogicalParameterEventBindingEditCommands.cs) 与 [绑定对话框](../../src/midora-desktop/Midora.Desktop/LogicalParameterEventBindingDialog.xaml.cs) 也需核对。这个结果证明**内置缺省** 的问题，不证明每条 Pure MIDI 轨都发过 0，更不能在音频端无条件补一条 CC74。
- [Q-CUT01](05-Decisions.md#q-cut01) 已定：新旧工程统一用 raw 64（显示 0），只改 CC74 实际需要缺省的地方，显式 0、64、127、项目全局/乐器/SubVoice 已设值、模板事件和已保存点均不动；旧快照内已物化的 0 不能凭数值推断是默认。原先依赖隐式缺省的旧曲可能听感改变，已接受此影响。实施前须检查语义版本、增量依赖、可复用音频缓存。不要顺带改 CC71～73/75～78、NRPN 或 SF2。
- 回归：无 target 不额外发消息；使用该 target 且未设置、显式值、Lane 首次初始化与非重叠复用、共享状态、跨段、冷启动、Loop、Mapping/Envelope 输入、预览、完整/增量编译、MIDI 导出和音频投影一致；纯 MIDI 原始 0 必须原样保留。不仅看界面。

**UAT-EP-01.a：** A 项目设范围开循环→打开 MIDI B→不播放先看开关→播放实际到尾；再试打开取消、清空、改范围和切 Tab，区分关闭来源页与非来源页、另一页显式接管及拖动中的取消。按复算例核对移动、部分裁剪、完全裁掉及撤销/重做；另以工程绝对范围作对照，检查实际播放边界，不只看按钮。Cutoff 用一份未设置和一份显式最小值的乐器，检查界面、编译输出与重开。与 [W1 焦点检查](01-Commands-and-Feedback.md#w1) 同一验收批次，不合并通过结论。

<a id="w8"></a>

## W8　先采基线，再按瓶颈修；性能调查不是预判结果

调查后拆分为 [VI-a 停止与缓存](17-Batch-VI-Implementation-Plan.md#stop)、[VI-b 曲尾与零帧](17-Batch-VI-Implementation-Plan.md#end)、[VI-c 提示](17-Batch-VI-Implementation-Plan.md#tip)、[VI-d0 起播](17-Batch-VI-Implementation-Plan.md#startup)、[VI-d～f 冷播、热播与监听](17-Batch-VI-Implementation-Plan.md#cold)。本节编号不变。

共享时间轴：以单调时钟统一关联 UI、控制器、Worker 和设备帧位置。记录累计帧、音频欠载、Buffering 次数/时长、UI 消息排队和帧间隔、CPU 分进程、分配/GC、文件访问量、缓存冷热及停止耗时；设备回调不加分配、锁、磁盘或逐事件日志。提前冻结工程、编译结果、SF、设备/采样率、缓冲配置、音量与 Limiter、线程设置；区分离线可重放逻辑与实时结果。

### EP-17　自然结束卡顿

[PlaybackController.Update](../../src/midora-core/Midora.Playback/PlaybackController.cs) 约 792～803 行收到后端完成后决定重启/停止；StopCore 进入 `_backend.Stop(flush: true)`。[BassWasapiChildPlaybackBackend.Stop](../../src/midora-core/Midora.Playback.BassWasapi/BassWasapiChildPlaybackBackend.cs) 走 session.Stop、释放、recovery spool 清理等。主窗口的 Timer 还负责捕获播放位置及跟随。以下均为**待测区间** ，不是耗时排名：

1. 最后有效帧交付 → 设备播放到尾 → 后端报告完成 → 控制器见到完成 → 停止协议应答 → 缓存/文件/快照释放 → 编辑锁解除 → 光标回位且首个可交互帧。并行阶段只算真实关键路径。
2. 1、10、30 分钟，做等密度和等总量两组；从头与只播末 10 秒，正常自然结束与接近终点主动 Stop；分别测两个 Stop Cursor Behavior、Follow 开关、缓存冷热和尾部密集/稀疏。分清“工程很长”和“实际播放了很久”。
3. 若是回位触发重建，复用未变视图；若是停止协议，找真实等待依赖；若是资源释放，只把已解除所有权的可延后工作放到有界清理队列。不能仅提前显示 Stopped，不能松开仍由 Worker 使用的数据。检查立即重新播放、打开另一曲、退出、取消和设备异常。

### EP-21　Tooltip 出现与指针掉帧

**实施与对照：** [VI-c 主窗提示](27-Batch-VI-c.md)。下文保留原调查计划。

同一镜头做首次/已热 Tooltip、静止悬停无 Tooltip、重复打开相同/不同内容、切换 DPI 对照。观察打开前后约一秒 UI 帧、Dispatcher 延迟、Popup 创建/布局、字体图标、绑定与 GC、播放位置读数和设备帧连续性。若仅 UI 卡，优先隔离重布局或昂贵动态内容；若设备也断，转查共同锁、线程竞争/资源。不能改成延后 Tooltip、伪造光标匀速或顺带实现阶段 D 的 FOLLOW。离屏测试无法验证原生 Popup 开销。

### EP-23　控制“每秒音符数相同、16 Channels 相同”

| 实验 | 固定项 | 变化与结论界限 |
|---|---|---|
| 主对照 | 一个 Port、16 个 Fixed Root、每 Channel 的同一事件序列、顺序、起止范围、每秒 NoteOn/Off 数、同音色和并发复音 | 16/32/50/100/200/400 条实际 MIDI Track；同 Channel 内稳定分桶，不复制消息；不整除时各 Channel 轨数至多差一 |
| 目录开销 | 同一批发声轨不变 | 仅追加同 Root 的空轨或空段，分离轨数与活跃段数 |
| 视图开销 | 同一工程与播放位置 | Arrangement、单段、最小化/不可见对照；另开一组测 Follow、滚动和 Mute/Solo，不混进主测 |
| 热冷和负载 | 每轮同曲长、速度图和事件流；预先完成编译 | 每个密度内单独比较冷/热缓存、首次/重复播放、启动/稳态/停止；低负载和重负载分开 |

先验算**按 Channel 的实际消费事件** （忽略本来会变的 Track 来源 ID）：每轨等长覆盖、音符无跨尾、不用同高重叠和同刻有序依赖制造伪差异；核对编译后 Unit 数、状态、NoteOff、Reset 和音频入口顺序。固定合计及每 Channel 速率，不能为每条新增轨都增加一份音符。可从 1,600 与 16,000 NoteOn/s 两档起步，视机器调低，先避开复音上限。至少三轮交错顺序，分开测准备、稳态及 UI。若存在增长再拆 Track→Unit 归并、监听投影、缓存查找、文件读写及轨道头更新；不能预设磁盘是主因。

### EP-31　缩短主播放起播等待与各类试听响应时间

[VI-d0](24-Batch-VI-d0-Startup.md) 在 VI-d 前单列。首播、停后重播、中途和编辑后立即播放分测；真实命令、控制器返回、首帧交付与端点推进不同。纯音高、事件乐器键盘、定长预览和音色选择器另测按下、换音与松键。不能把等待挪到编辑、项目打开、停止或开头欠载。按[修订 9](24-Batch-VI-d0-Startup.md#questions)直接安排短留设备和落点预备实验；前者待看过数据再决定，后者若安全有效可采用。未达理想时间可带着已定位的问题继续 d/e。

[修订 10 已确认](24-Batch-VI-d0-Startup.md#follow-up)：再测工程期持有、跨正式试听交接；已受理的正常短按保留，替换或取消不补响。新增[事件乐器打开/编辑后的按键预处理实验](24-Batch-VI-d0-Startup.md#preview-preparation)，不自动实装。纯音高若证实输出链不一致，本阶段先校正再提速。

[修订 11 已确认](24-Batch-VI-d0-Startup.md#preview-questions)：界面接下合法手按即保留对应松键，覆盖设置检查、同入口旧声收尾及音色选择器待处理；不允许新任务抢占。事件乐器及指定 SubVoice 底部键盘的映射统一使用实际按住时长，松键仍只影响未渲染内容。新增[空闲期精确预设预载实验](24-Batch-VI-d0-Startup.md#sample-preload)，不能证明资源有界、能及时让位和回收时不执行原生组，不影响其他实验。

**UAT-EP-09：** 测试方先交付可重放基准、数据和归因，再请用户针对实际慢曲的自然结束、悬停 Tooltip、起播、试听、同负载多轨分别确认体验，不要求用户手工造 400 条轨。按 [2026-12-29 排期](17-Batch-VI-Implementation-Plan.md#deferred)，[DX2 设备短留](17-Batch-VI-Implementation-Plan.md#dx2)仍独立待实施；[09.a～d、f～h 合并验收](19-Batch-VI-Verification.md#uat)，[09.e](19-Batch-VI-Verification.md#uat-deferred) 随 VI-f1、f2 延期。无复现时保留配置和采样入口，不登记为已修复。

<a id="w9"></a>

## W9　EP-15：循环无额外等待的可行性实验

**研究已交付；VI-g～i 产品实施和[原第三批验收](19-Batch-VI-Verification.md#uat-deferred)延期。** 以下是恢复后的目标。[08 A、09 B、10 B、11 A](18-Batch-VI-Decisions.md#q-aud08) 已决定后续做 [短圈、长圈及手动交接](17-Batch-VI-Implementation-Plan.md#loop)。自动回绕准备充足时必须连续，已知无法连续就明确拒绝、停播但保留有效来源和 Loop。手动切换优先保持设备运行，到安全边界仍未就绪就冻结等待。仅可独立起播却无法安全交接的手动请求允许重开一次。先跳转再改范围或关 Loop 时，按[20 A](20-Batch-VI-Follow-up.md#q-aud20)优先用仍有效的待播目标判断下一步，不以它代替实际进度。详见[切换结果表](20-Batch-VI-Follow-up.md#transitions)。

[Q-AUD01](05-Decisions.md#q-aud01) 最初仅选 A：当时是连续供帧的可行性研究，现在仍不引入跨圈延音、混合上一圈尾音、交叉淡化或补发跨界 NoteOn。

**目标不是消除乐曲本身的停顿。** §13.7.2 要求在末端精确关闭活动音、必要清理，回起点按冷启动恢复非音符状态；§13.8 不补发更早的 NoteOn。起点本来就无新音、音色有起音延时、截掉混响或有相位跳变，与“设备断供”不是同一件事。

现行 `Update → IsCompleted → RestartAt → Stop(flush:true) → StartPreparedRange` 是事后重启。仅缩短 UI Timer 不能保证无缝。先做三路对照：

1. 记录当前一圈头尾的调度、渲染、排队、消费帧与 UI 光标；单圈离线参考给出正式期望 NoteOff/Reset 及起点状态，分别量化额外静音/重帧、正确但天然的静音。
2. 优先评估同一输出设备上，提前准备下一圈有限首块、按样本边界连续供帧，后台生产端负责换圈，UI 只消费位置。沿用 canonical、按 §4.1.4 / §13.9.1 对完整相对 Tempo 区间积分且只在末端取整的 tick→frame、同 Tick 顺序、非音符状态、独立干净 Unit/池和资源上限。明确 Limiter 前瞻、内部状态、首尾延迟如何保持，不能每圈再塞一次启动延迟。若需改变听感先单独提案。
3. 对短而稳定的循环可评估有界重用已核验的循环内容，不依赖整曲常驻 PCM；与连续预备比较占用和失效成本。原研究曾考虑回退旧路径；10 B 已排除此退路。暂时未就绪按既有 Buffering，已知不支持时拒绝，不能漏音、无限忙等或循环输出旧块。Mute/Solo、改范围、关闭 Loop、Seek、Stop、设备丢失、切项目要作废旧轮次，不能把过期帧接进新会话。

**UAT-EP-10（研究门）：** 短于一个回调块、非整块、长循环、极短正 Tick 映射零帧、变速、非零起点、共享状态、跨界音符、静音开头、数千次回绕。记录期望与实得帧序、漂移、欠载、峰值及中断恢复；准备充分时目标为零额外空帧、漏帧和重复帧。先提交可行性、代价与退路，不预先承诺所有设备零延迟，也不默认引入跨边界延音或交叉淡化。
