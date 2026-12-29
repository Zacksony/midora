# C1a/b/c/d 实测记录：身份、定位、项目事务、共享资源与持久音乐槽

2026-12-14 · 基线 `9954be2` ＋本轮工作树 · [C1 计划](../Midora-Next-Development-Requirements-2026-09-11/execution/06c-Multi-Instance-Foundation-C1.md) · [ADR-MI-001](Midora-C1-Coordination-ADR-2026-12-14.md)

**C1a 四项受限验证已补齐；C1b 的项目写保护与外改处理见 §5；C1c 见 §6，C1d 与综合门见 §7** 。§1～4 保留 C1a 的历史证据，彼时 P/Q 为合成字节。C1 总门未过，不开放第二个用户窗口。

## 1. 初测与复跑命令

Windows x64，SDK 10.0.404，探针实际运行时 10.0.16，NTFS，本机受限环境。构建临时文件使用工作树内 `.tmp/c1a-build`；NuGet 使用本地已有依赖。以下为仓库根的等价命令（离线还原在本次运行另传 `-p:NuGetAudit=false`，不改变仓库设置）。

```powershell
dotnet restore eng/CoordinationProbe/CoordinationProbe.csproj --locked-mode /m:1
dotnet build eng/CoordinationProbe/CoordinationProbe.csproj -c Release --no-restore /m:1 /nr:false -p:UseSharedCompilation=false
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release /m:1 --filter FullyQualifiedName~CoordinationFoundationTests
```

[测试宿主](../../eng/CoordinationProbe/Program.cs) 只在自身构建目录下创建带随机名及 owner 的测试树，包含两个模拟根及树内但在两根外的项目样本。用正式的目录解析、v1 协调器与新内部原语；两根由测试宿主显式传给解析器，不是两份已发布软件。父进程与子进程通过重定向的标准流报告试验步骤，待测定位另走限用户管道；父进程屏障、响应超时及子进程峰值保护不依赖定位可用。回收逐项限定到本次文件和空目录，异常退出只针对父测试器启动并持有的第三号角色。退出码：0 全部通过；1 断言或未预期失败；2 有明确未验证的能力。初测最后一次返回 **2** ，补验单独记录。

## 2. 初测结果与证据边界

| 试验 | 实测 | 留给后续的工作 |
|---|---|---|
| T-MI-01b 真实身份 | 同一文件的硬链接得到相同 ID，异路径申请被拒；释放后成功。首次创建前后，目标名和已预占的文件 ID 均挡住竞争者 | C1b 接入真正包句柄，再测短名、切项目、非协作外写及版本证据 |
| 双根与实例 | 同根旧启动标记可见、异根不可见。同根 quota/slot 键互斥，异根独立；A 持 P、B 持 Q 互换均立即被拒 | 非额度结算、ACL 或旧程序实际升级证明 |
| 四进程压力 | 固定调度种子 125，四方先报告 ARMED，再同时放行；100/100 轮恰好一个获准、三个被拒。最后一轮运行各角色获准次数 25/20/23/32 | 重现的是竞争条件，不要求某个进程必胜。非公平性测试 |
| 异常退出 | 仍活跃时两方各连续 10 次均被拒。一次初测在收到退出通知后立即申请仍占用；改为仅在探针内限 2 秒重新申请，末轮第 2 次成功（约 24 ms），第三方仍不能抢占 | 不能据此推断内核延迟成因或把 24 ms 写成产品等待阈值。正式凭据仍零等待，只有实际取得才可写 |
| 同账号定位 | 旧 v1 在 TryConnect 收到拒绝访问 5，新定位返回 Indeterminate/5，未释放或接管占位；不存在的端点为 Unreachable | 同用户成功通信及跨用户、跨登录会话隔离均未证实。只证明拒绝后不接管；不可关闭 CurrentUserOnly 来过测 |
| 合成项目与索引分别调用 File.Replace | 两次均返回拒绝访问 5。旧目标身份/字节与准备文件身份仍在；索引和候选内容未改变 | 待真实 Replace 成功及故障注入，不能以拒绝路径、模拟包或 Move 代替 |
| 同卷 Move 独立样本 | 不覆盖首次创建、预占新 ID 后覆盖换名均成功；硬链接保留原内容/身份，另一进程在替换前后均不能取得目标。索引另取独立样本，同根新读取见 Y，旧读者仍读 X，在读删除收到共享冲突 32，归还后删除成功 | 不证明断电持久性或非协作外改的原子比较替换。未引入正式发布回退。不是 C1d 协议与目录回收验收 |

