# C2a · 独立窗口工程验证

2026-12-14，起点 a89332d。[任务](../Midora-Next-Development-Requirements-2026-09-11/execution/06d-Multi-Instance-and-Basic-Clipboard-C2.md)｜[C1 原始证据](Midora-C1-Foundation-Verification-2026-12-14.md)｜[ADR-MI-001 §8](Midora-C1-Coordination-ADR-2026-12-14.md)。

## 1. C2-0：独立开发宿主的前置核对

沿用 C1 §4～7 的输入、故障矩阵、预算解释及释放条件。本轮先在代码修改前以 SDK 10.0.404、Release、--no-restore /m:1 /nr:false 复跑 CoordinationProbe 的无参、--resources、--music 三轮，均退出 0。逐行仅核销已测分支，非正式入口批准。

| EG-C1 | 结果／证据 | 对 C2a 的处理 |
|---|---|---|
| 01 | 真实争用、硬链、短名、定位三结果，退出后 35 ms 重新取得；无参共 20 PASS，子进程峰值求和 219.9 MiB | 写保护关键路径通过，窗口行为续测 |
| 02 | 双项目互开不换权、忙拒绝；Desktop 原相关集 34/34 含候选失败和取消 | 通过，实窗续测 |
| 03 | 首次保存、Save Copy、Replace 三屏障保护与同名冲突 | 通过 |
| 04 | C1 §5；本轮 Persistence 283/285，非通过项见 14 | 事务回归通过，未实测物理盘满 |
| 05 | 跨根草稿、过期扫描、分字段更新和 MRU | 通过 |
| 06 | 四进程活动目录清理、持预约退出 | 通过 |
| 07 | 用仓库内 Release/audio-worker 的 Native AOT 和固定原生库，IndependentWorkersKeepTheirOwnExchangeAndPlaybackAcrossPeerFailure 1/1，C1 §6.3 另含配置冻结 | 隔离通过，独立进程实窗另列 |
| 08 | 100 轮 600+300+300 争 1000，p95 含 IPC 14.60 ms，退出重获 12.27 ms | 通过 |
| 09 | Application 筛选 93/93 含 MusicCodec、MusicSlot、Coordination、SingleApplicationInstance 与此前耗时波动断言 | 试验能力通过 |
| 10 | 7 个写入中断点、最后提交胜出 | 通过 |
| 11 | 旧代慢读、过期清空、换代、回收及读者退出 | 通过 |
| 12 | 全进程退出重开独立读取，异根／权限拒绝见 §7 | 部分；不同账号、登录会话、注销重启、真实换版与旧版共存未测 |
| 13 | 百万合成、长字段取消 1.86 ms、四进程峰值求和上界 220893184 B，竞争 100 轮；沿用 §7.1～2 预约、16/32 GiB 缩额测试和 64 MiB 余量 | 可解释的工程上限通过，不是产品传输预算 |
| 14 | 原单实例相关集通过。V3/V4 冻结 schema 哈希仍为原 CRLF 差异（预期 8aea8413…、实际 883605e5…），未改文件或断言 | 既有两项失败；非窗口回归 |

结论：关键工程分支足以在独立目录进行 C2a 验证；受限环境、断电、真实盘满、全消费者与正式剪贴板性能未据此签收，不放开日常入口。

## 2. 使用边界与复验入口

