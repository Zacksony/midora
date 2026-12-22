# 01｜命令焦点、操作反馈和文件入口

[工作台](README.md) · [首轮确认 Q-FB](05-Decisions.md#feedback) · [路径](05-Decisions.md#files) · [目录并发 Q-FILE03](06-Follow-up-Decisions.md#q-file03)。W1、W2 的产品选择已明确。[W1 人工验收通过（UAT-EP-01.b、02）](09-Batch-I-Implementation.md#uat)；[W2 人工验收通过（UAT-EP-03）](10-Batch-II-Implementation.md#uat)。下文行号与调查针对实施前源码。

<a id="w1"></a>

## W1a　先让命令知道用户点了哪里（EP-01、20、28）

**实施前核对：** [命令区域](../../src/midora-desktop/Midora.Desktop/MainWindow.CommandRegions.cs) 的 `TrackCommandInput` 根据来源和祖先推断区域，把 ScrollBar、Thumb 等当作交互子控件；[布局](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 中有表头、主绘图区、独立的 Overview 和滚动组件，并非所有点击都能从同一个 Surface 找到 owner。命中交互控件与切换命令区域是两件事。不能简单把每个 ScrollBar 都当成钢琴卷帘。

| 点击位置 | 本批命令目标 | 不能附带的操作 |
|---|---|---|
| Arrangement 轨道头顶栏空白、侧栏自有滚动条；Segment 的 Tracks 栏 | 对应 Track 区域；轨道头下方真正的空白仍按 §24.6 清 Track 选择 | 不模拟点击最近轨；不让旧 Segment 接收 Delete |
| Arrangement 内容、Segments、钢琴卷帘的横条／纵条及空白 | 独占条归所属区域；共享条保留上一个参与同步的区域，否则回主画布 | 不清选、不改蓝线/范围，不把拖柄当成创建 |
| 事件栏、Velocity、Inst.、List、事件乐器各列表、Conductor 分区 | 跟随所在区域，包括轨道槽、箭头和拖柄 | 不改变激活 Lane，不让手势穿透 |
| 有独立命令的按钮、分隔拖条、下拉内容、输入框、代码编辑、模态窗口 | 先保持其既有命令、输入及焦点恢复规则 | 不抢编辑焦点、IME 或鼠标捕获；滚轮经过不自动切焦点 |

- 建 owner 对照表，区分视觉焦点角标、快捷键路由、实际键盘焦点。按下先锁定归属，松开/失捕后按仍有效的 workspace 恢复；不吞控件本身事件。复核滚动后 A、Ctrl+P、Ctrl+C/V、删除与预期对象一致。未显示/禁用滚动条不得产生隐形命令目标。
- [TimelineSurface](../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TimelineSurface.cs) 的 Velocity 悬停分支（约 10202）检查点命中和延迟检索。Select 仅悬停普通柱/点时不切 SizeNS、Hand 或 Wait，也防旧异步命中回写；不动 Draw 调力度、框选、浮动工具、正在捕获的指针。
- [PresentationModels](../../src/midora-desktop/Midora.Desktop/PresentationModels.cs) 约 2415 行构造的参数候选含可空 LaneId；[LaneTabs](../../src/midora-desktop/Midora.Desktop/MainWindow.LaneTabs.cs) 的 Directory 和添加入口不能共用同一份“可激活”判定。Directory 只列真实存在的 Lane，空但已创建的保留；无实例的定义只在 Add Lane 出现。已损坏但仍有数据的引用保留原有修复/删除路径。检查从旧视图恢复、删 Lane、Undo/Redo、同轨不同段切换，不制造幽灵 Tab、不自动创建。

## W1b　把明确拒绝、失败、取消和部分成功分开（EP-08～11）

**实施前核对：** [音乐命令](../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs) 约 580～629 行先进入任务，再读取粘贴槽；传入 `handledException: MusicFailure`。[通用任务](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 约 8875～8892 行中，已翻译的异常走 `Needs input` 后返回，未翻译的才走 `Failed + ShowError`。[会话控制器](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 完成任务时又按结果名称决定红色。外层另有只报状态的异常及未抛异常的部分成功。只在 catch 里再加一个弹窗不能覆盖这些路径。

按 Q-FB05，按一次用户动作归并结果，先撤进度覆盖层，再由正确 owner 展示最终结果，最后恢复焦点。不得以“没有抛异常”推断已提交。首批扫描热键、右键、浮动工具、拖放、List、批量命令、轨道与事件乐器、文件、播放/导出；给每个入口标明是否已有结果窗、谁负责显示。

| 场景 | 确认的反馈方向 | 结果与恢复 |
|---|---|---|
| 显式命令失败、拒绝，包括不兼容、修订失效、无权限、锁冲突、资源不足 | 一次阻塞反馈；错误红色常驻到可读，现有合格结果窗算一次 | 说明动作、对象、人能看懂的原因、是否改动及下一步，不暴露稳定 ID |
| `CopiedNotCut` / `PublicationUncertain`、保存已成功但后续预热失败 | 单独写明已完成部分与不确定部分，不能只写失败 | 不二次删除、不自动重试；用户能判断源是否在、剪贴板是否需核对 |
| 用户明确取消、在确认框选否、成功但内容没有变化 | 不伪造错误；必要时说明没有发生改变 | 不产生空 Undo；按现有规则处理已提交部分 |
| 已可靠确认空槽 | 菜单禁用，Ctrl+V 仅简短提示；进度和错误弹窗都不显示 | 忙、权限不足、损坏、版本不兼容绝不能当空槽 |
| 自动轮询、显示菜单探测、字段尚在输入、后台诊断刷新 | 不当成一次用户执行，不反复弹窗 | 保留禁用原因、内联校验、诊断；需要用户立即决策的致命错误另走既有路径 |

现行 §20.11.10 的阻塞框只用于无法安全继续的情形；用户要求覆盖显式拒绝，本批仅对明确发起的操作扩展这项规则，不能顺带推翻 §20.11.12 的后台非干扰。参见 [SRS 20](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)。

## W1c　进度窗只管显示，不承担互斥（EP-03、04、09）

- **Q-FB02 A、Q-FB03 B：** 从一次编辑操作开始计时，未满 500 ms 不出现进度；达到时若仍在执行、适合呈现才显示。单击新增一个事件点也遵守此规则，不做“单点永不弹窗”的特例。包括复制、剪切、非空粘贴、批量读取与准备、需等待的 Undo/Redo。原本无需前台任务的快路不增加任务；打开、保存、导出、音频准备沿用原流程；拒绝、失败、操作前确认不等待。
- 原有 `RunOperationAsync → BeginTask` 与主窗口锁、遮罩、焦点联动；单点与批量准备都可能走 staged 路径。分离命令保留、实际执行、可见进度、最终结果。计时从用户发起同一操作算起，不按阶段反复归零；操作立即开始，不插 500 ms 等待。
- 同一命令持有唯一令牌，先防重入、冻结来源/目标；交互仍可响应重绘和允许的 Escape，不放行新的冲突编辑，也不把下一次点击积压到别处。不能给每次无等待的鼠标动作强套慢任务路径。UI 同步阻塞时计时器不会救场，重工作必须实测线程与可取消边界。
- 菜单按已观察版本执行；键盘粘贴先在命令保护下异步观察槽，确认空则直接结束，无论读取多慢都不出现粘贴进度。不能用上次“空”缓存拒绝新内容，也不能检查 A 后偷偷粘贴 B。未返回时用非模态忙提示与取消，非空后把耗时计入总时间。跨窗口清空/替换时，观察版本过期且尚未锁定原代的请求不能读错代；已取得有效读取租约则按 §20.6.3 读完原代，不被替换打断。
- 到阈值检查令牌、存活、完成、确认框、锁级别；仍执行方可显示，展示最新阶段/实际可取消性。确认框可见时不叠加或争焦；旧计时器不能弹到下一命令。完成不强留最短显示时间。失败不等待计时器。保留任务原有原子发布点、取消清理和有限内存路径。
- **UAT-EP-01.b：** 从另一面板切入各空白、横纵滚动区域，观察角标与一次安全快捷键；Select 划过 Velocity；逻辑参数创建前、创建空 Lane 后及撤销后各查 Directory。
- **UAT-EP-02：** 单点（快/故意慢两种）、双音移动、长批量与取消、空槽/正常粘贴、权限拒绝和已复制但未剪切各做一次。自动化用虚拟时钟打 0/499/500/501 ms、恰好完成、连续两任务、确认/失败/取消竞争、切换 owner；故障注入只用隔离目录，不碰真实剪贴板和用户权限。

<a id="w2"></a>

## W2　路径与图标（EP-12、13）

### W2a　按用途记忆而不是让系统猜

[ApplicationPreferences](../../src/midora-core/Midora.Application/ApplicationPreferences.cs) 已有 OpenProject、SaveAndSaveCopy、SoundFont、MidiExport、AudioRender 五类；不是完全没有。对照 [文件入口](../../src/midora-desktop/Midora.Desktop/MainWindow.FileOpen.cs)、[主窗口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 和 [设置对话框](../../src/midora-desktop/Midora.Desktop/ApplicationPreferencesDialog.xaml.cs)：项目与 MIDI 打开共用第一类，多个保存入口共用第二类；新键不能只加在主窗口。

| 入口核对 | 现在从哪里取初始目录 |
|---|---|
| [新建立即保存](../../src/midora-desktop/Midora.Desktop/NewProjectDialog.xaml.cs)、普通保存、保存副本 | 当前多个入口使用 SaveAndSaveCopy。已有明确保存路径的直接 Save 不需要为记忆目录再弹选择器 |
| [音色库](../../src/midora-desktop/Midora.Desktop/ApplicationPreferencesDialog.xaml.cs) | 列表最后一项的目录；空列表传 null，未用独立 SoundFont 记忆 |
| [Catalog](../../src/midora-desktop/Midora.Desktop/InstrumentCatalogDialog.xaml.cs) | 导出和导入选择器未显式传 InitialDirectory |
| [MIDI 导出](../../src/midora-desktop/Midora.Desktop/MidiExportDialog.xaml.cs)、[音频导出](../../src/midora-desktop/Midora.Desktop/AudioRenderDialog.xaml.cs) | 主窗口已有各自记忆，回退当前工程目录或文档目录；窗口内再浏览以当前草稿为起点。音频区分整曲文件与多文件文件夹 |

按 [Q-FILE01](05-Decisions.md#q-file01) 的用途而非菜单位置分键：打开项目（含 ZIP）、打开 MIDI、新建立即保存、首次保存、保存副本、添加音色库、Catalog 导入/导出、MIDI 导出、音频导出；其他实际存在的文件选择器同样入表。相同用途多入口共享。保留显式目标目录/文件名、覆盖授权、只读迁移保护；只记目录，不恢复文件名。确认时即记，后续操作失败仍记；最近项目、拖放、命令行不改。目录跨窗口、跨重启共享。已存在的记忆作为新键首次回退，失效/拒绝访问时用安全默认目录，不扫描离线卷，不写项目、不改变当前工作目录。按应用现有多实例事务合并各键，同用途确认按最后一次成功写入为准，取消按下述弱更新规则，禁止旧设置页覆盖其他实例的新键。

<a id="cancel-folder"></a>

#### 取消时能否记住刚浏览的目录？能，但要在选择器仍打开时捕获

[Q-FILE02](05-Decisions.md#q-file02)、[Q-FILE03 已选 A](06-Follow-up-Decisions.md#q-file03)：从 D:\A 进入 D:\B 后正常取消，下次同用途从 B 打开，但不能盖掉别窗同期更新的目录。只记目录，不打开文件、不保存草稿、不写 Recent Projects。

- 当前 WPF [CommonItemDialog](https://learn.microsoft.com/en-us/dotnet/api/microsoft.win32.commonitemdialog?view=windowsdesktop-10.0) 提供初始目录与 ClientGuid；[按标识隔离 Windows 状态](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifiledialog-setclientguid) 不等于保证 Midora 得到取消前的路径。原生 [GetResult](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifiledialog-getresult) 需要 Show 成功，不能靠取消后读 FileName 或进程当前目录。
- 后续优先评估统一薄封装，保留原生选择器、owner、过滤器、多选和覆盖确认。通过 [Advise](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifiledialog-advise) 订阅 [OnFolderChange](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifiledialogevents-onfolderchange)，显示期间取 [GetFolder](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifiledialog-getfolder) 并转换 [SIGDN_FILESYSPATH](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/ne-shobjidl_core-sigdn)。首次打开也会通知，不代表用户走访过；在内存中只保留本次最后浏览位置，关闭后至多合并一次，正常和异常退出均 [解除订阅](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifiledialog-unadvise)。不反射私有 WPF 字段，不捕捉全局键鼠。
- **写入条件：** 区分初始定位与本次实际进入目录。仅高亮、未导航就退出、选择器异常均不写。Esc 或关闭时，停在“此电脑”等虚拟位置则回看本次最后实际进入且仍可用的文件系统目录；没有则不改。确认选中按最终结果写，不沿用临时浏览位置。
- **并发例：** 甲从 A 浏览到 B，乙同用途确认 C，甲后取消，保留 C；乙仅更新其他用途，甲取消可以写 B。建议按用途记打开时的版本，在同一写事务内检查并合并；同一用途中途改去 C 又改回 A 也算已更新，不能只比较路径文本。弱更新冲突直接放弃，不拿旧值重试覆盖。记忆失败不把已确认的业务操作重跑，也不把取消当成文件操作失败。
- 上述是产品规则与实现建议，尚未用真实选择器验证导航回调、取消时机及不同系统位置的返回值。

### W2b　白底边缘

只读检查 [midora.ico](../../assets/midora.ico)：16/20/24/32/40/48/64/128/256 共九帧，目录标注 32 位，帧为 PNG。不能由此断定是透明边 RGB、素材底色、缩放、EXE 嵌入还是系统图标缓存。后续按“原帧 → EXE 资源 → 窗口图标 → 系统选帧”对照，分别合成白、浅灰、深背景，检查半透明边与 DPI 非整数缩放。只修命中层；不改左上角独立透明图、品牌轮廓，不要求用户清空系统缓存。若原素材不可无损修复，再请求高质量原图。

**UAT-EP-03：** 不同用途各选目录 A/B，分别测试打开即取消、实际进入子目录后 Esc/关闭、只高亮子目录、确认后业务失败，重开、第二窗口交替确认、旧窗口后取消（同用途、不同用途、改回原值）、虚拟目录回退、目录被移走后重试；明暗背景对比任务管理器、任务栏和窗口。原帧合成可静默，真实桌面结果单列。
