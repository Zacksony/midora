# EP 批次 I｜W0 与 W1 设计、实现和复验

2026-12-21 · 基线 `b1d0ac5` · [工作台](README.md) · [W0](04-Playback-and-Defaults.md#w0) · [W1](01-Commands-and-Feedback.md#w1)

## 需求追踪与设计决定

本批采用 Q-LOOP01/02、Q-RANGE02、Q-CUT01、Q-FB01～05 的已确认回答。仅实施现有范围入口，不提前引入 W6 的新手柄、W9 的无缝循环、W2 的文件路径偏好或 W4 的新粘贴格式。以下记录产品选择与当前 SRS 的差异，不自行修订规格。

| 输入 | 正式结果与边界 | 失败、归属与回归 |
|---|---|---|
| 时间轴提交/清除范围、切页、换工程、段移动裁剪、Undo/Redo | 会话记录来源与未裁剪的原范围。段内先取内容交集再投影，工程标尺保持绝对值。只把有效半开区间交给主播放控制器；沿用 §13.6～7 的冷启动与结束清理 | 非来源清空不影响循环。来源关闭、失效、删除或新会话接管立即失效；取消打开不改变旧会话。非音乐，不写文件和历史，不改变模板或键盘预览 |
| 内置控制器缺省 | CC74 raw 64，适用 UI 显示 0。编译器、Reset、Mapping 与新建快捷绑定共用。显式原值及其他控制器不变；仅有实际需求的 target 生效 | Q-CUT01 接受依赖隐式 0 的旧工程重编译后听感改变。无迁移、不按数值猜来源，不在消费者强发事件。核查增量结果和 PCM 键是否真正随正式消息改变 |
| 空白及滚动组件、Velocity、逻辑 Lane | 命令区、键盘焦点与原生滚动手势分离；独占归属与共享条回退按 Q-FB01。Select 悬停不发起力度拖动命中；仅已有 Lane 可从目录激活 | 输入、模态和弹层优先；不变选择或编辑线，不制造缺失 Lane |
| 用户执行、阶段进度、提交结果和取消 | 执行与互斥立即开始；编辑类任务满 500 ms 且仍活跃才呈现进度。可靠空槽只提示。失败、拒绝或部分成功由用户动作的负责人解释一次；不改变已提交部分 | Q-FB05 对 §20.11.10 的扩展仅限显式操作。取消、无动作、输入中和后台刷新不升级；保留 §20.6.3 的代与租约、§20.11.12 的非干扰及 INV-078。任务状态仅运行时，不持久化 |

验证默认仅静默：离屏绑定和输入路由、假后端、隔离目录、可控计时及项目命令。真正桌面焦点、设备发声和用户验收另列，不以静态检查代替。

## 实现与入口

- **W0a（EP-16）：** [会话循环](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.Loop.cs) 将来源、原局部范围和有效工程范围放在同一项目会话；播放引擎重新配置时重投，项目更换不复制。标尺和对象范围都经过同一提交通知。处理内容变更时，先判断是否已经失效，再合并界面刷新，防止连续裁空、撤销误开。原有播放控制器只在当前位置已到或超过新终点时回起点；不引入无缝循环。主窗口显示来源与有效区间，开关保持单向绑定。
- **W0b（EP-19）：** [缺省表](../../src/midora-core/Midora.Domain/MidiValueTargetDefaults.cs) 与模板映射的目标默认值使用 CC74 raw 64。逻辑音频身份来自实际编译消息；[Pure MIDI 分页片段](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs) 原来哈希源数据和显式默认值，不能区分内置值改变。只对使用 CC74 且没有显式 Reset 的 Root 连通区间加入新的语义标记和默认值；沿用现成有序目标集合，不重扫事件，也不清全库缓存。
- **W1a（EP-01、20、28）：** [命令区域](../../src/midora-desktop/Midora.Desktop/MainWindow.CommandRegions.cs) 将独立滚动组件关联到同一模板内的编辑器。滚动手势结束才按当前输入版本恢复键盘焦点。Velocity 的 Select 悬停不再查调值手柄。逻辑参数候选仍保留定义、类型和范围；[目录与 Tab](../../src/midora-desktop/Midora.Desktop/MainWindow.LaneTabs.cs) 只接收本段实际拥有的 Lane，不能用事件点数量判存在。

| W1b / W1c 入口（EP-03、04、08～11） | 进度与互斥 | 结果由谁反馈 |
|---|---|---|
| 菜单、热键、浮动工具、拖动、画点、批改、Undo/Redo、上层 Segments、List | 保留直接同步快路；需要前台准备则立即互斥、后台执行，读取与提交属于同一连续命令时共用计时，500 ms 后才显示。打开设置弹窗前的准备与用户点确定后的执行分开 | 主窗口统一处理执行异常、失效目标和已提交后的刷新失败。明确取消不报错；菜单构建、预取和只读后台故障不反复弹窗 |
| [音乐剪贴板](../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs)：复制、剪切、粘贴、清空、修复 | 菜单沿用已观察的代，热键异步新读。判空期间只给轻提示，可 Esc。判定非空后计入已用时间；确认时隐藏进度，拒绝后不再弹回 | 空槽短提示；失败先撤任务再报一次，区分无权限、忙、损坏、不兼容、只复制未剪切、发布结果不确定。后台刷新不代替实际执行 |
| Properties、轨道和事件乐器编辑 | 属性提交的遮罩和取消归所属弹窗；[任务](../../src/midora-desktop/Midora.Desktop/DesktopTaskViewModel.Progress.cs) 仍锁主窗口，不在背后再画一层进度 | 同步命令错误在主窗口；弹窗内的提交失败保留草稿，按当前弹窗解释。输入中的校验保持内联 |
| 文件、拖放、编译、播放、设置、MIDI / Audio 导出 | 保留原锁级别、准备及进度出现时机 | 失败用原有结果窗或统一阻塞提示并保留红色状态；区分已打开项目／已保存设置但音频未就绪、导出部分失败和主动取消。自动设置同步、编译通知等不主动打断 |

<a id="uat"></a>

## 人工验收（全部通过）

2026-12-21，用户确认 UAT-EP-01.a、UAT-EP-01.b、UAT-EP-02 三项均通过，批次 I（W0、W1）验收完成。以下保留各项复测步骤。

1. **UAT-EP-01.a｜循环与 Cutoff。** 工程 A 设范围并开循环，取消一次打开，原循环应仍在；再成功打开 MIDI B，播放前先看开关，播放到尾应不再回跳。同工程切页、清非来源、另一页显式接管、清来源/关来源都试一次。按 [W0 复算例](04-Playback-and-Defaults.md#w0) 对比段移动、左裁、撤销、完全裁掉、再撤销；用对象设范围和标尺拖选应一致。另用 CC74 在较晚位置才出现的素材，对照无显式缺省（raw 64，界面 0）和显式 raw 0（界面 −64），保存重开后显式值不变。
2. **UAT-EP-01.b｜焦点、Velocity、Lane。** 带选区依次点 Arrangement 顶栏空白、双向滚动条、Tracks、Segments、List、事件乐器列表和 Conductor。观察角标，试 A 或 Ctrl+P；共用横条从下方 Lane 过去应仍控制该 Lane，独占纵条切到所属区；不应因滚动清选、挪蓝线或改范围。Select 经过 Velocity 点/柱应保持普通指针，Draw 仍能调力度。只有定义时查 Directory → Add Lane 建空 Lane → 撤销/重做 → 换到同轨另一段，目录应依次为无、有、无/有、无。
3. **UAT-EP-02｜操作反馈。** 单击画点、移动两个音符、Ctrl+D、短复制/粘贴、Undo/Redo 正常不闪窗；长批量出现时应已在执行，试按 Esc 和取消，核对没有半次修改或空历史。空音乐槽 Ctrl+V 只有短提示；正常粘贴、需要询问的粘贴、拒绝确认、明确不兼容分别检查。真正失败应只有一次说明、右下角标红，关闭后快捷键可继续。权限失败、部分发布等不要求在日常安装改 ACL、删文件或破坏真实剪贴板；用隔离测试检查。

## 静默验证记录（2026-12-21）

- **Release 自动测试：** Application 1,712、Compiler 590、MidiExport 91、Playback 165、AudioRender 37、Persistence 328、Desktop.Presentation 658、Desktop 797，共 **4,378 项通过，0 失败**。使用独立输出目录 `-p:BaseOutputPath=bin/EP1/`、`-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`；不含 Interactive，不重复计入开发中的定向复测。
- **范围与缺省：** [会话测试](../../src/midora-desktop/Midora.Desktop.Tests/TimelineLoopTests.cs) 覆盖两种 Segment、重叠交集、端点相接、导航、关闭、取消接管及旧回调；Playback 用替身验证终点与重启。CC74 核对无目标、缺省、显式原值、Mapping、快速绑定、增量与完整编译、音频投影/缓存键、SMF 消息。另在 [共享 Root 的分页测试](../../src/midora-core/Midora.Compiler.Tests/PagedPureMidiCompilationTests.cs) 检查：第 25 Tick 写入 0，事件轨第 100 Tick 结束，音符轨仍在；从 10 开始应是 64，从 150 开始仍是 0。
- **交互与反馈：** [计时和取消](../../src/midora-desktop/Midora.Desktop.Tests/EditingFeedbackTests.cs) 使用可控时钟覆盖 0／499／500／501 ms、提前结束、连续任务、确认、取消与旧回调；[桌面集成](../../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateIntegrationTests.cs) 通过离屏 Dispatcher、独立音乐槽和替代提示接收器检查互斥、一次性提示、提示前释放任务锁、过期代与快捷键。分开验证主动试听和编辑附带试听。迭代中发现过滤定义会破坏元数据查询，改为只过滤目录和激活入口；不改原有元数据断言。
- **性能：** `pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite Quick -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-Quick-P3-P5.json`。16 场景 × 8,192 对象 × 3 轮，结果指纹全部一致，0 条性能告警。进程树峰值私有内存约 162.2 → 149.2 MiB。单项耗时有升有降（例如 CC 接收 +6.7%）；这是批量命令回归检查，不代表 WPF 真窗口延迟或百万级上限。
- **静默验证范围：** 自动测试不包含实窗焦点、鼠标捕获、真实双进程桌面交互、设备发声与主观听感。用户的[人工验收结论](#uat)单独记录。没有发布至 `dist`。