最后一轮探针报告到汇总约 3.29 秒，四个子进程各自峰值工作集相加 143.8 MiB（非同时刻占用、未计父进程；子进程抽样保护线 512 MiB）。这些数字只描述轻量试验，不是产品性能预算。复跑后未发现测试目录下残留 owner、合成项目或 current。未进行真机注销/重启、第二账号、跨会话、WPF、升级共存、实际音频 Worker、大型项目或满盘试验。仓库规则仍限制正式启动和目录白名单，后续实际接入前须复核。

## 3. 自动回归

- Release 探针构建 0 警告、0 错误。[CoordinationFoundationTests](../../src/midora-core/Midora.Application.Tests/CoordinationFoundationTests.cs) 9/9；最初暴露 Windows 规范化吞掉尾部句点、缺失父目录异常分类，已修正后复测。覆盖键域、句柄布局、同名异类型拒绝、多键回滚、重复释放、跨线程释放、取消、过期/坏消息和忙/不兼容应答。消息单测不代表真实管道连接。
- 同一 Application.Tests Release，`--no-build --filter FullyQualifiedName~` 分别追加 `ProjectClipboard`、`ProjectObjectClipboard`、`SingleApplicationInstanceCoordinatorTests.Protocol`：36/36、26/26、3/3。仅筛选集，不是完整应用回归。
- T-MI-02～06 未实施。后续每项 EG-C1 仍按实际成功、拒绝与恢复分支独立记录；有平台缺口时不签收对应门。

## 4. 同机补验（2026-12-14）

本次直接用当前会话执行，不再嵌套额外沙盒。仍是 Windows x64、NTFS、SDK 10.0.404、探针运行时 10.0.16；未更改系统权限、管道限制、发布方法或测试断言。先运行原有 Release 探针，再按 §1 以已有还原结果重新构建（0 警告、0 错误），连续运行三次。**四次退出码均为 0，均报告 `unavailable=0`** 。原二进制也能成功，说明初测的拒绝访问与执行环境有关；不据此推定是哪一条具体策略所致。

| 初测受限项 | 补验结果（四次均成功） |
|---|---|
| 旧 v1 启动转发 | 同一应用键的两个真实进程完成请求转发及接收。 |
| 同用户、同登录会话的定位管道 | 逐一核对 `Located`、`Busy`、`Incompatible` 及应答实例身份；无端点为 `Unreachable`。各次请求后占位仍归原主。 |
| 合成项目 `File.Replace` | 持有名字、旧 ID 和准备文件 ID，替换后目标为新 ID 和新字节，硬链接仍指向旧文件；竞争者在交接前后均被拒绝。 |
| 索引 `File.Replace` | 保持 X 的读者期间把 current 切到 Y，新读取 Y、原读者仍读 X；在读删除 X 返回共享冲突 32，释放后回收成功。 |

四进程争用 **400/400** 轮恰好一个获准（每次 100 轮，种子 125）。按运行顺序，到探针汇总用时 3.207、3.273、3.570、3.788 秒；子进程各自峰值工作集之和 146.1、145.4、145.2、145.3 MiB，口径同 §2。主动终止第三号测试角色后重新申请成功，耗时分别为 27、0、22、28 ms；这不是产品等待预算。复查无残留探针目录。

- Release `Midora.Application.Tests` 筛选 `FullyQualifiedName~CoordinationFoundationTests|FullyQualifiedName~SingleApplicationInstanceCoordinatorTests`：**23/23**，包括原启动协议真实跨进程转发。
- [B3 §10.8](../Midora-Next-Development-Requirements-2026-09-11/execution/06b-Workspace-State-Restore-B3.md) 单独复跑实际项目保存和迁移，原先受阻的 12 项均通过。该组使用现有保存事务，未把 C1a 的竞争占位接入产品。
- 尚未验证第二账号、跨登录会话隔离、真实 WPF 窗口定位、注销/重启或新旧安装共存。C1b～d 仍需分别完成正式项目交接、共享资源、音乐槽与综合工程门。

## 5. C1b｜项目文件所有权与保存

范围：同机 Windows x64、NTFS、同用户同登录会话，运行时 10.0.16。延续 §4 的两个模拟安装根；实际调用 [项目打开](../../src/midora-core/Midora.Application/ProjectOpenCoordinator.cs)、[保存协调](../../src/midora-core/Midora.Application/ProjectPersistenceCoordinator.cs)、[事务](../../src/midora-core/Midora.Persistence/Coordination/ProjectPublication.cs)，不再仅用模拟文件。按 §1 的 Release 命令构建后分别运行无参数与 `--project-io`。没有开放产品的第二窗口。

### 5.1 证据与边界

