# C2d｜跨窗口音乐剪贴板候选与工程验证

2026-12-14 · Windows x64 · .NET SDK 10.0.404 · Midora 1.0.0-dev · `a89332d` 加本地 C2a～d 改动

**UAT-C2-01、02 均已通过人工验收，未开放日常入口，未发布。** [任务 §7～9](Midora-Next-Development-Requirements-2026-09-11/execution/06d-Multi-Instance-and-Basic-Clipboard-C2.md#uat-c2) · [ADR §11](Midora-C1-Coordination-ADR-2026-12-14.md) · [过渡策略 D-MI07.a A](Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#d-mi07-a)。

## 1. 候选范围

- **T-MI-07e。** [独立 apphost](../eng/C2Candidate/Program.cs) 使用正式 App 和 MainWindow。无参或 File → New Window 启动空的独立进程；本窗 New、Open、Recent 走本窗会话切换，目标已被占用时沿用按实际文件定位和持有者保护。普通入口仍走启动转发和原本地剪贴板。两种入口不混用程序根。
- **T-MI-08g/h。** [命令绑定](../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs) 与 [上下文](../src/midora-desktop/Midora.Desktop/MusicCommandContext.cs) 汇合到 [工作区事务](../src/midora-desktop/Midora.Desktop/DesktopSessionController.MusicClipboard.cs)。同 TPQN 的逻辑音符、Direct 音符、适用的 MIDI 通道事件与 SubVoice 模板音符／事件走同一音乐槽。音符转逻辑音符若丢非零释放力度先确认。C3 依赖对象及组合包装在候选禁用，不回退到本地第二份内容。Duplicate 不是复制到剪贴板。
- 普通 Paste 落本地编辑线；Paste Here 固定右击时的局部 Tick，不随菜单展开后视图变化、不再吸附。显式事件目标必须匹配，不把 CC11 写成 CC7。混选按类型用子菜单处理；播放中仅允许 Copy。文本和代码编辑仍用系统文字，不靠音乐摘要或粘贴文字恢复对象。
- **T-MI-08i。** 激活、菜单、操作刷新轻量描述。打开菜单不租用整份数据；执行复验编辑器、会话、修订、选择、目标及所见代。激活刷新不能给排队中的清空操作换代。Edit → Clear Music Clipboard 仅清所见代；已取得的读租约和目标撤销历史独立。占用、损坏、空间不足、发布不确定、已复制未剪切及已提交但刷新失败均与正常成功分开处理。文档关闭不清公共槽，不改项目格式、编译、音频与诊断。

<a id="rebuild"></a>

## 2. 人工入口与复位

本机本轮产物在 `eng/C2Candidate/bin/Release/net10.0-windows/win-x64/`。只启动 **Midora.C2Candidate.exe** ，同目录 `UAT-C2-6a869b8a/` 已备好 A、B，和生成器输出逐文件哈希一致。依赖 x64 .NET 10 Desktop Runtime。该目录不是自包含发行包，不含另行部署的音频 Worker 与原生音源；这两项验收无需播放。程序会真实读写打开的项目，请仅用可丢弃的样例。

如需重建，在仓库根执行以下命令。最后一条只生成样例，打印新目录中的两个完整路径，不启动界面。用候选内 File → Open 分别打开；也可手动将这个新目录复制到候选目录，以便查找。不要从文件关联或同目录的 Midora.exe 启动。每次生成新目录，不覆盖已编辑样例。关闭测试项目不保存、清空候选音乐槽可复位；若曾保存则换新样例，不必删除配置。

```powershell
dotnet build eng/C2Candidate/C2Candidate.csproj -c Release
dotnet build eng/CoordinationProbe/CoordinationProbe.csproj -c Release
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --c2-samples
```

## 3. 工程门：证据与未测项

| 门 | 证据及判定 |
|---|---|
| E01～04 | 沿用 [C2a §1～3](Midora-C2a-Window-Verification-2026-12-14.md) 中窗口、定位、会话、Worker 各自已验证部分。本轮只复验非交互部分；未启动实窗、Worker 或真实设备，不把旧宿主实测当成新候选已验收。C1 的真实磁盘耗尽、用户与登录会话隔离、重启、旧版共存等仍未核销。 |
| E05～07 | [C2b 正式协议](Midora-C2b-Music-Verification-2026-12-14.md) 的能力、固定字节、目标、坏数据及页边界测试。重跑 `--timeline`：独立写端退出后，另一进程按五类样例重建并核验，未传源会话或对象引用。 |
| E08～11 | [C2c 事务验证](Midora-C2c-Clipboard-Transactions-Verification-2026-12-14.md) 及重跑 `--transactions`。跨进程正式发布、目标提交、选择及双端历史；在预约、首块、回验、切换前、切换后、读入和读完七个屏障终止自建测试子进程，检查可读代及释放结果。 |
| E12 | [路由测试](../src/midora-desktop/Midora.Desktop.Tests/ClipboardSelectionRoutingTests.Commands.cs)、[静默 STA](../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateIntegrationTests.cs)：加载真实 MainWindow BAML，在没有 HWND 的窗口内建立菜单模型、触发 Click，不打开菜单。检查 Edit、右键、浮动命令可用性，原右击位置、混选、播放、目标、取消释放力度丢失确认后不修改项目。非零 SubVoice 光标由工作区测试覆盖。实键盘、鼠标、焦点恢复和弹出时序仍需实窗。 |
| E13 | A/B 样例经正式包保存、重开和[双控制器验算](../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateSampleTests.cs)：恢复 Segment、CC11 和 Snap；只选中新音 528，CC11 得 40/90，独立 Undo。另测拒绝整轨、换代后旧 Paste／Clear 无效，清空后 Undo/Redo 不读槽。未触碰用户系统剪贴板；两窗实际复制文字再粘音乐归 UAT-C2。 |
| E14 | 正式负载与协议试验分开，见 §4。未实测真实 UI 停顿、长会话、百万音符四窗同时编辑。 |
| E15 | [存储故障用例](../src/midora-core/Midora.Application.Tests/MusicTimelineTests.CandidateStorage.cs) 模拟写入、落盘或回验阶段空间耗尽及旧代被租用导致额度不足，验证未删源、旧内容可用和释放后可重试。另有正常首次、覆盖、异常进程退出、版本拒绝和错误文件隔离测试。不是物理填盘、断电或完整软件原地换版。 |
| E16 | 见 §5。候选单独构建，日常构造不启用候选。普通入口及 C3 过渡能力分开；未代签 UAT，未放开日常入口。 |

## 4. 多进程负载

[探针](../eng/CoordinationProbe/MusicLoadProbe.cs) 使用独立文档与正式命令。密集为 Tick = floor(i/128)，稀疏为 Tick = 4i；Key = i % 128，Gate 1，力度 100，释放力度 73。先检验空槽／空选择，再跑 1、4,095、4,096、4,097、40 万、100 万。每种布局先单进程做原本地复制粘贴，再做两轮共享 Copy → Paste，最后单写者 Cut；4,097 用四个、40 万用两个、其他用一个子进程。每轮多写者一起出发，发布都完成后多读者一起出发。同组同值，不借此证明不同值的竞争胜出顺序。每种布局结束清空、回收，断言没有在用音乐文件或工作文件；全部子进程正常退出。

**实测毫秒** （首轮／重复轮，多进程列为同轮各参与者的最小～最大；未清系统缓存）。本地列为同文档两个 Segment；共享 Paste 另建无源音符的文档。计时从建立项目和冻结选区 ID 后开始，包含正式命令的值解析和准备，不含建谱、构造选区和 WPF 刷新；后台编译去抖 1 分钟。两条路径进程数和源数据常驻量有别，不可直接当成端到端提速比。

| 数量／布局 | 本地 Copy → 含粘贴累计 | 共享 Copy | 共享 Paste | 共享 Cut |
|---|---:|---:|---:|---:|
| 40 万密集 | 247 → 9,899 | 1,086～1,107 / 573～607 | 8,456～12,815 / 7,855～8,035 | 4,200 |
| 40 万稀疏 | 101 → 6,167 | 573～589 / 635～677 | 8,652～8,838 / 8,297～8,351 | 4,404 |
| 100 万密集 | 598 → 20,052 | 1,776 / 1,476 | 18,769 / 19,012 | 10,226 |
| 100 万稀疏 | 268 → 21,541 | 1,463 / 1,253 | 22,282 / 18,499 | 10,837 |

- 百万密集首轮 Copy 从开始到预约 1,050 ms，首块 1,067，写完 1,507，回验完成 1,749，切换 1,759；重复轮分别 622、624、1,106、1,424、1,448。共享比本地多持久写入、回验和发布，不能按本地仅取得载荷的成本估算。百万首轮 Cut 预约前已用 9.50～10.19 s，包括删源准备。
- 百万共享 Paste 的查询 1.2～2.1 ms，累计至完整读取 284～342 ms，至目标准备 18.50～22.28 s；余下提交约 0～1 ms。百万共享操作的模型 Undo、Redo 单步增量约 0～0.1 ms（0.1 ms 读数精度），校验目标数量、选择结果数量及重做后的 Gate 和释放力度。**没有测出 UI 只需这些时间。** 主要耗时在目标编辑准备；40 万有并发、首轮离散明显，要在同一项目分布和并发下重复测量才可比较。
- 单份内容 40 万为 19,208,864 字节、百万为 48,020,624 字节。父进程与全部参与者约每 40 ms 同时采样，含建谱与存活进程；40 万私有字节／工作集峰值分别 3,717／3,663 MiB，百万 4,330／4,323 MiB。采样不能捕捉全部瞬时峰值。保护为任一总量超过 6 GiB 或系统可用物理内存不足 2 GiB 即中止自建负载，未触发。
- 百万时每进程累计托管分配／持有文档与历史时强制 GC 的进程托管存活量（MiB）：本地 1,220～1,226／1,659，共享 Copy 134／1,395，Paste 1,112～1,119／342，Cut 783～790／1,412。各进程末次采样 258～278 个句柄。分配量不是峰值，存活量含原工程，不是传输缓冲大小；有限重复没有证明无限次操作不增长。
- 另跑 `--music` 合成协议：4 进程 100 轮，seed 17501，p50／95／99／最大 11.80／15.25／16.42／17.34 ms，长字段取消到释放 2.50 ms；百万合成数据 1／2／4 进程，四进程工作集上界 227,418,112 B。这不是百万条实际编辑的耗时、取消延迟或内存。

## 5. 回归与复跑

- 候选与 CoordinationProbe 的 Release 构建均 0 警告、0 错误。应用测试全套 1,406 项通过；之后新增的 4 个存储故障／额度用例连同原有选中集合再跑 121 项通过，两轮有重复，不相加。
- 桌面 Release 方案：Presentation 563 项通过、6 项跳过，Desktop 572 项通过、4 项跳过；10 项是按静默规则跳过的交互测试。桌面路由、窗口启动与静默 STA 目标集另外复跑 43 项通过。未调整既有阈值、golden 或两项历史 Persistence schema 行尾差异（见 C2a 表 14），本次未重验 Persistence 全套。
- 自建协调进程的四个验证模式均正常退出。测试默认不操作 Windows 剪贴板、不调用实窗探针。实际用户验收见 §6；真实音频、真实系统边界和长会话未声称通过。

```powershell
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 -m:1 /nr:false
dotnet test src/midora-desktop/midora-desktop.slnx -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 -m:1 /nr:false
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --timeline
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --transactions
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music-load
```

## 6. UAT-C2 首轮反馈与定位补验（2026-12-14）

- **首轮人工结果。** UAT-C2-02 全部通过；UAT-C2-01 除第 1 步前台切换外通过。B 打开已由 A 打开的项目，A 只闪任务栏，B 收到 ForegroundDenied。该响应说明原持有者执行到了激活检查，不代表开了第二份项目。
- **定位修正。** 见 [ADR §12](Midora-C1-Coordination-ADR-2026-12-14.md)。请求方此前未向持有者交接前台资格。现在从同用户、同会话的已连接管道获取服务 PID，在写定位请求前尝试定向授权，覆盖启动、本窗检查及实际打开时的竞争。持有者仍复查有效性，以系统当前前台窗口是否为自己的 HWND 判定，不将成功调用或本地 IsActive 当作前台证明。操作系统仍可能拒绝，保留明确提示。
- **自动复验。** 候选与 CoordinationProbe 的 Release 构建各 0 警告、0 错误；无参 CoordinationProbe 22 PASS，unavailable=0。四进程试验中用事件屏障确认服务端处理前已向正确进程发出交接意图，另检查真实项目的预检查、正式占位及硬链接定位。进程号只在探针中记录比较，不执行真实桌面授权。应用层定向 42/42、桌面定向 51/51（包含恢复后已到前台、仍被拒、取消或失去有效性等分支）。此处是增量回归，不与 §5 累加。
- **定位补验通过。** 2026-12-14 用户确认修订后的候选通过重复打开同一项目时的前台切换验证。至此 UAT-C2-01、UAT-C2-02 均通过，依据为用户实测，不是进程探针的模拟结果。未将可选的最小化复试单独计为通过，§3 的工程未测项继续保留。
