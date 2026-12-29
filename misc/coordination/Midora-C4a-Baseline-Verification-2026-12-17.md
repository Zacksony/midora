# C4a｜多实例与音乐剪贴板基线复核

2026-12-17 · T-MI-12a · [C4 任务书](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4a) · [D-MI12 原答](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#c4-questions)

**结论：基线可以重跑，进入 C4b 的条件已具备；未放行普通入口。** 本次解决了冻结文件检出的工程问题，未变更项目格式。真实进程中观察到旧读者退出后文件暂时被占用；另用两种不同的受控条件复现写者退出后的相同计数。历史 C3f 那一次缺少文件名及错误码，不能指定唯一原因。没有更改槽、回收或窗口的产品逻辑，也不要求人工验收本步。

## 1. 比较规则与条件

- 基准产品和双方数据生成器均为 `de22b99`，另加本次检出规则和工程探针；无两个版本互测。Windows 11 x64 10.0.26200，NTFS，SDK 10.0.404，探针报告 .NET 10.0.16，Release。新随机目录及命名空间，不传用户工程；每次从相同场景重新构造文档与选区，保留各次生成的身份在本次内比较，不跨次复用编号。正式结果比内容、来源、顺序及历史，不比独立创建的随机槽 ID。
- 普通入口＝当前同一构建内原有启动与本地命令；隔离候选＝独立宿主及选用候选服务的离屏用例；独立 CLI＝同一用户下另起进程的协议验证。**不启动或衔接旧单例开发版** 。C 专题排除该过渡。已支持项目格式、外部写入冲突、多实例协议版本和不同账号的隔离不因此免验。
- 同根：各音乐参与者实际向 A 的一个槽读写，不能由工作目录或进程号推断隔离。异根：基础探针与资源探针在 A、B 上分别争用根级资源与**同一个**项目。`Located` 等为测试回包，不代表实窗抢到前台。每次执行保存第一条异常，区分阻塞点、是否有外加持有者和是否已解除；不以末次重跑覆盖首轮。
- 时间从各探针注明的屏障算起，不是音频或 UI 延迟。只比较相同种子、对象类别、页形状、冷暖顺序和进程数；百轮可给分位数，小样本逐次记录。子进程各自峰值之和不等于同时实占，工作文件长度、预留、物理占用分开。C4d 正式大负载沿用[原预算与停止线](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4d)，不以本次小夹具重新定预算。

## 2. E15：冻结 JSON 文件的原始字节

[原始清单及 Schema](../../src/midora-core/Midora.Persistence/Schemas/Json) · [V1 断言](../../src/midora-core/Midora.Persistence.Tests/PersistenceContractV1Tests.cs) · [V2～4 断言](../../src/midora-core/Midora.Persistence.Tests/PersistenceContractV2Tests.cs)

修复前只跑 `JsonSchema`，V1/V2 通过，V3/V4 分别在 `PersistenceContractV2Tests.cs` 的 442、475 行因同一个 V3 文件失败。逐文件复核还发现 V4 自有文件也不一致，且 V1 只在本地符合。以下仅为 SHA-256 前缀；实际逐条比较完整值。

| 文件 | 冻结值 | 基准 Git blob | 修复前工作文件 | 处理 |
|---|---|---|---|---|
| `manifest-v1.schema.json` | e41b6ee95d | d8dcc58a3d | e41b6ee95d | 以原冻结值验证混合行尾，按原始字节保存 |
| `project-presentation-v3.schema.json` | 8aea841393 | 8aea841393 | 883605e571 | 仅恢复工作文件为 Git 的 LF，V3/V4 共用 |
| `project-presentation-v4.schema.json` | c88b0c5f4c | c88b0c5f4c | 25ab7485c6 | 同上；首个断言会掩盖此差异 |
| 其余 12 份 | 各清单 | 相符 | 相符 | 仍为 LF |

复原依据：`40b9652` 的 V1 文件与冻结清单加入时 `22cfcf3` 以及本次基准的 Git 内容相同（2,422 B，LF），并非原 blob 本来就匹配。以该 LF 文件为输入，仅为第 1～46、48～57、62～64、95～97 行的 LF 加上 CR，独立重建 2,484 B，与本地原件逐字节相等，且精确命中 `22cfcf3` 起的 `e41b6ee95d3d1a1581d98fdfda48399c30ecff3ed3dbf77c2a9536e79e72d96f`。去除行尾 CR 后与原 Git 文件相同，未按 JSON 内容重排或重签。

[Git 属性](../../.gitattributes) 只固定 JSON Schema 的 LF 检出，V1 manifest 例外禁用换行转换；[编辑器](../../.editorconfig) 同步，不代替哈希门。[验证脚本](../../eng/Testing/Test-FrozenJsonSchemas.ps1) 读取原四份清单，逐字节验源、Persistence 和 Tests 的 Release 加载目录；复制源与属性到一个全新测试库，经 Git 索引分别检出 `core.autocrlf=false / true`。五处均通过（8+8+11+12＝39 条，15 个不同文件）。不改真实仓库索引、清单或全局配置。旧工作树已存在的错误行尾不一定因属性更新而自动重写；此时先核本地差异，工具会报具体文件而不覆盖。

## 3. E03：区分索引切换、读者结束和最后一个句柄关闭

[新探针](../../eng/CoordinationProbe/MusicBaselineProbe.cs) · [原严格门](../../eng/CoordinationProbe/MusicProbe.cs) · [租约](../../src/midora-common/Midora.Common/Coordination/CoordinationLease.cs) · [回收与计费](../../src/midora-core/Midora.Application/MusicClipboard/MusicStorageBudget.cs) · [发布和维护](../../src/midora-core/Midora.Application/MusicClipboard/MusicSlot.cs)

`--music-baseline` 每案独立发布 base→next，主测进程记录 fixture 标记、PID、屏障、相对毫秒、目录状态、文件后缀／大小、能否取得标记、独占试开 Win32 码及预算；子进程退出码另列。首次读取正文会在 `MusicRead.Dispose` 时发起回收，故这里先在屏障读索引和计数、终止自建对端、确认退出、在存储门内单次调用实际 `Collect` 读取 `NeedsRetry`，再由幸存进程运行正式维护；释放外加句柄后复验，原参与者退出后重开读回 next。异常保留新探针专用目录，不清空重跑。

下表为**正式 .music 份数／准备目录文件数**，不是丢失的对象数。无外加干预两案为本机观察，不是关于 Windows 清理时限的保证；受控三案持续持有额外句柄，故维护期间**应保留**。首跑 5/5；补强标记和错误码断言后两轮各 5/5。

| 时序 | 屏障→对端退出 | 首轮／重试信号 | 仍持有时维护后 | 解除占用后再维护／重开 |
|---|---|---|---|---|
| Writer：Switched 终止，无额外持有 | 2/1 → 2/1 | 1/0，否 | 1/0 | 1/0，读新代 |
| Reader：持旧代，换新后终止，无额外持有 | 2/0 → 2/0 | 2/0，是 | 1/0 | 1/0，读新代 |
| RetainedClaim：额外打开已存在的名字标记，终止写者 | 2/1 → 2/1 | 1/1，否 | 1/1；标记占用，票据独占试开成功 | 1/0，读新代 |
| OpenTicket：只额外持有 .hold 文件，终止写者 | 2/1 → 2/1 | 1/1，是 | 1/1；标记可取，文件错误 32 | 1/0，读新代 |
| OpenOldBody：只额外持有旧 .music，终止读者 | 2/0 → 2/0 | 2/0，是 | 2/0；标记可取，文件错误 32 | 1/0，读新代 |

- 实例：收尾第一轮 Reader 在屏障后 3.72 ms 已见进程退出，独占试开错误 32；6.03 ms 观测到首轮返回 2/0、需重试，而**之后**独占试开已成功；12.34 ms 正式维护后 1/0。错误码是采样时的独立试开，不冒充前一次系统调用的结果。受控的票据／旧正文文件占用分别在 578.83／556.78 ms 仍在，验证 0、25、100、400 ms 的有界重试不会误删。正常参与者退出 0，主动终止的角色 1 退出 −1。
- 本夹具每份正文 132,548 B，旧代额外占用同量；`current` 192 B、`.hold` 128 B。已放置正文抵扣对应预留，两个 1/1 均为已用 132,548 B、预留 0，2/0 为已用 265,096 B、预留 0。不能据此推断尚有 `.part` 的中断也为零预留。
- **未决范围与 C4b 入口：** 标记按内核对象存在性判占用，并非等待线程锁。当取不到标记时当前实现跳过，不发共享冲突重试；独占失败 32／33 才会发信号。观察同一数字不能区分两条路径。C3f 原失败未记录后缀，不能证明是 `.hold`、不能认定原故障已修好。下一步在正式载荷的各屏障留存实际跳过分支、失活依据及再入结果，测试最后持有者释放与重试耗尽、异常恢复；不抢占活动者，不放宽原 `--music` 断言，不把探针里的受控持有变成产品重试策略。

## 4. 本次执行与复跑

仓库根目录，已还原依赖。Release 编译 Probe、C2Candidate（含普通 Desktop 依赖）均 0 警告、0 错误；未运行 WPF 宿主。表中是最后一次同范围合并筛选，前面重复跑的子集不相加。两项历史时序失败本次都通过，未改断言，不作永久消除的结论。

| 命令组 | 本轮结果 | 核验内容 |
|---|---|---|
| Common、Persistence 全套 | 81/81、285/285 | 目录与身份、持久化；修复前 2 个哈希用例失败见 §2 |
| Application 定向 | 401/401 | 音乐协议、协调、剪贴板、应用实例与文件会话，另含 `MillionLogicalNotesKeepSparseAndFarRegionSnapshotsBounded` |
| Desktop 静默定向 | 115/115 | 启动、工作区、设置与剪贴板路由。已核对 `MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces`、WPF 主题离屏入口及 C3h 取消重试。候选测试是[主题调用链](../../src/midora-desktop/Midora.Desktop.Tests/TimelineObjectListIntegrationTests.cs)里的静态检查，不另计测试数 |
| 无参 | 22 PASS，unavailable=0 | 四进程 seed=125，100 次争用，赢者分布 26/25/28/21；死亡后两次申请、27 ms 重获，子进程峰值和 223.4 MiB。含当前构建自己的原路径对照，并非两个版本衔接 |
| `--resources` | 3 PASS | 双根设置、目录清理、所有者终止后 11.99 ms 重获准入，四进程；两方 600+300+300 争 1,000，seed=126，100 轮含 IPC p50/p95/p99/max 14.48/16.21/21.44/24.20 ms |
| `--timeline`、`--transactions` | 5、44 PASS | 5 类源退出后读取；正式事务含 26 个时间线／事件／结构／Arrangement 场景，Marker 历史与替换 2 项、9 次 Marker 及 7 次音符事务中断；不等于 44 类对象 |
| `--music` | 修改探针前后各 16 PASS | 原 7 个写入中断点、四进程竞争（seed=17501，每轮 100 次），p95 10.38／12.10 ms；满依赖表写读 818.57／1,019.29 ms，长字段取消至释放 1.80／1.56 ms，4 子进程峰值和 226,672,640／227,651,584 B。合成负载，非正式整轨 |
| `--music-baseline` | 见 §3 | 对照保留自然时序，受控时不允许先删后补；不能用最后读取成功代替中间状态 |

以下为可从已还原的源码重建的等价命令；本次已构建部分复跑用 `--no-build`。进程探针正常退出码均为 0。

```powershell
dotnet build eng/CoordinationProbe -c Release --no-restore -m:1 -nr:false -v minimal
dotnet build eng/C2Candidate -c Release --no-restore -m:1 -nr:false -v minimal
dotnet test src/midora-common/Midora.Common.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Persistence.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~Music|FullyQualifiedName~Coordination|FullyQualifiedName~Clipboard|FullyQualifiedName~SingleApplicationInstance|FullyQualifiedName~ProjectFileSession|FullyQualifiedName~MillionLogicalNotesKeepSparseAndFarRegionSnapshotsBounded"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "(FullyQualifiedName~DesktopWindowLaunchTests|FullyQualifiedName~ClipboardSelectionRoutingTests|FullyQualifiedName~ProjectFileSessionTests|FullyQualifiedName~WorkspaceNavigationRecoveryTests|FullyQualifiedName~SharedSettings|FullyQualifiedName~Startup|FullyQualifiedName~WpfInteractionRegressionTests|FullyQualifiedName~MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces)&Category!=Interactive" --logger "console;verbosity=normal"
pwsh -NoProfile -File eng/Testing/Test-FrozenJsonSchemas.ps1
$probe = 'eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll'
dotnet $probe
dotnet $probe --resources
dotnet $probe --timeline
dotnet $probe --transactions
dotnet $probe --music
dotnet $probe --music-baseline
```

## 5. 逐门交接

编号沿用 [C1 §10](../Midora-Next-Development-Requirements-2026-09-11/execution/06c-Multi-Instance-Foundation-C1.md) 与 [C3 §9、§16.3～5](../Midora-Next-Development-Requirements-2026-09-11/execution/06e-Complex-Clipboard-and-TPQN-C3.md#c3f-report)。历史列给出**归档成果所在提交**，不把归档提交冒充当时未提交二进制的精确哈希；本轮均为 §1 版本，命令、进程数、计时和边界见 §3～4。各行“有证”只指该列列出的样本，末列是补验证据的责任增量，不是签收。

- C1＝`a89332d` [C1 进程与资源实测 §5～7](Midora-C1-Foundation-Verification-2026-12-14.md)，C2＝`5aae1e2` [窗口宿主](Midora-C2a-Window-Verification-2026-12-14.md) 与[候选 §3、§6](Midora-C2d-Candidate-Verification-2026-12-14.md)。
- C3＝`ae268b6` 起至 `db8f0af`，按上方 C3 §11～16 及 UAT 记录。G＝`8c25e49` [命令区域](../Midora-Next-Development-Requirements-2026-09-11/execution/06f-Command-Focus-and-Region-Highlight-C3g.md)，H＝`de22b99` [复杂逻辑时间换算及 §6 负载](../Midora-Next-Development-Requirements-2026-09-11/execution/06g-Logical-Clipboard-Time-Conversion-C3h.md)。候选 C2/C3/G/H 人工通过记录保留，不替代普通入口。

| 原门 | 历史可复用证据 | 本轮有证范围 | 尚需验证 |
|---|---|---|---|
| EG-C1-01 | C1 同文件争用、C2 定位补验 | 无参抢占、硬链接、长短名、定位回包、死亡释放 | c/e 跨程序根实窗定位与拒绝 |
| EG-C1-02 | C1 互开、C2 切换服务 | 无参 P/Q 与失联不转移、桌面路由 | c 关闭取消、预热失败、切换中退出组合 |
| EG-C1-03 | C1 首存与复制发布 | 无参 Move、Replace、预占新旧身份 | c 双方 Save Copy、同长同时间再写 |
| EG-C1-04 | C1 正常保存／迁移 | Persistence 全套，§2 字节证据 | c 外改三路径、永久副本抢占和故障注入，不实填磁盘 |
| EG-C1-05 | C1/C2 共享设置 | resources 双根草稿、扫描、自动更新、MRU | c 同名预设、删除／清空与退出交错 |
| EG-C1-06 | C1 死目录保护 | resources 四进程清理与预约者终止 | c 四类工作目录、未知项、链接和多次启动 |
| EG-C1-07 | C2a Native AOT Worker 静音样本 | 仅桌面设置逻辑；未启动真实设备 | c 双窗配置连续变化、播放／试听与 Worker 生命周期 |
| EG-C1-08 | C1 预约核销 | resources 百轮额度竞争与重新准入 | c/d 降额、设零、故障与长会话 |
| EG-C1-09 | C1 固定协议、C2/C3 正式向量 | Application 音乐协议及读取 | b 版本／损坏隔离、重置权限与竞态 |
| EG-C1-10 | C1 七屏障、C3 首轮异常 | music、transactions、§3 两条 1/1 | b 逐点取消、回执不明、真实占用消失后的闭环 |
| EG-C1-11 | C1 持旧代直至释放与重试 | music 慢读取、清空；§3 自然及受控 2/0 | b 正式结构页读取取消与超时再入 |
| EG-C1-12 | C1 全退出后新进程读取 | music、baseline 独立重开；无参异根键对照 | b/c 同根多实例版换版、跨账号／登录会话、注销及真重启 |
| EG-C1-13 | C1 缩额、C3/H 正式分档负载 | music 合成百万、长字段、依赖表，§3 计费 | b/d 正式并发大样本、持有与释放 |
| EG-C1-14 | C2/C3 原路由，旧哈希失败 | 当前原入口与候选离屏、Persistence 全过 | d/e B3、编译及导出同输入系统对照 |
| E01 | C3 应用层 23/23 | Application、transactions、桌面分类命令 | d 各类禁用原因、换项目及菜单查询无读页 |
| E02 | C2/C3 固定字节与坏包 | Application 协议向量 | b 组合版本、摘要正确但语义非法、真实换版 |
| E03 | C3 Marker、切换即刻回收失败 | transactions 两写者与 Marker 九处终止；§3 计数复现 | b 查实跳过分支、超额、确认及恢复 |
| E04 | C3 非音符／Conductor | transactions 的 conductor、opaque、raw | d 起止边界、跨页末尾取消、历史重复 |
| E05 | C3 显式包装与保存 | transactions 的 inst2、inst3；Persistence | d 双向替换、部分选择后引用与 Undo |
| E06 | C3 点／整 Lane 和显式配对 | transactions 的 points、lane；桌面配对 | d 空 Lane、失配和取消后的完整后态 |
| E07 | C3 同名隔离、重映射与表达式限制 | transactions 结构；桌面独立历史 | d 共享去重、禁止剪切及 ABI 负向 |
| E08 | C3 九种结构，H 跨乐器与风险预审 | transactions 含整乐器、SubVoice、映射；桌面 C3h | d 未用依赖、断裂、时间读取和模板扩长 |
| E09 | C3 三种片段放置／转换 | transactions 三个 Segment 样例 | d 混合轨距、隐藏、损失确认和回退 |
| E10 | C3 共享子集与整轨 | transactions 两种整轨 | d 不连续 Fixed、空壳、末成员、颜色与 Redo |
| E11 | H 取代 C3f 的复杂逻辑轨一律拒绝 | Application 时间换算、桌面两模式和风险预审 | d 非整比、极限、Loop 坍缩与重试 |
| E12 | C3/H 顺序、碰撞与 Gate | Application 音乐时间线、C3h 对照 | d 跨页碰撞、同刻稳定性与多次重做 |
| E13 | C2/C3/G 候选人工和命令路由 | Desktop 静默菜单与事务 | c/d 真焦点、模态、双窗播放、系统文本隔离 |
| E14 | C3 61 组整轨、H 73 组单工作进程 | music 合成，非正式多进程大负载 | b/d 真实页取消、历史、长会话与进程树 |
| E15 | C3/H 部分手工对照，旧哈希失败 | Persistence 修复、Application 音乐对照 | d 分族补齐来源、全量／增量、诊断、SMF 同序 |
| E16 | C2/C3/G/H 仅候选 | **切换前部分**：同版本原入口与候选仍分离 | d 差异清单和前置判定；e **切换后未跑**，普通入口与 UAT-C4-01 |

未执行桌面交互、音频设备、系统重启、跨账号、真实多实例版本替换、正式极限容量、长时间混合负载或发布。不能用上述进程退出代替系统重启。