| 工程门 | 本次结果 |
|---|---|
| EG-C1-01 | 三次各 100 轮，种子 125，四进程基础争用 **300/300** 每轮恰一位获准。另每次用真实包双进程同时打开、同账号定位、占用忙拒绝、硬链接/8.3 短名定位、异常退出释放。大小写与相对分量另有同进程断言。不可达或协议不兼容不转让资格。 |
| EG-C1-02 | P/Q 同时互开只定位，无等待环。桌面会话测试：同一项目不重新装载、损坏和候选就绪时取消保留未保存文档，成功切换才释放 P；缺失测试 SoundFont 的初始化失败保留新所有者，关闭后可重开。未模拟窗口管理器的前台抢焦点，也不是音频设备测试。 |
| EG-C1-03 | 两进程争创建和副本各仅一位成功，拒绝覆盖已开目标和原件硬链接。持有者在 BeforePublish、最后检查后、Replace 返回但未更新会话的三个屏障停下，第三进程不能取得名字、现文件 ID、旧硬链接；交接后旧链接可独立编辑。同 ID 同长度同时间单字节变化及同字节换 ID 都阻止自动覆盖。 |
| EG-C1-04 | 取消、另存、确认后永久原字节副本；来源消失/替换、确认失效、永久副本被占、只读共享阻断 Replace、原子创建前出现新文件、模拟磁盘满、回包丢失、提交中关闭、通知和清理失败。Format 1/2/3 分别在桌面/应用/持久化验证备份原字节及 Format 4 重开。磁盘满只注入 HRESULT，不填满物理盘。 |

最终无参数进程探针 3 次均退出 0，至汇总分别 7.355/7.073/7.143 s；四个子进程各自峰值工作集之和 218.8/218.5/219.1 MiB（非同一时刻，不含父进程），结束自有角色后再次取得资格为 33/21/23 ms。300 轮只指原语，不是 300 次项目保存。

**Windows 限制** ：非协作程序可先把原件改名移走再移入别的文件。终检前换名会拒绝发布；终检与系统调用之间替换则可能实际发布，不能保证路径完全不变。用两次真实 rename 注入此窗口，验证已保留实际被替换文件的原字节、原项目不再直接重试、仍可另存。此时应先保留报错中的恢复文件、把编辑内容另存到新位置，再人工核对，不能自动回滚。副本状态不明只隔离该目标，不阻断原件。清理时发现文件或暂存目录被换走不删；不承诺对抗拥有同等权限、主动篡改的进程。

### 5.2 打开和保存 I/O

[ProjectIoProbe](../../eng/CoordinationProbe/ProjectIoProbe.cs) 单进程内合成每个规模一个 Direct MIDI Segment，重复三遍。一次依次只读、可编辑打开、原地 Save、单独 Inspect，下表单位 ms。包已生成，未清系统页缓存，前几次含初始化成本，文件重开校验数量和最后一条的位置。只读为同版纯读对照，**不是历史构建速度** 。独立 Inspect 含获取身份和完整 SHA-256，不等于两列打开耗时之差，不与保存列相加。

| 音符 | 只读 | 可编辑打开 | 独立 Inspect | 原地保存 |
|---:|---:|---:|---:|---:|
| 0 | 24.69 / 7.58 / 6.75 | 9.56 / 6.14 / 5.71 | 4.12 / 1.02 / 0.80 | 59.41 / 44.08 / 36.47 |
| 1 | 14.15 / 7.89 / 7.42 | 6.30 / 5.99 / 5.70 | 1.23 / 0.85 / 0.96 | 37.27 / 34.63 / 48.13 |
| 4095 | 21.01 / 15.12 / 13.48 | 60.92 / 17.44 / 18.36 | 1.67 / 1.24 / 1.58 | 54.28 / 67.29 / 51.76 |
| 4096 | 17.71 / 21.00 / 16.06 | 16.53 / 17.43 / 15.91 | 1.42 / 1.35 / 1.68 | 54.64 / 57.25 / 54.48 |
| 4097 | 18.24 / 17.83 / 14.65 | 19.31 / 17.22 / 12.62 | 1.41 / 1.26 / 1.02 | 59.52 / 51.92 / 51.63 |
| 400000 | 590.57 / 481.70 / 475.11 | 524.52 / 522.12 / 464.51 | 48.72 / 52.23 / 61.54 | 775.46 / 732.41 / 773.42 |
| 1000000 | 919.08 / 983.88 / 1072.80 | 1227.95 / 960.99 / 980.93 | 150.80 / 121.98 / 132.69 | 1958.09 / 1928.30 / 1824.33 |

