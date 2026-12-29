# Midora Project Presentation and Format 3 Architecture Decisions

状态：Accepted；Format 3 历史决策已实施，B1/B2 workspace 持久化已实施，Onion UI 仍按当前产品实现维护

2026-09-20 B3：workspace navigation 已实施为 presentation schema 4；schema 1/2/3 继续只读兼容，外层 Project Format 4 不变。旧的“B3 尚未保存 Tabs/活动页”段落保留为历史上下文，当前约束以本节新增 ADR-PRESENTATION-B3-001 为准。

2026-09-18 B1/B2 补充：以下 Format 3 初始决定保留历史语境；当前 writer 为 Format 4、presentation writer 为 schema 3（继续读取 schema 1/2）。按已确认 D-STATE03.d，删除目标自身立即清除其自身配置；仍存活目标的 dormant 来源 ID 则保留至会话结束/显式修改，以支持音乐 Undo 恢复来源。B1 新增的 Track/Segment/SubVoice 编辑器状态在会话内记忆，B2 将批准白名单保存到独立 workspaceState 分区；B3 的 Tabs/活动页仍未保存。实现与资源门见 [B1 记录](../desktop/Midora-B1-Workspace-State-Implementation-2026-09-18.md) 和 [B2 执行记录](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md)。

2026-09-18 B2 实施记录：[B2 执行文档](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md) 已落地 presentation codec、Save/Save Copy 的分区准备、分区损坏隔离、recovery-dirty、运行期 Mute/Solo 和字节预算门。D01～D06 已确认；保存端不会截断数组，非法或超预算 section 会被完整省略并通过保存诊断列出，音乐 source 仍可原子保存。B3 的自动 Tabs/活动页恢复仍未实施。

上位规范：SRS §3.11、§16.7.5、§16.24、§16.33、INV-088、INV-090～092。本文是实现决策；冲突时以 SRS 为准。

## ADR-PRESENTATION-B2-001：schema 3 workspace 分区与保存降级

2026-09-18 已实施。`settings/project-presentation.json` 的 writer 使用 schema 3，继续读取 schema 1/2，外层 Project Format 4 不变。B2 批准的 profile、Segment/SubVoice 局部 view、Lane memory、Onion/All Tracks 和运行期 Mute/Solo 以稳定 ID 写入 `workspaceState`；Tabs、活动页和子页留给 B3。

读取时 Onion/All Tracks 与 workspace 的分区独立校验；坏 section 回退为空、产生 recovery-dirty，打开过程不写回。下一次显式 Save 才发布修复后的可用状态。Save 之前使用有界 typed snapshot；保存准备阶段按完整 section 校验，非法或超过 64 MiB presentation JSON budget 的 section 整体省略，不截断数组、不阻塞音乐 source 保存，并在 `MidoraProjectSaveResultV1.Diagnostics` 以 `MIDORA-PERSIST-PRESENTATION-SECTION-OMITTED` 列出省略项。

Mute/Solo 只进入 presentation dirty 和首次播放前的运行期过滤，不进入 Project source、Undo/Redo、canonical fingerprint、MIDI/WAV 或音频缓存。旧软件读取 schema 3 时只承诺音乐可读，新 workspace 字段可能被丢弃；这不是完整视图恢复保证。

## ADR-FORMAT3-001：只增加 presentation entry

决定：当前 writer 使用 Project Format 3 / manifest schema v3。相对 Format 2，唯一新的 package payload 是 `settings/project-presentation.json`，manifest kind 为 `project-presentation-json`、schemaVersion=1。

Format 3 复用 Format 2 的 Event Instrument protobuf v2，以及 Format 1/2 已冻结的其余 JSON/protobuf/content-pack。V1/V2 reader、schema、descriptor 与 golden 不修改、不双写、不由 V3 codec 猜测替代。

## ADR-FORMAT3-002：presentation 与音乐 Source 分离

决定：Application 层的 `ProjectPresentationSessionV3` 独立拥有 state、revision、saved revision 和 recovery dirty。它不进入 `MidoraProject`、Project edit command、Undo/Redo、compile change set、canonical fingerprint 或音频缓存 identity。

普通 Save 同时冻结 Project source 与 presentation snapshot；成功后分别提交各自 baseline。保存期间产生的新 presentation revision 不能被旧 snapshot 错误清除。Save Copy 写出冻结 presentation，但不更新当前 presentation baseline。

