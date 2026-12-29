# 测试分组与复验

2026-12-14。目标：在用户使用桌面、游戏或输入时，常规测试不打断用户。约束见 [AGENTS.md §1](../../AGENTS.md)。本项只改变验证方式，不修改 SRS、产品交互、用户设置、项目格式、编译或播放语义。

## 默认静默

- 实窗、原生弹层（包括右键菜单和下拉框）、窗口恢复/激活、实际焦点、鼠标捕获及真实音频设备用例标记 `Category=Interactive`。xUnit 在发现时默认跳过，执行入口再次检查。只筛选这些用例不会启用它们。透明、屏幕外、隐藏父窗口、无任务栏图标都不是隔离。
- 日常运行使用下面的进程级关闭值，避免继承终端设置。不要把开启值写进用户/系统环境、IDE 配置、仓库默认配置或父进程。不要通过系统剪贴板或全局输入验证控件。
- 仅要检查跳过以外的失败时，可加 `--filter 'Category!=Interactive'`；这不代表通过了交互测试。MemoryStage6 的零跳过检查只针对明确筛选后的静默集。交付时区分通过、失败、按策略跳过、未执行。
- 默认仍验证真实 BAML、测量布局、未弹出的菜单命令、选区与数据绑定。需要观察真实弹出位置、焦点转移、捕获或物理设备的断言保留在交互组。不要在普通测试里调用会显示真实菜单或对话框的事件处理程序；优先复用构建命令和数据的代码。
- WPF 主题用例每个进程只创建一个 Application。默认执行离屏版；明确开启时改用含离屏断言的交互版，避免在同一进程中重复创建 Application。未授权的 WindowProbe 退出码为 2，在创建 WPF 应用、启动任何子窗口及验证准备之前返回。

仓库根目录，PowerShell：

```powershell
dotnet test src/midora-desktop/midora-desktop.slnx -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
```

### C4a 独立基线（静默）

- 先用上面的关闭开关运行 Release 的 `Midora.Persistence.Tests`，再用 `pwsh -NoProfile -File eng/Testing/Test-FrozenJsonSchemas.ps1`。按原始 SHA-256 对照源文件、两处构建输出、测试仓库中两种 Git 检出；不改当前索引、用户配置或冻结值。已有工作副本若遗留 CRLF，应先核实是否有本地改动，脚本不代为覆盖。V1 manifest 刻意混合换行，不能统一格式化。
- `dotnet run --project eng/CoordinationProbe -c Release -- --music-baseline` 在独立目录中只终止自建参与进程。分别记录退出、首轮回收、后台维护、解除占用和重开；失败保留带随机标记的合成现场，不复用。原 `--music` 即刻断言独立保留。适用范围与复验见 [C4a](../../misc/coordination/Midora-C4a-Baseline-Verification-2026-12-17.md)。
- C4b：同一探针还可指定 `--music-released`（只核验退出后的租约与独占句柄，确认释放后仍要求首轮 1/0）和 `--music-faults`（正式音符、事件乐器、SubVoice、四参与者及重置中断）。前者不取代 `--music`，不要跳过失败记录。仅自建独立目录和自建 CLI 进程。
- `pwsh -NoProfile -NonInteractive -File eng/Testing/Test-MusicSlotVersions.ps1` 需要本地完整 Git 历史及锁定 SDK／依赖。构建当前与两个指定历史协调探针，在仓库 `.tmp` 唯一测试目录内轮换探针、保留槽；失败保留现场。不是桌面应用、旧单例版或跨账号测试。[C4b 结果与边界](../../misc/coordination/Midora-C4b-Slot-Verification-2026-12-17.md)。
- C4c：[项目、窗口与共享资源](../../misc/coordination/Midora-C4c-Coordination-Verification-2026-12-17.md)。同一 CLI 单独指定 `--project-owners`（跨根真实项目写保护、交接和自建子进程中止，不测旧单例衔接）、`--project-io`（合成数据至百万音符）、`--resources`（自建根内链接、配置、音乐、缓存、目录与进程退出）。只验项目仲裁时请用专项，不把旧转发入口混算在内。
- C4d：[正式事务与长会话](../../misc/coordination/Midora-C4d-Clipboard-Verification-2026-12-17.md)。使用同一 CLI，`--music-guard` 只在独立子进程上故意触发停止（预期 STOP 后 PASS）；再逐条运行 `--music-matrix`、`--music-smoke`、`--music-sizes`（可追加单一族名：`load`、`marker-load`、`parameter-load`、`structure-load`、`arrangement-load`、`timing-load`、`logical-load`）、`--music-soak`（先 300 轮短测，再至少 30 分钟）。规模和长测只在资源充足时串行执行；6 GiB 私有字节或工作集、系统可用低于 2 GiB 或持续异常增长即停，不能将多轮各自的上限当作合计保护。无需实窗、系统剪贴板或实时音频。

