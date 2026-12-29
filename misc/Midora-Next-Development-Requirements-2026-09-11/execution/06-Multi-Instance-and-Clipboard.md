# 多实例、持久音乐剪贴板与文件打开：执行边界

更新：2026-12-19。状态：**[C1 执行计划](06c-Multi-Instance-Foundation-C1.md) 已实施 C1a 基础、C1b 项目文件所有权/安全保存、C1c 共享资源及 C1d 持久音乐槽底层，综合门见实测 §7；[C2 任务与验收](06d-Multi-Instance-and-Basic-Clipboard-C2.md) 已实施 C2a 隔离工程宿主、C2b 正式音乐载荷、C2c 编辑事务、C2d 候选接线并通过两项人工验收；[C3 计划](06e-Complex-Clipboard-and-TPQN-C3.md) 已实施 C3a～C3f 隔离候选，两项人工验收均通过；C3g、C3h 各三项人工验收均通过；[C4 综合验证](06h-Multi-Instance-Stability-and-Rollout-C4.md) C4a～e 已实施，[VM-07 未测、非阻塞且保留补测](06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)；阶段 D [R04／OPEN](06i-Unified-File-Opening-OPEN.md) OPEN-a／b 已实施，UAT-OPEN-01.a～e 全部通过** 。普通入口已启用多实例和共享音乐剪贴板，普通版 [UAT-C4-01.a～d](06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4) 全部验收通过。