- 100 万音符包约 24.31 MB。最终运行的进程峰值工作集 984.3 MiB，三遍末尾句柄各 277，私有内存 942.1/723.9/731.5 MiB；整轮流水线分配量约每遍 802 MiB，不是摘要占用或常驻内存。大样本未使用用户文件，未出现接近 9 GiB 的情况。
- 保留完整哈希。单独读取 100 万音符包，原 `SHA256.HashDataAsync` 111.12/166.62/108.60 ms；改为租借至多 512 KiB 的增量顺序块后首轮 98.92/98.31/97.67 ms，最终数据见表。只证明量级，样本不足以宣称稳定提速。保存要读取目标、准备包和发布后包，写同目录临时包与必要备份；大包和慢盘仍有线性 I/O 成本。未测真正冷盘、物理 I/O 计数、WPF 最大停顿、1/2/4 并发大包尾延迟或跨会话资源竞争，不报告分位数，不冻结 C1 总预算。

### 5.3 自动回归

仓库根 PowerShell，使用 C1a 已有依赖；未构建 dist。最终复跑命令（控制台详细度可按需调整）：

```powershell
dotnet test src/midora-common/Midora.Common.Tests/Midora.Common.Tests.csproj -c Release --no-restore /m:1 /nr:false -p:UseSharedCompilation=false -v minimal
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore /m:1 /nr:false -p:UseSharedCompilation=false -v minimal --filter 'ProjectFileCoordinationTests|ProjectOpenCoordinatorTests|ProjectCreationCoordinatorTests|ProjectPersistenceCoordinatorTests|SingleApplicationInstanceCoordinatorTests|CoordinationFoundationTests|RecentProjectsService|ProjectSwitchGuard|ApplicationTaskCoordinator|ProjectPresentationSession|OnionPresentationLifecycle|ApplicationPreferencesStore'
dotnet test src/midora-core/Midora.Persistence.Tests/Midora.Persistence.Tests.csproj -c Release --no-restore /m:1 /nr:false -p:UseSharedCompilation=false -v minimal
dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release --no-restore /m:1 /nr:false -p:UseSharedCompilation=false -v minimal --filter 'ProjectFile|WorkspaceNavigation|FormatMigrationDesktop|WorkspaceLifecycle|WorkspaceStateB1|OnionLifetime|MemoryStage6ContextCleanup|DesktopSessionControllerTests'
dotnet build eng/CoordinationProbe/CoordinationProbe.csproj -c Release --no-restore /m:1 /nr:false -p:UseSharedCompilation=false -v quiet
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --project-io
```

Common **81/81** ，Application 筛选 **130/130** ，Desktop 筛选 **125/125** 。Persistence 全套 **283/285** ，与 C1a 相同的两个已知失败：`V3JsonSchemaSetIsStrictAndHasFrozenHashes`、`V4JsonSchemaSetIsStrictAndHasFrozenHashes` 。`git ls-files --eol` 显示 `project-presentation-v3.schema.json`、`project-presentation-v4.schema.json` 均为 i/lf、w/crlf；在内存中将输出目录对应两个文件的 CRLF 还原 LF 后与两套冻结清单逐项一致。没有改 schema、哈希或断言。

桌面筛选集在补强清理后曾出现 123/124：`OpenReportsRecoveryOnceAndDoesNotDirtyMusic(missing)` 在出现缓存不可用警告时，摘要是缓存警告而不是 Workspace warning。未确定当次缓存实际不可用的系统原因；可确定原展示规则受两条通知的顺序影响。现保留工作区恢复摘要并合并缓存详情，真正的播放/编译错误仍优先；注入会话级零缓存额度稳定触发两条警告，加测后 125 项通过，另用 `--no-build --filter 'WorkspaceNavigationRecoveryTests|ProjectFileSessionTests'` 单独复跑 7/7 通过。没有改缓存实现。

C1b 完成时，C1c、C1d 和收口联测仍待完成。没有验证跨账号、跨登录会话、重启、旧版共存、真实窗口抢焦点、外部程序持续恶意竞争或断电；上述结果不构成 C2 放行。

## 6. C1c｜共享资源

2026-12-14，同一 Windows x64 桌面登录会话，SDK 10.0.404，Release。仅限自建测试目录与本轮启动的子进程。现有单实例用户入口、Project Format、音乐语义与用户配置文件布局不变。

### 6.1 正式接线与故障策略