- C4e：[普通入口成对复验及 UAT 准备](../../misc/coordination/Midora-C4e-Desktop-Rollout-2026-12-18.md)。PowerShell 7.2+ 在仓库根运行 `./eng/Testing/New-C4eVerification.ps1 -BassNativeDirectory <固定基线目录>`，创建独立的 `.tmp/C4e-*` 与 `outputs/C4e-*`，不启动桌面端或实时音频、不写 dist。另可用 `dotnet run --project eng/CoordinationProbe -c Release -- --music-faults reset` 单测三个重置中断点；完整门仍是无后缀的 `--music-faults`。
  - C4e 后已移除独立候选宿主。日常验收使用 `src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64/Midora.exe`，同根多窗用 File → New Window。成对复验用同一份 Desktop 构建生成 Ordinary、Control 两个隔离根，任一根缺文件、字节不符或静默检查失败即中止。依照 SRS §3.3、§16.34、§20.6.1，不合并旧根的 Data 或 .tmp，不改项目、剪贴板协议或音频行为。只有 [VM 历史版本互读](C4VM/README.md) 需要从固定提交提取旧启动逻辑。

- C4d [Direct 音符追加补测](../../misc/coordination/Midora-C4d-Direct-Note-Paste-2026-12-17.md)：先验证同一保护线程，之后串行运行 `--music-sizes load` 和 `--music-paste local`、`--music-paste same`、`--music-paste reopen`、`--music-paste cross`。后四项分别测原剪贴板同项目、候选同项目、同进程换文档和两个进程；每种使用两批新进程，先预热再交换密集／稀疏顺序。只对比命令内 Paste 到提交的 `done`，不要把 Copy、控制端墙钟或故意等待读者的轮次并入。

## OPEN 文件打开回归

