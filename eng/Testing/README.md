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

## 仅在用户明确同意后运行

先说明要验证的范围及影响。每次只开所需项目与开关，有更小范围时按测试名继续筛选。实窗测试可能抢焦点、弹菜单和捕获鼠标；实时音频测试会访问真实输出设备，可能发声。它们不互相授权，不授权 computer-use、本地发布、提交或推送。

```powershell
# 只验证 WPF 交互
dotnet test src/midora-desktop/midora-desktop.slnx -c Release --filter 'Category=Interactive' -e MIDORA_INTERACTIVE_TESTS=1 -e MIDORA_REALTIME_AUDIO_TESTS=0

# 仅真实音频用例，须另行具备测试音色库、BASS 目录及对应 Worker
dotnet test src/midora-audio/Midora.Audio.Bass.Tests/Midora.Audio.Bass.Tests.csproj -c Release --filter 'Device=RealtimeAudio' -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=1
```

完整 `Test-NonUIRelease.ps1` 包含物理音频验证。需在原参数上显式加 `-AllowRealtimeAudio`，否则脚本立即拒绝。仍核对基线数量、全部通过和零跳过；不能用静默子集替代。

### C2 窗口探针

[实窗验证说明](../../misc/Midora-C2a-Window-Verification-2026-12-14.md)。构建不需要开启开关。只有当次授权后才运行以下示例；使用子进程专属环境，不改变当前终端或其他测试进程。此示例是实窗、不带音频的 `--verify`：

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

## 维护规则

新交互用例使用 `InteractiveFact` / `InteractiveTheory` 与 `[Trait("Category", "Interactive")]`，进到任何可能打扰用户的路径前调用 `InteractiveDesktop.Require()`。实时音频使用 `RealtimeAudioFact` / `RealtimeAudioTheory`、同一分类、`[Trait("Device", "RealtimeAudio")]` 和 `InteractiveAudio.Require()`。独立探针从入口检查，包含测试子进程。没有开关、空值、`0` 及其他非精确 `1` 的值都不允许执行。以上开关只约束显式接入的测试和探针，不是操作系统隔离，也不作用于正式程序。