- EG-C1-05：`ResourceGate` 以父目录物理身份＋用途/文件名仲裁，500 ms 超时，锁不跨异步等待。Preferences 显式保存按打开字节版本复核，自动保存只重放本次字段差量（有界冲突重读）；Catalog 固定先核对设置再核对 Catalog，扫描在锁外。Recent 只应用本次 MRU 操作。Batch Edit、Split、Generation 同名新建不覆盖，旧删除确认不能删除同名同内容的新文件。
- EG-C1-06：`OwnedWorkDirectory` 统一 AudioCache、SessionContent、CompilerRuns、AudioWorkerExchange 的子项认领。先持活动锁再发布清单；清理顺序先检查活动锁、再独占清单，避免影响活跃 Worker 连接。进程独立读者持清单，遇未知内容、重解析点、占用或身份异常保留再试。账目在普通有效载荷之后删除。读者未释放时会话关闭不强删。
- EG-C1-07：设置弹窗只在持久化成功后生效；初始配置同源；2 秒后台轮询作为唤醒提示，重新读盘并检查空闲、前台任务、弹窗和播放/试听状态。项目接管、播放、音频渲染和开始试听复查，结束手势使延迟到达的试听失效。保留当前窗口布局，按既有音频等价规则决定是否重建，不接管对方 Worker。
- EG-C1-08：每会话一个 64 字节 `quota.v1` 记录（magic、live、reserved、limit、SHA-256），损坏/无法核实不放贷。准入按减法校验，正式路径还核对最新已发布额度；在途保守占额，索引写入失败撤回命中，死字节留待压实或清理。读者在途不会被限额下调强删；0 不新增。无可留存额度仍可使用独立的恢复 spool。占用快照不做跨进程扫描，诊断探针独立测量文件分配量（不含目录/文件系统元数据，非原子快照，不能当作准入依据）。

### 6.2 复现与实测

构建 `eng/CoordinationProbe/CoordinationProbe.csproj` 后，运行 `dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --resources`；无参数另跑 C1a/b 同机回归。两处物理根、四个独立子进程，同步草稿冲突、陈旧扫描、不同字段自动合并、MRU 清空后重新激活、创建清单时清理、活动会话清理、预留后终止本轮受控子进程（预期退出 -1），验证生存方文件和额度。每轮使用种子 126、100 次 600＋300＋300 争 1000 字节，每次只有一个 300 成功，结算 900/0。记录是 IPC＋双边发布总耗时，不是纯锁等待、UI 停顿或音频延迟。

| 最终复跑 | 竞争 p50/p95/p99/最大 ms | 退出至再次准入 ms | 所采子进程的 PeakWorkingSet 合计最大值（非整树峰值） |
|---|---|---|---|
| 1 | 16.21 / 19.14 / 24.13 / 25.80 | 13.73 | 135,770,112 B |
| 2 | 16.16 / 19.61 / 26.51 / 31.33 | 13.65 | 135,766,016 B |

两轮的恢复后单会话样本均为 900 B 有效记录、4,328 B reusable 文件分配量、16,384 B transient 分配量；16 B/pack 文件头不计入记录额度。早期探针把文件头当作死数据且未校验采样命令返回值，已改为失败即终止；该两轮之前的错误采样不作为通过依据。无参项目占位探针 20 个 PASS，退出后 2 次 / 25 ms 重新占位。

- 首轮并行构建压力下，显式设置竞争曾出现通用写入失败而非草稿冲突，未证明具体 OS 错误；后将序列化、刷盘移至锁外，锁内重验版本。父目录被文件占用按存储错误处理。
- 退出后第一次回收曾连续 6 轮未能立即重新准入。追踪到活动锁仍拒绝打开；不得按进程退出即返还。失败后保持无留存，其他会话造成的额度不足允许后续请求间隔至少 1 s 再试；无等待线程。修订后四轮冷启动各 100 次竞争通过，恢复分别为 21.58、13.91、1020.75、20.84 ms。此处第三次为延迟重试，不能承诺退出即回收。

### 6.3 自动回归和未覆盖项

- Common 81/81，Application 筛选 152/152（含 `SharedResourceTests` 、配置/目录/Recent/额度与前序项目协调）。收紧自有文件名匹配后再次通过；即使扩展名相同，也保留 `foreign.pages` 、`mt_other.mpk` 等未知数据。额外覆盖索引写失败、超长溢出、撤销占用、读租约、并发清理和不同配置字段合并。
- Desktop 筛选 167/167，另跑 `ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry` 1/1：不可见 WPF 宿主在模拟 Render 前台任务期间收到三次配置变更，实际刷新入口拒绝中途切换，结束后读取最新值、重复刷新及切回原值；不等同于真实离线渲染设备实验。
- `PersistentBassMidiAudioWorkerHostIntegrationTests.IndependentWorkersKeepTheirOwnExchangeAndPlaybackAcrossPeerFailure` 等共 9/9。固定 BASS DLL 校验、win-x64 Native AOT 测试版放在工作目录的 `.tmp/c1c-tests/worker` 。同一测试宿主启动不同真实子进程，合成静音 SFZ、默认输出设备，播放时另一侧试听、清理、关闭，另起替换方并仅终止该测试创建的进程；生存方 PID 未变、帧位置继续前进、正常停止无 fault。此项验证的是进度与进程隔离，不是听感或多窗口真实编曲。未写 dist。
- Persistence 中 `SessionContentDirectoryLease|ProjectPublicationRaceTests` 17/17。扩到 `PersistenceContractV2Tests` 共 26/28，仍为 §5.3 的 V3/V4 哈希问题；复核工作树 CRLF、索引 LF，仅对输出目录这两个文件的内容在内存中转 LF 后，分别匹配 `8aea8413…`、`c88b0c5f…`。未更改冻结协议或断言。
- 未实测跨账号/跨登录、重启、物理断电、真实磁盘耗尽、双前台 UI 交错操作与全状态音频矩阵；模拟写失败与受控退出不能替代这些。未做所有指令点抢占、独立锁等待分位、完整 UI 停顿和全进程树峰值采样。多进程测试中的文件是合成负载，不证明百万音符场景已验证。当时计划由 C1d 继续完成文件槽、预算与总门，不在本轮开放 C2。