普通版的[静默命令、脱敏合成样例及一次人工验收](../../misc/Midora-Next-Development-Requirements-2026-09-11/execution/06i-Unified-File-Opening-OPEN.md#open-gates)。在仓库根执行 `dotnet run --project eng/CoordinationProbe -c Release -- --open-samples`，只在探针输出目录新建 `UAT-OPEN-*`，自检项目、ZIP、导入提示和端口复审，不启动桌面程序。真实文件拖放、Open With、输入焦点和播放检查留给人工验收。

## 编辑正确性回归

[编辑正确性验证包](EditCorrectness.md)：用 `pwsh -NoProfile -File eng/Testing/Test-EditCorrectness.ps1` 执行静默 Quick。大改加 `-Suite Full`，可用 `-Midi` 追加固定 9KX2 样本的桌面命令链。核对数据、选区、属性、剪贴板和历史，不以性能探针能跑完代替正确性断言。

## 批量编辑性能回归

[有界批量编辑验证包](BulkEditPerformance.md)：日常 Quick、大改 Full、P1～P5 专项、分割曲线、历史结果比较、其他性能验证入口索引。编辑后首屏、选区、概览、编译及任务回收另跑 [PostEdit](PostEditPerformance.md)。默认静默，重型验证仅串行运行。

[Segment 预览专项](SegmentPreviewPerformance.md)：`-Suite SegmentPreview`，合成小型 MIDI，测 Arrangement 与顶部 Segments 首屏、冷热平移、缩放回访、像素一致性和分配；不要求本地 MIDI。

## 播放与音频回归

[VI-0 播放基线](PlaybackBaseline.md)：重建配对主端与 Worker 后默认只跑静默投影。可以单独复核已归档的逐次数据、负例和资源上限，不需要真实设备。实窗和真实输出分开授权，组合用例必须同时明确开启。实验副本、已知失败和缺测不可并入通过数。

[VI-a1 缓存验证](PlaybackBaseline.md#journal-receive)：可离线双读分卷和目录、比对实际合成与缓存 PCM、验证跨进程配额和回收，或复核实窗计时副本的停止分段。正式版、带计时版本和控制组不混用。

[VI-a2 停止验证](PlaybackBaseline.md#stop-async)：[完整冷播配对](Read-PlaybackStopPairs.ps1)和[追加诊断](Read-PlaybackStopDiagnostics.ps1)均可离线复算。真实窗口、音频、故障注入和正式计时单列，默认不重跑。

[VI-b1 端点验证](PlaybackBaseline.md#endpoint-drain)：短尾、监听重建、主动打断与故障注入。可离线重建每代设备提交量 / 有效内容量及首次完成顺序，实窗和实际设备另需授权。

[VI-c 主窗提示](PlaybackBaseline.md#window-tips)：同控件开关、光标和输入的成对复算、生命周期与回退检查、人工验收项目生成。已有报告与样本生成均可静默使用；重跑窗口测量需要当次实窗与实际音频两项授权。

[VI-d0 起播与试听](PlaybackBaseline.md#startup)：合成电平、音色与预备预算先离线检查；真实主窗到设备的起播、设备策略及试听组同时要求当次实窗与实时音频授权。归档回读不打开窗口或音频。 [DX2 停流连接短留](PlaybackBaseline.md#stopped-output)沿用该授权与电平前检。

[VI-d 冷播滚动查询与首批供给](PlaybackBaseline.md#rolling)：普通构建、起播计时和供给插桩分开比较。已归档结果可静默验算；复采实窗和实时音频需分别授权。另有 [Pure MIDI 只读跨窗复验](../PureMidiRangeProbe/README.md)、不接设备的[首窗分档](PlaybackBaseline.md#firstslice)与[双版本交错复测](PlaybackBaseline.md#query-pairs)。

[VI-e 热播 PCM 读块、试听交接和首次补环](PlaybackBaseline.md#verified-blocks)：[一条命令离线复核](Test-PlaybackHotArchive.ps1)普通版热播、同场读验、实窗交接、唤醒、冷热查询和失败档案。重采需要分别取得音频、实窗及外部样本授权，不能用插桩版计时替代普通版，也不能把松键或唤醒修复算作缓存收益。 [编辑回归](PlaybackBaseline.md#hot-external)另用同机冻结产品对照，保留原历史画面检查结论。

## 仅在用户明确同意后运行

先说明要验证的范围及影响。每次只开所需项目与开关，有更小范围时按测试名继续筛选。实窗测试可能抢焦点、弹菜单和捕获鼠标；实时音频测试会访问真实输出设备，可能发声。它们不互相授权，不授权 computer-use、本地发布、提交或推送。

```powershell
# 只验证 WPF 交互
dotnet test src/midora-desktop/midora-desktop.slnx -c Release --filter 'Category=Interactive' -e MIDORA_INTERACTIVE_TESTS=1 -e MIDORA_REALTIME_AUDIO_TESTS=0

# 仅真实音频用例，须另行具备测试音色库、BASS 目录及对应 Worker
dotnet test src/midora-audio/Midora.Audio.Bass.Tests/Midora.Audio.Bass.Tests.csproj -c Release --filter 'Device=RealtimeAudio' -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=1 -e MIDORA_TEST_DUAL_OUTPUTS=0
```

**双端点另行授权。** 默认跳过 `SameRateEndpointSwitchDoesNotReuseThePreviousEndpoint`。只有当次明确允许两台同采样率真实输出之间的静音切换，才在单次实时音频测试命令上追加 `-e MIDORA_TEST_DUAL_OUTPUTS=1`，并把 filter 缩至该方法名；同时显式提供 `MIDORA_BASS_NATIVE_DIR`、`MIDORA_TEST_NATIVE_AOT_REALTIME_WORKER`。不改系统设置；缺少第二台匹配设备时不计通过。其他实时音频命令显式传 `-e MIDORA_TEST_DUAL_OUTPUTS=0`。不要在终端全局设置。

完整 `Test-NonUIRelease.ps1` 包含物理音频验证。需在原参数上显式加 `-AllowRealtimeAudio`，否则脚本立即拒绝。脚本关闭双端点授权，只排除上述另测的新方法；原有物理设备项仍全部执行。仍核对基线数量、全部通过和零跳过；不能用静默子集替代。

### C2／C4c 窗口探针

[实窗验证说明](../../misc/coordination/Midora-C2a-Window-Verification-2026-12-14.md)。构建不需要开启开关。只有当次授权后才运行以下示例；使用子进程专属环境，不改变当前终端或其他测试进程。此示例是实窗、不带音频的 `--verify`：

```powershell
$probeInfo = [Diagnostics.ProcessStartInfo]::new()
$probeInfo.FileName = (Get-Command dotnet -CommandType Application).Source
$probeInfo.UseShellExecute = $false
$probeInfo.CreateNoWindow = $true
$probeInfo.Arguments = 'eng/WindowProbe/bin/Release/net10.0-windows/win-x64/Midora.WindowProbe.dll --verify'
$probeInfo.EnvironmentVariables['MIDORA_INTERACTIVE_TESTS'] = '1'
$probeInfo.EnvironmentVariables['MIDORA_REALTIME_AUDIO_TESTS'] = '0'
$probeProcess = [Diagnostics.Process]::Start($probeInfo)
$probeProcess.WaitForExit()
$probeProcess.ExitCode
$probeProcess.Dispose()
```

`CreateNoWindow` 仅避免额外的控制台窗口，不能隔离 WPF。带音频的一轮需同时获准两项，在该子进程内把实时音频开关也设为 `1`，并将 `--verify` 换为 `--verify-audio "Worker 目录"`。不带参数的手动实窗同样需要实窗开关。

仅测 TRACK 整段跨窗：同样设置子进程级开关（实窗 1、实时音频 0），将示例中的 `--verify` 换成 `--verify-track`。在独立新根启动两个真实 WPF 进程，会弹出右键和 Edit 菜单，可能影响焦点；不注入输入、不改系统剪贴板，不运行音频。验证单轨多段、跨 TPQN 两种放置、撤销重做、源窗口关闭、未选段右击吸附分割及撤销、空位右击按蓝线分割、撤销回干净状态、保存后新进程读取视图；不能据此声明已人工按过快捷键。

C4c 扩展了上述两个实窗模式：会新建、最小化、恢复和关闭测试窗口，触发未保存确认框、验证跨安装定位并终止自建窗口。即使 `--verify` 不发声也会影响前台。`--verify-audio` 还将使用独立测试 SFZ、默认设备、实际 WAV 导出和两个常驻 Worker；只传已验证的 win-x64 Native AOT Worker 目录。单独的双 Worker 故障用例、命令和实测边界见 [C4c 验证报告](../../misc/coordination/Midora-C4c-Coordination-Verification-2026-12-17.md)。

## 维护规则

新交互用例使用 `InteractiveFact` / `InteractiveTheory` 与 `[Trait("Category", "Interactive")]`，进到任何可能打扰用户的路径前调用 `InteractiveDesktop.Require()`。实时音频使用 `RealtimeAudioFact` / `RealtimeAudioTheory`、同一分类、`[Trait("Device", "RealtimeAudio")]` 和 `InteractiveAudio.Require()`。独立探针从入口检查，包含测试子进程。没有开关、空值、`0` 及其他非精确 `1` 的值都不允许执行。以上开关只约束显式接入的测试和探针，不是操作系统隔离，也不作用于正式程序。
