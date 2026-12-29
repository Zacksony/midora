# 阶段 D｜R04／OPEN：拖入文件与 Windows 打开方式

更新：2026-12-19 · P3 · [执行总表](00-Execution-Plan.md#open-handoff) → [父任务 T-OPEN-01／02](06-Multi-Instance-and-Clipboard.md#open-parent) · [D-OPEN01 原答](../04-Decisions-and-Preparation.md#open-original) · [**04 §20：5 题已答及补充确认**](../04-Decisions-and-Preparation.md#open-questions)

**状态：** [OPEN-a 已实施](#open-a-report)；[OPEN-b 已实施](#open-b-report)，[UAT-OPEN-01.a～e](#uat-open) 五项全部通过，R04／OPEN 完成。C4e 普通入口是起点，不再做候选开关；[VM-07](06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm) 保留补测，不阻塞本批。R04 不依赖 TRACK、WINDOW、MENU 或 HOTKEY。

| 建议实施顺序 | 产物 | 开始前确认 | 验收 |
|---|---|---|---|
| [OPEN-a](#open-a) | 统一请求与切换流程；菜单、Recent、启动参数；补齐从系统启动导入 MIDI | D-OPEN02.a、b、e | 工程验证，无独立人工轮 |
| [OPEN-b](#open-b) | 主窗口外部拖放与反馈；内部拖动隔离；全入口回归 | OPEN-a 通过，D-OPEN02.c、d | [UAT-OPEN-01.a～e](#uat-open) 一轮 |

统一的是请求分流、切换保护和结果处理。**打开项目包** 与 **将 MIDI 导入为未保存的新项目** 仍是两条事务，不能让任一读取器代替另一条。以下提到 D-OPEN02 的条件均按最终答复执行，推荐不是批准。

### 设计记录 OPEN-a（2026-12-19，实施前）

- **输入与分流：** 02.a 以用户最后的四后缀修正为准。启动冻结 argv 和调用目录，先数参数、按末尾后缀分流，外部不嗅探内容。手选命令和 Recent 已指定读取器，不改变“所有文件”的含义。仅项目走建窗前定位；MIDI 直接交本次新窗导入。
- **切换与输出：** 02.b/e 选 A。每窗从选择器开始到提交后报告只持有一个请求，任务与端口复审可分段，拒绝迟到重入。候选、定位、取消、失败、提交分开；选择器取消不触发普通停播和保存。建窗后无项目的普通失败保留欢迎页，仅为他窗定位而启动的不留空壳。
- **所有权：** 运行时路由不进工程、Undo、剪贴板或音频。流式导入已打开的源文件提供会话级保存保护依据，仅用于拒绝 Save／Save Copy 覆盖导入源，非项目占位，不长期持有句柄，不新增源内容散列。沿用正式写权和发布时复核。提交后预热故障单列。
- **非目标：** 不改项目格式、SMF 解析或音频时序。02.c A 和 02.d C 只记录规格，不在本步做拖放。

## 1. 用户操作和结果

| 入口 | 打开未占用的项目 | 打开 MIDI | 窗口归属 |
|---|---|---|---|
| 无参启动／New Window | 不带文件 | 不带文件 | 各开一个独立空窗，不重放上次参数 |
| 手选 `Midora.exe` 打开／命令行传文件 | 本次启动的进程打开 | 本次启动的进程导入 | 不转发给任意旧窗，也不由新进程再拉一个进程 |
| 主窗口拖入 | 在落点所在窗口打开 | 在该窗口导入为新项目 | 即使已有别的空窗口也不改投；绝不向当前轨道追加 |
| File、欢迎页、工具栏、Ctrl+O、Recent 的既有入口 | 走对应项目命令，Recent 不重新选文件 | 仅已有独立的 Open MIDI 命令 | 当前窗口；不合并菜单，不给其他入口补造快捷键 |

### 1.1 三个容易混淆的例子

1. **A 正在改 P，B 正在改 Q。** 把 P 拖进 B：只尝试定位 A，不询问 B 是否丢弃 Q，不重读 P、不替 A 保存；拖回 A 也不重载。A 忙、定位无权或超时就告知结果，不接管、不排队。若 Windows 没允许前置，明确引导任务栏切换，不声称定位成功。
2. **A 从 X.mid 导入后从未保存。** 从系统再次打开 X.mid：新进程得到独立未保存项目，A 不受影响。拖进 A 则按切换未保存项目处理。源 MIDI 不是已占用的可写项目；不按工程名、同名 `.midora` 或导入历史去重。两个实例日后若要保存到同一项目文件，仍由 C1 写保护裁决。
3. **一次给两个路径。** 一组启动参数或一个 FileDrop 列表内，两个有效、同一项重复、好坏混合均整次拒绝，不能先过滤再数。若系统拆成多次独立单文件启动，应用没有共同批次证据，逐次按规则处理；不按时间猜一次多选、不新增全局拦截器。实测记录应用实际收到的请求形态。

### 1.2 需求边界

- **输入：** 外部只认一个文件系统路径，扩展名忽略大小写，`.midora`／`.zip`／`.mid`／`.midi`。后缀只负责选读取器，不保证文件有效。目录、空参数、未知扩展、附加开关、文本路径、URL、无真实路径的虚拟附件均不转换。手选与 Recent 的例外见 02.a。
- **正式输出：** 每次最多提交一个活动会话，或仅定位、取消、拒绝、失败。成功导入沿用 SMF 0/1、MIDI 1.0、TPQN、Port 复审、兼容归一化与已有诊断；不新增格式、临时解包入口、自动导出、自动播放或新的 Undo 步骤。
- **归属：** 请求、拖放反馈、占用检查、命令进行中标记均为运行时状态。成功打开项目记录项目及打开目录，成功导入仅更新打开目录；不把 MIDI 加入 Recent Projects 或设为保存路径。定位／失败不记作成功打开。独立成功的保存仍按其自身规则记录。
- **不做：** 不注册文件关联、改默认程序或写系统配置，不增加 shell 扩展、批量打开、跨窗拖内部对象、启动转发队列。不给音色库设置增加功能；不改音乐语义、项目或视图格式、跨实例协议、编译、音频后端与音乐剪贴板。打开期间的后台维护沿用现行规则。

## 2. 普通入口源码复核

基线 `0a0ebb4`，静态阅读，非运行结论。[原调查 §5](../03-Multi-Instance-and-Workspace-State.md#r04-open) 早于 [C4e](../../coordination/Midora-C4e-Desktop-Rollout-2026-12-18.md)；下表区分已有能力和缺口。

| 位置 | 已有行为 | 实施切入点 |
|---|---|---|
| [App.xaml.cs](../../../src/midora-desktop/Midora.Desktop/App.xaml.cs) 的 OnStartup、[DesktopWindowLaunch](../../../src/midora-desktop/Midora.Desktop/DesktopWindowLaunch.cs) | ProgramRoot 探测后冻结工作目录和参数，建窗前只接受无参或一个 `.midora` 并预查占用。New Window 不回放 argv | 将可空项目路径改为可区分类型的请求。不能只增加两个后缀，否则 MIDI 也会进项目写权探测和包读取器 |
| [MainWindow.xaml.cs](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 的 HandleInitialProjectAsync、OpenProjectFileAsync；[Recent](../../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs) | 识别本窗、预查他窗、切换保护、共享设置刷新、打开及预热。返回的 bool 只表示“另一进程已处理”，并不表示“打开成功” | 显式区分结果，避免定位后遗留启动空窗，或迟到结果误关原窗口。保留菜单、欢迎页、Ctrl+O、Recent 各自入口 |
| 同文件 OnOpenProjectClick、OnOpenMidiAsNewProjectClick | 项目筛选器含 ZIP；MIDI 已含 `*.mid;*.midi` 两种后缀。前者先选文件，后者先停播并询问保存。MIDI 导入循环直接引用 dialog.FileName | 从选文件中抽出按路径导入；所有来源复用相同复审、进度、状态详情、预热和焦点处理，不另写简化导入 |
| [ProjectWindowActivation](../../../src/midora-desktop/Midora.Desktop/ProjectWindowActivation.cs) → [ProjectOpenCoordinator](../../../src/midora-core/Midora.Application/ProjectOpenCoordinator.cs) | CheckAvailabilityAsync 检查后释放，OpenAsync 再正式占位。激活结果核实前台窗口，不用 API 返回值冒充成功 | 保留两阶段检查、别名与跨安装保护；启动预检不能当预约或传成跳过最终占位的标志 |
| [DesktopSessionController](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) → [MidiProjectStreamingImportService](../../../src/midora-core/Midora.Application/MidiProjectStreamingImportService.cs) | 项目走 OpenProjectAsync；MIDI 已走后台 ImportFile 和 AdoptMidiImportAsNewProjectAsync，二者已有 ActivateAsync 所有权交接 | 不走字节数组测试入口，不复制全文件，不把交接后清理或预热报错当作未打开 |
| [MainWindow.xaml](../../../src/midora-desktop/Midora.Desktop/MainWindow.xaml)、[LaneTabHeader.Drag.cs](../../../src/midora-desktop/Midora.Desktop/LaneTabHeader.Drag.cs) | 乐器栏、时间线、树、主 Tab 与 Lane Tab 已有内部拖放；静态检索没有发现主窗 FileDrop 处理 | 主窗统一识别文件，在子控件消费前仲裁。不得通过改内部 Drop 的对象类型、Effects 或手势来实现 |

<a id="open-spec"></a>

## 3. 实施时的规格衔接

**D-OPEN02 已答并已同步目标规格。** 以下保留两步实施的规格差异记录。

| 依据 | 需要写清或保持的界线 |
|---|---|
| §3.3、§16.17.2、§19.2.2、INV-019/125/126 | 项目唯一写者的对象是实际项目，非 MIDI 来源。§3.3 已写单个项目启动，补 MIDI 路由和仅启动窗口的结束条件（02.e）。按实例判断忙碌，不加全局锁 |
| §16.1.1、§19.3.1、§19.11.1、§20.5.7 | 外部按最终四后缀裁决；独立选择器补明 `.midi`。手选与 Recent 沿用各自读取器，保留内容校验 |
| §19.2.2、§19.10.8～10、§20.5.1～5、§20.5.8 | §19.10.9 的打开先停播与 §20.5.8 的播放中只允许查看类拖动需区分内外。按 02.b～d 写清选文件、有效放手、允许落点与停播边界，保持 Stopping 和模态保护 |
| §16.17～18、§16.22、§17.5、§19.3、§19.10、§19.11、§23.11、§23.16、INV-054/078/079/093/094 | 复用迁移副本保护、可隔离损坏、B3 视图恢复、两遍流式导入、复审、诊断、单前台任务与提交后预热。§19.3.2 有 Cancel Open 示意，但现有项目打开 UI 的 RunOperationAsync 传 `canCancel: false`；区分候选层取消与 UI 开关，不借 OPEN 偷改项目取消能力，也不删减 MIDI 取消 |

<a id="open-a"></a>

## 4. OPEN-a｜统一命令与带文件启动

以下为 OPEN-a 实施边界，子项挂回原父编号。静默结果与未覆盖项分别记录于 [§8](#open-a-report)。

| 子项 | 工作 | 完成判据 |
|---|---|---|
| T-OPEN-01a｜请求建模 | 固定来源（项目选择器、Recent、MIDI 选择器、启动、拖入）、原参数数量、目标窗口、工作目录、已解析路径及文件种类。区分无参启动、取消和无效输入 | 不重拆 Windows 已分好的 argv，不拼命令；相对路径以请求时 WorkingDirectory 解析，不改进程当前目录。空格、中文、日文、大小写、相对路径按同一规则处理 |
| T-OPEN-01b｜集中切换保护 | 统一菜单、欢迎页、工具栏、快捷键和 Recent 的打开调用。按 02.b 确定保护在选文件之前或之后；用一次请求贯穿选择器、检查、询问、保存、复审及提交 | 仅本次请求持有操作资格。其他请求立即拒绝。不能只依赖每段 RunOperationAsync 的短暂忙标记，也不能让本次保存或复审被自己的标记挡住。异常和取消都释放资格 |
| T-OPEN-01c｜按文件类型执行 | 抽取不依赖文件选择器的 MIDI 路径流程，项目路径继续沿用正式项目打开；两者共享结果分类，不共享文件语义 | 遇到 Port 复审按原路径及用户映射重试，切换保护只走一次。无重复保存、重复记录、重复报告、重复预热。失败不交叉重试另一读取器 |
| T-OPEN-02a｜普通启动 | App 启动识别类型，只有项目做建窗前定位，MIDI 跳过项目探测；新窗复用同一打开命令。无参和 New Window 保持原样 | 未占用时只创建本次启动窗口。已定位或系统拒绝前置按 C4 处理。参数错误、打开失败、用户取消和已接管后的警告不能都落入“启动失败” |
| T-OPEN-02b｜并发与结束 | 复核本窗身份、跨根文件占位、预查与正式打开之间的竞争，以及是否确实为本次启动创建的空窗口 | 后到请求不关旧窗、不卸掉别的请求刚提交的会话。定位类启动只清理自己的空壳；普通失败按 02.e。关闭经过现有 ShutdownCleanup，不遗留候选、占位或 Worker |

### 4.1 状态与失败检查

1. **收到而未接纳。** 先判参数和窗口是否可用；目录、消失文件、无权限等在实际提交请求时检查，文件内容仍由正式读取器校验。不在 UI 线程同步冷读文件。系统不传递的请求不声称已处理。启动错误提供可操作的格式／数量／路径提示，不暴露内部 ID。

2. **定位不是替换。** 对项目先判断当前会话是否已拥有，再查询他窗。不可达、忙、无法证明文件身份时拒绝；预查发现同一项目时不触发未保存确认。若预查后才被他窗抢先打开，按最终占位结果处理，不销毁原项目；已完成的停播／保存不会被回滚。
3. **需要替换。** 允许进入切换的请求先 Stop 并完成清理；未保存或 Modified 走保存／不保存／取消，含损坏占位禁止保存、首次保存取消、外改和迁移保护。保存失败或用户取消不得继续。选择“不保存”也不能立刻销毁旧项目。刷新共享设置失败不得进入提交。
4. **构造候选。** 原会话保留且不可编辑。项目沿用包校验、可能的隔离诊断、迁移和视图修复；MIDI 按字节扫描、按事件导入、验证，保留可取消区间。端口冲突不能静默重映射；关闭 Review 等于取消。禁止为了探测而额外扫描一遍。异步返回前复核窗口生命周期与请求归属，关窗后不能迟到弹窗、切项目或抢回焦点。
5. **交接前失败。** 释放未交接的候选、页包及文件占位，保留原项目、原路径、有效写权、选择和历史；按实际已经执行的独立保存更新 Modified。已停播则不自动续播。空窗失败看 02.e，不产生伪造的 Recent 项。
6. **交接后。** 所有权只转移一次。项目按现有 presentation 恢复，MIDI 以源 TPQN、文件名 stem、无保存路径、单一初始状态进入 Arrangement；关闭时提示另存。结束取消区间，原任务内完成已有 Worker 接管或预热尝试。预热失败仍保留新项目，独立给出可重试的音频错误，不重开文件。MIDI 兼容报告保留首次全文及状态栏 View 入口，按既有状态消息替换规则处理；不以音频报错吞掉首次报告。成功或取消后恢复当前有效命令区域。

<a id="open-b"></a>

## 5. OPEN-b｜主窗口文件拖入

### OPEN-b 实施前追踪（2026-12-19）

- **依据及输入：** D-OPEN01、02.a～e，SRS §3.3、§19.2.2/10/11、§20.5.7～8、§23.11、INV-019/054/078/125/130。主窗口预览事件仅识别未经格式转换的 FileDrop，沿用 OPEN-a 四后缀；同包即使附带文本也由文件入口独占。纯文本、内部对象、独立弹窗不纳入。
- **运行时与交接：** 悬停只缓存本次候选及反馈，不查盘、不改变焦点或播放。松手复判真实列表、Copy 能力、区域和忙闲；仅冻结单一路径并同步占用本窗请求，退出 OLE 回调后复核会话及生命周期，再走 OPEN-a。重入或失效拒绝，不构造等待空闲的队列。窗口切换前先处理正在编辑的字段，不能先让任务锁禁用其失焦提交。
- **结果与诊断：** 本窗打开项目、作为新项目导入或仅定位；落点与状态拒绝通过非交互提示，放手后的 I/O、占用、复审、提交与预热按原命令报告。失败／取消不提前释放原会话。无改写来源、无新增持久化、无内部拖动、编译、音频或文件关联改动。联测及样例见 §6～8。

| 子项 | 工作与约束 |
|---|---|
| T-OPEN-01d｜识别与隔离 | 在主窗统一仲裁 Enter／Over／Leave／Drop，只识别真实文件列表，区分内部专有格式、文本和外部文件。没有文件格式的内部操作原样通过，不设置 Handled 或 Effects。子控件已有 Drop 的位置也必须测试；不能给每个音符或轨道装处理器 |
| T-OPEN-01e｜可见反馈 | 按 02.c/d 判定状态与区域。有效时说明是“打开项目”或“作为新项目导入”，有项目时说明将替换本窗；未查占用前不承诺一定替换。多文件、错误类型、禁用落点、当前忙等在能收到拖动事件时即时提示原因。沿用主题，反馈不抢焦点、不参与命中、不逐帧弹窗 |
| T-OPEN-01f｜放手转交 | 只在明确放手时冻结路径，复判数量、区域与忙闲。允许时只向来源声明非破坏性效果（Copy），源只允许移动或链接时拒绝；不移动、删除或改写 Explorer 源文件。先同步标记这次已接收并阻断重复路由，再退出拖放回调进入 OPEN-a。不得跨 await 保留 OLE 数据对象 |
| T-OPEN-02c｜重入与回收 | 同一手势只转交一次；由可用变忙立即放弃，绝不等空闲补开。离开、取消、Drop、子控件切换、禁用、失活、关闭与异常均清理反馈。验证跨窗口 A→B 移动不让 A 误触发，落点之后不向别的活动窗口重新派发 |
| T-OPEN-02d｜联合验证 | 普通版同一构建完成工程检查、样例和 UAT；失败按入口及请求阶段定位，复测同一分支和相邻入口。不重开 C4 全套验收 |

**输入区补充（[02.d 追加选项 C](../04-Decisions-and-Preparation.md#d-open02-d)，已确认）：** 主窗口在预览拖放阶段优先分辨真实文件列表和纯文本，前者即使落在文本框内也按同一文件入口处理。OPEN-E07／08 增测快速从空白移入编辑框放手、文件同时提供文本格式、拖动已选文字或代码、拒绝后无路径插入、悬停不触发失焦提交。项目设置和重命名有失焦提交逻辑；验证已编辑但未失焦时不会漏掉保存询问。现有表达式编辑器在模态窗口中，单测其不会穿透、丢弃草稿或迟到打开，不把它当主窗口落点验收。

**实现边界：** DragOver 只读缓存的类型、数量、落点与即时忙闲，不调用 File.Exists、目录枚举、写权检查、读包、MIDI 解析、停播或弹窗。不能靠扩展名识别伪装成 `folder.mid` 的目录，放手后必须再验。若禁放意味着系统不会触发 Drop，不能只在 Drop 中解释原因；若系统或模态窗口根本不投递，记录为平台边界，不绕过锁定，也不监听全局鼠标。

<a id="open-gates"></a>

## 6. 工程验证清单（要求，非通过声明）

先固定样例输入及预期，再以普通入口和既有菜单对照。每一步构建并运行对应静默集，OPEN-b 重跑 OPEN-a。候选数据、离屏 UI、真实系统投递分开出证据；不能仅用参数解析单测代替用户实际打开文件。

| 编号 | 阶段 | 必测场景 → 判定 |
|---|---|---|
| OPEN-E01 | a | 无参、单文件、空串、混合／重复多参数、未知开关、大小写、双后缀、带空格和中日文、变更当前目录后的相对路径、路径无效／目录／文件消失／无权限。断言来源、种类、完整路径、错误类别及执行次数；输入无效时执行次数为零 |
| OPEN-E02 | a | 项目选择器、MIDI 选择器、快捷键、Recent 与启动分别验证；按 02.a/b 验 ZIP 与改名文件、选择器取消和停播时机；伪装后缀不回退到另一读取器。New Window 没有上次参数 |
| OPEN-E03 | a | 同窗重复、本窗 Modified、他窗打开、路径别名、跨根、最终占位竞争、定位超时／忙／系统拒绝前台。核对定位次数、写者最多一个、预查不持锁、旧窗不被关闭、提示与实际定位结果一致 |
| OPEN-E04 | a | 无项目、干净、未保存、已改、损坏占位、外改、迁移。覆盖保存／丢弃／取消、另存取消、保存出错、停止清理失败、设置刷新失败、包损坏和提交前取消。逐项比对活动文档、可写资格、Modified、历史、选择、目标磁盘字节及候选释放 |
| OPEN-E05 | a | 同一份 SMF 0/1 用两种扩展名、菜单及启动导入。校验 TPQN、名称、通道与事件、无保存路径、Arrangement 和关闭确认；同一源反复导入独立。Format 2、SMPTE、截断、无效事件明确失败；Port 复审确认／取消、两遍进度、兼容报告首次与 View 全文一致 |
| OPEN-E06 | a | 分别注入交接前错误与交接后 Worker 预热失败。验证无启用音色库也能打开，有配置才接管或预热；失败保留新项目、可重试。检查 Recent 和目录、焦点、候选页包与关闭清理，按 02.e 核对新空窗去留 |
| OPEN-E07 | b | 外部文件经过不同子控件、无效→有效→无效、同一拖动跨窗、列表混合、目录伪装、Only-Move、数据提取异常、Escape、离开和失活。可见反馈与落点一致；被拒绝不泄漏到子控件，放手只触发一次 |
| OPEN-E08 | b | 内部主 Tab、Lane Tab、轨道头、事件乐器到时间线、文本、Ctrl 拖动与音乐剪贴板回归。操纵窗口锁定及请求重入，模拟快连投、复审期间投递、关闭时回调；拒绝的请求永不补开 |
| OPEN-E09 | b | 同一数据分别从菜单、启动、拖入进入；对照提交结果、错误与进度、播放／预览／停止中、快捷键及资源释放。离屏断言与真实 Explorer、Open With、焦点／前台结果分开，不把单个成功例当完整覆盖 |

### 6.1 可复用入口与证据

- 桌面：[DesktopWindowLaunchTests](../../../src/midora-desktop/Midora.Desktop.Tests/DesktopWindowLaunchTests.cs) 的 `IndependentStartupIsEmptyOrExactlyOneSupportedFile` 与末后缀用例覆盖启动参数；[请求保护](../../../src/midora-desktop/Midora.Desktop.Tests/FileOpenWorkflowTests.cs) 和 [真实文件及会话](../../../src/midora-desktop/Midora.Desktop.Tests/FileOpenTests.cs) 覆盖重入、取消、路径分流、提交及资源释放。联跑 [启动占位竞争](../../../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateSampleTests.cs)、[ProjectFileSessionTests](../../../src/midora-desktop/Midora.Desktop.Tests/ProjectFileSessionTests.cs)、[会话与报告测试](../../../src/midora-desktop/Midora.Desktop.Tests/DesktopSessionControllerTests.cs)。
- 应用层：复用 [ProjectOpenCoordinatorTests](../../../src/midora-core/Midora.Application.Tests/ProjectOpenCoordinatorTests.cs)、[文件协调](../../../src/midora-core/Midora.Application.Tests/ProjectFileCoordinationTests.cs)、[MIDI 导入](../../../src/midora-core/Midora.Application.Tests/MidiProjectImportServiceTests.cs) 与 [流式导入](../../../src/midora-core/Midora.Application.Tests/StreamingMidiProjectImportTests.cs)。补齐真实路径的两种 MIDI 后缀、失败注入与跨入口一致性，不只走内存字节测试。
- 执行依据：[静默与交互分组](../../../eng/Testing/README.md)。以下是后续静默复验入口，不是本次运行记录。默认不显示任何窗口或菜单，不抢焦点，不改系统剪贴板，不发声。真实投递、窗口激活、WindowProbe 仅在当次明确允许时执行；实时音频另行授权。否则分别列未测，交由 UAT 补足可见行为。

```powershell
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Persistence.Tests/Midora.Persistence.Tests.csproj -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet run --project eng/CoordinationProbe -c Release -- --project-owners
```

### 6.2 资源和时间对照

- **硬约束：** 重复悬停不随鼠标事件次数积累路径数组、后台任务或 UI 元素；无文件内容 I/O、启动解析或抢写权。单窗只接受一个切换请求，待执行队列为零。项目与 MIDI 不增加整包／整文件托管副本或额外全量遍历；端口复审发生时单列现有重试成本。
- **实测方法：** 实施前冻结同机 Release、样本、设置及正常菜单基线，实施后复用。小样本覆盖冷启动、暖切换和重复失败；大样本优先合成分页 MIDI，获准且可用时追加 9KX2。分别测启动到可接收、入场到候选、提交、首内容、Worker 就绪，用户对话耗时单列。记次数、冷暖、尾延迟、最长 UI 停顿、分配、进程树峰值、临时目录和关闭回落。与菜单同路径对照，不臆定毫秒或内存收益。
- **中止与记录：** 复用[共同验证门 §5](00-Execution-Plan.md)，接近 9 GiB、持续无界增长或系统内存余量不足时立即停探针，不能把保护线当作产品合格线。对照明显退化、丢项目、重复写者、失去取消能力或破坏内部拖动均阻塞交付。实施时在本页 §8 记录基线、命令、样本、结果和独立报告链接，失败、跳过和未执行分别列出。

<a id="uat-open"></a>

## 7. UAT-OPEN-01｜一次集中人工验收

**验收记录（2026-12-19）：** 用户确认“UAT-OPEN-01.a～e 全部验收通过”。以下五项为 OPEN-a／b 合并人工验收结果，不替代 §8 的静默工程证据，也不将未运行的专项测试计作通过。

**交付准备（实施方）：** 提供同一份普通版 `Midora.exe` 的实际路径及可丢弃样本目录，不要求打开正式作品、不用 C2Candidate、不覆盖 dist。准备内容可辨的 P／Q 项目、带空格和中文的短曲 `.mid` 及同内容 `.MIDI`、带提示的 MIDI、需复审的 MIDI、损坏样例、普通文本与文件夹；附可直接执行的带引号单参／多参命令及按最终答复填写的唯一预期。系统“打开方式”只试手选一次，不要求修改默认应用。

- [x] **UAT-OPEN-01.a｜从外部启动。** 先打开 P，做一处未保存修改。从系统分别打开 Q 和 MIDI，确认各自独立，P 不变；再次打开 Q 只定位已有窗口。重复打开 MIDI 得到独立未保存项目。关掉多余测试窗。
- [x] **UAT-OPEN-01.b｜窗口内替换。** 将已打开的 Q 拖到 P，确认只定位 Q；关闭 Q 后再拖，取消保存提示应仍在 P。再试不保存后打开损坏文件，P 仍可继续编辑；最后拖有效 Q 正常替换。另按 02.a/b 验手选兼容及取消选文件时机。
- [x] **UAT-OPEN-01.c｜MIDI 结果。** 欢迎页拖入短曲，检查工程名、Arrangement、无保存路径；从有项目的窗口拖入带提示的另一后缀，检查保存询问和 View 全文。复审取消保留原项目，确认后只导入一次；关闭未保存的导入项目应提示保存。
- [x] **UAT-OPEN-01.d｜无效与忙碌。** 一次拖两个文件、文件混目录、错误类型及多参启动，都不能部分打开。弹窗或前台任务期间尝试拖入，结束后没有迟到打开；检查 02.e 所选启动失败／取消行为。区分系统未投递与应用明确拒绝。
- [x] **UAT-OPEN-01.e｜手势和焦点。** 按 02.c/d 验播放中悬停、松手及不同落点，确认不会影响别窗；内部 Tab／Lane 重排、乐器拖放、文本编辑仍正常。取消或完成后反馈消失，编辑区快捷键可用。无播放条件时该部分单列未测。

### 7.1 普通版与可丢弃样本

在仓库根目录使用 PowerShell。请用同一权限级别的资源管理器和普通版主程序，非 C2Candidate。以下准备命令不启动窗口；第一行只在没有本轮样本或要重置样本时运行，每次创建新目录，不覆盖上一次。

```powershell
dotnet run --project eng/CoordinationProbe -c Release --no-restore -- --open-samples
$openApp = (Resolve-Path 'src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64/Midora.exe').Path
$openSamples = (Get-ChildItem 'eng/CoordinationProbe/bin/Release/net10.0-windows' -Directory -Filter 'UAT-OPEN-*' | Sort-Object CreationTimeUtc -Descending | Select-Object -First 1).FullName
$openSamples
```

以下仅供人工逐行执行，会启动程序。先开 P（低音），编辑但不保存；开 Q（高音），再用第二条重复尝试同一 Q。两次打开 MIDI 为两份独立会话。最后一条是**一次调用传两个参数**，应整体拒绝，不创建编辑窗。

```powershell
& "$openApp" "$openSamples\P.midora"
& "$openApp" "$openSamples\Q.midora"
& "$openApp" "$openSamples\测试 短曲.mid"
& "$openApp" "$openSamples\测试 短曲.MIDI"
& "$openApp" "$openSamples\broken.mid"
& "$openApp" "$openSamples\复审.mid"
& "$openApp" "$openSamples\Q.midora" "$openSamples\测试 短曲.mid"
```

- **a／b：** `Q 副本.zip` 是单独的项目副本，应读包；`MIDI-data.dat` 是改后缀的合法 MIDI，拖入与带参都拒绝，用菜单 Open MIDI 的 All files 可读。取消任一选择器不停止普通播放、不询问保存。切换后失败或取消不自动续播。
- **c／d：** `带 提示.MIDI` 省略初始 Tempo，`复审.mid` 含原始 Port 字节 47。启动时读取 `broken.mid`／`broken.midora` 失败或端口复审取消后，应有可操作的欢迎页；窗内失败保留原项目。试 `text.txt`、`folder.mid`、多选、弹窗和前台任务，均不得替换。目录等候选只在放手后查盘。
- **e：** 先在项目设置改名称，不手动确认，将文件从空白移到编辑框上松开，路径不得写进文本，合法修改应参与保存确认。菜单和窗口按钮不可放；拖纯文字仍是文字。跨两窗移动、Esc 和离开不残留提示。普通播放、Buffering 或预览时悬停不打断；仅定位已有项目不主动停播，要替换才清理本窗。无需在现有模态代码编辑器中切换项目，关弹窗后也不得补开。

<a id="open-a-report"></a>

## 8. 交接记录

| 日期 | 节点 | 已有证据 | 未完成 |
|---|---|---|---|
| 2026-12-19 | 任务细化 | D-OPEN01 原答、SRS 差异、普通入口静态复核 | 当时 D-OPEN02.a～e 待答，尚未实施 |
| 2026-12-19 | OPEN-a | D-OPEN02 五题及 02.a 补充答复已归并。T-OPEN-01a～c、02a～b 已实施；证据见下 | OPEN-b 与 UAT-OPEN-01 尚未执行 |
| 2026-12-19 | OPEN-b | T-OPEN-01d～f、02c～d 已实施；[工程记录](#open-b-report) | 交接时待人工验收 |
| 2026-12-19 | OPEN-a／b 合验 | 用户确认 [UAT-OPEN-01.a～e](#uat-open) 五项全部通过 | 本批无遗留验收项 |

### 8.1 OPEN-a｜实现与复验（2026-12-19）

- [请求与顺序](../../../src/midora-desktop/Midora.Desktop/DesktopFileOpen.cs) → [启动](../../../src/midora-desktop/Midora.Desktop/App.xaml.cs)／[窗口执行](../../../src/midora-desktop/Midora.Desktop/MainWindow.FileOpen.cs)：无参空窗；带参先看数量，再按末尾扩展名选唯一读取器，忽略大小写。仅项目在建窗前定位；预查不占位。选择器按现有命令选读取器，取消不触发普通停播或保存。一次请求覆盖复审重试，拒绝重入。
- [会话交接](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs)：取消在候选清理范围内观察，交接开始封闭取消。提交后旧会话清理错误和 Worker 预热失败单列，不回到旧会话。正式导入仍走两遍流式读取；只在入场前查读取权限，不加内容探测。
- [来源保护](../../../src/midora-core/Midora.Persistence/Coordination/ProjectFileSession.cs)：导入使用既有打开句柄保留路径和可取得的物理身份；选择保存目标和正式发布各检查一次。无可用物理身份时仍保护原路径，不承诺识别全部别名。非导入项目不增加此项文件查询。
- 命令见 §6.1，使用本机 Release、已有还原、两项交互开关为 0，未使用 WindowProbe。Application **1,700 通过**，Persistence **285 通过**，Desktop **661 通过、4 项实窗跳过**。Desktop 的 OPEN 定向 41 项包含在全套内，不累加；基线 15 项为旧入口特征测试，不是实窗耗时基线。
- 复跑记录：Application 首轮 1,699 通过、1 失败，`ProjectFileCoordinationTests.ForegroundDenialNeverGrantsASecondWriterOrClaimsActivation` 第 38 行，第二次占用异常的 ForegroundDenied 标记不合预期；并未产生第二写者。协调／打开／流式导入定向 25 项及完整 1,700 项随后通过。此次未捕获首次返回码，不能确定原因；不改定位协议、650 ms 限制和断言。另有开发中错后缀用例预期异常类型错误，已对齐正式 SMF 读取器的 MidoraMidiException。
- `--project-owners`：独立 CLI 子进程，20 条 PASS、0 未验证，100 轮同步四方竞争，胜出 24／16／33／27 次。覆盖跨根、短路径和硬链接、前台授权目标与回执、替换发布、占用、取消交接及进程异常退出；子进程峰值之和 226.5 MiB。非实际窗口前置。

| 检查 | 本轮证据与边界 |
|---|---|
| E01～02 | 无参、非法／多参、双后缀、大小写、相对路径、非 ASCII、URL、锁定／消失／目录、类型伪装不回退、两选择器与 Recent、选择器取消及重入。欢迎页、快捷键、工具栏按绑定核对，未真实点选，未模拟 ACL 变更 |
| E03～04 | 项目与 ZIP 真实读写、定位及最终竞争、Modified 保留、读取失败、候选就绪时取消、保存来源及硬链接保护；损坏、迁移、外改等用持久化／应用套件回归。未逐个实操保存对话框和停播、设置刷新异常 |
| E05～06 | SMF 0/1 与两后缀交叉、Format 2／SMPTE／截断、端口复审取消／重试、独立导入、释放、进度、预热失败后项目仍可保存。未实测 Windows 投递、欢迎页去留、快捷键焦点、实际播放／预热与诊断弹窗；留 OPEN-b 合验 |

**同机静默对照：** 在 §6.1 Desktop 命令追加 `--filter FullyQualifiedName~PagedMidiEntryPointsUseOneImport --logger "console;verbosity=detailed"` 可单独复跑。以下取最终定向 41 项的同一进程，合成单轨 32,768 音符；直接会话 → 手选请求 → 启动请求，再反序。直接导入为当版控制组，不是旧程序；请求组含路径与可读性预查。均为一次开始扫描、一次完成、完整进度序列相同、32,768 个分页音符。各两次样本只做工作量核对，不能据此断言性能提升。

| 入口 | 导入至会话就绪 ms | 进程累计分配增量 B（非驻留或峰值） |
|---|---|---|
| 直接会话 | 319.51 / 288.92 | 19,574,616 / 7,412,632 |
| 手选请求 | 267.01 / 270.67 | 12,659,520 / 7,412,760 |
| 启动请求 | 276.32 / 282.84 | 10,625,704 / 10,432,456 |

未测旧版菜单端到端、冷启动首帧、UI 最长停顿、实际 Worker、9KX2 或完整桌面进程树峰值。E07～09 与 §7 一轮五项留 OPEN-b；本次不接收 FileDrop、不注册关联、不发布。

<a id="open-b-report"></a>

### 8.2 OPEN-b｜主窗口拖入与联合静默复验（2026-12-19）

- **交付：** [手势与路由](../../../src/midora-desktop/Midora.Desktop/DesktopFileDrop.cs)、[窗口接入](../../../src/midora-desktop/Midora.Desktop/MainWindow.FileDrop.cs)、[共享打开流程](../../../src/midora-desktop/Midora.Desktop/MainWindow.FileOpen.cs)。主窗口从预览事件识别原生文件列表，不取自动转换格式。文件即使被拒也不落入文本框。次数、可复制、区域、忙闲与来源在放手时再判，原地同步占用请求，退出拖放回调后再验窗口和会话。悬停不查盘、不改焦点、不动传输。失焦校验在前台锁之前；实际切换除正式播放、预览外还结束钢琴尺的独立试听。
- **工程结果：** §6.1 的 Desktop Release（已有还原，两项交互开关显式 0）**673 通过、4 项 Interactive 跳过、0 失败**。定向 53 项为相同构建复验，不相加。未再改应用层、持久化或音频算法；Application、Persistence 本步沿用 §8.1，不计作重跑。`--project-owners` 独立 CLI 再测 **20 PASS、0 未验证**，100 轮四方写权竞争胜出 23／27／23／27，子进程峰值之和 229.0 MiB。包含强制退出测试进程和重新占位，不验证 Windows 真正前置。
- **样本：** [生成器](../../../eng/CoordinationProbe/OpenSamples.cs) 按 §7.1 运行，P／Q 各 48 音符并已回读，ZIP 可读，提示样本 1 条诊断，端口样本触发复审。普通 Release 目录确认有主程序、Worker 和三项 BASS 库，未启动实窗、未发布。

| 检查 | 本步证据与边界 |
|---|---|
| E07 | [FileDropTests](../../../src/midora-desktop/Midora.Desktop.Tests/FileDropTests.cs) 在离屏 WPF 树中路由 Preview 事件。文件同时带 Unicode 文本仍优先；输入框、已有拖放的列表、普通区域、菜单和窗口按钮，四后缀、无效／重复／混合路径、拒绝 Move／Link、改变或撤回列表、数据源异常、切换忙闲、Leave 与独立手势。另由主题测试加载真实提示标记，确认不命中、不可聚焦。 |
| E08 | 内部 Tab／Lane／树／乐器专有格式和文本原样传到子级，不改效果。Dispatcher 交接中第二请求不排队；失效后不执行，重新手动发起可通过。会话前台锁、占用复核、复审期间重入沿用 OPEN-a。不是向系统注入拖动。 |
| E09 | 项目与 ZIP 自身／占用预查、伪装目录、端口映射取消和重试、同样本分页与全进度比对；全套回归内部编辑和音乐剪贴板。Explorer／Open With、真实键鼠、输入法、失焦提交、模态遮挡、播放与预览、预热和窗口前置不在静默测试范围内；人工验收结果见 [§7](#uat-open)。 |

**复测说明：** 开发时先纠正两个 WPF 名称解析错误。首次新增测试中，无窗口 STA 没有安装 WPF Dispatcher 上下文；首次测量悬停记录 23,704 B，未定位到具体分配者。测试显式设置 Dispatcher 上下文，预热 10,000 次后再测 10,000 次：复用事件参数的路由方法当前线程净新增分配 0 B，进入时只读取一次列表、放手重新读取。不包括系统构造事件、视图命中、窗口状态查询和绘制。

**同机对照：** §8.1 相同的 32,768 音符，增加拖放路径后正反各一次；各入口均只进入扫描一次、完成一次，完整进度序列相同，音符数量及分页断言通过。以下为定向集的进程级采样（含并行开销），只比较相同输入的请求到会话就绪，不包含真实手势。没有据此推断 UI 延迟、峰值或加速；大工程及实窗指标未测。

| 入口 | ms | 进程累计分配增量 B |
|---|---|---|
| 直接会话 | 295.79 / 277.42 | 19,519,776 / 7,411,248 |
| 手选请求 | 274.37 / 263.80 | 11,844,200 / 8,327,616 |
| 带参启动 | 249.98 / 268.65 | 10,431,048 / 7,412,280 |
| 拖放请求 | 268.08 / 263.21 | 7,420,152 / 11,475,824 |