## 7. C1d｜持久音乐槽与综合门

同机、同 Windows 账号/会话、NTFS、独立测试目录与进程，2026-12-14。前序无参协调探针的 X/Y 字节示例只作行为基线，不能与这轮完整读写时长直接相减。应用入口继续单实例；启动仅探测可用性、安排后台维护，不读入音乐。C1d 不绑定现有产品剪贴板。

### 7.1 复跑

```powershell
dotnet build eng/CoordinationProbe/CoordinationProbe.csproj -c Release --no-restore /m:1 /nr:false
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore /m:1 /nr:false --filter 'FullyQualifiedName~MusicSlot|FullyQualifiedName~MusicCodec'
```

- [服务与撤销测试](../../src/midora-core/Midora.Application.Tests/MusicSlotTests.cs)、[协议与数量门](../../src/midora-core/Midora.Application.Tests/MusicCodecTests.cs)、[独立进程屏障](../../eng/CoordinationProbe/MusicProbe.cs)。测试源为可重建合成序列，独立目录在测试输出内，结束只清理本轮自建测试根。以变更代号、行值、边、长度、读取得到的标签与文件数验证，不记录正文。
- 头/页/目录/依赖和总量以 C1 §7～9 为准；单份 16 GiB，当前作用域 32 GiB（不乘以同用户进程数），按逻辑文件长度和剩余预约准入，另保留可用空间余量 64 MiB，含固定控制文件；不是文件系统硬配额或跨账号全盘预留。每私有目录超过 256 个条目拒绝继续无界枚举。未知内容可能导致保守拒绝，绝不为准入先删当前。正文缓冲最多 1 MiB、深度表最多约 1 MiB；没有按音符数分配的 ID 表或全目录数组。测试字节上限与正式产品字段上限分开。

### 7.2 实测（最终 --music）

每个进程一轮 0/1/4,095/4,096/4,097、40 万、100 万等九组，1/2/4 进程共 63 个样本。每组有 4,097 条跨页共享边、一个数值点，故 0 表示音符数而非空槽。标签区分各次发布。下表为同一进程首次和紧随其后的暖态密集百万音符原始值（24,053,660 B/代）。每次快照写一次、发布前完整读一次、取得当时 current 后再读一次，另有小索引和锁内头部读取，不是物理磁盘流量。首块与刷盘均从操作开始算，后续列为各阶段增量；回读校验包括关写句柄与重开。进程首次启动不等于清空 OS 文件缓存。耗时 ms，内存 B，分配为发起线程本次累计，堆/私有/句柄为操作结束采样，WS 为进程至当时峰值。每种负载样本数不足，不推算可靠分位。