首个 state 只冻结后续 Onion 所需结构：Track targets/sources、SubVoice targets/sources、enabled、opacity 与 All-Tracks raw/compiled mode。Stage 1 不提供编辑 UI。

## ADR-FORMAT3-003：presentation 损坏隔离

决定：manifest 本体仍是结构关键文件；但 presentation entry 的缺失、hash、strict JSON、schema、range 或 dangling reference 错误都只恢复 `ProjectPresentationStateV3.Empty`，产生独立 Warning，并令 presentation recovery dirty。音乐 Project `IsModified`、Damaged Placeholder 与 canonical 均不受影响。

保存 snapshot 会丢弃 target 已删除的 preset，并从 source list 过滤已删除、自引用和重复项；保存后的 JSON 再通过严格 codec 完整验证和确定排序。

## ADR-FORMAT3-004：Format 1/2 detached migration

决定：Open 先按 manifest header 分派冻结 reader。Format 1 通过既有明确规则补 `Pre-Roll Ticks=0`；Format 2 保留原值；两者都附加空 presentation。候选完整验证后才提交活动会话。Open 不写来源、不创建备份。

迁移会话不建立 CurrentProjectPath，而是保存 protected source path 与冻结 identity：absolute path、source format、length、last-write UTC 和完整 SHA-256。普通 Save/Save Copy 不得绕过该保护去覆盖来源。

## ADR-FORMAT3-005：确认后原路径升级

决定：普通 Save 先调用 prepare，确定并展示永久副本路径；用户确认后把同一 plan 传回事务。执行顺序是：

```text
verify and lease legacy source
build Format 3 staging content
write deterministic zip
strict reopen/self-compare
create or reuse exact-byte permanent backup at confirmed path
atomic replace original path
commit document + presentation baselines
```

永久副本与来源同目录，名称保留明确的 source/target Format；使用 Unicode text-element 安全截断和稳定 `(n)`。候选已存在且 SHA-256/length 与来源相同则复用；内容不同则 prepare 选择下一候选。确认后候选被抢占时事务失败并要求重新确认，不能静默改名。

发布前 source stream 以拒绝 write/delete sharing 的方式持有；length、mtime 和 SHA-256 必须匹配打开 identity。副本写入使用 write-through、flush-to-disk、完整 SHA-256 校验后无覆盖发布。副本完成后才释放 source lease并立即执行同卷 `File.Replace`。

## 失败原子性

- prepare/cancel：零写入；
- source identity/lease 失败：Preflight，零副本、零覆盖；
- staging/self-validation 失败：清理 staging，来源不动；
- backup 失败：来源不动；
- publish 失败：来源仍为旧格式，永久副本与验证过的 temporary package 保留供诊断/重试；
- publish 成功、cleanup 失败：保存成功并报告 Warning；
- 会话状态只在磁盘发布成功后切换为 persisted Format 3。

## 验证门

- V1/V2/V3 reader 与 deterministic V3 package golden；
- presentation non-empty round-trip、strict rejection、damage isolation；
- V1/V2 migration 的 source/canonical 等价；
- source mutation、backup collision/reuse、confirmed-path race；
- backup、staging、self-validation、publish、cleanup fault injection；
- Save Copy 不改变 migration/document/presentation baseline；
- Desktop 普通 Save 路径显示 backup 并完成原路径升级。

## ADR-PRESENTATION-B3-001：schema 4 工作区导航、活动优先与懒激活

状态：Accepted；2026-09-20 重新实施，待真实 WPF UAT。

`settings/project-presentation.json` 在 B3 阶段使用 schema 4（当前 writer 见 ADR-PRESENTATION-TRACK-001），新增独立 `workspaceNavigation` section。该 section 只保存确定性的 Tab key/order、ActiveTab 和已批准的页面/视口标量；不保存 VM、WPF 控件、Selection、Undo/Redo、任务、焦点、菜单、缓存、编译结果或音频资源。外层 Project Format 4、音乐 source、canonical、Project Modified 和音频/MIDI 语义不变。

读取继续支持 schema 1/2/3。根级 presentation 或导航 section 损坏只隔离 presentation；无效 owner、重复 key、非法范围或无效活动项不得创建幽灵 Workspace，活动项统一回退 Arrangement 并给出状态提示。Arrangement 始终位于首位。Settings 与 Diagnostics 的批准导航字段属于当前 Project presentation；无 Project 时不产生项目恢复状态。