入口：[执行总计划](00-Execution-Plan.md)。需求／源码依据：[03](../03-Multi-Instance-and-Workspace-State.md)；唯一原答：[04](../04-Decisions-and-Preparation.md) D-MI01～07、D-OPEN01；[D-MI08～09](../04-Decisions-and-Preparation.md#c3-questions) 8 项已答。本文件保留 C1～C4 的父任务与验收编号，不重开Q1/Q2，不承诺未经实测的协议吞吐。 [D-MI10～11](../04-Decisions-and-Preparation.md#c3gh-questions) 10 项已答。 [D-MI12.a～d](../04-Decisions-and-Preparation.md#c4-questions) 4 项已答，整个 C 专题不做旧单例版衔接。

## 1. 追踪与不扩大范围

| 维度 | 已定边界 |
|---|---|
| 需求／优先级 | R01=P2 多阶段专题；R04=P3 独立交付，复用已启用的多实例选窗，不重开 C4 |
| 输入／输出 | 冻结源修订／选择→有界完整快照→同ProgramRoot持久当前槽→目标独立原子Paste；Stable ID重新分配，不按名称猜依赖 |
| 存储 | `<ProgramRoot>\Data\SharedClipboard`完整快照／current索引；`<ProgramRoot>\.tmp\SharedClipboard`未完成准备；同ProgramRoot、同用户共享，不在外部用户目录兜底 |
| 生命周期 | 仅一个持久当前槽，不做历史库；源退出／崩溃／Windows重启后完整兼容项仍可用；显式Clear或下次成功Copy/Cut替换 |
| 原子性 | 发布失败保旧槽；Cut只在可靠发布后删源，删源失败保源，不反向回滚全局已发布槽。目标Paste独立Undo，失败不反向Undo源Cut |
| 清理／升级 | 旧非当前快照待接收lease释放才回收；当前项不按年龄删；独立协议／数值契约／能力版本，兼容继续、不兼容明确拒绝、不自动删未知文件 |
| 同文件保护 | 一个项目文件一个可写会话；不同安装目录也不能绕过文件身份保护；保存检测外部修改，明确取消／Save Copy／确认备份后覆盖 |
| 非目标 | 不做跨目录／跨exe音乐剪贴板、云同步、历史素材库或自动恢复项目；文本框保持Windows文本剪贴板，外部文字Copy不改变音乐槽 |

正式最终范围仍含全部当前可复制对象：Note、适用Event/Parameter、Segment、Track、Definition、SubVoice及现有Mapping／曲线入口。首切片同TPQN基础对象不代表全部完成；在 C3f 合同下复杂逻辑依赖仍限同TPQN，基础对象及适用Pure MIDI的跨TPQN按已确认比例与取整处理。 上述同 TPQN 限制现已由获批的跨 TPQN 规则替代，见 [C3h](06g-Logical-Clipboard-Time-Conversion-C3h.md)，不追溯改写旧验收。

2026-12-14 C1a 已同步分阶段 SRS 和 [ADR-MI-001](../../coordination/Midora-C1-Coordination-ADR-2026-12-14.md)。不得仅删 Mutex 就暴露多实例；配置、缓存、Worker 隔离仍是必要正确性门。

## 2. C1：共享安全基础（C1a～d 已实施，未签收全门，不要求独立整软件人工轮）

细分与证据清单见 [06c｜C1](06c-Multi-Instance-Foundation-C1.md)。下表保留原任务 ID；C1a 契约与试验台 → C1b 项目写保护 → C1c 共享资源 → C1d 文件槽与综合验证。C1 仍使用单实例用户入口，工程测试使用隔离的多进程宿主。

| ID | 决定／前置 | 交付 | 当轮必须通过的证据 |
|---|---|---|---|
| T-MI-01 | D-MI01/02；源调查 | 冻结实例scope、项目文件身份／可写所有权、设置与各目录owner矩阵；建立并发设计记录 | 路径别名、同文件不同ProgramRoot、活动锁与异常退出状态图；SRS准确更新 |
| T-MI-02 | T-MI-01；D-MI01.a/b | 同文件写保护、外部修改冲突和确认备份事务 | 两进程抢占、文件别名、原子替换、owner退出、来源变化、备份冲突故障注入；不会丢原文件 |
| T-MI-03 | T-MI-01；D-MI02 | 共享Preferences/Catalog/Presets/Recent协调，临时目录和Worker按实例隔离、reusable quota按同目录合计 | 设置草稿冲突、Recent合并、停止后接新配置、关闭A不杀B/删B目录、quota并发不超预算 |
| T-MI-04 | T-MI-01；D-MI06 | 单槽协议、current索引、不可变分块快照和接收lease；严格长度／类型／能力校验 | 半写、截断、解压膨胀、未知版本、任意路径／对象注入、竞争发布；不执行旧自由C#或任意反序列化 |
| T-MI-05 | T-MI-03/04 | 原子发布／Clear、旧快照安全回收、跨重启发现、协议兼容升级；确定合计磁盘／内存预算 | 发布中断、lease尚存时替换／清空、磁盘不足保旧、源退出、未知文件保留；无无限历史积累 |
| T-MI-06 | T-MI-02～05 | C1真实双／多进程工程通过门，冻结C2可调用合同 | 不只单进程mock；记录锁/回收/资源与失败矩阵。未过门不曝光多实例启动入口 |

C1完成是设计、实现和自动证据齐备，不是仅写完协议文档。C4只是最终综合验收，不能把C1风险推迟到C4才测试。

## 3. C2/C3/C4：能力铺开（C2a～C2d 已实施，UAT-C2 两项已通过）

[06d｜C2](06d-Multi-Instance-and-Basic-Clipboard-C2.md) 保留 T-MI-07／08：核销 C1 关键门后，按窗口与定位、正式对象协议、事务、窗口联调四步推进。[D-MI07.a](../04-Decisions-and-Preparation.md#d-mi07-a) 已选 A。[C2a 验证](../../coordination/Midora-C2a-Window-Verification-2026-12-14.md) 仅针对隔离宿主；[C2b 验证](../../coordination/Midora-C2b-Music-Verification-2026-12-14.md) 覆盖独立进程基础值传输；[C2c 验证](../../coordination/Midora-C2c-Clipboard-Transactions-Verification-2026-12-14.md) 覆盖正式事务、碰撞、选择和双端历史。[C2d 验证](../../coordination/Midora-C2d-Candidate-Verification-2026-12-14.md) 覆盖隔离候选、共享命令与负载，样例见 [§9](06d-Multi-Instance-and-Basic-Clipboard-C2.md#uat-c2)。普通入口尚未切换到共享槽。

[06e｜C3](06e-Complex-Clipboard-and-TPQN-C3.md) 将下列 T-MI-09～11 拆成 C3a 快照身份、C3b 事件与参数、C3c 乐器依赖、C3d Segment／Track、C3e 时间换算、C3f 统一入口六个增量。[对象矩阵](06e-Complex-Clipboard-and-TPQN-C3.md#matrix-c3) 和 [验证门](06e-Complex-Clipboard-and-TPQN-C3.md#gates-c3) 分项追踪，现有命令与建议扩展分开；未答项不默认采用推荐。

| ID | 范围／决定 | 前置 | 交付及证据 | 批次 |
|---|---|---|---|---|
| T-MI-07 | 无参数新窗口、New Window、窗口内New/Open仍替换当前；D-MI01 | T-MI-06 | 启动路由、未保存确认、模态/前台忙时明确拒绝不排队；各实例关闭隔离 | C2 |
| T-MI-08 | 同TPQN基础Note/适用Event，D-MI03/04 | T-MI-06 | 当前音乐槽与系统文本隔离；Copy/Cut/Paste有界、进度取消、碰撞、目标选择及独立Undo | C2 |
| T-MI-09 | 完整对象依赖闭包、D-MI03 | T-MI-08；R27包装合同 | Segment/Track/Definition/SubVoice/Mapping/Curve逐类矩阵；同次共享依赖只复制一次、新ID、新Root默认Auto、保共享子集、不猜绑定 | C3 |
| T-MI-10 | 基础与适用Pure MIDI跨TPQN、D-MI04 | T-MI-08 | 默认节拍比例，可选原Tick；精确比例终点换算后一次AwayFromZero、最小gate与精确碰撞；复杂逻辑依赖明确拒绝不同TPQN | C3 |
| T-MI-11 | UI菜单／快捷键／上下文错误／资源提示完整接入 | T-MI-09/10 | 所有当前copy入口覆盖，没有“数据有但菜单不能操作”的遗漏；未知／不兼容payload友好失败 | C3 |
| T-MI-13 | [命令区域与高亮](06f-Command-Focus-and-Region-Highlight-C3g.md)，D-MI10 | T-MI-11 | 左键空白可粘、目标一致、快捷键隔离、焦点恢复与低开销标识 | C3g |
| T-MI-14 | [跨 TPQN 逻辑对象](06g-Logical-Clipboard-Time-Conversion-C3h.md)，D-MI11 | T-MI-09～11、13；规格确认 | 整轨与依赖、附加入口、转换预审、原子历史和大规模验证 | C3h |
| T-MI-12 | 全专题组合与长会话，D-MI全部 | T-MI-07～11、13～14 | 2/4实例、同时播放、重复copy/paste、关闭、取消、重启、多实例协议版本、跨安装同文件冲突；全进程树有界与同输入结果确定 | [C4a～e](06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-flow) |

跨项目Paste沿目标现有owner语义，不自动更改Usage／Root／Instrument；需保留源绑定应复制完整Track。剪贴板不包含SoundFonts，不承诺跨项目听感一致。音乐仍经正式编译／消费者链，不让交换文件变成第二套业务解释器。

<a id="open-parent"></a>

## 4. R04：统一打开入口（P3，独立OPEN批次）

[OPEN 任务书](06i-Unified-File-Opening-OPEN.md) · [已确认的 D-OPEN01](../04-Decisions-and-Preparation.md#open-original) · [已确认的 D-OPEN02 及补充答复](../04-Decisions-and-Preparation.md#open-questions)。阶段 D 先做本项。OPEN-a／b 是交付顺序，以下是跨步骤保留的父任务，不增加人工轮次。

| ID | 前置／决定 | 工作与完成证据 |
|---|---|---|
| T-OPEN-01 | D-OPEN01／02；项目打开与 MIDI 导入两条现有事务 | [01a～c](06i-Unified-File-Opening-OPEN.md#open-a) 请求、切换保护、按路径执行；[01d～f](06i-Unified-File-Opening-OPEN.md#open-b) 主窗拖入、反馈、放手。外部一次仅一个 `.midora`／`.zip`／`.mid`／`.midi`，多文件整批拒绝，忙时不排队，不注册关联 |
| T-OPEN-02 | T-OPEN-01；已交付的 T-MI-07、C4e | [02a～b](06i-Unified-File-Opening-OPEN.md#open-a) 带文件启动、同项目定位和竞争；[02c～d](06i-Unified-File-Opening-OPEN.md#open-b) 重入、回收与联合验证。外部默认新窗，窗口内替换本窗，保持失败原子性 |

已交付 [OPEN-a](06i-Unified-File-Opening-OPEN.md#open-a-report) 的统一命令和带文件启动。[OPEN-b](06i-Unified-File-Opening-OPEN.md#open-b-report) 主窗口拖放已接入，合并验收五项全部通过；不计入 C4。

## 5. 人工验收批次轮廓

2026-12-14 用户已确认 C2 两项通过，含重复打开时的前台定位补验。两项合为[一次双窗口验收](06d-Multi-Instance-and-Basic-Clipboard-C2.md#uat-c2)，具体样本、步骤及结果以该页为准；[C3](06e-Complex-Clipboard-and-TPQN-C3.md#uat-c3) 一轮两项于 2026-12-17 通过。C3g、C3h 各三项均通过。[C4](06h-Multi-Instance-Stability-and-Rollout-C4.md) 已通过一轮集中验收，另列平台验证；OPEN 独立排期。

- [x] UAT-C2-01：打开两个项目窗口，重复打开同一项目时定位已有窗口；同TPQN复制音符/事件至另一窗口；目标碰撞与选中结果正确，两窗口Undo分别作用于自身。
- [x] UAT-C2-02：复制后关源项目／窗口，目标仍可粘贴；外部复制文字不改变音乐槽，文本框仍能粘贴文字。
- [x] [UAT-C3-01](06e-Complex-Clipboard-and-TPQN-C3.md#uat-c3)：使用提供的对象矩阵样本，复制Track和Definition/SubVoice等代表性完整对象；目标独立、共享子集另由 E10 自动验证，不错误按名称合并。
- [x] [UAT-C3-02](06e-Complex-Clipboard-and-TPQN-C3.md#uat-c3)：基础音符跨不同TPQN，节拍比例与保留Tick两种方式符合预期；按 C3f 原合同，复杂逻辑依赖不同TPQN明确拒绝，不部分粘贴。
- [x] [UAT-C3g-01～03](06f-Command-Focus-and-Region-Highlight-C3g.md#uat-c3g)：乐器栏粘贴、命令目标与焦点恢复。2026-12-17 用户确认通过，追加微调另记。
- [x] [UAT-C3h-01～03](06g-Logical-Clipboard-Time-Conversion-C3h.md#uat-c3h)：逻辑整轨保拍、保留原 Tick、风险确认与失败原子性。2026-12-17 用户确认全部通过。
- [x] [UAT-C4-01.a～d](06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4)：2026-12-19 用户确认普通版四项全部通过，包括打开定位、音乐槽重开与清空、保存冲突以及关闭与隔离。
- [x] [UAT-OPEN-01.a～e](06i-Unified-File-Opening-OPEN.md#uat-open)：外部启动、窗口内替换、MIDI 导入、整批拒绝／忙碌、拖放与焦点。2026-12-19 用户确认五项全部通过。

并发抢占、损坏字节、磁盘满、lease中途退出、成百次竞争及资源预算由自动化承担，用户不需要人为制造系统故障。Windows重启测试只在获准环境进行，不为验证强制重启用户系统。

## 6. 后续细化门

[06c §7～10](06c-Multi-Instance-Foundation-C1.md) 已列出协议字段与字节上限试验值、23 类载荷、故障注入点及 14 项工程门。[C1a～d 试验台与能力记录](../../coordination/Midora-C1-Foundation-Verification-2026-12-14.md) 记录并发试验、补验和未覆盖边界；已测项目 I/O、共享资源、独立 Worker、试验音乐槽与持租约竞争；不等于正式音乐载荷和双窗口联调，尚未签收全门或冻结正式预算。[C3 §3](06e-Complex-Clipboard-and-TPQN-C3.md#matrix-c3) 已列逐对象依赖与命令能力计划，含 R27 包装；[C3a](06e-Complex-Clipboard-and-TPQN-C3.md#c3a-report) 已接通普通 Marker；[C3b](06e-Complex-Clipboard-and-TPQN-C3.md#c3b-report) 已接通独立事件、包装和参数的应用命令；[C3c](06e-Complex-Clipboard-and-TPQN-C3.md#c3c-report) 接通整件乐器、SubVoice、参数定义、映射与曲线等九类对象；[C3d](06e-Complex-Clipboard-and-TPQN-C3.md#c3d-report) 接通同 TPQN 的三类片段与两类整轨。[C3e](06e-Complex-Clipboard-and-TPQN-C3.md#c3e-report) 已接通跨 TPQN 换算和预审；[C3f](06e-Complex-Clipboard-and-TPQN-C3.md#c3f-report) 已交隔离候选和三份可重建样例，普通入口暂不切换。各阶段遵守[共同验证门](00-Execution-Plan.md)。

2026-12-17 交接：[C4 任务书](06h-Multi-Instance-Stability-and-Rollout-C4.md) 将 T-MI-12 拆为基线复核、槽事务与回收、文件与资源、综合负载、条件满足后一次切换普通入口。先复盘 C3f E03 的首次残留及 V1～V4 冻结字节差异；[工程门交叉表](06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-gates) 逐项承接 C1 与 C3，不用已通过的 UAT 代替。[04 §19](../04-Decisions-and-Preparation.md#c4-questions) 已归并；[C4a 报告](../../coordination/Midora-C4a-Baseline-Verification-2026-12-17.md) 记录冻结字节修复和两种残留的对照实验，[C4b 报告](../../coordination/Midora-C4b-Slot-Verification-2026-12-17.md) 记录后台回收、受保护重置及换版实测，[C4c 报告](../../coordination/Midora-C4c-Coordination-Verification-2026-12-17.md) 记录项目唯一写者、双窗设置接管与同根资源账；平台验证缺口独立保留。 [C4d 实测](../../coordination/Midora-C4d-Clipboard-Verification-2026-12-17.md) 汇总 23 类、规模、长会话和原工程门；本次未变更普通入口。

2026-12-18 交接：[C4e 切换与验证](../../coordination/Midora-C4e-Desktop-Rollout-2026-12-18.md)。11 项 VM 通过；仅 VM-07 按用户决定改为非阻塞、保留补测。普通版与候选共用 WPF 入口，候选不再有专用行为。只验收一次 [UAT-C4-01](06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4)，不以候选签收替代。