| 进程数 | 轮 | 首块 | 至刷盘 | 回读校验 | 至切换 | 返回清理 | 获取/解码/释放 | 分配 | 堆 | 私有 | 峰值 WS | 句柄 |
|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 首 | 109.57 | 362.93 | 240.35 | 11.74 | 12.50 | 319.30 | 1596272 | 2379472 | 12832768 | 37306368 | 231 |
| 1 | 暖 | 6.26 | 217.56 | 124.80 | 6.17 | 7.88 | 115.14 | 410336 | 2838224 | 12836864 | 37445632 | 231 |
| 2 | 首 | 122.76 | 348.83 | 195.99 | 6.53 | 5.45 | 256.39 | 1605024 | 2383104 | 12677120 | 36659200 | 232 |
| 2 | 首 | 87.37 | 324.21 | 168.66 | 10.52 | 9.95 | 261.05 | 1622936 | 2399416 | 12693504 | 36458496 | 231 |
| 2 | 暖 | 5.19 | 258.24 | 240.48 | 12.40 | 22.65 | 300.07 | 444688 | 2878512 | 12967936 | 37842944 | 233 |
| 2 | 暖 | 10.53 | 276.78 | 226.99 | 12.00 | 18.96 | 213.84 | 413192 | 2822120 | 12783616 | 37384192 | 231 |
| 4 | 首 | 270.02 | 600.49 | 271.79 | 50.66 | 25.09 | 348.77 | 1647968 | 2424096 | 13578240 | 38404096 | 232 |
| 4 | 首 | 127.41 | 456.43 | 272.63 | 19.01 | 19.03 | 452.96 | 1660160 | 2436320 | 12984320 | 37818368 | 232 |
| 4 | 首 | 224.65 | 553.87 | 271.40 | 32.56 | 7.36 | 375.38 | 1653304 | 2429808 | 13258752 | 37908480 | 232 |
| 4 | 首 | 172.13 | 497.22 | 277.23 | 11.15 | 7.06 | 379.72 | 1656120 | 2433080 | 12910592 | 37715968 | 232 |
| 4 | 暖 | 6.20 | 446.99 | 238.93 | 19.25 | 25.54 | 238.51 | 471632 | 2942400 | 13688832 | 38854656 | 233 |
| 4 | 暖 | 11.74 | 441.72 | 247.85 | 19.49 | 36.15 | 211.94 | 437752 | 2888032 | 13746176 | 39104512 | 233 |
| 4 | 暖 | 17.37 | 435.21 | 234.87 | 16.04 | 14.97 | 233.13 | 498296 | 2941856 | 14159872 | 39145472 | 233 |
| 4 | 暖 | 23.39 | 468.67 | 250.45 | 30.50 | 3.22 | 219.04 | 449760 | 2895552 | 13717504 | 38854656 | 233 |

- 1/2/4 进程连同测试协调父进程的峰值 WS 求和上界分别为 90,357,760 / 134,213,632 / 228,270,080 B，非同时峰值；每轮后检查 1 GiB 保护线，未触及。最终单进程百万暖态到切换 348.53 ms，四进程暖态同工作量约为 686.12～749.62 ms/请求，包含并发 I/O 和调度，不能归因于锁。40 万稀疏单进程 9,641,900 B，至刷盘 67.36 ms，复验 42.32，切换 5.93，清理 6.85，读 47.89。稀疏百万至刷盘 167.41 ms，读 128.55 ms。
- 4,097 音符＋16,777,217 B 字段单进程实占逻辑长度 16,911,125 B，至刷盘 99.21 ms，读 73.47 ms；另 16 MiB 长字段在第 5 块接收时取消到退出 1.84 ms，无提交。实际 100 万节点、400 万边写入＋发布前复验＋再读 1065.25 ms。16/32 GiB 只测算术与缩小额度，没有写满磁盘。未测产品窗口停顿、正式命令与其他活跃编辑叠加后的堆峰值或断电。

### 7.3 工程门（分支核销，不代替签收）

| 编号 | 实测、恢复与限制 |
|---|---|
| 01～04 | 逐项见 §5.1。本轮无参重跑 20 个 PASS，进程退出后第一次重获，四子进程峰值 WS 求和 221.1 MiB。不宣称任意非协作程序或挂起窗口的前台行为已验证。 |
| 05～08 | 逐项见 §6。本轮 --resources 再测 100 轮，IPC＋争用 p50/95/99/max 为 16.54/19.63/25.56/27.15 ms；退出至重新准入 19.94 ms。Worker 沿用 §6.3 实测，本轮不改后端。 |
| 09 | 非法/重签头、未知能力、类型、伪造作用域、截断与尾随、错误页号/长度/编码、Gate 回绕、无效 Key、非有限值、错误引用/环/重复、深度 63/64/65、短字段、最后一页翻转。先暂存的 4,096 行也没有提交并已释放；固定字节与不同代音乐等价。无路径和可执行类型，旧代码不进入映射执行器。 |
| 10 | 源修订变化、取消、提交前各故障不删源；已切换丢回包不删，删源冲突返回仅复制。两写者按切换顺序；真实子进程分别在预留、首块、刷盘、验证、就位、切换前后终止，前六次读原代，最后一次读新代，均收敛到 1/0（完整代/准备文件）。测试适配器使用两真实项目会话和 4,097 音符：一次真实删源、源 Undo、源退出后目标一次粘贴，清槽后目标独立 Undo/Redo，复验数量与位置。 |
| 11 | B 锁 X，A 发布 Y，C 用过期标记清空失败、重查后清空，D 回收保留 X，B 仍读到 X，释放后 0/0。另终止读者：首轮立即清理曾得到 2/0；先用测试端两次重试验证约 35.6 ms 后可释放，再改为服务只对共享冲突在锁外 25/100/400 ms 有界退避，两轮调用各 45.68/13.52 ms，均为 1/0。超时仍保留并计费。 |
| 12 | 全部参与者退出重开、兼容字节继续读取、异根复制拒绝、ACL 不满足拒绝，缺索引、损坏、未知协议、缺文件不推断新代；启动探测不清损坏内容。未实测不同账号/登录会话、换装不同二进制、系统注销/重启和断电。ACL 和协议测试不能替代这些。 |
| 13 | 见 §7.2；小额度双满阻止第三份、释放后重试、读取占用及独占失败留存。四进程固定种子 17501：D 持旧代、A/B 在验证或切换前屏障竞争、C 同时回收，100/100 成功；屏障至写者与回收者响应（含 IPC，非锁时长）p50/95/99/max＝11.69/15.68/18.13/18.93 ms。每轮无历史累积。长时间真实命令负载仍归 C2～C4。 |
| 14 | 原单实例启动和本地命令不改道，回归见下。未做手工跨窗口、真实 OS 文本与全消费者联调。 |