打开 Project 时只物化 Arrangement 和保存的 Active Workspace；其他保存的 Tab 以轻量纯值占位符保留，用户激活时才建立真实 Workspace、分页/渲染状态和订阅。隐藏页不预热、不编译、不扫描大型内容。活动 All Tracks 的 Compiled 准备沿用既有可取消后台链路；迟到结果必须受当前 Project/revision 约束。当前实现没有跨打开流程的延迟恢复任务，因此新的用户 Tab/编辑动作不会被旧恢复回调抢回；Diagnostics 的筛选、翻页等用户动作会清除尚未应用的恢复页码。

导航 section 与既有 presentation 共用 64 MiB 总预算；预算不足时完整省略该 section 并保留音乐和可表达的其他 presentation，不静默截断数组。确定性保存、旧 schema 读取、坏 section 隔离和失效 owner 回退均属于 B3 自动门；真实 WPF 冷启动、长会话和 50/100/200 Tab 资源门仍需单独运行。

本 ADR 取代本文中“B3 尚未保存 Tabs/活动页”的当前状态描述，但保留 Format 3 的历史章节、旧 reader/golden 以及旧软件丢弃新 presentation 字段的兼容边界。

<a id="adr-presentation-track-001"></a>

## ADR-PRESENTATION-TRACK-001：实际轨侧栏和单段上栏（schema 5）

2026-12-20 UTC · Accepted，按 D-TRACK08.i、08.j、D-STATE03 及本轮同步授权。只替换当前视图版本，不改音乐文件格式。前文“当前 writer”按其历史节点理解。

| 文件 | 当前读取 | Save／Save Copy |
|---|---|---|
| Project Format 1／2 | 默认视图；按原规则 detached 迁移 | Format 4，视图 5；升级原路径仍要确认和永久副本 |
| Format 3／4，视图 1／2／3 | 各自旧字段；不造导航，默认 Arrangement | 同上。仅格式升级需要迁移保护 |
| Format 3／4，视图 4 | 保留 B3 的导航和 B2 状态；左栏开、上栏关，未记录不算损坏 | 同上 |
| Format 4，视图 5 | 继续读 B3 导航并恢复新字段 | 同上；从未用过也总是 5 |
| 仅认识 4 的旧读者遇到 5 | 只保证音乐可读；可警告、回退整份视图。旧读者再保存会丢掉新旧视图偏好 | 不做降级双写 |

- 两个必需根数组 `trackSidebars` 和 `segmentStrips`，各自是完整验证、恢复、预算和省略单元。空数组表示没有记录。引用正式实际 Track／Segment 的稳定 ID，而非共享组、行号、页签或轨道名。各按 ID 升序、唯一、上限 131,072；布尔值、有限实数、整数严格区分。见 SRS §16.7.5。它们是工作区值快照的扩展；不改 1～4 schema/DTO 的读取白名单，不复用 B3 页键存放仅单段有效的字段。
- Tracks 只取持久偏好，非临时可见性，宽度为 164～600 DIP。段条按独立 Segment 保存画布 64～240 DIP（不含底栏）、显隐、全曲左端、跨度 16～2^50、独立全曲蓝线。左端＋跨度须可表示；蓝线无需落在可见范围。没有初始化过的上栏不写伪造值；显式折叠保留已有数值。选区、命令区域、焦点、临时展开、拖动、浮动工具覆盖不落盘。
- 捕获时使用 registry 同一纯值快照，按 B1 现有实际轨 profile、Segment 本地视图合并；另一分区缺少 owner 记录时只补默认基底，不激活 Tab。去除失效 owner，不通过恢复凭空建立音乐对象。挂起页不得反写未改字段。运行时仍按 64 MiB／131,072 条计费，已计费的同一 owner 不重复登记，新增上栏单独计费。容量不足整区拒绝并提示，不以部分遍历的顺序决定幸存项。
- 文件侧仍为独立 64 MiB UTF-8 上限，按 B2 原顺序接纳完整区块，B3 导航后追加侧栏、上栏；放不下填写空数组并准确报告省略区块，不截尾、不静默。不可读根／版本／哈希回退整份视图，子区错误只回退该区，均不更改音乐脏状态。打开与恢复不写回；取消和写入失败保留原包。旧冻结 schema 不改字节，新增独立 v5 视图 hash。
