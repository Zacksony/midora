# 下一批开发：主题执行计划与验收批次总索引

更新：2026-12-21。状态：**A1～A4b 及已归档追加修订、B1、B2 已验收；B3 已实施，人工与自动证据分列；[C1](06c-Multi-Instance-Foundation-C1.md) 已实施 C1a～d，综合验证见 §18；[C2](06d-Multi-Instance-and-Basic-Clipboard-C2.md) 隔离候选已通过两项人工验收；[C3](06e-Complex-Clipboard-and-TPQN-C3.md) 已完成 C3a～C3e 内部命令与 C3f 隔离候选接线，UAT-C3 两项通过；C3g、C3h 各三项人工验收均通过；[C4](06h-Multi-Instance-Stability-and-Rollout-C4.md) 已实施 C4a～C4e，普通版 UAT-C4-01.a～d 全部通过，[VM-07 为非阻塞验证缺口](06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)；逻辑参数写入约束继续延期** 。A2b/A3/A4a/A4b 实际工程门分别见 §10/§11/§12/§13；B1 见 §15；B2 见 [06](06-Workspace-State-Persistence-B2.md)；B3 见 [06b](06b-Workspace-State-Restore-B3.md)。阶段 D [R04／OPEN](#open-handoff) OPEN-a／b 已实施，UAT-OPEN-01.a～e 全部通过。 [R30／TRACK](#track-handoff) 保留 Segment Tab，上层可管理同轨多个段，不另开轨道页；[七阶段、三轮验收](05b-TRACK-Delivery-and-Acceptance.md#sequence)，[TRACK-a 已实施](05c-TRACK-a-Implementation.md)，[TRACK-b 已实施](05d-TRACK-b-Implementation.md)，[第一轮联验](05b-TRACK-Delivery-and-Acceptance.md#uat-1) 8 项已通过；[TRACK-c 已实施](05e-TRACK-c-Implementation.md)、[TRACK-d 已实施](05f-TRACK-d-Implementation.md)，[第二轮 6 项联验](05b-TRACK-Delivery-and-Acceptance.md#uat-2) 已通过，[段条细节](05b-TRACK-Delivery-and-Acceptance.md#strip-polish) 已通过，[默认缩放和蓝框](05b-TRACK-Delivery-and-Acceptance.md#strip-viewport) 已通过。[TRACK-e](05g-TRACK-e-Implementation.md)、[TRACK-f](05h-TRACK-f-Implementation.md)、[TRACK-g](05i-TRACK-g-Implementation.md) 已实施，[第三轮 7 项](05b-TRACK-Delivery-and-Acceptance.md#uat-3) 已全部通过。

本目录按用户要求将32项需求拆为9份主题执行文档，临近实施时补齐具体代码落点、样本、验证入口及预算冻结方式。**工程子任务数不等于用户验收轮数** 。A1～A4b 的归档见 §8～13；B1 的前序文档细化见 §14，实施交接见 §15。C4 普通版验收与遗留验证项见 §18。

## 1. 文件分工与事实来源

| 层次 | 入口 | 职责 |
|---|---|---|
| 原始要求/优先级 | [00需求总表](../00-Overview-and-Delivery-Plan.md) | R01～R32的范围、原优先级、全局依赖，不因拆任务改写需求。 |
| 具体问答 | [04唯一问答文档](../04-Decisions-and-Preparation.md) | 保留原问题、推荐、用户原答和后续追问；空白/推荐不是批准。 |
| 已定结论导航 | [05 Q1/Q2归并](../05-Decision-Summary-and-Q2-2026-09-14.md) | 104项决定的归纳与被后续答复取代的历史推荐，不能代替原答。 |
| 源码调查 | 上级 [01](../01-Interaction-and-Display.md)、[02](../02-Instrument-Changes-and-Lanes.md)、[03](../03-Multi-Instance-and-Workspace-State.md) | 已确认源码现状、候选原因与正式规格待改清单；未运行不称复现。 |
| 执行与验收 | 本索引及下列9主题 | 子任务、工程依赖、完成证据、人工批次；不再复制第二套答卷。 |

实施仍先读仓库AGENTS、SRS目录/第22章及相关章节。用户已批准的新要求与现行SRS需要衔接的，必须在对应正式切片同步规格/ADR后落代码；本规划不冒充SRS已经修改，不把既有代码缺陷当新需求。新发现若确实需要改变可听结果、兼容性或工作流，回04追加可独立理解的具体问题，不静默决定。

## 2. 主题索引与32项覆盖

| 主题文档 | 覆盖R-ID | 原优先级 | 细化程度/交付批次 |
|---|---|---|---|
| [01 通用UI与基础编辑](01-Common-UI-and-Editing.md) | R05、R13、R14、R16、R17、R23、R24、R25、R26 | P0/P1 | 原清单及全部返修人工通过；归档见报告 §7.3 |
| [02 乐器变化点与统一选择器](02-Instrument-Changes.md) | R27 | P0 | A2a、A2b 全编辑／List 及 Inst. 交互返修人工通过；保留未跑工程门 |
| [03 Lane Tabs与事件显示](03-Lane-Tabs-and-Event-Display.md) | R28、R12、R29 | P1/P2 | R28/A2b 全部人工通过；A4a 原清单大体通过，Lines 范围／开关返修验收通过；样例已自动验证，逻辑参数约束强化延期，证据/缺测见 §12 |
| [04 手势与浮动工具](04-Gestures-and-Selection-Tools.md) | R18、R19、R20、R21 | P1；R20为P2 | A3 主清单及局部返修全部验收通过，见 04 §5。R20因关联而合并，不改变优先级 |
| [05 工作区状态与轨道导航](05-Workspace-State-and-Track-Navigation.md) | R06、R07、R30 | P2；R30为P3 | B1、B2 已验收；B2 任务记录见 [06](06-Workspace-State-Persistence-B2.md)；B3 细化见 [06b](06b-Workspace-State-Restore-B3.md)；R30 三轮及[坐标追加验收](05b-TRACK-Delivery-and-Acceptance.md#strip-coordinates)已通过，见 [05a 决策](05a-Segment-Tracks-TRACK.md#track-final)、[05b 实施与验收](05b-TRACK-Delivery-and-Acceptance.md#sequence) |
| [06 多实例与共享剪贴板](06-Multi-Instance-and-Clipboard.md) | R01、R04 | P2；R04为P3 | [06c C1](06c-Multi-Instance-Foundation-C1.md) 四个内部增量，无独立人工轮；[06d C2](06d-Multi-Instance-and-Basic-Clipboard-C2.md) 四个内部增量、一次双窗口验收；[06e C3](06e-Complex-Clipboard-and-TPQN-C3.md) 六个内部增量、一轮两项通过；[06f C3g](06f-Command-Focus-and-Region-Highlight-C3g.md)、[06g C3h](06g-Logical-Clipboard-Time-Conversion-C3h.md) 各一轮三项通过；[06h C4](06h-Multi-Instance-Stability-and-Rollout-C4.md) 五个内部增量，一轮四项人工验收通过；[06i R04／OPEN](06i-Unified-File-Opening-OPEN.md) 已实施第一步，第二步后合验五项 |
| [07 模板、标尺与编译反馈](07-Template-Timeline-and-Compile-Feedback.md) | R15、R22、R31、R32 | P2；R22为P3 | A4b 及新增手柄/编译提示、Template 标签/圆角柔化全部验收通过，见 §13 |
| [08 连续跟随与琴键染色](08-Playback-Follow-and-Key-Highlights.md) | R10、R11 | P3 | 后续独立性能门；FOLLOW、KEYCOLOR |
| [09 窗口、菜单、快捷键与动效](09-Window-Menus-and-Effects.md) | R02、R03、R08、R09 | P3；R02为P4 | 条件化后续；WINDOW、MENU、HOTKEY、FX |

32项各有一个主要归属，无整项遗漏；交叉主题只引用接口和回归，不另造重复实现。优先级仍为P0=7、P1=7、P2=9、P3=8、P4=1。

## 3. 近期默认执行与人工验收安排

已完成验收顺序为 **A1 → A2a → A2b → A3 → A4a → A4b → B1 → B2** ，含各次明确验收的追加修订。B3 的用户确认和自动复验分开记录，[C1d 持久音乐槽与综合验证](06c-Multi-Instance-Foundation-C1.md) 已实施，C2a 仅在独立工程宿主实施，C2b、C2c 已实现应用层正式载荷、事务和工作区接缝，C2d 独立候选已通过 UAT-C2-01／02，当时未切换普通入口，当前见 §18。该顺序不是要求所有无关小项严格串行；共享文件和事务语义集中整合。

| 人工批次 | 内部任务 | 本次验收只关心 | 清单量 |
|---|---|---|---|
| A1 | T-UI-01～09 | 常规UI、列表/下拉滚动、模板外创建、Clamp与焦点 | UAT-A1，9项 |
| A2a | T-IN-01～07 | 完整安全的包装单点、选择器/Initial State/500ms试听 | UAT-A2a-IN，6项 |
| A2b | T-IN-08～10＋T-LANE-01～08 | 包装全编辑与List、Lane Tabs/目录/计数/显隐集成 | UAT-A2b-IN 6项＋UAT-A2b-LANE 6项，**同一轮** |
| A3 | T-GEST-01～09 | 右键/绘线形态/指针/浮动工具/捕获出界 | UAT-A3，10项 |

近期是36个内部任务、4轮人工验收、37个主检查场景；场景可覆盖多个R-ID，工程边界/压力/故障注入不交用户逐条重复。数量是当前规划，不是不得拆合的硬上限：实施中若风险/依赖变化，需要在本文说明拆合原因，保持原任务ID和需求覆盖。

### 3.1 近期不得越过的门

- A1不等待新手势才能修R14。先修现行创建路径；A3迁移绘线后补同一回归，不让用户重复整轮。
- A2a对已暴露的raw/owner编辑必须先保证包装关联与事务最终态一致；不能把基础完整性拖到A2b。A2a只是安全垂直切片，不声称R27全范围完成。
- A2b两个主题是一个集成验收包，不让用户分别重复测同一选择器/事件链。Lane目录计数不能为显示精确数字阻塞UI扫描全轨。
- A3不删除共享Draw、不拆两套主ToolMode；只增加数值区绘线子形态。B尚未交付时只报告已实现会话行为，不声称新状态已保存重开。
- A3 框选 Ctrl 键的文码差异已核实：ADR-UI-023 已明确批准 Ctrl/Shift Add、Alt Remove、Ctrl+Alt Toggle；实现沿用已批准键义并同步旧 SRS 简表。见 [04 §2](04-Gestures-and-Selection-Tools.md)，不依靠测试或源码自行批准新键义。
- P0 R27不能因体量大被低优先级外观项持续后移。局部失败是否拆出要按安全可独立性判断，不能把“交了部分UI”写成整项完成。

## 4. 后续依赖与待细化批次

| 后续主题 | 真正的前置 | 不必等待/不能省略 |
|---|---|---|
| A4a数值显示/阶梯线 | R28目标身份/目录、既有有界编辑；R12显示/raw分层合同 | 不改Project Mapping/raw语义；与A4b可独立验收。 |
| A4b模板/标尺/Fit/进度 | 各自共享基础稳定、相应性能基线 | R22低优先级可顺带，不拖住P2；R31性能不合格可按已批准条件暂缓。 |
| B1状态所有权 | R28的target/显隐/轴归属、A3工具字段合同，现已具备 | 见主题05 §3～8的源码复核、字段表、10子项/6检查；不必等R30，先会话共享/释放，不提前写新格式。 |
| B2/B3保存与恢复 | B1；B2 的 schema 3 codec、预算、原子保存合同；B3 的 schema 4 导航、懒激活与恢复 | 不能持久化 runtime 资源；音乐加载不被坏视图区阻塞；回归现有迁移副本保护。B2 已实施并完成 UAT；B3 已完成 schema/导航实现，真实 WPF、损坏注入和资源压力门仍见 [06b](06b-Workspace-State-Restore-B3.md)。 |
| [C1 多实例基础](06c-Multi-Instance-Foundation-C1.md) | D-MI01～06、启动/保存/共享资源审计、B2/B3 保存合同 | T-MI-01～06 分四步；同文件、临时目录、配置与额度、单槽并发通过后才能在 C2 开放多窗口。 |
| [C2 独立窗口与基础共享](06d-Multi-Instance-and-Basic-Clipboard-C2.md) | 已核对 C1 证据，D-MI07.a 已选 A | T-MI-07／08，C2a～d，16 项工程检查＋UAT-C2-01／02 同一轮。C2a～C2d 已实施，01／02 均已通过。 |
| [C3 复杂对象与跨 TPQN](06e-Complex-Clipboard-and-TPQN-C3.md) | C2 正式对象合同、复杂包装接口接 R27 | T-MI-09～11：快照 → 事件与参数 → 乐器 → 片段与轨道 → 换算 → 统一入口；逐对象补齐能力并验并发与失败后态，不能推迟到 C4。 |
| [C3g 命令区域与高亮](06f-Command-Focus-and-Region-Highlight-C3g.md) | C3f 路由、D-MI10.a～c | T-MI-13：输入目标、区域标识、快捷键和失效恢复，独立于时间换算。 |
| [C3h 跨 TPQN 逻辑整轨](06g-Logical-Clipboard-Time-Conversion-C3h.md) | C3g、D-MI11.a～g、规格变更确认 | T-MI-14：依赖投影、时间风险、整批事务与大规模验证。 |
| [C4 综合稳定性](06h-Multi-Instance-Stability-and-Rollout-C4.md) | C1 复核、C2 与 C3a～h；[D-MI12](../04-Decisions-and-Preparation.md#c4-questions) 已答 | T-MI-12a～e：先核基线和故障，复验多进程与长会话；满足前置门后才同次切普通入口，不自动发布。 |
| [R04／OPEN](06i-Unified-File-Opening-OPEN.md) | C4e 已启用；[D-OPEN02.a～e](../04-Decisions-and-Preparation.md#open-questions) 已确认 | OPEN-a 已统一打开事务并分流启动参数，OPEN-b 已接通主窗口拖入，[UAT-OPEN-01.a～e](06i-Unified-File-Opening-OPEN.md#uat-open) 全部通过。不依赖其他 D 主题。 |
| [R30／TRACK](05a-Segment-Tracks-TRACK.md#track-final) | 08.a～j、[09.a／b](../04-Decisions-and-Preparation.md#track-final-questions) 已归并；保留 B1～B3、C3g／h、OPEN 约束 | Tracks、同轨整段变换、结束手柄；下方不跨段选子对象，[TRACK-a 已实施](05c-TRACK-a-Implementation.md)，[TRACK-b 已实施](05d-TRACK-b-Implementation.md)，[第一轮联验](05b-TRACK-Delivery-and-Acceptance.md#uat-1) 8 项已通过；[TRACK-c 已实施](05e-TRACK-c-Implementation.md)、[TRACK-d 已实施](05f-TRACK-d-Implementation.md)，[第二轮 6 项联验](05b-TRACK-Delivery-and-Acceptance.md#uat-2) 已通过，[段条细节](05b-TRACK-Delivery-and-Acceptance.md#strip-polish) 已通过，[默认缩放和蓝框](05b-TRACK-Delivery-and-Acceptance.md#strip-viewport) 已通过。[TRACK-e](05g-TRACK-e-Implementation.md)、[TRACK-f](05h-TRACK-f-Implementation.md)、[TRACK-g](05i-TRACK-g-Implementation.md) 已实施，[第三轮 7 项](05b-TRACK-Delivery-and-Acceptance.md#uat-3) 已全部通过。 |
| FOLLOW、KEYCOLOR | 各自冷/热对照性能门 | 五类跟随与三类琴键矩阵分开，组合再测；性能不合格可暂缓。 |
| WINDOW、MENU、HOTKEY、FX | OS能力、用户其余图标、命令键表、正式发布稳定等各自条件 | 不阻塞近期音乐编辑。新按钮涉及的既有焦点/快捷键回归不能等HOTKEY才测。 |

不预先固定整个大需求必须几阶段完成。后续主题进入前在其文档内补“实际文件/测试入口、每轮清单、资源预算与证据路径”，再更新本索引的轮次数。B1 已完成展开、实施并通过人工验收；B2 已完成 schema 3、分区 Save/Restore、坏 section 隔离和保存省略诊断，实际测试及未测项见 [06](06-Workspace-State-Persistence-B2.md)；B3 的任务、恢复顺序、懒激活、自动门和 UAT 已细化在 [06b](06b-Workspace-State-Restore-B3.md)，恢复并发预算仍待对应实验冻结，不能把待测矩阵当成实测。用户已确认的需求不因计划细化重新提问；工程参数不能甩给用户估算。

## 5. 每个子任务的共同工程验证门

这些门适用于每个相关增量，不是最后统一补测。按实际风险选择覆盖：文本/样式小改不强制重跑整个编译器；涉及source/顺序/保存/并发时不能跳过对应严格门。

| 门 | 需要留下的证据 | 不通过时 |
|---|---|---|
| EG-01 需求/基线 | R/D→输入/输出/边界/失败/持久化归属/非目标；当前git状态、源码基线、相关SRS/ADR；候选原因和已复现分开。 | 缺关键行为依据先消歧，不按旧推荐或源码方便性实施。 |
| EG-02 正确性 | 对旧问题稳定失败的回归；新能力golden/性质测试；三种宿主、全部实际命令入口、精确碰撞、Selection后态/Undo前态。 | 不把少量对象可用推成百万对象正确；失败需定位/修复/重测。 |
| EG-03 事务/生命周期 | 取消、失捕获、owner删除、旧revision、关闭/切Tab、异常/资源不足；source/presentation/clipboard各自原子发布。 | 不能部分提交、复活旧选择、清掉别人新槽、留下无限任务/引用。 |
| EG-04 有界性能 | 同机/样本/设置的前后冷暖时间、p50/p95/p99、首内容/最长UI停顿、GC分配/heap/进程树内存、spill/队列/关闭释放。 | 确认退化原因与影响，不用单次平均值掩盖冷区/尾延迟，不以无界内存换取速度。 |
| EG-05 格式/正式消费者 | 按风险验证旧项目重开/迁移副本/Save Copy/损坏隔离、Full/Incremental等价、canonical/source trace/MIDI顺序、试听所有权。 | UI展示/名称/隐藏Tab不得改变声音；格式和公共协议有ADR/schema/golden方可交付。 |
| EG-06 集成/人工交付 | 构建及实际运行命令/结果、真实WPF而非仅ViewModel证据；小清单、已知限制和待验收项。 | 未跑标未跑；用户粗验通过不自动覆盖未测平台/边界。 |

### 5.1 性能实验安全与可比性

- 基线优先沿用`9KX2 18 Million Notes.mid`、MIDI Out #23密集段及40万/百万选择；每次实际运行先确认用户授权样本与文件存在。合成数据覆盖空/1/10、稀疏/密集/跨页、极端Tick和重复，不能只拿大样本测平均。
- MIDI→Logical→SubVoice、冷首用与同位置重复要分别记；页面/视图/后台编译的工作集不可混成一条“命令耗时”。明确计时含不含准备、Selection、刷新及取消回收。
- 记录现有有限内存预算，新增buffer/索引/快照需写容量、增长规则、spill/淘汰/释放时机；预算通过实验冻结，不在本规划编造耗时或收益目标。
- 进程树内存接近9 GiB或出现持续失控趋势时停止探针，避免系统分页假死；**9 GiB是实验安全警戒，不是产品合格预算** 。同机内存余量不足时更早停止。
- UI不得同步冷解码/全轨计数；预览按现有共享路径、局部失效和有界后台任务实现，不恢复已经否决的多层陈旧Piano图像。
- 不主动改音频后端；R27试听及播放中UI相关实验仍需确认无所有权冲突、卡音/underrun回退。未做听感验收不写“声音完全通过”。

## 6. 状态、验收与返修方式

每个任务使用稳定ID，不因移批重编号。建议状态：`未开始 → 实施中 → 自动验证通过 → 待人工验收 → 验收通过`；另记`阻塞/返修中/暂缓`。工程任务无需人工检查的，可在其所属批次通过时关闭，不让用户逐个签字。

每轮交付时在主题文档追加一份记录：

| 字段 | 必填内容 |
|---|---|
| 本轮范围 | 批次、T-ID、R/D、完成与未完成项，实际基线/差异/证据文件。 |
| 自动验证 | 命令、环境、样本、结果；失败/未跑单列，不用计划替代结果。 |
| 性能 | 同条件前后对照、冷暖/资源峰值、取消与关闭释放；无测量则明确无数据。 |
| 人工清单 | 使用本目录UAT-ID；准备好小项目/说明，给操作步骤和可观察预期，避免要求用户创造复杂前置。 |
| 用户结果 | 保留用户原反馈；通过/失败/未测分别记，失败关联回归测试与修复T-ID。 |
| 下一步 | 只推荐下一批或阻塞处理；提交/推送/发布按该次用户明确授权执行。 |

一次人工验收覆盖同批多个子任务，减少切版本和准备样本的成本。返修只给失败项及必要邻接回归，不重发已通过全表；若底层共享改动确实扩大风险，说明追加检查原因。交付清单统一编号，避免“第3项”在换表后失去含义。

## 7. 原规划交付记录（历史）

已建立9主题、近期4个人工批次及其详细工程任务。后续B/C等阶段只记实施门和验收骨架，未固定全部日期或最终轮数。文档维护保留原32项优先级、Q1/Q2原答和未准备条件。

建立本规划时的验证仅针对文档：检查覆盖/编号/链接、原答未变及工作区修改范围；当时没有产品构建、自动化UI、音频或性能运行结果，产品状态全部未开始。该历史记录不代表下节最新进度。

本轮文档检查结果：32个R-ID主要归属各一次，优先级计数不变；93个工程任务ID与69个人工检查ID无重复（含后续轮廓），其中近期36/37项与上表一致；整套16份规划文档的120处相对链接/锚点有效。上级01～04相对本轮开始内容未变，Q1/Q2原问题与原答完整保留；新文档粗体空格/行尾空白单独检查，已跟踪差异通过`git diff --check`。本轮只新增10份执行Markdown并更新上级00/05入口，保留此前尚未提交的Q2归并改动。

## 8. 最新实施记录：A1

2026-09-14，基于干净的 `5deaaceb` 实施 T-UI-01～09 / 9项R。已同步对应SRS；没有改原问答、版本、音频后端或Project格式。Release构建、Presentation/桌面全套及核心相关回归通过；含真实WPF路由/布局、有界40万/百万事件与验收工程保存重开。完整9KX2 UI冷热统计、实机多DPI和听感未运行，均在报告明确保留，不以局部测试代替全部验证门。

原 UAT-A1 9 项、报告 §6 返修及两种 Segment 的 Add Lane 焦点补齐均已获用户通过，记录见 [报告 §7](../../desktop/Midora-A1-Common-UI-and-Editing-Implementation-2026-09-14.md#7-segment-add-lane-焦点遗漏补齐)。本次按用户要求提交、推送完整 A1 成果，不本地发布。下一默认批次为 A2a，未在本次启动。

## 9. 最新实施记录：A2a

2026-09-14，基于 `7b4866d0` 接入统一乐器选择器、Event Instrument/SubVoice Initial State、MIDI Segment/SubVoice Inst. 单点及独立 preset audition。源关联与音乐值分离，当前 writer 升为 Format 4；Format 1/2/3 仍读并沿用确认＋永久副本后原子覆盖的迁移流程，应用版本仍为 `1.0.0-dev`。

工程证据与缺测：[A2a 报告](../../desktop/Midora-A2a-Instrument-Changes-Implementation-2026-09-14.md)；任务逐门对照：[计划 02 §7](02-Instrument-Changes.md#7-a2a-实施记录2026-09-14)。已有合成数据、真实 WPF 模态/受控 DPI、持久化／播放控制器回归及真实 9KX2 数据层探针；真实 BASS 听感、全 UI 帧时序、百万包装及完整交叉压力门未完成。不能写成所有工程门通过。

本轮人工入口 **UAT-A2a-IN-01～06** 已获用户整体确认通过，原答与归档见 [A2a 报告 §8](../../desktop/Midora-A2a-Instrument-Changes-Implementation-2026-09-14.md#8-人工验收归档2026-09-14)。A2b 包装全编辑、List 及 Lane Tabs 没有提前实施；R27 未完结。实施轮未提交；本次仅记录验收并按用户要求提交／推送，不本地发布或使用 computer-use。未跑工程门保持原记录，不因为用户整体通过而改成自动验证通过。

## 10. 最新实施记录：A2b

2026-09-14～15，基于干净 `10afe2e9` 实施 T-IN-08／09 与 T-LANE-01～07；T-IN-10／T-LANE-08 汇总功能回归、实际 WPF 布局及大样本记录，尚有明确列出的扩大压力门未穷尽。完整实现、预算、测量和缺测见 [A2b 报告](../../desktop/Midora-A2b-Instrument-Changes-and-Lane-Tabs-Implementation-2026-09-14.md)。

Instrument Change 包装全编辑、特殊 List 行与三类宿主的 target Tabs／目录／准确计数／独立纵轴已经接入；仅一个活动画布。保留 Format 4、A2a 音色选择器与 raw 能力，不改变 Compiler 音乐语义、音频后端、A3 手势或 A4 数值显示。已同步 SRS §8.55.4、§18.2.5/7/8、§18.4.2 和 INV-120。

用户先确认除 LANE-02 外整体验收通过，随后以“验收通过。记录、提交、推送。”确认 LANE-02 及五项交互返修通过。**UAT-A2b-IN-01～06、UAT-A2b-LANE-01～06 全部通过** ，原答与返修归档见 [报告 §8.3](../../desktop/Midora-A2b-Instrument-Changes-and-Lane-Tabs-Implementation-2026-09-14.md#83-人工验收归档2026-09-15)。原工程缺测仍保留；本次按用户要求记录、提交／推送完整 A2b 成果，不启动 A3，不使用 computer-use，不生成 dist。

## 11. 最新实施记录：A3

最终局部修订见报告 §8：15 DIP 浮动图标 / 27 DIP 居中按钮；有选区时空白右击使用完整选区菜单；标尺原生菜单清除上次内容点击偏移。用户已以“验收通过。记录、提交、推送。”确认通过，UAT-A3-01～10、R01～R06 均完成，原答见报告 §9。本次只归档并提交、推送，不启动 A4/B，不本地发布。

2026-09-15，基于干净 `e4db96b` 实施 R18～21 / T-GEST-01～09：取消右双击切模式；右键即时菜单/右拖框选；共享 Draw 下独立绘线形态；Ctrl+ruler 编辑指针；跨模式 13 个常驻浮动命令及共同拖动/两端 Resize；世界坐标与持续边缘滚屏。包含 Inst. 固定 y 包装视图的适用分支，不扩展只读 All Tracks。

首次交付已同步 SRS §18/§20、INV-097/098 与 ADR-UI-045；本次返修按用户明确要求同步 Note Copy pitch 越界规则。Project Format 4、音频与原问答不变；工具跨重启保存仍属于 B。真实 WPF 模板、捕获、冷菜单取消、全部 Presentation/Desktop 回归及合成规模测量见 [A3报告](../../desktop/Midora-A3-Gestures-Implementation-2026-09-15.md)。完整 9KX2 整机帧时序、多 DPI 实机视觉、音频听感和所有故障交叉组合未跑，保留工程缺测。

首轮用户确认 UAT-A3-01～08、10 通过，09 进入返修；随后增加内置名称栏、Deselect All，统一三种 Note Copy pitch 越界丢弃，并继续完成以下视觉及菜单修订。局部清单和最终勾选结果见 [04 §5](04-Gestures-and-Selection-Tools.md#5-收尾与风险记录2026-09-15)。各实施轮未提交、推送或本地发布；本次最终验收后按用户明确要求归档提交。

后续视觉修订：用户将浮动图标明确调为 16 DIP，并指定 Pin/左右边界/Move 图标；普通与 Inst. 统一最多三行按钮区，Deselect All 移到第一行末尾。只更新局部清单 R01/R02；编辑与上一轮 Copy pitch 修复保持，记录见 [报告 §6](../../desktop/Midora-A3-Gestures-Implementation-2026-09-15.md#6-浮动工具紧凑布局修订2026-09-15)。

后续视觉修订（历史）：共享菜单图标空间改为独立 20+8 DIP，浮动按钮收紧为 28 DIP、图标为 16 DIP 且隔离时间线 Aliased 进行平滑渲染；三行/命令/音乐语义保持，参见报告 §7。最终尺寸及菜单规则由 §8 取代，验收已在 §9 归档；这些历史中间尺寸不代表当前实现。

## 12. 最新实施记录：A4a

2026-09-15，基于 `59bf911` 完成 R12 指定 CC 友好数值与 R29 三宿主辅助阶梯线的产品实现。六项原人工检查见 [计划 03 §6](03-Lane-Tabs-and-Event-Display.md#uat-a4a--显示域与阶梯线后续-p2共-6-项)，2026-09-17 用户确认“大体全部验收通过”。自动证据/性能/限制见 [A4a 报告](../../desktop/Midora-A4a-Event-Display-Implementation-2026-09-15.md)；不宣称原计划中的全部极端故障与长期压力矩阵已完成。

Event 工具 profile/numeric contract 升至 v2，Mapping ABI、Project Format、原始音乐值和音频不变。已同步 SRS 与 INV-121/122。没有新增待决定语义，没有改写用户原回答；本轮不提交/推送/发布、不启动 A4b/B/C。

2026-09-17 验收后明确修订：除 Vel.／Inst. 外全部 Lane 的位置辅助线、Appearance 全局开关，见 D-STEP05；并修正 A2b 样例生成器漏设 Step 导致的 8 条 MIDORA1316。已保留原项目并另存修正版，未放宽验证。局部复验及本轮证据见 [跟进记录](../../desktop/Midora-A4a-Acceptance-Followup-2026-09-17.md)。

用户随后明确确认 Lines 优化验收通过，要求记录、提交并推送；逻辑参数独立类型／统一集合写入约束强化按 `DEFER-LPARAM-01` 延期。本次只做验收归档和 Git 检查，保留既有 2514 项全量回归、定向测试与工程缺测记录；不重新运行产品测试、不本地发布、不自动启动下一阶段。

## 13. 最新实施记录：A4b

2026-09-17，基于已提交 A4a 的 `87ba50ab`，实施 R15/R22/R31/R32，任务门见 [计划 07](07-Template-Timeline-and-Compile-Feedback.md)。SubVoice 模板尾手柄共享合法下界摘要和正式 Undo 命令；小节标签全局锚定；Compile 显示实际阶段/可靠阶段百分比；All Tracks 只在首次有效布局做整数设备像素适配。无 Project 格式、音频语义或 logical-parameter 类型变更。

实现、自动测试、编译反馈开销、WPF 实测与未测平台分别记入 [A4b 报告](../../desktop/Midora-A4b-Template-Timeline-Feedback-2026-09-17.md)。用户已明确确认 **UAT-A4b-01～05 全部验收通过** 。随后的 Loop/Pre-Roll 手柄、手柄右键编辑、ruler 直接添加、编译黄字/旋转提示、Template 蓝色标签和四种手柄圆角柔化也已分别获明确验收，见 [追加记录](../../desktop/Midora-A4b-Marker-Editing-Followup-2026-09-17.md)。

2026-09-18 验收收尾：按用户明确要求记录、提交和推送 A4b 全部成果。本轮不重跑产品测试，保留各实施轮实际证据、两处完整绘图回归性能断言波动及独立复测结果，不声称完整回归单次全绿。B/C 未启动，DEFER-LPARAM-01 继续延期；不本地发布。

## 14. B1 前序文档细化（历史记录）

2026-09-18，以已提交 A4b 的 `caf8cec` 为基线，按用户“按照建议写入文档”细化 [主题05](05-Workspace-State-and-Track-Navigation.md)。本轮只读源码、维护计划，不启动产品开发；原 Q1/Q2 问题和回答未改写，无需重新开放已确认白名单/所有权决定。

- 原 `T-STATE-01～03` 展开为10个稳定子项：01a～01c、02a～02c、03a～03d；B1 仍一次整体人工验收，保留 UAT-B1-01/02 并补齐到06。
- 明确 Track 共用与 Segment/SubVoice 局部状态、无记忆默认、关闭与删除的区别；共享偏好不共享拍号上下文，普通视图 revision 不连带使 Onion/All Tracks 内容失效。
- 给出 B2 Freeze/Restore/保存基线、B3 懒激活及未来 C 同文件协调边界；B2 实施后 writer 已升为 schema 3，B3 任务已在 [06b](06b-Workspace-State-Restore-B3.md) 细化但仍未落地。
- 自动正确性、真实 WPF、资源释放与冷暖性能门分列；预算按实验冻结，不把工程数值变成用户问卷，也不为了轻量记忆保留 VM/source/页/位图。
- R30/其他低优先级任务及 DEFER-LPARAM-01 不夹带实施。本轮无产品测试或性能结果，不提交、推送、本地发布。

## 15. B1 实施与验收归档

用户随后明确授权“实施 B1”。[主题05](05-Workspace-State-and-Track-Navigation.md) 的 T-STATE-01～03 共10个子项已实现并通过用户整体验收，新增会话轻量状态、同轨通用设置/每 Segment 局部状态、SubVoice 隔离、关闭/删除/转轨与正式转换 ID 衔接。SRS 会话条款与 Onion 目标删除边界同步；音乐文件 Format 4 保持不变，B2 后 presentation writer 为 schema 3。提交 `a6ac12a` 已推送。

[B1 实施记录](../../desktop/Midora-B1-Workspace-State-Implementation-2026-09-18.md) 集中列出自动验证、同机 `caf8cec` 对照、状态预算与 UAT 工程；人工 UAT-B1-01～06 已全部通过。B2 已在 [06-B2 执行文档](06-Workspace-State-Persistence-B2.md) 中实施并记录自动测试，且 UAT-B2-01～06 已全部通过；B3 仅完成任务细化，代码实施和 UAT 尚未开始，不自动发布。
> B3 状态更正（2026-09-20）：本轮已重新落地 schema 4 工作区导航、活动页恢复和轻量懒激活；Persistence/Desktop 构建与测试已通过。上文仍使用“未落地”的历史措辞时，以 [B3 实施记录](06b-Workspace-State-Restore-B3.md#10-b3-实施记录2026-09-20) 为准；真实 WPF、损坏注入和资源压力门仍待运行。

## 16. B3 → C1 → C2 → C3 交接（2026-12-14）

以 [B3 §10.7～10.8](06b-Workspace-State-Restore-B3.md) 为准：01～04 用户确认，05 返修后自动复验，06 沿用长会话专项；不记为六项全人工验收。已有保存流程的原地升级及永久备份已补验，C1b 已复测接入写保护后的交接。

[06c](06c-Multi-Instance-Foundation-C1.md) 已列出 C1a～d 的 6 项父任务、14 项工程验收和转入 C2 的条件。C1a 已完成规格、内部原语与试验台；[验证记录](../../coordination/Midora-C1-Foundation-Verification-2026-12-14.md) §4 已补齐两条命名管道及两项 Replace 成功路径。§5 记录 C1b 正式项目候选、写保护、外改和恢复边界。§6 记录 C1c 配置冲突、独占回收、Worker 和额度试验。§7 记录 C1d 文件协议、故障验证与 C2 交接；C1 不新增整软件人工轮，未向用户开放多实例或共享音乐槽。

[06d C2 任务细分](06d-Multi-Instance-and-Basic-Clipboard-C2.md) 按 [D-MI07.a](../04-Decisions-and-Preparation.md#d-mi07-a) 方案 A 推进。[C2a 实测](../../coordination/Midora-C2a-Window-Verification-2026-12-14.md) 记录前置核对与真实窗口、Worker 验证。[C2b 实测](../../coordination/Midora-C2b-Music-Verification-2026-12-14.md) 记录正式载荷、目标矩阵和独立进程收发。[C2c 实测](../../coordination/Midora-C2c-Clipboard-Transactions-Verification-2026-12-14.md) 记录正式事务与双端历史。[C2d 实测](../../coordination/Midora-C2d-Candidate-Verification-2026-12-14.md) 记录隔离候选与多进程负载。普通入口仍转发，[UAT-C2](06d-Multi-Instance-and-Basic-Clipboard-C2.md#uat-c2) 两项均已通过。2026-12-14 用户确认重复打开同一项目时的前台切换修复有效。不将人工验收等同于全部工程门通过。

[06e C3 任务细分](06e-Complex-Clipboard-and-TPQN-C3.md) 已按 `5aae1e2` 核对 [23 类对象](06e-Complex-Clipboard-and-TPQN-C3.md#matrix-c3)。[04 §17](../04-Decisions-and-Preparation.md#c3-questions) 8 项已逐题确认。[C3a 实测](06e-Complex-Clipboard-and-TPQN-C3.md#c3a-report) 覆盖普通 Marker 与原四类对照；[C3b 实测](06e-Complex-Clipboard-and-TPQN-C3.md#c3b-report) 覆盖独立事件、包装及逻辑参数；[C3c 实测](06e-Complex-Clipboard-and-TPQN-C3.md#c3c-report) 覆盖乐器与内部结构；[C3d 实测](06e-Complex-Clipboard-and-TPQN-C3.md#c3d-report) 覆盖同 TPQN 的 Segment 与整轨；[C3e 实测](06e-Complex-Clipboard-and-TPQN-C3.md#c3e-report) 覆盖跨 TPQN 时间换算与损失预审。[C3f](06e-Complex-Clipboard-and-TPQN-C3.md#c3f-report) 已统一隔离宿主的窗口命令，附三份可重建工程。[E01～16](06e-Complex-Clipboard-and-TPQN-C3.md#gates-c3) 逐步复验，[UAT-C3-01／02](06e-Complex-Clipboard-and-TPQN-C3.md#uat-c3) 合并一轮。普通入口切换另核对 C1 安全门和仓库约束。

<a id="c3gh-handoff"></a>

## 17. 2026-12-17｜C3 验收与 C4 前追加工作

[UAT-C3-01、02](06e-Complex-Clipboard-and-TPQN-C3.md#c3-accepted) 用户均确认通过。保留旧合同的测试预期。新增父任务使用 T-MI-13、14，不重排 C4 的 T-MI-12。[04 §18 修订 1](../04-Decisions-and-Preparation.md#c3gh-questions) 两组均已作答，按组实施、独立验收。

1. [C3g](06f-Command-Focus-and-Region-Highlight-C3g.md)：已统一乐器栏 Ctrl+V、可见区域与命令目标，已通过 [01～03](06f-Command-Focus-and-Region-Highlight-C3g.md#uat-c3g)。
2. [C3h](06g-Logical-Clipboard-Time-Conversion-C3h.md)：隔离候选已开放整轨及乐器依赖的换算、风险确认和失败保护，已通过 [01～03](06g-Logical-Clipboard-Time-Conversion-C3h.md#uat-c3h)。
3. C4 综合稳定性仍需复核 [C3f 工程门](06e-Complex-Clipboard-and-TPQN-C3.md#c3f-report) 的未覆盖项和 C1 准入，上述人工验收不代表切换日常入口。

<a id="c4-handoff"></a>

## 18. 2026-12-19｜C4 交接（普通版 UAT-C4-01.a～d 全部通过）

[06h 任务书](06h-Multi-Instance-Stability-and-Rollout-C4.md) · [四项决策，04 §19](../04-Decisions-and-Preparation.md#c4-questions) · [验证门与记录格式](06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-gates) · [UAT-C4-01](06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4)。

1. [C4a 实测及逐门交接](../../coordination/Midora-C4a-Baseline-Verification-2026-12-17.md)：冻结 Schema 原始哈希已恢复，受控复现两种残留；不能反推历史首次残留的确切原因。
2. [C4b 实测](../../coordination/Midora-C4b-Slot-Verification-2026-12-17.md)：正式载荷中断、坏槽重置、回收和多实例协议换版。区分退出瞬间和最后句柄释放，保留所有失败记录和跨账号、注销、重启缺口。
3. [C4c 实测](../../coordination/Midora-C4c-Coordination-Verification-2026-12-17.md)：跨根项目争用、交接、迁移与外改；同根缓存、实窗定位、双 Worker 与共享设置。保留平台实测缺口，不以设备测试代替长会话。
4. [C4d 实测](../../coordination/Midora-C4d-Clipboard-Verification-2026-12-17.md)：同文档、换项目和同根多进程复验、长会话与停止线验证已实施。原报告保留 12 月 17 日的证据范围。
5. [VM 补测与复核](06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)：11 项通过，含修复后的 VM-12 及 9KX2 配大型音色库双窗口并播复测。仅 VM-07（同一 Windows 账户的两个并行登录会话）缺环境。用户确认改为非阻塞、保留补测，不计为通过。
6. [C4e 实施与复验](../../coordination/Midora-C4e-Desktop-Rollout-2026-12-18.md)：已一次切换普通程序的启动、项目定位和全部音乐剪贴板入口。[工程验证](../../coordination/Midora-C4e-Desktop-Rollout-2026-12-18.md#engineering) 保留当时的手柄缓存分配断言失败。2026-12-19 已[修正计量并复验](../../coordination/Midora-C4e-Desktop-Rollout-2026-12-18.md#marker-cap-allocation)，未放宽阈值。
7. 2026-12-19 用户确认 [UAT-C4-01.a～d](06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4) 全部通过。C 专题人工验收完成，VM-07 仍保留补测。R04／OPEN 是独立批次，C4 收尾时尚未实施；进展另见 §19。

<a id="open-handoff"></a>

## 19. 2026-12-19｜阶段 D 开始：R04／OPEN

1. [06i 任务书](06i-Unified-File-Opening-OPEN.md) 承接 T-OPEN-01／02。依据 [D-OPEN01.a～d 原答](../04-Decisions-and-Preparation.md#open-original)，仅补问 [04 §20 修订 1 的 5 项](../04-Decisions-and-Preparation.md#open-questions)。5 项已答，已同步 SRS；02.a 以后续明确的四后缀为准。
2. [OPEN-a](06i-Unified-File-Opening-OPEN.md#open-a) 先统一文件请求、切换保护、项目与 MIDI 命令，补外部启动 MIDI；[OPEN-b](06i-Unified-File-Opening-OPEN.md#open-b) 再接文件拖入、反馈与内部手势隔离。两步各有[工程检查](06i-Unified-File-Opening-OPEN.md#open-gates)，只交付一轮 [UAT-OPEN-01.a～e](06i-Unified-File-Opening-OPEN.md#uat-open)。
3. [OPEN-a 工程记录](06i-Unified-File-Opening-OPEN.md#open-a-report)：已实施，启动按 `.midora`／`.zip` 读项目包、`.mid`／`.midi` 导入 MIDI。[OPEN-b 工程记录](06i-Unified-File-Opening-OPEN.md#open-b-report)：已接通拖放。
4. 2026-12-19 用户确认 [UAT-OPEN-01.a～e](06i-Unified-File-Opening-OPEN.md#uat-open) 全部验收通过，R04／OPEN 完成。其余 D 主题未排定先后。

<a id="track-handoff"></a>

## 20. 2026-12-19｜阶段 D：R30／TRACK

1. [05a §15](05a-Segment-Tracks-TRACK.md#track-final) 承接 R30（P3）。按 Segment 身份保留原页，无空轨页或同轨 Tab 合并。
2. 上层默认收起，可对同轨整段执行已有变换。上下单段右界同样限长。Arrangement 不新增双击入口。[04 §28](../04-Decisions-and-Preparation.md#track-final-questions) 已确认按位置切割，结果只选新右段。
3. 当前无待答项。08.i／j 已定上层按段记忆、presentation 统一写 5，外层 Project Format 4 不变。[TRACK-a 实施与验证](05c-TRACK-a-Implementation.md)：已接通侧栏、导航和手选洋葱皮，新增显隐／宽度本步仅会话共享；当时仍写 presentation 4，版本升级留到 g。[TRACK-b 实施与验证](05d-TRACK-b-Implementation.md)：两个入口共用轨头管理、监听与整轨命令。[第一轮 8 项联验](05b-TRACK-Delivery-and-Acceptance.md#uat-1) 已通过，[两轮侧栏与概览细节复验通过](05d-TRACK-b-Implementation.md#track-sidebar-polish)。[TRACK-c](05e-TRACK-c-Implementation.md) 已接通同轨段条、定位和独立选区。[TRACK-d](05f-TRACK-d-Implementation.md) 已接通建段、移动／复制、调边及下方本段结束手柄。[UAT-TRACK-03.a～f](05b-TRACK-Delivery-and-Acceptance.md#uat-2) 已全部通过；[追加复核](05b-TRACK-Delivery-and-Acceptance.md#strip-polish) 已通过；[03.j～k](05b-TRACK-Delivery-and-Acceptance.md#strip-viewport) 已通过。另行完成[分页缓存并发修复](05f-TRACK-d-Implementation.md#shared-store-fix)。[TRACK-e](05g-TRACK-e-Implementation.md)、[TRACK-f](05h-TRACK-f-Implementation.md)、[TRACK-g](05i-TRACK-g-Implementation.md) 已实施，[第三轮 7 项](05b-TRACK-Delivery-and-Acceptance.md#uat-3) 已全部通过。
4. [05b 实施与验收](05b-TRACK-Delivery-and-Acceptance.md#sequence) 取代 05a §1～8 旧排期。2026-12-21 用户确认[上方段条悬停坐标](05b-TRACK-Delivery-and-Acceptance.md#strip-coordinates)验收通过。R30 七阶段、三轮人工验收及追加复验完成：

| 阶段 | 范围 | 人工入口 |
|---|---|---|
| a → b | 轨头导航、洋葱皮、管理和整轨事务 | [第一轮，8 项](05b-TRACK-Delivery-and-Acceptance.md#uat-1) |
| c → d | 同轨段条、独立选区、直接操作与结束手柄 | [第二轮，6 项](05b-TRACK-Delivery-and-Acceptance.md#uat-2) |
| e → f → g | 分割与变换、剪贴、视图持久化和恢复 | [第三轮，7 项](05b-TRACK-Delivery-and-Acceptance.md#uat-3) |