### 7.4 C2 接入边界

| 入口与责任方 | 调用、重复操作与反馈 |
|---|---|
| C1a/b 项目打开、定位、保存服务 | UI 发起操作，候选持有者负责取消和释放，切换成功后交给文档。重复打开只定位，忙或不可达保留原会话。保存后台准备、切换前可取消；外改先确认，结果不明保留恢复文件并重新核验。详见 §5。 |
| C1c 配置与缓存服务 | 草稿带版本，冲突保留并提示重载；通知只触发空闲时重读。冻结任务不切换配置。缓存先预留、发布或撤销核销一次，所有者负责释放；超额退化为无留存，不停音。见 §6。 |
| MusicCapability.Query / MusicSlot.Current.Query | 不以枚举序号做协议值；返回接入阶段与未实现对象原因。槽查询只验证当前指针与固定头，非完整粘贴授权。仅在服务内部保存变更凭据；UI 不展示路径令牌、锁或 ID。 |
| Publish | 一个实例共用一个服务。工作线程传入冻结源、非阻塞版本复核与可选原子删源回调。复核不得调度回 UI 或重入服务。切换前允许取消，之后封口。Copied、Cut、CopiedNotCut、PublicationUncertain 分别对应已复制、已剪切、已复制未剪切、结果不明请先核对；后两者不自动回滚/重发。异常表示提交前拒绝，保留原源和原 current。C2 若使用异步 UI 提交，须在调用方继续沿用原修订的 staged edit，不在锁内等待。 |
| Acquire / Paste | 工作线程在锁内取得读句柄，调用方 finally 释放 MusicRead（可重复 Dispose）；解码要求独立暂存，完整性、目标修订、取消均通过后执行一次原子命令。每次 Paste 独立。任务 busy 提示重试，未知能力提示用兼容版本重新复制，损坏/权限/配额错误不得假装为空。不支持的类型或 TPQN 整体拒绝。 |
| Clear / CollectInactiveAsync | 清空校验用户看到的变更凭据，过期或已空返回 false，刷新而不盲重试。写/读结束立即尝试一次清扫，启动在后台短暂重试；退出不等待，未清理部分下次复核。只有登记且可验证的文件才处理。 |

### 7.5 Release 回归和未签收项

各测试项目使用 `dotnet test <csproj> -c Release --no-restore /m:1 /nr:false -v minimal` 。最终工程探针构建 0 警告、0 错误。Common 81/81，Compiler 576/576，Desktop 全套 545/545（启动接线后另跑 Clipboard/Startup/WorkspaceNavigation/HostedWorkspace/ProjectFileSession 34/34），Application 收尾相关集 170/170、最终完整 `--no-build` 1348/1348。前一次全套 1335/1336，`MillionLogicalNotesKeepSparseAndFarRegionSnapshotsBounded` 第 145 行 far snapshot 用时 695.03 ms 超过 250 ms，独立详细复跑为 23.30 ms、分配 512 B，最终全套也通过。未调阈值，未证明首轮波动原因。Persistence 283/285，仍为 §5.3/§6.3 两个 V3/V4 冻结 JSON Schema 哈希与工作树 CRLF 的已知差异；未改测试、文件格式或签名。未发布 dist。

**交接结论** ：同用户同机工程切片已实现，保留跨账号、跨登录会话、授权重启、原地实际换版及 §7.2～3 未测项；没有据此签收 C1 全门、冻结正式预算或开放 C2。无法确认权属的裸准备文件/损坏票据保留；无权访问或不可解释的数据阻止破坏性处理。不具备对管理员、同账号恶意篡改、物理断电、文件系统损坏的恢复保证。实际跨项目业务闭包、用户确认和界面回归仍需按 C2～C4 完成。
