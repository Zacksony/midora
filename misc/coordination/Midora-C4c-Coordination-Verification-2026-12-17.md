# C4c｜项目写保护、窗口和共享资源组合验证

2026-12-17 · 基线 `de22b99` ＋本工作区 C4a～C4c；Windows x64、本机 NTFS、同一账户及同一交互会话，Release，.NET SDK 10.0.404，运行时 10.0.16。对应 [06h §5 / T-MI-12c](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4c)、[D-MI12.b～d](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#c4-questions)、[ADR-MI-001 §20](Midora-C1-Coordination-ADR-2026-12-14.md)、[C1 工程门](../Midora-Next-Development-Requirements-2026-09-11/execution/06c-Multi-Instance-Foundation-C1.md)。接续 [C4b](Midora-C4b-Slot-Verification-2026-12-17.md)。

**结论：** 本机上述范围内，隔离候选未发现第二写者、误删活动材料、缓存超发或共享设置抢停播放。窗口定位确实存在前台成功和系统拒绝两种结果，两者都没有放开文件写权。静默测试 385 项通过，另有一个独立的双 Worker 实时测试通过；独立 CLI 和真实 WPF 场景不计入 xUnit 项数。不是平台全通过或切换许可。普通入口不变，C4d 承接负载与长会话，C4e 才考虑切换和一次合并 UAT。

## 1. 实测矩阵

以下均为本轮工程复验；除明确列出的模拟外，进程竞争、窗口、文件与目录操作均用真实隔离进程或测试根。多个程序根位于同一 NTFS 卷，非多台机器。所有测试材料均为合成数据，不使用用户项目、系统剪贴板或用户偏好。

| 门 | 执行路径与预期 | 实际结果及边界 |
|---|---|---|
| EG-C1-01 | [项目探针](../../eng/CoordinationProbe/Probe.cs) + [WPF](../../eng/WindowProbe/Verification.cs)；A/B 两个根，四参与者争用同一文件，每轮只许一个持有者 | 通过。相对参数、大小写、硬链接和本卷可用的短名称均指向正确持有者。真实 UI 忙、模态、Dispatcher 阻塞及过期请求不抢权，前台结果见 §3。协议不兼容为模拟。 |
| EG-C1-02 | A/P、B/Q 都修改后相互打开；取消关闭、切换未完成时退出、失败候选和预热失败 | 通过。互开后仍为 P/Q 且都为 dirty。Q 候选已持锁时取消，P 仍脏、Q 再次可取得；重复到同一边界终止持有者，两个正常新会话均能独占重开。实窗关闭取消未丢项目；坏包及音频初始化失败由 Desktop 会话测试另验，不是实窗磁盘故障。 |
| EG-C1-03 | 真实首存、同名 Save Copy、覆盖别名、同一目标 Replace 及 Move | 通过。双方同步创建、打开、另存各一胜。外窗不能覆盖已占用目标；§2 分别检查名字和文件 ID，不用组合键失败代替各键均受保护。 |
| EG-C1-04 | [外改与保存](../../src/midora-core/Midora.Application.Tests/ProjectFileCoordinationTests.cs)、[迁移](../../src/midora-desktop/Midora.Desktop.Tests/FormatMigrationDesktopTests.cs)、[发布竞争](../../src/midora-core/Midora.Persistence.Tests/ProjectPublicationRaceTests.cs) | 通过。Format 4 取消／另存／备份覆盖以及 Format 1～3 迁移见 §2。磁盘满为异常注入，非实盘写满；不承诺约束非协作进程的任意写入。 |
| EG-C1-05 | [配置与目录](../../eng/CoordinationProbe/ResourceProbe.cs)、实窗预设＋Recent、共享设置测试 | 通过。同根同字段只允许一次提交，旧草稿明确冲突；不同目录字段并存。扫描期间移除源音色库后，过期结果被拒，既有 Catalog 和另一根设置字节不变。这里测的是扫描结果提交，不是 SF2 解析性能。同名预设删后重建拒绝旧窗口再删；清空 Recent 后旧窗退出未复活条目。 |
| EG-C1-06 | 两根各两个进程，再以同根四进程创建、退出、清理 | 通过。四类目录独立读者持有时零回收，释放后收回四项。包括真实符号链接、创建中、活跃、未知、正常退出和异常终止，详见 §4。 |
| EG-C1-07 | 实窗、当前 Native AOT Worker、默认 WASAPI 设备、独立故障测试 | 本机组合通过。非音频设置、任务冻结、文件导出、播放准备失败、同时试听和播放、空闲重建次数、对端退出及故障见 §3。非听感、长时稳定性或多设备测试。 |
| EG-C1-08 | 同根缓存同时预留、提交、取消、死亡、下调和设零 | 通过。额度按根、内容按会话，100 轮无双发；§4 区分总额度、预留、有效记录及物理占用。 |

## 2. 文件写保护：何时允许第二个项目打开

- `--project-owners`：四进程，种子 125，100 轮同时放行，最后一轮套件四角色各胜 29、20、21、30 次，每轮均恰好一胜；首次正式成功套件为 21、25、22、32，也无双写。随机数只打乱发令顺序，不指定获胜者。最终持有者在切项目过程中被测试主动终止（角色 3，退出码 -1）；旧路径第 2 次申请取得，耗时 23 ms，又独占重开 P/Q。前一套件的单独持锁退出为 4 次、94 ms。两种耗时不是承诺的回收上限。末轮约 7.1 s，子进程采样峰值之和 221.2 MiB。
- [提交屏障](../../eng/CoordinationProbe/ProjectParticipant.cs)：真实写 `.midora`，分别停在 `BeforePublish`、`BeforeAtomicReplace`、`AfterPublish`。两个竞争者（同根、异根）各自单独争目标名称、原文件标识及新文件标识。换名前通过临时包取得新标识，换名后通过目标取得新标识，保留旧硬链接验证旧标识仍受保护。完成后原路径归新文件，旧硬链接已是独立物理文件，可以另开；保存者 clean，Q 仍 dirty。
- 外改：在同一文件和替换文件两种情形用等长同时间内容检出变化；外改确认后再改、删除或占用备份名均拒绝原授权。另造有效外部项目：第一次冲突不确认，Save Copy 保留外部字节和当前 dirty；再次确认后，永久副本逐字节等于外部版本且可打开，新包和 Save Copy 都能重开并找到编辑后的轨道。只读时保留写权、原件和修改标记，仍能另存；解除只读后原路径可重试。
- 迁移：以结构最小项目构造三种旧包。Save Copy 产出 Format 4，不解除旧源保护及待保存状态。抢占已确认副本名会失败且不改原件；重新计划后放入完全一致的副本，持仅读句柄证明可复用而非重写。迁移成功后新包为 Format 4，持有权连续，永久副本等于迁移前原件。旧项目格式兼容不等于旧单例程序衔接。
- [故障注入](../../src/midora-core/Midora.Persistence.Tests/MidoraProjectPackageFaultInjectionV1Tests.cs)：提交前取消、模拟磁盘不足、共享拒绝、迁移发布失败与发布后的回执丢失、清理失败、通知失败分开判断。无法确认实际前像时保留恢复材料，不能以迟到的取消或通知失败盲目重写目标。

## 3. 实窗、真实 Worker 与设置

本轮用户分别授权真实窗口与实时设备。工程测试在独立根启动实际 WPF 进程及 HWND，用进程内事件操作自有窗口，不注入系统输入。三次 `--verify` 无音频通过；另两次 `--verify-audio` 通过，第二次加入实际 WAV 写入。无音频的渲染忙态只用前台任务锁，不能视同文件渲染。CLI 的 Located / Busy / ForegroundDenied / Incompatible 与记录授权目标 PID 的测试也不代替实窗。

1. A/B 同时启动，各有独立项目。重复打开与另一安装根通过相对路径和大小写打开同一项目均退出，未在另一根增加 Recent。A 修改后触发真实关闭确认并 Cancel，仍持有原文档；File / New Window 新窗为空。主窗口可见但安排在屏幕外，仍可能切换前台。本次最终音频轮直接观察到 1 次 DENIED、3 次 busy（前台任务、模态、Dispatcher 超时）、2 次 FOREGROUND。拒绝时明确提示用任务栏切换；挂起后迟到回调未恢复最小化窗口。测的是服务返回及窗口状态，不是人工视觉评审。
2. A 保存 All Tracks 标签，B 保持自己的 Arrangement；新开 A 恢复标签且无旧 Undo。B 在 A 退出后仍保持项目；重开的 A 被强制终止，两份项目最终都可再次取得。现行普通单窗入口只做同构建转发对照，不测试旧程序过渡。
3. [实窗参与者](../../eng/WindowProbe/Program.cs) 以提交后的通知数、当前配置差异、[Worker 登记](../../src/midora-audio/Midora.Audio.Bass/AudioWorkerProcessGroup.cs) 及原进程句柄为依据。以下取最后一轮，数字为进程内累计直接登记数，不是同时运行数：

| 阶段 | 试听窗 A | 播放窗 B |
|---|---|---|
| 启动、切换事件辅助线 | 初始 1；两窗各收到一次外观更新 | 初始 1；外观更新后仍为原进程，计数 1 |
| B 导出期间 A 提交 Render-Ahead 211、212、213 ms | 空闲接管 213，累计 2 | 先完成准备验证，切入实际渲染前等待 A 提交；验证 48 kHz 混音 480,000 帧。两个文件子进程已退，常驻身份不变，累计 3；前台任务结束才应用一次，常驻重建后累计 4 |
| B 准备失败；随后 A 试听，B 真播放；第三窗提交 305、306、307 ms 后退出 | 试听期间仍为原进程，累计 2，零配置接管 | 负游标触发进入准备后安全退出，设置锁释放。正式播放中仍为原进程，累计 4，零配置接管 |
| 各自空闲、关闭与异常退出 | 结束试听接管 307 一次，累计 3；正常关闭。重开后另一个常驻随测试主进程强制退出 | 同伴退出前后 Tick 都继续前进；停止后接管 307 一次，累计 5，再正常关闭 |

- 音频轮用自行生成的全零 WAV 与 SFZ，不用用户音源；验证默认设备实际调度、生命周期及文件帧数，未评价听感。最终轮 B 的进度抽查包括 23→38、737→756、794→817、2208→2223、3363→3379 Tick。两窗及重开窗口共观察的 7 个常驻进程逐一等待退出。准备失败验证的是待启动期间拒绝接收及失败后恢复，不是模拟设备丢失。
- [独立 Worker 故障用例](../../src/midora-audio/Midora.Audio.Bass.Tests/PersistentBassMidiAudioWorkerHostIntegrationTests.cs) 单独通过：真实 Native AOT、空事件计划，依次正常关闭、异常终止同伴 Worker，存活 Worker 身份不变、采样位置继续前进、停止无故障。与强制退出整个同伴窗口为两种不同故障。

## 4. 共享和隔离的边界

- `--resources`：实际物理根 A 写 Direct 音符，根 B 仍空、随后独立写 Logical 音符；两根各由同根另一进程验自己的正式载荷。程序配置、目录自动写、Recent 与 Catalog 竞争见 §1。音乐另受 SID 限制；本轮没有切换账户。
- AudioCache、SessionContent、CompilerRuns、AudioWorkerExchange 分开验。四进程同根同步创建及扫描时，不回收活动项。所有者退出使用后，控制器独立读者仍在则 0 项，释放后 4 项。每类都在测试目录内建立指向另一测试根的实际目录符号链接，清理器均保留，探针只解除它自己建立并核对过的链接后才回收。异常终止持有预留的进程后，缓存核销、其余三类残留清理和存活方读取分别核对。
- 额度单位为字节。常驻 600、在途 300，取消后回到 600/0，无半成品命中；另一方可提交至 900/0。上限从 1000 降到 500 再设零，既存记录仍为 900，超额分别为 400、900，可用始终为 0，拒绝新增。只有来源会话能读自己的 PCM；关闭两个持有会话后有效、预留和记录字节均为 0。上限仍为零，不能重启写入。
- 两提交方争同根 1000 的剩余额度（600 + 300 + 300），种子 126，100 轮每轮只一胜且结账 900/0。末次 IPC＋争用耗时 P50/P95/P99/最大为 14.76/16.87/22.60/26.03 ms；参与组峰值工作集之和采样最大 215.3 MiB。异常终止后恢复受理 10.88 ms；独立磁盘样本：记录 900、reusable 分配 4328、临时 spool 16384。文件系统分配和临时区不是有效记录配额。各子进程历史峰值求和不等于同时常驻，亦非完整进程树长会话统计。

## 5. 复跑命令和异常记录

工作区根执行；需先还原相应依赖。静默结果按以下次序为 Common 81、Application 90、Persistence 46、Desktop 150、Audio.Bass 18，均无失败或跳过；重复执行不累加。仅为相关回归，不是全仓计数。两个探针 Release 构建均 0 错误、0 警告。

```powershell
dotnet test src/midora-common/Midora.Common.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~ProjectFileCoordinationTests|FullyQualifiedName~CoordinationFoundationTests|FullyQualifiedName~SharedResourceTests|FullyQualifiedName~ProjectOpenCoordinatorTests|FullyQualifiedName~RecentProjectsServiceTests|FullyQualifiedName~ApplicationPreferencesStoreTests|FullyQualifiedName~InstrumentCatalogStore" --logger "console;verbosity=normal"
dotnet test src/midora-core/Midora.Persistence.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~ProjectPublicationRaceTests|FullyQualifiedName~MidoraProjectPackageFaultInjectionV1Tests|FullyQualifiedName~PersistenceContractV2Tests|FullyQualifiedName~InstrumentChangesPersistenceTests"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "(FullyQualifiedName~DesktopWindowLaunchTests|FullyQualifiedName~FormatMigrationDesktopTests|FullyQualifiedName~PresetStoreTests|FullyQualifiedName~DesktopSessionControllerTests.SharedSettings|FullyQualifiedName~DesktopSessionControllerTests.AudioWorkerRebuild|FullyQualifiedName~ClipboardSelectionRoutingTests|FullyQualifiedName~ProjectFileSessionTests|FullyQualifiedName~WorkspaceNavigationRecoveryTests|FullyQualifiedName~SharedSettings|FullyQualifiedName~Startup|FullyQualifiedName~WpfInteractionRegressionTests|FullyQualifiedName~MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces)&Category!=Interactive" --logger "console;verbosity=normal"
dotnet test src/midora-audio/Midora.Audio.Bass.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~AudioWorkerProcessGroupTests|FullyQualifiedName~AudioUnitCacheStagingTests|FullyQualifiedName~PlaybackSpanCacheStagingTests|FullyQualifiedName~UnitPcmCacheIoBridgeTests"
dotnet build eng/CoordinationProbe -c Release --no-restore -m:1 -nr:false -v minimal
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --project-owners
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --project-io
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --resources
dotnet build eng/WindowProbe -c Release --no-restore -m:1 -nr:false -v minimal
```

[项目 I/O](../../eng/CoordinationProbe/ProjectIoProbe.cs) 用 0、1、4095、4096、4097、40 万、100 万音符，各 3 轮。百万样本打开供编辑 1010.38 / 923.85 / 939.82 ms，保存 1626.62 / 1708.83 / 1668.49 ms，进程累计峰值工作集 1021.9 MiB。每轮从普通读到重新检查的托管累计分配约 802 MiB，非保留增量。复读比数量和尾音符 Tick，不等于每个音符逐一比对或大型工程全流程。

**非静默复验仅限当次分别获准。** 按 [测试分组与子进程开关](../../eng/Testing/README.md) 单独运行 `--verify`；带音频那轮改为 `--verify-audio "<新建的 Worker 目录>"`，并且仅对该子进程同时授权两个开关。下列占位均换成本机绝对路径；测试 Worker 在仓库独立 `.tmp` 目录构建，不是 `dist` 发布。本次 Worker SHA-256 `11090caa4f2c990f9da4ec5618f21f56a78e62ac86a08b795ae016b24950afd3`，原生三库通过[固定基线](../../src/midora-audio/bass-native-baseline.win-x64.json)验证；不把当次构建哈希作为以后发布基线。

```powershell
dotnet publish src/midora-audio/Midora.Audio.Bass.Worker -c Release -r win-x64 --no-restore -p:BassNativeDirectory="<固定原生库目录>" -o "<新建的 Worker 目录>" -m:1 -nr:false
dotnet test src/midora-audio/Midora.Audio.Bass.Tests -c Release --no-build -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=1 -e MIDORA_BASS_NATIVE_DIR="<新建的 Worker 目录>" -e MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER="<新建的 Worker 目录>\Midora.Audio.Bass.Worker.exe" --filter "FullyQualifiedName~PersistentBassMidiAudioWorkerHostIntegrationTests.IndependentWorkersKeepTheirOwnExchangeAndPlaybackAcrossPeerFailure" --logger "console;verbosity=normal"
```

**保留首次失败：**

- 新增相对路径夹具先后在底层身份检查和打开候选处被要求提供绝对路径。两次都未进入要验证的写权竞争，改为按调用方工作目录解析后再交底层；另用真实 WPF 相对命令行参数验证入口。没有放宽正式路径校验。
- 初版 Worker 探针把 Windows Job 总数视为直接 Worker 数。一个受控子进程的两次采样曾读到 `job=2/3, registered=1, assigned=1`，无法从该结果推断是何种额外进程。改为登记时计数并校验 PID、创建时间及退出；进程组测试用可控无窗子进程验证稳定和更换两种情况，音频相关 18 项通过后再连跑三次均通过。未改 Job 资源统计、任务调度或后端声音。

## 6. 尚未验证和交接

- 同根不同账户／同用户不同登录会话、跨会话前台拒绝、物理 ACL 受限环境、注销与整机重启后状态未测。需获准的本地多账户测试环境：在同一可写安装根及另一独立根复跑同文件争用，核对看不到对方时仍拒绝写、Peer 定位只在本会话、音乐槽按 SID 隔离，配置和额度按根共享；再分别注销和重启核对持久项与失活租约。无此环境不签为通过。
- [C4b 的同根历史协议实测](Midora-C4b-Slot-Verification-2026-12-17.md) 只涵盖协调探针；本轮同一构建的两个真实安装根不等于桌面应用多版本原地轮换。需准备两份支持协调的安装包另核，明确排除旧单例程序过渡。
- C4d 做正式命令能力、冷暖、长会话及进程树预算；C4e 复跑切换差异和人工验收。跨账号、重启、换版及未跑交叉组合不能由本轮结果自动豁免。未修改项目格式或音乐语义，未切换普通入口。