[D-MI07.a](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#d-mi07-a) 选 A。普通 `Run-MidoraDesktop.ps1` 和普通应用入口继续走单实例；C2a 的 [WindowProbe](../../eng/WindowProbe/WindowProbe.csproj) 是单独构建、不可发布的开发宿主，加载正式 App 和 MainWindow。它的程序根在自己的输出目录，不要把文件拷进日常版目录。它仍然会真实写入所打开的项目，手动试用请用测试副本。共享音乐载荷、Copy/Cut/Paste 窗口接线及未接入类型的禁用提示留给 C2b～d；此时不能用两个窗口验收共享复制。

在仓库根目录，SDK 10.0.404、win-x64；首次构建须能还原已锁定依赖。普通验证不要求音频设备。带音频的一条需已有完整的 Release 版 Worker 目录及输出设备，不会发布或更新 dist。

**静默测试约束（2026-12-14 追加）**：下方构建可直接执行，实窗命令是原验收记录。现在探针默认拒绝启动，不能把无设备验证当作无窗口验证。仅在当次获得明确授权后按 [测试分组与复验](../../eng/Testing/README.md) 为该进程开启实窗开关；带音频验证须另外开启实时音频开关。

```powershell
dotnet build eng/WindowProbe/WindowProbe.csproj -c Release
dotnet eng/WindowProbe/bin/Release/net10.0-windows/win-x64/Midora.WindowProbe.dll --verify
dotnet eng/WindowProbe/bin/Release/net10.0-windows/win-x64/Midora.WindowProbe.dll --verify-audio src/midora-desktop/Midora.Desktop/bin/Release/net10.0-windows/win-x64/audio-worker
```

经授权并设置实窗开关后，也可手动运行 `eng\WindowProbe\bin\Release\net10.0-windows\win-x64\Midora.WindowProbe.exe`（无参数或一个 .midora 路径），通过 File → New Window 另开空窗。普通工程构建不会为此目录部署原生音频后端。带音频验证只在临时根装入所指定的 Worker 和原生依赖。

验证进程在宿主输出下的 .tmp 创建带空格及中文的随机目录，使用合成工程，按需写入静音 WAV、SFZ 和测试配置。子进程在独立 WPF Dispatcher 创建真实 HWND；在进程内调命令、查询会话状态，不模拟用户输入。菜单验证走实际 Click 路由，派生窗口必须是空会话并正常退出。异常终止只针对本次启动的测试进程；结束时清理该临时根。没有用测试专属参数改变普通程序的单实例策略。

## 3. C2a 结果与限制

| 门 | 检查与实际结果 | 证据边界 |
|---|---|---|
| E01 独立启动 | 同根并发打开两工程；无参空窗；未保存项目和播放中分别由 File → New Window 启动空进程，源会话不替换。开发 apphost 与 dotnet + DLL 两种路径。普通 App 同根二次启动转发后退出，新菜单隐藏 | 路径、错误宿主、禁止多参数、缺少入口等另做单测；未发布自包含包，不宣称对所有 OS 启动失败做过注入 |
| E02 定位 | 同文件二次启动只通知持有者并退出。最小化后前台任务、模态、阻塞 Dispatcher 三次返回 Busy；过期回调放行后仍最小化且有原更改，下一次有效请求才恢复。进程正常退出或被终止后可重获资格。C1 进程探针在新协议回复下复跑无参 20 PASS，33 ms 重获，峰值求和 225.6 MiB | 回包区分 Located 和 ForegroundDenied；后者用真实项目占用＋受控激活结果验证，非强迫操作系统拒绝。可写性只看占位，不看激活结果。别名和跨根争用沿用 C1 分层证据 |
| E03 会话 | A 改谱变脏，B 保持原状态；A Undo 恢复干净。A 保存 All Tracks 后正常关闭，新进程重新打开 A，恢复两页与活动 All Tracks，无历史、未修改；B 仍只有 Arrangement。另跑 ProjectFileSession、WorkspaceNavigation 系列含切换、损坏、取消、冷开与 Save Copy | 事务试验和真实进程分别取证，未重做所有交互式确认及旧项目迁移。未改变项目格式、保存事务或 B3 白名单 |
| E04 音频与共享设置 | 真实 Native AOT Worker，B 播放期间启动空窗、A 试听与释放；A 写入 307 ms Render-Ahead 后关窗，再开 A 并终止它。B 的 Tick 继续推进；音频配置在 B 播放时仍与磁盘新值不同，Stop 且空闲后自动收敛 | 静音样本验证生命周期和 Tick 推进，非听感或无 underrun 证明。共享资源故障矩阵、目录及预约另见 §1，不把单次小工程运行当长稳测试 |

### 3.1 复跑记录

- Release 构建 WindowProbe：0 警告、0 错误。上列两种验证均退出 0。最后一轮从程序根以外的子目录传相对文件名。音频轮 B 的 Tick 在新窗打开前 15→38，打开后 936→956，A 试听期间 990→1009，A 关闭后 1117→1136，替代 A 进程终止后 2753→2776。使用同根普通 App 路由的对照也是独立测试目录内的进程，不向日常版转发。
- Midora.Application.Tests：改后按 Coordination、SingleApplicationInstance、MusicSlot、MusicCodec 筛选，93/93，含新增的前台拒绝占用测试。与 §1 开工前的筛选集不完全相同，不能相加。
- Midora.Desktop.Tests：全套 548/548。之后将显式关停策略从 OnStartup 移至 App.xaml 并补缺失入口测试，重跑 DesktopWindowLaunch、WpfInteractionRegression、WorkspaceNavigation、ProjectFileSession、SharedSettings：首次 71/72，同一构建重跑 72/72。首次与窗口联测并行，`MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces` 第 316 行总刷新计数预期 2、实得 3，单项另复跑 4 次均通过。总计数包括异步编译等非内容通知，未隔离出具体额外来源；保留为时序风险，无断言、超时或刷新代码调整。此前全套结果不代表新增测试后又跑过一次全套。
- 未测环境、Persistence 的两项基线失败见 §1。下一步 C2b（T-MI-08a～c），不放开普通入口；E05～16 及两项人工验收不在本次签收范围。
