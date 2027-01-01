# CW6～7 · 项目事件乐器与共享轨监听

[总表](README.md) · [文件夹问题](06-Decisions.md#q-cw20) · [监听问题](06-Decisions.md#q-cw25)

**先分清对象。** Event Instrument 是工程内可复用的定义；Usage 是逻辑轨道引用定义时的执行归属，可能被多轨共享；Root 是纯 MIDI 轨道的通道归属。文件夹只整理定义，不建轨道组、不重新绑定。下文的监听命令只操作实际轨道，不通过文件夹批量静音。音色库仍是[程序级资源](../Midora-SRS-Initial-Release-v0.1/06-SoundFont-and-Sound-Resources.md)，不属于这里的目录管理或组监听。

## CW6a · 决定树的归属，再动顺序和文件

### CW-21

**第 36 行 · 嵌套文件夹。** [§7.1、§7.13](../Midora-SRS-Initial-Release-v0.1/07-Event-Instrument-Library-and-Definition.md) 与 [§18.8](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md) 明确不提供 Folder；[§16.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) 指定 `project.json` 是 Definition order 的权威。[主窗口](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 拖放命中由扁平序号和列表容器求插入点。不能只给列表套一层树，尤其不能用过滤后的第 3 行去修改原索引第 3 个乐器。

1. **先定保存责任。** [Q-CW20](06-Decisions.md#q-cw20) 选择项目结构或独立展示。若选项目结构，设计版本、旧文件读入根层、首次保存及副本策略，禁用旧读取方静默抹掉结构；若选展示，损坏不得阻断音乐打开、丢失时能回退原顺序。两案都不把展开态或查询词当成音乐。
2. **再定顺序和编辑。** [Q-CW21](06-Decisions.md#q-cw21)、[Q-CW22](06-Decisions.md#q-cw22)。每个定义只出现一次，可在根层；文件夹有独立身份，不按名合并，不占通道。防自身/后代成环、重复成员、丢失父级和越界深度，读写应有数量与深度预算。文件夹重命名或挪动不能生成新音色、重建 Usage、改 Track 顺序或改变输出；一次结构编辑最多一条对应的撤销。不能悄悄改变被引用定义的删除保护。
3. **最后核对跨项目入口。** [Q-CW24](06-Decisions.md#q-cw24)。单定义 Copy/Cut/Paste/Duplicate 与整轨带入依赖要分别测；默认不推导出整棵文件夹跨实例复制。仍要生成新身份并重映射内部引用，不能按路径同名合并或引用别的项目。旧格式回读 → 另存 → 重开后核对顺序、绑定、未使用定义及实际音乐等价。

## CW6b · 选择器与 Arrangement 辅助栏共享投影

### CW-22

**第 37～39 行 · 搜索乐器和文件夹。** 使用共用的可搜索树及当前身份定位，选择器只负责返回定义 ID 或原有特殊选项，原调用者负责起草、确认、损失检查和提交。不要把搜索预览变成即时换绑。入口清单：

| 入口 | 对照位置与保持项 |
|---|---|
| Existing / New Logical Track | [NewLogicalTrackWithInstrumentDialog](../../src/midora-desktop/Midora.Desktop/NewLogicalTrackWithInstrumentDialog.xaml.cs)，保留新建、未绑定等原有分支 |
| Logical Track Properties，包括多轨 | [TrackPropertiesDialog.AddInstrument](../../src/midora-desktop/Midora.Desktop/TrackPropertiesDialog.xaml.cs)，保留不修改、混合值、解除绑定及预览语义，点选不提交 |
| Bind / Change Event Instrument、Shared Group 全组换绑 | [MainWindow](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 中 `OnTreeBindInstrumentClick` 及构造 `SelectionDialogItem` 的单轨和组入口；[轨道头菜单](../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs)，区分只改选中轨和整个原组 |
| Arrangement Event Instruments | 保留定义颜色竖线、轨/Usage 计数、未用定义、双击编辑、复制和拖至轨道空隙；文件夹只导航和管理 |
| 实施前补扫 | 反搜所有 `EventInstruments` 候选集合、快捷入口与等价弹窗。只接受既有定义 ID 的入口接入；MIDI Bank/Program 的 Select Instrument、逻辑参数和 SubVoice 选择不是本功能 |

按 [Q-CW23](06-Decisions.md#q-cw23) 处理命中文件夹、同名乐器与路径；搜索显示必要的祖先链，清空回到原展开状态和有效身份。按 §20.18.5，搜索隐藏既选对象时保留其身份，不把首个命中当成新选择；操作目标与当前查询不一致时要明确展示。过滤时避免在不完整的兄弟顺序中错误插入；明确选中目标、清筛选后才允许重排。目录搜索要可取消、滚动不为每项建整套控件，旧查询不得覆盖新词。回归中文输入法、键盘上下/回车/Esc、焦点与全局快捷键，关闭窗口不改绑定。

**开工衔接：** [§20.5.6.2、§20.9.6](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§24.2.1、§24.6.2、§24.7.5、§24.8.1、§24.13～15](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、[原架构决定](../project/Midora-Flat-Arrangement-and-Shared-Usage-Architecture-Decisions.md)。若改变工程源或交换包，先有 ADR、版本和兼容测试，不能让旧保存路径悄悄丢层级。

## CW7 · 组 M/S 从独立状态改为批量命令

### CW-11

**第 21 行 · 一次直接设置当前成员。** 暂按草稿方向拆解，问的是迁移与操作细节，不是再次询问要不要去掉独立组状态。当前 [§13.10.2](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 和 [§24.9](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md) 与这个方向明确相反。旧 [Q-TR20 保存](../Midora-Editing-and-Playback-2026-12-21/07-Remaining-Decisions.md#q-tr20)、[Q-TR23 组变化](../Midora-Editing-and-Playback-2026-12-21/08-Track-Properties-Decisions.md#q-tr23)、[Q-TR26 单成员](../Midora-Editing-and-Playback-2026-12-21/08-Track-Properties-Decisions.md#q-tr26) 必须分别标出保留和替代部分，不能把 GP6 的非音符传递当作本次变更。

### CW7a · 旧文件与真值表

[工作区恢复](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.WorkspaceState.cs) 目前分别存取两套开关；[PlaybackController.RebuildAudibleTracks](../../src/midora-core/Midora.Playback/PlaybackController.cs) 明确优先看组 Solo。[Q-CW26](06-Decisions.md#q-cw26) 先决定转换口径，不能把两种 Solo 简单合并。若采用“初次听感不变”，先按既有 reader 做无效引用隔离和单成员处理，再在首次下发前一次换算：

| 旧的有效开关 | 拟折成的逐轨开关 |
|---|---|
| Mute | 每轨取本轨 Mute 或有效归属组 Mute，保留 Mute 对 Solo 的最终否决 |
| 全项目没有有效组 Solo | 保持逐轨 Solo |
| 存在任一有效组 Solo | 仅所有有效 Solo 组的成员写 Solo（包括已静音成员）；旧轨道 Solo 不取并集 |

例：A、B 同组开 Solo，A 自己 Mute，独立 C 自己 Solo。原来只听 B。迁移成 A、B Solo，A Mute，C 不 Solo，仍只听 B。如果旧组全被 Mute，也不能把 Solo 候选清空而放出 C。**只保证转换时**，不能事后还原已不存在的“先关组再露出旧轨道 Solo”两层记忆。

核对 [§16.7.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md) 和 [ProjectPresentationCodecV4](../../src/midora-core/Midora.Persistence/ProjectPresentationCodecV4.cs) 的实际多版本入口。旧版无监听、旧轨/组、失效组、空工程、可省略视图区、单成员警告逐案测。新写出不再承载有效组开关；比较兼容写空组集和版本化调整，不假设必改音乐格式。打开不自动覆写，迁移提示、显式保存、Save Copy 不替原件消账，坏视图不妨碍音乐加载。

### CW7b · 运行、交互与合验

- 从 [主会话](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 的 `SetSharedGroupMonitoringState` 到 [轨道头](../../src/midora-desktop/Midora.Desktop/MainWindow.TrackHeaderCommands.cs)、[关系变更](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.TrackCommands.cs)、轨道头展示、播放候选和 Reset 全链检查。只保留轨道位。组状态由真实成员各自相应位推导，不拿“实际没声音”当 Mute；[Q-CW25](06-Decisions.md#q-cw25)、[Q-CW27](06-Decisions.md#q-cw27) 解决半选和多选。按 Usage/Root 身份找全成员，不以相邻行推断，含非连续 Fixed、无音符成员，排除 Conductor。
- 拆组、迁出、并入、整组换地址不产生一层隐含状态。单轨按钮、所选轨批量操作、组命令和 Reset 各自边界明确；强制覆盖的只是指定开关。复制/删除/撤销重做沿用监听不随音乐回放，不复活已删除的开关。Arrangement、Segment 的 Tracks 侧栏、重开项目展示一致。
- 同一动作冻结一份成员和目标位，计算最终可听集合并一次下发，失败还原，不能循环触发 N 次播放重建。保留 [GP6 监听交接](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md) 的共享控制、精确停音、兄弟轨不断音、恢复和热缓存规则；全静音也不丢有效非音符。旧→新对照听到的来源和控制命令，不只比较按钮颜色。编译、独立导出轨选择、渲染、音乐 Modified 和 Undo 历史不受影响。

**开工衔接：** 上述条款外，交叉核对 [§11.5](../Midora-SRS-Initial-Release-v0.1/11-Logical-Tracks-Segments-and-Arrangement-Semantics.md)、[§23.4、§23.13](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md)、[§20.18.4 监听](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[INV-011/060/091/132](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 与[桌面规则 §7.24](../rules/desktop.md)。新的可听选择和迁移先记 ADR，再同步实际受影响的主管条款及规则引用。独立复验 [UAT-CW-07](07-Verification.md#uat-cw-07)，不并入延期中的 VI-f 性能项目。
