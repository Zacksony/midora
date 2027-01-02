# 规格衔接与历史读法

[文档入口](README.md) · [任务页](workstreams.md) · [当前交接](STATUS.md)

<a id="srs-pending"></a>

## 当前待衔接事项

按[同步清单](maintenance/README.md#srs-sync)登记已确认但未同步的要求。待决定的问题在原任务页回答；仅实现偏离现行规格的缺陷在[实现差异](maintenance/srs-consistency.md#实现差异)或对应任务页跟踪，不靠修改规格关闭。补齐时把记录移到下方“已衔接”，保留确认来源、日期和条款去向。

**2027-01-02 · CW 修订 1 及补充 1～3｜已确认但未同步。** 本轮只整理规划。[分批结论与原答](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#start)及[补充 3 的 11 题](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#round3)已收齐。以下按批次在改软件前补齐主管条文、00 文控、22 索引及不变量；涉及持久化、可听结果或跨进程接口先记 ADR 与兼容验证。

- CW1～2：[01～04](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw01) 核对 §18.2/4/7、§20.1/3/4 的数值绘制结果（含同值）、Inst. 空白点创建和取消、SubVoice 各标尺只移模板蓝线；§17.2.2、§20.14 两处 Add Lane 共用程序级最近 10 个 CC，成功重开也前移。
- CW1：[CW-32](Midora-Composition-Workflow-2027-01-01/01-Editing-and-Feedback.md#cw-32) 取代 §18.2.5 直拖仅改命中音及单柱预览限制。[43 B](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw43) 逐音限界、[44 A](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw44) 按移动距离联动预览。§20.1.7 区分单音实际偏移和终值、多音只报请求偏移；区分绘线和直拖，核对 §18.4.2、§20.3～4、INV-069/095/096/098/099。
- CW3～4：[05～13](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw05) 核对 §4.9.4、§13.6～7、§17.7、§18、§20、INV-097/098/113 的灰线、标尺吸附、段体起手、Here 与 At…、工具提示、手调跟随和四键导航。06 取消新增开关，07 不适用。[45 B](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw45) 小节按真实相邻编号；目标在有效范围外禁用，不截到半节、不绕回。首尾按钮仍精确到边界，显式到终点沿用 §13.7.2。
- CW3b：[CW-01 手柄](Midora-Composition-Workflow-2027-01-01/02-Timeline-and-Playback.md#cw-01-handles) 按 [42 A](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw42) 明确拖动时普通滚轮水平平移、Ctrl+滚轮锚定缩放与静止指针下预览。核对 §20.1.3～5、§18.2.11、§18.4.4、INV-113。段体复制另按 08 A。
- CW3b：[CW-06 补充原话](Midora-Composition-Workflow-2027-01-01/02-Timeline-and-Playback.md#cw-06-value) 要求事件单点保留偏移并显示调整后事件值，核对 §18.2.7/9、§18.4.2、§20.1.7、§20.4.5。普通事件点不采用多音力度的逐音限界规则。
- CW5：[14～19](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw14)、[46 B](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw46) 核对 §4.8.1、§18.7、§20.4.12.1、§20.4.13、§20.4.17～19、INV-104/107/108/110/111。给 Tempo 补批量变换、量化及生成的适用范围及预设数值契约；保持 0 点身份。可交换，批量移空 0 时额外留原 BPM、不额外选中。直接移动、删除和拍号保护不放宽。
- CW5：[47 A](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw47) 明确取代 19 A 的重开默认，保留其 Split 切换。§18.1.2/18.7、§24 补原位展开、固定与两处独立视角；§3.11、§16.7.5、§17.2.3、INV-091/124 补显式保存的展开、固定、高度、左表开关及视图版本、降级与预算，不属于音乐源。
- CW6：[20～24](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw20)、[48～51](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw48)、[55 A](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw55)。目录归项目源，可撤销；树序、只删容器、同层共用名域、斜杠是本名、两栏显示路径、移入冲突预览确认、入口落位与搜索。同步 §3.7.2、§3.18.1、§7 名称/顺序和诊断、§16.5/19/24/31、§18.8、§20.5.6.2、§20.8.4/6～8、§20.9、§21.7、§24 与 INV-058/062/088/092。保留旧格式读取，新结构用新项目版本，原路径升级保留确认与备份。
- CW6：[52～54](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw52) 补 §7.6、§20.6、§24.8、INV-059/127～129：普通粘贴只带定义，特殊入口另恢复复制时的祖先目录链；复用同名目录，中间被乐器占用整笔拒绝，末项冲突自动取副本名。保留整轨依赖及跨 TPQN 规则；剪贴能力独立于项目版本，不按同名重绑。
- CW7：[25～27](Midora-Composition-Workflow-2027-01-01/06b-Decision-Record.md#q-cw25) 按当前组成员执行四项批量命令；废弃独立组状态，静默忽略旧组位，保留合法单轨位。核对 §11.5、§13.10.2、§16.7.5、§20.18.4、§23、§24.9、INV-011/060/091/132 和桌面规则 §7.24；标出替代的 Q-TR20/23/26 部分。先记迁移与可听影响，不改变 GP6 非音符传递。

## 已衔接

**2027-01-01 · ORD｜规格已同步。** [方案 C](Midora-Same-Tick-Order-2027-01-01/README.md#confirmed)、[首轮 12 项](Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#round1)及[补充 4 项](Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#round2)均已确认。纯 MIDI 保留导入原序，编辑时安排新落点，已有完整 Inst. 确实换 Tick 也重新定位，三种 List 按各自源语义展示。补充明确旧普通控制反序时仍可提前 PC、坐标盖写占第一处、散点冲突局部保序、后续独立命令读取已提交序号；[区分结构复制与散点编辑](Midora-Same-Tick-Order-2027-01-01/01-Plan.md#review)。见 §23.6.6、§23.14.3、§8.55.4、§18.2.7～8、§20.4/6、00/22 和 [ADR-PMIDI-013](midi/Midora-Pure-MIDI-Tracks-and-SMF-Import-Architecture-Decisions.md)。实施与验收见[独立记录](Midora-Same-Tick-Order-2027-01-01/03-Verification.md#gates)。

**2027-01-02 · ORD 补问｜规格已同步。** [Q-ORD17](Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#q-ord17) 取 A。多个竞争新来者按原执行先后，补 §23.6.6、§23.14.3、§20.5.6.1、INV-077 和 ADR-PMIDI-013。

**2026-12-31 · PM-03｜已同步。** [原需求与决定](audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#questions) 由 [GP6a](Midora-Correctness-2026-12-30/06-Live-Monitoring.md#gp6a) 按长期授权补入 §12.6、13.10/12/19、23.4/13、24.9、00/22、ADR-AUDIO-030。Mute 或因 Solo 被过滤不移除非音符；不重设音符规则，原 Tick 执行的显式 CC120/123 不补放。不回写为原 Q-SRS 答案，不代表 VI-f 复工。

**2026-12-31 · PM-04 / GP6c｜已同步。** [Q-GP06、07 原答](Midora-Correctness-2026-12-30/06-Live-Monitoring.md#q-gp06) 允许按需重建同一播放任务的必要历史、配套升级并禁止混用。§13.10.10、13.19、13.30、00/22 与 [ADR-AUDIO-031](audio/Midora-Audio-Backend-Architecture-Decisions.md#gp6-frontier) 同步。实际未消费帧交接，旧帧不送出；不改变普通起播和跳转，不跨 Seek 或回绕继承旧键。

**2026-12-31 · GAP-SRS07、09、10、12、18 / GP5｜无需更新。** [Bank 取值、执行顺序、音色恢复、承载和预载](Midora-Correctness-2026-12-30/05-Program-and-Projection.md#gp5-evidence)落实 Q-SRS09～11、18、23，§6.4、§8.55.3、§11.17.7、§12.4.3～4、§12.6.1、§12.10～11、§13.12.9、§14.12～13、§15.6、§23.7.5，INV-033、045、047、049～053、079。未改变文件或预载键格式；00、22 无需修订。

**2026-12-31 · [Q-GP05](Midora-Correctness-2026-12-30/05-Program-and-Projection.md#q-gp05)｜已同步。** GP5 之后的范围调整：取消 MIDI 与 WAV 按逻辑轨分文件。00、4、5、13～15、18～20、22（INV-036、045 和主题索引）、23 及 ADR-CORE-011/016/017 已修订。保留选轨与按 Port 导出 MIDI；音频固定单 WAV。

**2026-12-30 · GAP-SRS05、06、08、16、17 / GP4｜无需更新。** [逐层映射、持续状态和高级参数](Midora-Correctness-2026-12-30/04-Mapping-and-Parameters.md#gp4-evidence)落实 Q-SRS07、08、12～14、20～22 与 §8.56～57、§9.1/4/8.5、§11.16～18、§12.6/8/9/11、§16.9.2、§20.4.1/6.8、INV-046、047、100、102。未改表达式接口、手写 CC、文件格式或用户选择；00、22 无需修订。音色、预载与跨轨承载另见 GP5。

**2026-12-30 · GAP-SRS11、14、15、19 / PM-01（部分）/ GP3｜无需更新。** [范围通道状态](Midora-Correctness-2026-12-30/03-Channel-State.md#gp3-evidence)落实 §12.4.3、§12.10.4、§12.11、§12.25.3、§13.7～8、§13.19.13、§23.6～7、§23.13.2 及 INV-049～051、071、073。调整同 Tick 执行顺序而非角色编号；不加新命令、不改项目格式，准备缓存、音频片段内部失效和离线测试读数不改公开协议，无需修订 00、22。映射、音色与预载仍需 GP4/5，GP6 的静音规则已另行同步，见上方。

**2026-12-30 · GAP-SRS01～04、25 / GP2｜无需更新。** [复现与修复记录](Midora-Correctness-2026-12-30/02-Scope-and-Boundaries.md#gp2-evidence)落实 §7.12、§12.3～6、§12.10、§12.19.8、§15.13、§15.17.5、§16.9.3、§16.17～19、§23.7～8 和 INV-004、051～053、062、073 的既有要求。无新语义决定、格式迁移或公开协议变更；分页音频片段缓存标识升级属于内部失效措施，不改 00、22。GP3 的通道恢复和 GP6 的监听另行跟踪。

**2026-12-30 · PM-02 / GP1｜无需更新。** [修复和复验](Midora-Correctness-2026-12-30/01-Monitoring-Commands.md#gp1-evidence)落实 §13.10、§13.12.6、§23.13.2 已有音频边界，§14.12 的 SMF 规则不变。[ADR-AUDIO-029](audio/Midora-Audio-Backend-Architecture-Decisions.md#gp1-handoff) 仅约束运行时交接；无需改 00、22 或项目格式。PM-03 仍见上项。

**2026-12-30 · SRS 同步检查与长期授权｜已同步。** 用户确认的[根 §1](../AGENTS.md#1-事实来源与语言)和[§5](../AGENTS.md#srs-sync)已接入[第 00 章文控](Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md#2026-12-30-修订摘要)及实施、验证和交接记录。仅调整仓库流程；§2.9、§21.4、§22 的 INV 和主题索引、产品 ADR 均无需改动。

**2026-12-29 · [一致性修订](maintenance/srs-consistency.md#决策进度)｜已同步。** 批次 I～IV 已按用户批准范围并入 SRS。INV-116 现引用视图版本合同，00 日期已校正；§13.12.8 与 §13.14.5 已分清设备资源失效和同格式、无设备绑定、已完成 raw PCM 的复用资格。[首轮五题](maintenance/srs-consistency.md#首轮决策)已确认。[Q-SRS06](maintenance/srs-consistency.md#q-srs06) 按 A 写入 §11.23.5：遗留越界源点保留并阻断编译。[Q-SRS07、08](maintenance/srs-consistency.md#已确认的映射决策) 按 A 写入 §9.1.4 和 §12.8.7。[Q-SRS09～13](maintenance/srs-consistency.md#已确认的音色与映射边界) 均按 A 同步了音色取值、恢复、SMF 归属、两层映射与普通终点。§23.14～15 的编辑入口和持久化已对齐 §18.2.7、§16.7.5、§16.30～35。[Q-SRS14～21](maintenance/srs-consistency.md#已确认的参数与通道决策) 已同步同值 Program、纯 MIDI 恢复和分轨、同 Tick 风险计数、RPN Null 和弯音范围。[Q-SRS22～25](maintenance/srs-consistency.md#已确认的双入口与导出边界) 已区分先整值后分量、Bank 争用、参数字节缺省与文件初始化预检。[Q-SRS26](maintenance/srs-consistency.md#q-srs26) 已选 A，未获配的 Auto 轨只保留无通道结构。[Q-SRS27、28](maintenance/srs-consistency.md#已确认的轨尾与回读决定) 分别选 A、B，§23.5.3、§23.12.8 明确延长受影响的段并保留来源不明的消息。28 题均已确认。[实现差异](maintenance/srs-consistency.md#实现差异)单列，复现不等于修复。仍以 SRS 正文为准；旧发布清单的 3/3/3 不能用于新候选。

## 历史记录

> **以下是修订前的差异记录。** 为追溯保留原文；“待衔接”、旧版条款和“下次修订”等时态只对应当时，不是新一轮待办。

**只用于定位差异，不修订 SRS 或 ADR。** 基于 `a68110a`。正式基线查 [00 文控](Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md)、[22 不变量与章节索引](Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 和相关正文。下列仅列已核实的高影响交叉点，不是全产品一致性审计。新增或实质变化先在所属任务页记录影响、备选与原答，按 [§21.4 变更控制](Midora-SRS-Initial-Release-v0.1/21-Initial-Release-Scope-Boundaries-and-Change-Control.md#214-范围变更规则) 处理。

## 已确认，待规格衔接

下表各项按原授权范围已实施，有对应验收记录；不表示每一处技术细节都需要写入规格。下次获准修订时逐项核对用户可见差异，不把实现细节、性能数值或局部确认扩成新要求。

| 来源与有效范围 | 与现行规格的关系 | 下次修订要核实的边界 |
|---|---|---|
| [I 追踪表](Midora-Editing-and-Playback-2026-12-21/09-Batch-I-Implementation.md) · [Q-CUT01](Midora-Editing-and-Playback-2026-12-21/05-Decisions.md#q-cut01)、[Q-FB01～05](Midora-Editing-and-Playback-2026-12-21/05-Decisions.md#feedback)、[Q-LOOP02](Midora-Editing-and-Playback-2026-12-21/06-Follow-up-Decisions.md#q-loop02) | §8、§13.6～7、§20.1、§20.11.10～12。应用 CC74 内置缺省 raw 64，不改显式值；循环依赖有效来源。编辑任务互斥立刻生效，500 ms 是展示时机。 | 不把新缺省套给所有 CC；不以换页代替清空来源；区分显式失败、部分成功、取消、空槽及后台刷新。 |
| [II 追踪表](Midora-Editing-and-Playback-2026-12-21/10-Batch-II-Implementation.md) · [Q-FILE](Midora-Editing-and-Playback-2026-12-21/05-Decisions.md#files)、[补充](Midora-Editing-and-Playback-2026-12-21/06-Follow-up-Decisions.md#q-file03) 与 [Q-VIS01](Midora-Editing-and-Playback-2026-12-21/05-Decisions.md#q-vis01) | §17.2.2、§§18～20：按用途记目录、力度亮度、标尺与双指针。 | 不扩展为工程设置。§24.11、INV-063 已规定概览层次，[EP-07 修复](Midora-Editing-and-Playback-2026-12-21/11-EP07-Preview-Performance.md)是保留显示效果的性能证据。 |
| [III 实施与 List](Midora-Editing-and-Playback-2026-12-21/12-Batch-III-Implementation.md) · [05.b+/c+/f](Midora-Editing-and-Playback-2026-12-21/12-Batch-III-Implementation.md#follow-up) · [05.g](Midora-Editing-and-Playback-2026-12-21/12-Batch-III-Implementation.md#selection-tools) | [§20.6.8 独立参数内容](Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md#2068-logical-parameter-内容) 仍写 exact target。已确认的跨目标转换限有明确源域与目标的独立数值点。后补覆盖 Q-PASTE04/07/09 相应部分：SubVoice 按存活点扩长；同原 Tick 无正式次序用已规定的稳定顺序。 | 对照 §8.55.4、§18.2/4、§20.6.9～11、INV-127，同时补 List 筛选、反查和跨 Lane 命令能力。不能据此放开整 Lane、包装、非标量对象或旧包缺失源域时的猜测转换。 |
| [IV 交付](Midora-Editing-and-Playback-2026-12-21/13-Batch-IV-Implementation.md) · [Q-NAV](Midora-Editing-and-Playback-2026-12-21/05-Decisions.md#q-nav01)、[Q-RANGE](Midora-Editing-and-Playback-2026-12-21/05-Decisions.md#q-range01) | §18.2/7/11、§20.1～3、§24.11：反向 Locate、概览拖边、已有范围的移动和手柄。 | 限已支持的宿主；移动范围不移动对象。不等于更改循环引擎。 |

**不要重复立项。** [V 选轨、属性、剪贴和监听](Midora-Editing-and-Playback-2026-12-21/14-Batch-V-Implementation.md) 已同步 §24.6～9、INV-132 等；VI 的 [实施前核对表](Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#contracts) 不是未完成列表。对照 00 修订摘要、INV-133～137 和逐步结果。延期的 [监听](Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#monitor)、[连续循环](Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#loop) 等要恢复时再核对；不得把方案当成已交付行为。[阶段 D 已答问题](Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md)也不自动改变现有基线。

## 同一文档内的不同效力

- **格式版本**：按 [§16.35](Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md#1635-format-4instrument-change-编辑关联)、[§16.7.5](Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md#1675-project-presentationjsonformat-3)、INV-091/119/124 和 [实现交叉检查](project/README.md)区分三条版本轴。[发布模板 §2](delivery/Midora-Release-Checklist.md) 的 3/3/3 以及 INV-116 末句的 schema 3 需在各自下次获准修订时核对；不据此回退，亦不取消同条 All Tracks 显示合同。00 页首修订日期早于页内 2026-12-29 DX2 摘要，检索不要按页首截断。
- **旧 AGENTS 的限定**：[§4 第 13 条](rules/audio.md#r4-13)中把离线复音上限归 Project 的旧句与 [§15.20.1](Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md#15201-归属)、[ADR-CORE-048](compiler/Midora-Core-Architecture-Decisions.md#50-adr-core-048已接受playback-归属-application-preferencesexportrender-参数仅为任务-draft)、INV-080 不符。只用本次渲染草稿，数值边界仍有效。[§7.24](rules/desktop.md#r7-24)的监听保存范围按 §24.9、INV-011/060 修正读法，不能新增音乐持久化。旧 [§8 第 4 条](rules/desktop.md#r8-4)通用虚线不覆盖 C3g 命令区域。
- **同率换设备**：[§13.12.8 Stream](Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md#13128-stream-采样率) 的全失效与 [§13.14.5 换设备](Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md#13145-修改设备或设备采样率) 的无设备绑定、完成态 raw PCM 可保留存在表述差别。严格失效符合可选例外，保留原约束；若想实际扩大保留范围，先列可听风险与验证条件另请确认，不能推导出允许复用旧设备连接。
- **身份与表达式**：[ADR-CORE-035](compiler/Midora-Core-Architecture-Decisions.md#37-adr-core-035稳定-id-部分仍有效mapping-部分已由-adr-core-052-取代q-nui-024q-nui-025单-long-稳定-id-与历史-mapping-abi-v2) 的身份部分继续有效，Mapping 部分按 [052](compiler/Midora-Core-Architecture-Decisions.md#54-adr-core-052已接受mapping-function-使用受限表达式-abi-v3)；[原问答与 ABI 边界](compiler/README.md)。旧文件内的控制 ABI 版本也按时点看：VM-12 修复后的固定槽方案与后续 §13.30 版本号是两个问题。
- **来源与终点**：导出的相对 tick 0 初始化、Pure MIDI 独立 MTrk 名与超长 delta，分别核对 §14.12.7、§14.8.2、INV-118，见 [MIDI](midi/README.md)。[内存阶段 6](memory/README.md)的 Int32 缺口与编译范围阻塞已有独立后续证据，不覆盖历史失败。
