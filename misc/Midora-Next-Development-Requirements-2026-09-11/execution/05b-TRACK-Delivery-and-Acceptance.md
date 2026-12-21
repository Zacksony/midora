# R30／TRACK 实施与人工验收计划

2026-12-21 · 阶段 D · P3 · 规划核对基线 `aed395c`。**范围已经用户确认；TRACK-a／b 已实施，第一轮 8 项人工联验与两轮追加复验通过。c／d 已实施，第二轮 6 项已通过，[追加复核](#strip-polish) 已通过，[默认缩放和蓝框](#strip-viewport) 已通过；e、f、g 已实施，第三轮 7 项及[段条坐标追加验收](#strip-coordinates)均通过。** 不作为改动 SRS、发布或访问真实桌面的授权。

[执行总表](00-Execution-Plan.md#track-handoff) · [05a 当前行为](05a-Segment-Tracks-TRACK.md#track-final) · [04 决策原答](../04-Decisions-and-Preparation.md#track-final-questions) · [工程检查](#gates) · [样本](#fixture) · [验收一](#uat-1) · [验收二](#uat-2) · [验收三](#uat-3) · [交付记录](#handoff)

<a id="sequence"></a>

## 1. 七个实施阶段，三轮人工验收

| 顺序 | 本次可交付的结果 | 人工检查点 |
|---|---|---|
| [TRACK-a](#track-a) | 左侧 Tracks、切轨定位、洋葱皮 | 工程检查，不单独交人工验收 |
| [TRACK-b](#track-b) | 轨头管理、组拖放、监听、整轨剪贴与页签生命周期 | [第一轮：侧栏，8 项](#uat-1) |
| [TRACK-c](#track-c) | 上方同轨概览、时间尺、独立选区与焦点 | 工程检查，不单独交人工验收 |
| [TRACK-d](#track-d) | 段条直接编辑、上下右界、移动和调边工具 | [第二轮：编排手感，6 项](#uat-2) |
| [TRACK-e](#track-e) | 两种切割、整段变换、结果选择与撤销 | 工程检查 |
| [TRACK-f](#track-f) | 单轨整段剪贴、失败保护、全命令入口一致 | 工程检查 |
| [TRACK-g](#track-g) | 视图 schema 5、冷恢复、联合回归 | [第三轮：命令与重开，7 项](#uat-3) |

**如何使用。** “实施 TRACK-a”指本文件的 a，不是一次做完第一轮。按 a → b → 第一轮 → c → d → 第二轮 → e → f → g → 第三轮推进；每步可单独交接，工程门未过先修复。到人工检查点再集中体验，重点是第一轮确认导航及操作目标，第二轮确认直接编辑手感，最后用同一组编辑结果验切割、粘贴和重开。前两轮不要求新字段跨进程保存。未接通的入口不能误调用旧页命令。

**编号沿用。** [主题 05](05-Workspace-State-and-Track-Navigation.md) 的 T-TRACK-01／02 保留。05a §1～8 原草案只作历史：01a～g、02a～h 保留原工作身份，01h、02i～t 为新增细分；旧 c 的持久化移入 g。原 01.a～d 和 02.a～c 留在第一轮，02.d 随保存移到第三轮。以下 01.x 均指 `UAT-TRACK-01.x`，其余同理。没有增加产品选项或重新开放旧卷。

**范围追踪。** 主体是两种 Segment Tab；第一轮验收后的追加要求也覆盖 Arrangement 轨头的样式和宽度。输入是当前项目修订、实际轨与段身份、可见区域、当前选择、指针及命令落点。导航只改变视图；音乐修改走正式命令、一次原子历史；M/S 走既有监听，合法初值仍按原视图契约保存。失败给可操作原因，不展示 ID、不改投其他对象。只浏览不置音乐星号，不影响编译、canonical 或导出。无整轨页、空轨页、跨段子对象选区、新快捷键、Arrangement 新双击入口或音频后端改造。

## 2. 各阶段任务与完成条件

每阶段先读 [05a §12～15](05a-Segment-Tracks-TRACK.md#track-strip)、相关 SRS 和原答。下列是静态核对得到的代码入口和未来必须提供的证据，不表示现有测试已覆盖新功能。每阶段同时执行 [§3 共用检查](#gates)。

<a id="track-a"></a>

### TRACK-a｜先能找到要编的那一段

**进入条件：** D-TRACK01、03.e、04.c～e、07.b、08.a。先冻结 Arrangement 行为、导航和性能基线，记录 B1～B3 兼容矩阵与区域归属。此时确定后续两类会话状态的接口边界，不提前写新版项目。

- **T-TRACK-01a／b** 从 [RebuildArrangement](../../../src/midora-desktop/Midora.Desktop/PresentationModels.cs) 分离不读段内容的有序轨头描述，与 [TimelineSurface](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 共用可见行几何、绘制、命中与裁切。Conductor 首行、混排、同名、未绑定、颜色继承与覆盖、组首尾和 Fixed 分散成员都按真实身份处理。
- **T-TRACK-01c／d** 在 [两类 Segment 布局](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 的 List 左侧加默认展开的 Tracks。独立纵向滚动、可调宽、收起无残留热区。区分所属轨、与 Arrangement 共用的操作选轨和洋葱皮来源。单击切换选轨，空白清轨头选择，不清内容；双击一次只导航一次。摘要、组括号、按钮及拖动不冒充行主体。会话偏好按实际轨共享，临时展开与窄窗压缩不反写。
- **T-TRACK-02a／b** 在 [OpenSegment](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 和 [导航恢复](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.WorkspaceNavigation.cs) 分清入口。侧栏按下方蓝线 → Arrangement 蓝线 → 本段起点，用裁剪映射找命中段，否则按边距择近、等距取前。命中才定位居中；普通激活及择近不覆盖原视野。目标侧栏原本关闭则临时展开。无段不跳；空段可开；Conductor 走专用入口。
- **T-TRACK-01h** 复用 [原手选与邻轨命令](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.Onion.cs)。每行开关编辑手选名单、切回手选并启用；总关与 Previous／Next 保留名单，去掉最后一项不补选。当前轨不能选自己，Conductor 无开关。轨头浏览不得额外请求音符，真正打开洋葱皮的只读投影成本单独测。

**出口。** 增补 ProjectSegmentIndexTests、DesktopSessionControllerTests、OnionWorkspaceTests、WorkspaceStateB1WpfTests 的对应场景。独立区间参照覆盖共边、正中、左裁、Tick 0、极大 Tick、首次／已有／懒页及迟到定位。验证滚动命中、两种宿主布局及原 Arrangement、SubVoice 不变。a 尚未接线的轨头命令禁用，不回退下方。

<a id="track-b"></a>

### TRACK-b｜可在侧栏完成轨道管理

**依赖 a。** D-TRACK01.c／d、04.d／e；按 [05a §4 轨头矩阵](05a-Segment-Tracks-TRACK.md#track-b) 逐项核对，但 Conductor 确定保留，两个跨页选段命令确定排除。

- **T-TRACK-01e** 将 [命令区域](../../../src/midora-desktop/Midora.Desktop/MainWindow.CommandRegions.cs)、右键、快捷键和 Edit 菜单对齐同一目标。接通新建、改名、颜色、属性、乐器／路由标签、共享与独立、两种 Duplicate、删除等原有操作。空白和组各走专用菜单。保留 C3g 的焦点高亮、弹窗返回和文本优先，不切去隐藏 Arrangement 借命令。
- **T-TRACK-01f** 在 [MusicCommandContext](../../../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs) 和 [剪贴事务](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.MusicClipboard.cs) 配对校验真实轨头或空白、会话、活动页、修订及共享槽。整轨剪切发布成功才删源；换槽、跨项目、跨 TPQN、取消和失败沿用 C3，不把整轨结果写到音符选区。
- **T-TRACK-01g** 复用 Arrangement 的组边界、排序、跨组及整组拖放、确认和取消。检查 Auto 与 Fixed 差异、最后成员移动、Ctrl 拖轨不复制、滚动中落点一致。区分内部拖放与 OPEN 的文件拖入。
- **T-TRACK-02c** 单轨和组 M/S 同步两入口；模拟监听失败应回滚。移动、改绑、撤销后按 ID 刷新；确认删除／剪切生效才关闭失效页并释放订阅，包括未激活页。撤销恢复对象不自动开页。

**出口。** 对照 Stage5ArrangementRoutingTests、ProjectFlatArrangementEditCommandsTests、CommandRegionIntegrationTests、FileDropTests 及 C3g／h 路径。相同初始状态从两入口验证目标、能力、项目结构、历史和失败后态。提供第一轮样本后停在 [UAT 一](#uat-1)。

<a id="track-c"></a>

### TRACK-c｜先隔离上层视野和命令，再接音乐编辑

**依赖 b 与第一轮。** D-TRACK05.a、06.a、07.a、08.b／c／g／i。下方仍只有本页 Segment，选轨不替换上层显示轨。

- **T-TRACK-02i** 默认隐藏、可调高、横向独立的段条。与 Arrangement 同样默认至少显示 8 小节；只取同轨可见段，复用 [现有概览缓存](../../../src/midora-desktop/Midora.Desktop.Presentation/Rendering/TimelineRasterCache.cs)。只用蓝框显示下方可见的时间及键域投影，不额外画绿框；长段定位优先正在写的部分，只看裁剪区则取邻近段界。定位按钮只动上方视野。底部水平滚动条按同轨段起点显示密度，和下方概览独立。折叠即退订，迟到结果不得覆盖新页。
- **T-TRACK-02j** 全曲尺单击定位播放、Ctrl+单击设上方蓝线，不拖选时间。首次缺记录从下方蓝线投影，再无取本段起点，不借 Arrangement 蓝线。Select 内容区单击设置上方蓝线，不点选段。Draw／Select 双击段体按点击处打开并居中，进入其他段时目标页自动展开上层并 Locate；菜单打开恢复原视野。显式导航优先于懒恢复。独立保存会话内每段的上方视野，不跟随下方滚动。
- **T-TRACK-02k** 独立段选区、主项、锚点、修订与区域焦点。同步设计 [选择历史](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 的捕获、比较、过期及恢复；不能只按下方选择修订复用。支持本轨全选、按区域取消、右拖框选、冻结菜单，收起清上方选区。上层仅 T／按钮手动显示工具；不改变其他视图。未完成入口禁用，不能触发另一处的操作。

**出口。** TimelineCommandTargetTests、TimelineRasterSubscriptionTests、TimelineRasterAggregateCancellationTests、ExtremeTickTimelineTests 增补三个时间来源、相邻裁剪区、错位滚动、焦点和冷命中竞态。验证无编辑也能单独测段条首帧、失效、折叠和样本精度；不可借新增多层钢琴卷帘缓存掩盖延迟。

<a id="track-d"></a>

### TRACK-d｜建段、拖动、复制、调边和下方结束手柄

**依赖 c。** D-TRACK04.e～g、07.a、08.b／d／g。先用独立整数算例验证预览与最终命令，再同时接两个 Segment 宿主。

- **T-TRACK-02l** 接 Draw／Select／Erase、单多选及按下修饰键。段条 Snap 和 A 键跟卷帘，默认段长取 Arrangement，不读写默认音长。建段按可用正空隙截短。主体移动带内容，Ctrl 拖复制只选新段，Alt 强制移动；调边只改裁剪。无隐式切页。动作菜单与手柄命中不穿透。移动、左右调边、复制移动及 delta 同步接上层手动浮动工具。
- **T-TRACK-02m** 双入口共享 [右界算例](05a-Segment-Tracks-TRACK.md#track-strip)。本地手柄放在内容偏移 + 长度；上方按全曲起点 + 长度。下方始终只调本段，上方收起也能用。按增量吸附；原始请求到达或吸附后越过同轨下一段时，单段右界精确贴边。无邻段亦须检查坐标可表示性。不推邻段，不改原 Arrangement、上方多段调边或 Properties 的重叠拒绝。
- **T-TRACK-02n** 检查 [ArrangementGestureEditCommand](../../../src/midora-desktop/Midora.Desktop/ArrangementGestureEditCommand.cs) 的项目级目标解析，限定段条仅处理实际轨。指针帧不克隆内容，不逐帧改模型。对齐 [逻辑](../../../src/midora-core/Midora.Application/ProjectBatchTimelineEditCommands.cs) 与 [MIDI](../../../src/midora-core/Midora.Application/ProjectPureMidiTimelineEditCommands.cs) 正式调边路径。松开重验选区、邻段、修订和有效 delta，批量冲突整笔拒绝。提交后上下视图及已开页一致，Undo／Redo 分别恢复有效选区和数据。

**出口。** TimelineA3GestureTests、A3GestureIntegrationTests 与领域调边用例补齐：短于步长、非网格贴边、邻段为空、另一共享轨更近、Snap 关、左裁、极端 Tick、拖回原位、失捕获、播放锁、批量一项冲突。原 Arrangement、三类卷帘及 SubVoice 模板手柄做邻接回归。交付 [UAT 二](#uat-2)。

<a id="track-e"></a>

### TRACK-e｜两种切割与整段变换

**依赖 d 与第二轮。** D-TRACK08.e～g、09.a／b。重点核对非当前段、非点击段和屏外目标。

- **T-TRACK-02o** 按 [05a §15.4](05a-Segment-Tracks-TRACK.md#track-split) 分开“在此分割”与“在蓝线处切割”。后者从段体或内容空白发起，菜单显示实际目标和切点。按上层蓝线确定同轨唯一段，不能再吸附、不能择近；前者只允许点中段内部的吸附切点。两项分别禁用。不加常驻 Split，不改下方音符 Split。
- **T-TRACK-02p** 使用两种 Segment 的正式分割命令，包括分页路径。成功只选实际新右段，左段及已有页沿用原身份，不自动打开右段。以原右击规则处理后的选区为撤销基准；历史不重算蓝线，不借新分配 ID 范围猜右段。校验切开当前段后的下方选择、已开其他页、已折叠区、右页被撤销删除和重做。
- **T-TRACK-02q** 接段 Properties、Duplicate、删除、两种水平翻转、垂直翻转、Scale、移调和 Batch Edit。对照 [现有分派](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 与相同数据的 Arrangement；复用暴露内容规则、边界、碰撞及结果映射，不从多段拼内容选区，不扩展逐音符命令。改动涉及当前段时，下方只保留仍有效的对象。

**出口。** 拿 [已有四组分割测试](05a-Segment-Tracks-TRACK.md#track-split) 和 ProjectMixedArrangementSegmentEditCommandsTests 作对照；逻辑参数切点起始状态、跨切点音符、MIDI 事件、opaque、Inst. 包装、裁剪区、失败和准确 Undo 都要检查。增加“跨目标切割 → Delete → 两次 Undo → 两次 Redo”桌面命令链。批量操作有界、可取消，不能因当前页是 A 而扩大到未选段。

<a id="track-f"></a>

### TRACK-f｜整段剪贴与完整命令路由

**依赖 e。** D-TRACK08.b／c／e／g／h。此处处理 Segment 包，不是 b 的整轨包。

- **T-TRACK-02r** 在捕获、菜单能力、确认后复验和实际提交四处固定来源区域、所属轨、上方蓝线／Paste Here 及槽代次。Ctrl+V 最早段对齐蓝线，Paste Here 取右击处，不二次吸附。只收一条实际源轨的多段；多轨整包拒绝并提示去 Arrangement，不能看 Root、Usage 或同名猜来源，不能使用 [Arrangement 回退选轨](../../../src/midora-desktop/Midora.Desktop/MainWindow.SegmentConversion.cs)。
- **T-TRACK-02s** 沿用 [SegmentConversionService](../../../src/midora-core/Midora.Application/SegmentConversionService.cs) 和 C3h。覆盖同窗、跨实例、跨项目、两种 TPQN 选择、类型转换、依赖和损失确认、未绑定及重叠拒绝。Copy／Cut 的槽发布、Cut 删源、Paste 提交与历史各守原事务边界。剪切含本段时按 owner 失效关页，不把结果写给接替页。
- **T-TRACK-02t** 打通右键、工具、Edit 和快捷键的最终矩阵。当前页 A、侧栏选别轨、上方选 B+C、下方有混选，用每种入口检查能力、目标与 Undo；关闭菜单、确认取消、键盘编辑、播放锁、切 Tab、移轨、项目替换、旧任务迟到均不得跨区执行。单独确认 Ctrl+A／Ctrl+Shift+A 及 A／T 在每区仍正确。

**出口。** SegmentConversionRoutingTests、SegmentConversionPlacementAndHistoryTests、ClipboardSelectionRoutingTests 及 C3h 受影响入口做同输入对照。沿用隔离的真实双进程数据验证，和 C4e 普通入口一致，不把静默传输等同于实窗焦点验证。第三轮验收前完成 g，不先要求用户搭建第二个实例。

<a id="track-g"></a>

### TRACK-g｜视图保存、冷恢复和联合交付

**依赖 f。** D-TRACK08.i／j、D-STATE03。最后统一切换 writer，避免中间版本写出没有真实界面来源的默认值。前面步骤不写新字段，原有视图、监听及洋葱皮仍照常保存。

- **T-TRACK-02d／e** [会话 registry](../../../src/midora-desktop/Midora.Desktop/WorkspaceStateRegistry.cs) 按实际轨保存 Tracks 显隐和宽度，按 Segment 保存段条显隐、高度、水平缩放、位置和蓝线。按字段更新，过滤失效引用。临时显隐、选择、焦点、拖动、工具显隐覆盖不写入。验证转轨、Duplicate、撤销删除、共享组、多页反向激活及挂起页晚写。
- **T-TRACK-02f** 先完成版本矩阵与 ADR，再同步独立视图 schema、DTO、校验、[版本分派](../../../src/midora-core/Midora.Persistence/ProjectPresentationV3.cs)、[导航及字段白名单](../../../src/midora-core/Midora.Persistence/ProjectPresentationCodecV4.cs)、[包内声明](../../../src/midora-core/Midora.Persistence/MidoraProjectPackageV1.cs) 与 golden。读 1～5，Save／Save Copy 成功统一写 5；只打开不改盘，Project Format 仍为 4。旧 1～3 不造导航，4 必须读回原导航，缺新字段时左侧开、段条关。用旧读者验证：遇 5 时允许整份视图回退，音乐仍须可读。
- **T-TRACK-02g** [捕获／恢复](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.WorkspaceState.cs) 与 B3 冷激活：仅 Arrangement 与活动页物化，迟到恢复不能覆盖新操作。对损坏、重复引用、未知字段、越界、预算省略、取消及迁移备份复用 B2／B3 规则。分清局部恢复、整份视图回退与真正的音乐文件错误。
- **T-TRACK-02h** 复验 a～f、两类工程、生命周期和联合性能，交付版本路径、重开样本及证据。修复涉及公共选择、剪贴或存储时回跑关联门，不能只跑保存测试。

**出口。** WorkspaceStateB1WpfTests、WorkspaceNavigationRoundTripTests、WorkspaceNavigationRecoveryTests、ProjectFileSessionTests、MidoraProjectPackageV1Tests 补齐旧读新／新读旧与真实磁盘往返。同音乐仅改变视图时校验音乐字段、编译触发、canonical 和确定性 MIDI，而非要求整个 ZIP 字节相同。交付 [UAT 三](#uat-3)。

<a id="gates"></a>

## 3. 工程检查和证据（不交给用户逐项复现）

**每步都做。** 按 [EG-01～06](00-Execution-Plan.md) 先记录基线、实际提交及工作区差异，再做受影响 Release win-x64 构建、相关逻辑与离屏 WPF 验证、性能对照、复核及记录。新增控件必须测真实 BAML、资源和布局，不用模型断言代替。涉及音乐编辑时按相同输入对比 Project 结构、准确选区、Undo／Redo、Full／Incremental canonical 与来源追踪；另测取消、失捕获、过期请求与资源回收。

- **规格顺序。** 正式实施前依 [衔接清单](05a-Segment-Tracks-TRACK.md#track-spec) 与 [最新边界](05a-Segment-Tracks-TRACK.md#track-final) 核对：a／b 看 §17～18、§20.2／5～6、§24、INV-116／123／127～130；c／d 看 §18.1～2、§20.1／3～4、INV-063／083／095／097～099；e／f 看 §11.10.6、§20.4／6～7、§23、INV-109／119；g 看 §3.11、§16.7.5／33、INV-091／124。逐步列明差异并按仓库规则取得相应授权、衔接 SRS／ADR；不把新增段条特例推广到原 Arrangement。未定且影响工作流／兼容性的变更回 04，不自行新增产品规则。
- **默认静默。** 按 [测试分组](../../../eng/Testing/README.md)，WPF／音频相关测试显式传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。不得弹窗、抢焦点、改系统剪贴板或发声。菜单模型、进程内目标、离屏渲染、隔离数据槽与假监听可测。实窗、真实设备另行当次授权；未跑、跳过、失败分别记录。人工清单是用户操作，不是自动化授权。
- **正确性及性能包。** a～c 重点测区域路由、导航、布局和订阅；d～f 逐步跑 [编辑正确性 Quick](../../../eng/Testing/EditCorrectness.md) 和受影响批量入口；e／f 的大改及 g 联合回归用 Full。接入新路径的案例或独立测试，不能把旧包绿灯当作覆盖新区域。

| 验证窗口 | 对照与判定 |
|---|---|
| a 前留基线，各步同机重测，g 联合核对 | 记录基线和候选版本，固定运行环境、设备、DPI、视口、缓存、选择和项目；比较改前、改后全关、仅 Tracks、仅段条、同时展开。区分首次冷启动与重复操作。首帧、命中、最长 UI 停顿、耗时分布、分配、GC、峰值私有字节、队列及回收分列，注明轮数；样本不足不报尾百分位。 |
| a～c 轨道和段数分别扩大 | 50／200／400 轨混排、同轨万段、同名／空轨；100%／125%／150% DPI。只滚轨头不得额外解码音符或读取概览；段条只查可见段，不能为每段创建控件。区分因画布大小变化产生的已有卷帘重绘。 |
| c～g 大内容与取消 | 受授权且存在时用 9KX2 的 MIDI Out #23，对照合成的逻辑／MIDI 40 万、百万级选区。分开计入命令、选择、渲染、编译。重用 [BulkEdit](../../../eng/Testing/BulkEditPerformance.md) 与 [PostEdit](../../../eng/Testing/PostEditPerformance.md) 对比，后者单独运行。重型测试串行；比较用相同负载至少三轮。切换区域不枚举全部音符，单改不全量失效，取消无残留发布。 |
| b～g 生命周期和保存 | 底层引用、订阅和活动任务随折叠／切页／关闭回收，反复 100 轮后切项目。检查工作区 registry 的 64 MiB 计费／131,072 条与 presentation JSON 64 MiB 预算分别受控。旧 4 导航不能因版本常量变化而丢失，新 5 非默认值必须真正应用。 |

保留原脚本更严格的 Job／内存保护。额外探针出现失控增长、系统余量不足或整树接近 9 GiB 时立即停，记录中止原因；9 GiB 不是合格线。相同条件的可重复退化、旧断言失败、泄漏或正确性差异必须先调查，不提高阈值过关。没有真实样本就标明替代规模与验证缺口。

<a id="fixture"></a>

## 4. 人工验收准备：一套底稿，三份可丢弃副本

**由实施方在对应交付前生成并静默自检。三轮样本已就绪。** 给出普通版候选准确路径、提交和差异、独立测试工程副本路径、起始页及每项复位方法。不使用旧 C2 隔离宿主，不要求用户编辑正式曲子、准备千万音符或制作损坏包。测试剪贴会替换 Midora 的共享音乐槽，须提前提醒，必要时用独立测试安装目录。不同轮从干净副本起步，不依赖上一轮保存；不要让恢复过的旧设置掩盖默认值。

**统一坐标表（三轮已生成，均为全曲 Tick，区间不含右端）。** 4/4、TPQN 384；需要吸附的步骤以卷帘 `1/16` 即 96 Tick 为准，Arrangement 步长 `1/8`、默认段长 384，卷帘默认音长 49。除无段轨和空段轨外，音乐轨均用可识别的短音型或事件，段名 A／B／C 是下表的区间别名，不新增重命名功能。

| 轨道／准备 | 交付时应能直接观察 |
|---|---|
| 主轨 L（已绑定逻辑轨），起始页 A | A `[768,1536)`，左裁 96，本地有效范围 `[96,864)`，靠尾部有音，裁剪区中有可编辑音符。B `[1546,2304)`，C `[2304,3072)`，D `[3264,3648)`。另在 7680 开始放一个参照段，留长空隙做复制与粘贴。B、C 音型不同，C 有参数点。 |
| 目标轨 M（纯 MIDI） | M1 `[768,1152)`、M2 `[1344,2112)`，两段均无左裁，M1 内预放音符、CC 与 Inst.，供分割与有损转换。A 卷帘本地 288 → 全曲 960 命中 M1；本地 576 → 全曲 1248，距两段各 96，取 M1。下方卷帘及 Arrangement 不存编辑蓝线，视图 5 只增加对上方段条蓝线的记忆；要另测回退到 Arrangement 蓝线时，在设置 A 蓝线前先在 Arrangement 时间尺 Ctrl+单击 1536（M2 内）。 |
| 对照轨 | L 上一轨 P、另两条轨 X／Y 在 A 范围内各放不同音高。另备无段轨、有段无音轨、共享逻辑组、Auto 组与分散 Fixed 成员、可删除练习轨。提供所在行和练习段范围，不靠内部 ID。 |
| 分轮交付 | 第一轮备 M 侧栏临时收起步骤和两页删除练习；第二轮标出 10 Tick 缝隙与 192 Tick 空位；第三轮备独立双轨剪贴选区、另一 TPQN 的合法来源和 schema 4 带 Tab 旧副本。旧副本特指外层 Format 4、视图版本 4。 |

同一轮可以连续做。改动音乐后按清单撤销至本项起点；如不确定，关闭测试副本不保存，再从干净副本起步。Save 只用于指定的可丢弃副本，Save Copy 只用新路径。精确 Tick 由交付方准备放大位置、读数或操作图例，人工不靠像素估算。

<a id="uat-1"></a>

## 5. 第一轮｜TRACK-b 后：能否在写音时直接管理轨道（8 项）

以 L 的 A 为起点。侧栏交互与 Arrangement 做一次双向核对；不要求段条、结束手柄或新设置跨进程恢复。

- **本轮入口。** 仓库根下的 `src\midora-desktop\Midora.Desktop\bin\Release\net10.0-windows\win-x64\Midora.exe`，打开 `.tmp\uat\track-b\TRACK-b.midora`。不是旧 C2 候选，也不需要运行发布脚本。工程可丢弃；保留 `TRACK-b-clean.midora` 不改，复位时关掉测试页所在项目不保存，重开原件；已误保存则从干净副本另复制一份再打开。**02.a 会替换 Midora 各窗口共用的音乐剪贴内容。**
- **行号（不含 Conductor）。** 1 P、2 L、3 M、4 X、5 Y、6 No Segments、7 Empty Segment、8～9 Shared L1／L2、10～11 Auto 1／2、12 Fixed 1、13 Delete Practice、14 Fixed 2。练习轨的两个段在 `[768,1152)`、`[1344,1728)`。滚到底可见末行以下空白。测试重新绑定可拖 Y 到 Shared L1／L2，再取消确认。
- **蓝线。** 在 A 用 `Ctrl+左键` 单击时间尺，不拖动。已设 `1/16`，本地 Tick 288、576 分别在 Key 63、65 音符的左边。先把 M1 放大到可见不足 384 Tick，再回 A 定位，方便区别居中与恢复平移。蓝色圆眼（原蓝三角）是所属轨，红色是操作选轨，眼睛开关（原勾选框）为手选洋葱皮名单，绿点为实际启用的来源。

- [x] **UAT-TRACK-01.a 布局。** 打开 A 和 M1，分别看 Tracks 默认展开、List 默认隐藏。开 List 和 Lanes，调宽 Tracks、滚其列表、缩窗再还原；只能滚到目标区域，琴键和事件横向仍对齐。SubVoice 不多面板。
- [x] **UAT-TRACK-01.b 两种高亮。** 在 A 选几颗音，单击 M、切到 Arrangement 看选轨、回 A 再单击 M 或空白。所属标记始终是 L，操作选轨随点击变动。回音符区域打开 Properties，原音符仍可操作。
- [x] **UAT-TRACK-01.c 连续切轨。** 先放大 M1 并收起侧栏。回 A 把卷帘蓝线设在本地 288，双击左侧 M，定位到 M1 内 192。平移 M1 视野，回 A 改蓝线到 576 再双击 M，仍取 M1 但保留平移后的视野。侧栏临时露出，普通切回仍按原偏好。无段轨不跳，空段可开；播放指针不动。
- [x] **UAT-TRACK-01.d 专用入口。** 分别点乐器名、MIDI 路由、组括号和末行下空白，双击 Conductor。菜单、链接和导航各自命中，不误选成员或开启其他段。回 Arrangement 双击普通轨头不新增跳页，原有双击段体仍可用。
- [x] **UAT-TRACK-01.e 洋葱皮。** 在 A 只手选 X，Show Previous 只看 P，再点 Y 开关。现在是 X+Y，不是 P+Y。关闭总开关后再开启来源应回到手选并启用；清空后不自动补轨。L 自身不可选，Conductor 无开关。
- [x] **UAT-TRACK-02.a 整轨命令。** 保留 A 音符选择，在 M 轨头试改色或改名，复制后于侧栏空白粘贴。结果是新轨而非段或音符，Arrangement 同步；撤销。对照侧栏空白新建轨道；轨头菜单不出现两条跨页选段命令。
- [x] **UAT-TRACK-02.b 编组。** 普通 Duplicate 与 Duplicate and Share State 各做一次并还原。拖动成员移出／加入逻辑组，拖括号移整组；抽查 Auto 与分散 Fixed。预览、顺序、共享标记及撤销结果与 Arrangement 相同。
- [x] **UAT-TRACK-02.c 监听与关闭。** 分别切单轨与组 M/S，在两入口核对，组不覆盖成员。若有音频条件，另试播放过滤与编辑锁，未测听感单列。停播后打开练习轨两段，在侧栏取消删除再确认删除；仅关联页关闭，撤销恢复轨道但不重开页。

<a id="uat-2"></a>

## 6. 第二轮｜TRACK-d 后：能否边写边调整结构（6 项）

**2026-12-20 UTC · 用户确认 UAT-TRACK-03.a～f 全部通过。** 用普通版 `src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64/Midora.exe` 打开 `.tmp/uat/track-d/TRACK-d.midora`，从 L 的 A 页开始。复位用同目录 `TRACK-d-clean.midora`，不必保存改动。仅需下面 6 项；切割、剪贴包、整段变换与跨进程恢复留在第三轮。

**操作参照。** 点主工具栏的 `Segments` 展开。在上方 Ctrl+滚轮缩小，看到第 2、3、4 小节和后面的空白。4/4、TPQN 384：第 2 小节 = 1536（B 在它后面 10 Tick）；第 3 小节 = 3072（C 结束，空隙到 D 前有 192 Tick）；第 3 小节第 3 拍 = 3840。A 的下方蓝色末端手柄在本地 864，向右拉过空隙会显示 `+10 Ticks · Length 778 · Next Segment`。若上方手柄太窄可放大后从段内靠边处拖。M1 可从 A 在下方 Ctrl+单击本地 288 后双击侧栏 M 进入。

- [x] **UAT-TRACK-03.a 概览与定位。** 确认段条默认隐藏。展开、调高、独立水平缩放并移到远处；下方不跟着走。按定位只把上方拉回 A 和下方视野，不动两边蓝线、选区和播放指针。切到同轨 B 页，显隐和高度可以不同。
- [x] **UAT-TRACK-03.b 两根尺。** 上方 Ctrl+单击 C 内只改上方蓝线；普通单击尺改变播放位置，拖尺不选时间范围。双击 C 内某点进入 C 并定位，回 A 再试不重复开页；上方操作不改下方原蓝线。相同共边 Tick 2304 在全曲时间上属于 C，精确择段由工程门核对。
- [x] **UAT-TRACK-03.c 建段与工具。** 在段条按 A 验证切换的是卷帘 Snap，事件 Snap 不变。恢复 96 步长，Draw 在 3840 单击建长 384 的段，仍在 A；再从 3072 建段只到 3264。下方默认音长仍是 49。Erase 删除测试段，右击空白不建段。撤销到原状。
- [x] **UAT-TRACK-03.d 上下选区。** 下方保留几颗音，上方 Select 框选 B+C，无自动浮窗；T 或按钮手动唤出。上方 Ctrl+A 只选 L 全部段；Ctrl+Shift+A 只清上方。再选 B+C 后收起，上方选择及工具消失，下方仍有原音符且快捷键可用。
- [x] **UAT-TRACK-03.e 直接操作。** 上方多选 B+C，按 T 唤出移动工具，一起移到 3840 以后的空位，再撤销。Draw 下 Ctrl 拖多段复制到空位，只选副本、不切页。试单段左右改边、多选调边、非法重叠与 Esc。移动带内容，裁剪不搬音符；非法结果不部分提交，一次成功手势一次撤销。
- [x] **UAT-TRACK-03.f 两处右界。** 上方选 B+C，拖下方 A 尾手柄过 B，A 只增 10 到 1546，本地右界 864 → 874；B+C 不动。撤销后上方单拖 A 右界结果相同。收起上方，缩短再延长 A，尾部音仍在。M1 右界也可在上方收起时调。

<a id="strip-polish"></a>

### 第二轮追加复核｜Segments 交互与外观

**2026-12-20 UTC · 用户确认 UAT-TRACK-03.g～i 全部通过。** 03.h 的绿框随后按新要求取消，见[视野调整](#strip-viewport)。建议用 `.tmp/uat/track-d/TRACK-d-clean.midora` 且不保存，以便核对初始段数。见[改动与验证](05f-TRACK-d-Implementation.md#strip-polish)。

- [x] **03.g 滚动条。** 在 L 的 A 页展开后拖动上方滚动条、点空处、滚轮平移。竖线反映 L 的 5 个段起点，不是音符或其他轨道的密度。下方视野及播放位置不变。调高、收起重开，再到 M1 看 2 个段起点。
- [x] **03.h 单击与悬停。** Select 分别点段体、空隙：只动上方蓝线，不选中段；仍能拖框选 B+C。Draw 移入空隙后移到滚动条、段体再移出，预览不残留。当前段绿框、无白顶线，悬停无短竖线，边缘可调。
- [x] **03.i 双击定位。** 从 A 双击 B 的段体，B 页自动展开并定位。将 B 的上层放大、移远、收起，回 A 用另一种工具（Draw／Select）再双击 B，复用 B 页并在原缩放下重新定位。M1 → M2 同样检查。

<a id="strip-viewport"></a>

### 第二轮补充复核 · 03.j～k

**2026-12-20 UTC · 用户确认 UAT-TRACK-03.j～k 全部通过。** [实现与自动验证](05f-TRACK-d-Implementation.md#strip-viewport)。新建项目或用没有保存 Arrangement 视角的项目复核；已保存、手动调整过的缩放不应被强制重设。

- [x] **UAT-TRACK-03.j 默认视野。** 4/4 新项目的 Arrangement 和首次展开的 Segments 都至少能看到 8 小节（32 拍）。手动放大后，点 Locate、收起重开，不应重置上方缩放。下方卷帘保留自己的缩放。
- [x] **UAT-TRACK-03.k 蓝框。** 在逻辑和 MIDI 段分别展开 Segments，无独立绿色外框。下方水平和垂直平移、缩放，开关 Lanes 或调高时，蓝框跟随可见时间和琴键范围。找一个短段，让下方同时看到整段和所有琴键，蓝框应贴到四边。只看到段外裁剪内容时，仍在对应边界提示方向，不框邻段。

<a id="uat-3"></a>

## 7. 第三轮｜TRACK-g 后：切完选谁，批量改谁，重开还在不在（7 项）

**2026-12-21 UTC · 用户确认 UAT-TRACK-04.a～e、02.d、04.f 共 7 项全部通过。** 以下保留当轮候选与复现步骤。

从第三轮副本开始。前五项后复位，最后两项单独用可保存副本。未要求手工制造损坏文件或性能压力。

**第三轮候选（2026-12-20 UTC）。** 从仓库根运行普通 Release `src\midora-desktop\Midora.Desktop\bin\Release\net10.0-windows\win-x64\Midora.exe`，不用 C2Candidate 或 dist。**复制会替换同安装的 Midora 音乐剪贴槽**，请先用完需要保留的内容。本轮不读写系统剪贴板。

| 检查 | 本机路径（均相对仓库根，`.tmp` 不追踪） | 起点和复位 |
|---|---|---|
| 04.a～e、02.d | `.tmp\uat\track-g-20261220\TRACK-g.midora` | 活动页 A（L 轨第一段），首次请手动展开 Segments；检查 02.d 前用 `TRACK-g-clean.midora` 另复制一份，别把修改写回干净底稿。 |
| 04.e 跨 TPQN | 同目录 `TRACK-g-source-768.midora` | 另一窗口，在 Arrangement 复制 Source 768 的唯一 MIDI 段。为单独对照时基，粘到 M1 页上方 3840；默认保拍长度 384，保原 Tick 长度 768，每次粘贴后撤销。 |
| 04.f | `.tmp\uat\track-four-20261220\TRACK-4-Views.midora` | 真实旧视图 4：Arrangement、A、B、M1，活动 A。L 看 M 的洋葱皮，M1 有 List 无 Lanes，Delete Practice 已静音。请使用新路径另存副本。原件另有 `-clean`。 |
| 可选：直接看已保存布局 | `.tmp\uat\track-five-20261220\TRACK-5-Views.midora` | 同一音乐、视图 5：A、B 的侧栏宽 342，A 上栏高 147、起点 405、跨度 4032、蓝线 2688，B 收起；M 侧栏关闭，宽 280。 |

**读数。** 先在 A 上方保持 Snap 开启，1/16 = 96 Tick。第 2 小节的第 2、3、4 拍分别为 1920（B 内）、2304（共边）、2688（C 内），第 3 小节第 3 拍是 3840（空白）。在上方尺 Ctrl+单击设置蓝线；上方 Select 直接单击会清掉上方段选区，可先设线再框选。右击后菜单的 `Split at Edit Cursor` 会显示实际目标区间及精确 Tick，可先核对再点。04.d 贴 B+C 后的起点分别为 3840、4598，C 紧接 B，A 与 B 之间的 10 Tick 空隙不带入。

- [x] **UAT-TRACK-04.a 两种切割。** A 页上方将蓝线设在 2688，右击 B 内 1920。先“在此分割”，只选 B 右段；撤销。再右击 B 选“在蓝线处切割”，菜单应标出 C 的范围及 2688，只选 C 右段。撤销，再从空白处右击试蓝线切割，成功后撤销；蓝线恰在 2304 或空隙时不可切。
- [x] **UAT-TRACK-04.b 连续命令。** 在 A 页把上方蓝线重新设在 2688，选 B+C，右击 B 后按蓝线切 C，不另选直接 Delete，只删 C 右段。撤销删除应重新选中 C 右段；再撤销切割应选 B+C。重做两次，依次得到只选右段、只删右段，A 页始终不跳。复位后在 M1 页上方切 M1 自身，原页仍是左段，右段未自动打开。
- [x] **UAT-TRACK-04.c 批量变换。** A 选几颗音，上方 B+C 打开属性、移调或 Batch Edit 并撤销。只改所选段的适用内容，A 音符选择可继续编辑。再将 A 纳入选段做一次变换，下方立即反映，撤销后没有幽灵选择。两种水平翻转、垂直翻转、Scale 等全组合由工程侧对照。
- [x] **UAT-TRACK-04.d 单轨粘贴。** 侧栏先选 M，回上方复制 B+C，蓝线设在 3840，Ctrl+V 只贴到 L、最早副本从 3840 起；撤销，右击另一空位 Paste Here 对齐该处。仅选副本，不开页。再从 Arrangement 一起复制不同轨的段（可用 Auto 1、Auto 2 各自唯一的段，两者同 Root 且不重叠）；上方整包拒绝并提示去 Arrangement。
- [x] **UAT-TRACK-04.e 转换与取消。** 从 M 复制带 CC 和 Inst. 的第一段 M1，粘到 L 上方的 3840 空位，确认提示列出损失。先取消，确认没有新段、原选择仍可用；再确认，只按原规则转换可用内容，一次撤销。改用另一 TPQN 来源时核对时间选择入口。若无法使用第二实例，记录未测的跨窗体验，不能当作同窗已覆盖。
- [x] **UAT-TRACK-02.d 共享与局部保存。** 用干净副本，调 A 的侧栏宽度，确认同轨 B 共享，M 独立。A 展开段条、调高、平移、缩放并设蓝线 2688；B 保持收起。只改视图无音乐星号。让 B 为活动页，显式 Save，关项目重开，先看 B 再看 A。核对宽度、A 的四项视野设置与蓝线、B 仍收起；不恢复选区或浮动工具。
- [x] **UAT-TRACK-04.f 旧视图与副本。** 打开附带旧视图 4 的多页工程，确认原 Tabs、活动页、List／Lanes 及洋葱皮，新增 Tracks 默认开、段条关。改 A 段条状态后 Save Copy 到新路径；关闭后分别打开副本和原件，只有副本获得新偏好，音乐一致。旧软件可能丢整份视图的读回试验由工程侧负责。

<a id="handoff"></a>

## 8. 状态与交接

| 工程阶段 | 预定证据记录 | 人工批次 | 当前状态 |
|---|---|---|---|
| a、b | 基线、侧栏候选、命令对照与导航 | 01.a～e + 02.a～c | [a 已实施](05c-TRACK-a-Implementation.md)，[b 已实施](05d-TRACK-b-Implementation.md)／2026-12-20 用户确认 8 项通过 |
| c、d | 视图区隔、手势、冷绘制与撤销 | 03.a～k | [c 已实施](05e-TRACK-c-Implementation.md)，[d 已实施](05f-TRACK-d-Implementation.md)／03.a～i 已通过，[03.j～k](#strip-viewport) 已通过 |
| e、f、g | 分割、变换、跨实例、版本往返与综合回归 | 04.a～e + 02.d + 04.f | [e 记录](05g-TRACK-e-Implementation.md)、[f 记录](05h-TRACK-f-Implementation.md)、[g 记录](05i-TRACK-g-Implementation.md)／2026-12-21 用户确认 7 项通过 |

实施时在本节按阶段追加：`TRACK-x｜日期与基线／候选 → T-ID 与实际改动 → 命令与证据路径 → 通过、失败、未测和风险 → 下一步`。每轮只交付对应清单和可复现副本。按编号保留用户原反馈，返修列出失败项及需要联测的关联项，不要求无差别重验三轮。适用项通过且未测缺口得到明确处置后，再记录 R30 完成。提交、推送或本地发布另按当次指令处理。

**TRACK-a｜2026-12-19。** 基线 `aed395c` → 当前工作区。T-TRACK-01a～d、01h、02a～b：两类 Segment 左栏与共用轨头、操作选轨、按时间切段与手选洋葱皮。已接会话偏好，不写新视图字段。[设计、回归结果、性能与未测范围](05c-TRACK-a-Implementation.md)。

**TRACK-b｜2026-12-19 UTC。** 基线 `aed395c` + 工作区 a → 本轮工作区。T-TRACK-01e～g、02c：轨头命令、整轨事务、重排和分组、监听、失效页清理及未变大选区复用。[工程记录与可复现步骤](05d-TRACK-b-Implementation.md)。

**第一轮｜2026-12-20 UTC。** 用户确认 UAT-TRACK-01.a～e、02.a～c 全部验收通过，之后确认[两轮细节复验](05d-TRACK-b-Implementation.md#track-sidebar-polish)通过：轨头样式、侧栏缩放与命令、分隔条、焦点角标、M/S 指针及 Arrangement 底部概览布局。对应提交 `d30d1ae`。

**TRACK-c｜2026-12-20 UTC。** [实现范围与工程验证](05e-TRACK-c-Implementation.md)。本步仅 T-TRACK-02i／j／k，新增段条与独立命令目标，不开整段编辑。下一步 [TRACK-d](#track-d)，完成后按 [UAT-TRACK-03.a～f](#uat-2) 联验。

**TRACK-d｜2026-12-20 UTC。** 在 c 的工作区继续 T-TRACK-02l～n。同轨建段、擦除、选择与拖动、Ctrl 拖复制、左右调边和下方本段结束手柄已接通。见 [实现、验证、离屏测量和复测命令](05f-TRACK-d-Implementation.md)。[第二轮 03.a～f](#uat-2) 及 [03.g～i](#strip-polish) 用户确认全部通过；[03.j～k](#strip-viewport) 已通过；另行完成[分页缓存并发修复](05f-TRACK-d-Implementation.md#shared-store-fix)，当时暂停 TRACK-e。

**TRACK-e｜2026-12-20 UTC。** 基线 `2722ba0` → 本轮增量 T-TRACK-02o～q。[定位切割、变换、分页修复与三轮复测](05g-TRACK-e-Implementation.md)。人工合并在 g 后。

**TRACK-f｜2026-12-20 UTC。** T-TRACK-02r～t。[区域路由、单源轨剪贴、双窗口与资源复核](05h-TRACK-f-Implementation.md)。与 e、g 合并验收。

**TRACK-g｜2026-12-20 UTC。** T-TRACK-02d～h。[视图 5、冷页、共享状态、兼容读回与联合验证](05i-TRACK-g-Implementation.md)。[第三轮](#uat-3) 7 项于 2026-12-21 全部验收通过，R30 原定三轮人工验收完成。

<a id="strip-coordinates"></a>

**追加需求｜2026-12-21 UTC · 段条坐标。** 依据 §18.2.11、INV-131，Logical／MIDI Segment 页上方 Segments 内容区按该段条视口及主网格显示全曲 `(Tick)`，复用下方钢琴卷帘工具栏的坐标位置。回到卷帘仍显示本段 `(Tick, Key)`；离开内容区、收起段条或坐标不可表示时不保留段条读数。只读悬停，不移动蓝线、不切焦点、不写视图或工程，不计入上述七项。

**追加项验证。** Release 静默测试：`TimelineRenderingTests` 317 项、桌面端 `SegmentStrip` 与 `ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry` 50 项，均通过。含平移后全曲 Tick、吸附、移出、两类 Segment 的离屏模板共用同一坐标栏及收起清空。自动测试未操作实窗。

**2026-12-21 UTC · 用户确认段条坐标验收通过。** R30／TRACK 七阶段已实施，三轮人工验收及追加复验完成。各阶段工程验证的范围与未测项仍以原记录为准。
