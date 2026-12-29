# C4b｜共享音乐剪贴板：发布、回收与损坏恢复

2026-12-17 · 基线 `de22b99` ＋本工作区 C4a、C4b · Windows x64，Release，.NET SDK 10.0.404。对应 [06h §4、T-MI-12b](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4b)、[D-MI12.a A](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#d-mi12-a)、[ADR-MI-001 §19](Midora-C1-Coordination-ADR-2026-12-14.md)、SRS §16.34、§20.6.3、INV-127/128。接续 [C4a 首次观察](Midora-C4a-Baseline-Verification-2026-12-17.md)，不回写历史结论。

**交接：** 已在隔离候选实施。原程序入口不切换；不更改项目格式、音乐协议、粘贴能力、编译、音频、Undo 或系统文本剪贴板。下一步 C4c。无新一轮单独 UAT；本页不是 C4e 放行证明。

## 1. 用户能看到的变化

- 正常状态仍用 Copy、Cut、Paste 和 Clear。目标不适用不等于槽损坏；菜单只查指针与固定头，内容页由正式 Paste 校验。已知头完整但末页无效时拒绝 Paste，用户可重新复制，不提供破坏性修复。
- 若共享内容确实损坏且已经阻止正常写入，候选的 **Edit → Reset Damaged Music Clipboard** 才出现。确认框说明旧内容不能再贴、所有同作用域窗口都会看到空状态、需自行重新复制。取消不改变槽。确认前不保留锁，确认后独占复验；另一进程已修好或换代则旧确认失效。
- [识别与恢复](../../src/midora-core/Midora.Application/MusicClipboard/MusicSlot.Recovery.cs) 只承认可验证的已知格式和私有实际根。例如索引完整但正文丢失；索引校验损坏、正文头和绑定一致；可辨认的正文头校验损坏或实际长度缩短。只在内存中重建校验用于结构比对，不修补原件也不放宽正常解码。缺索引且仍有未归属正文、未知版本或字段、权限、链接、占用、无法安全保全均拒绝。提示区分忙、无权限、需要兼容版本和无法验证。
- 先将精确的 192 B 原指针留在 `Data/SharedClipboard/<scope>/<SHA256>.damaged-index`，有原正文时通过核验过的句柄同目录改名为 `<generation>.damaged-music`，最后原子切换新的空指针。历史证据不得被复用为音乐，也不由普通维护删除。重置不是找回数据、清空目录或释放空间；证据仍按实际字节计费。若需移走，先退出同目录所有实例并离线保存证据，勿手工删除 current 或活动代。准入预留下一次单条时间线复制的最小空间，不承诺任意大副本都放得下。

## 2. 回收原理与失败记录

- [回收器](../../src/midora-core/Midora.Application/MusicClipboard/MusicStorageBudget.cs) 遇到名字租约占用曾直接跳过；最后一个内核句柄关闭可晚于进程退出信号。现在名字占用和 Win32 32/33（含读取 current）触发有界后台复核，无法证明归属和权限拒绝不作失活处理。[服务](../../src/midora-core/Midora.Application/MusicClipboard/MusicSlot.cs) 每次重新取门、重读当前代；锁外 25/100/400 ms，启动与传输结束后共享调度，前台不会等重试，耗尽则保留并计费，后续传输或重启再入。
- 只凭 .hold 不能证明文件未发布（切换后被终止也会遗留）。指针缺失时还要求未消耗的 .index，不能猜最新代。Clear 先核验旧代再创建提案，避免坏槽拒绝写入时留下空提案。计费与目录准入包含在途正文、待生成的提案、已落位的数据和隔离证据。未知或残缺到不能证明身份的准备文件不擅删；在创建和登记之间硬杀，极小的未登记文件可能需离线检查。

以下 n/m 均为 **.music 正文数／准备区文件数**，不含 current 及隔离证据。记录首轮，不因后来通过而消除：

| 首次或中间失败 | 调查和复验 |
|---|---|
| 旧 C3f Switched 1/1，无后缀 | C4a 已证明同一个数字可以来自两个原因。历史那一次没有证据判定唯一成因。 |
| 本轮原 `--music` 在 Verified 首轮 1/2，.hold + .part，随后后台 1/0 | 保留无条件即时断言；另增 `--music-released`，只探测租约及独占句柄，不执行清理，最长 3 s，解除后**一次**即须 1/0。一次实测 7 个点有 6 个在进程退出后仍能观察到名字占用，Switched 至独占探测通过约 17.32 ms（含探测及调度开销）。 |
| OpenTicket 首轮约 6.07 ms 仍是名字占用，约 569 ms 后租约可取、票据仍报 32 | 先前假设首次总能分离错误来源不成立；记录早期两类阻挡，持续占用时单独断言受控阻挡的准确类别。保持占用不能删，解除后须恢复，重开复验。 |
| 首版强退探针以剪切前的 Segment 引用检查剪切结果，误报；隔离正文后强退，current 报共享冲突 | 改为从当前文档重新定位，Undo、Redo 后逐项核对；启动维护覆盖索引读取的共享冲突。另补受控锁住 current、旧正文、名字租约再释放，无需前台重试。 |
| 一轮正式音符 BeforeSwitch 首轮 2/2（.hold、.index），维护后 1/0；另一次 Marker Flushed 清空后报残留，旧探针未列后缀 | 正式探针打印首轮占用和文件；未证明被占用却残留立即失败。后续并行运行在 Marker／音符 FirstPage 分别抓到名字占用、预留 1,312／128 B，约 362／228 ms 后可取，释放后首轮 0/0、预留归零。不能据此补写早期 Marker 失败的具体文件。 |

## 3. 静默验证

仓库根，使用 [测试分组与命令](../../eng/Testing/README.md)。未开真实窗口、播放、捕获输入或访问系统剪贴板。CLI 只终止本轮自建参与者；用独立测试副本，不套用用户工程。

| 检查 | 实测结果 |
|---|---|
| Application 关联筛选 | 434/434；含 [恢复、拒绝与中断测试](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Recovery.cs)，与 MusicSlotTests 组成的 57 项子集不重复计数。 |
| Desktop 关联筛选（排除 Interactive） | 115/115；含主题入口调用的[离屏候选菜单](../../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateIntegrationTests.cs)，不把静态辅助方法再计一次。 |
| 原 `--music` | 最后一次 7 个无条件退出点全部 1/0，四进程 100/100（seed 17501），IPC＋竞争 p50/p95/p99/max 10.61/13.37/21.32/25.92 ms；四参与者含父进程工作集峰值和上界 228,040,704 B。不是历史首轮从未失败的证明。 |
| `--music-baseline`、`--music-released` | 5 组退出与占用对照、7 个已释放后首轮断言通过。`--music` 没有等待句柄释放的步骤。 |
| `--timeline`、`--transactions` | 5 组基础载荷，44 条事务 PASS（含 Marker、结构、整轨、退出与历史）；保持清空后 0/0 和项目／历史断言。 |
| [`--music-faults`](../../eng/CoordinationProbe/MusicFaultProbe.cs) | 27 个场景：音符及整乐器各 7 个写中断点、7 个过期／慢读场景、1 个真实 SubVoice 确认回调、2 个竞争写者、3 个重置中断点。首轮若被挡，真实收集器必须报告占用，解除后第一轮和维护后均须满足数量与字节断言。 |
| [历史多实例换版](../../eng/Testing/Test-MusicSlotVersions.ps1) | 14 步通过。历史 Git 对象 C2 `5aae1e2`、C3a `ae268b6` 与当前独立构建。相同测试目录和物理根，前一进程退出后原地替换 CLI。2/2/2 直接音符、3/3/3 Marker 双向验证；C2 拒绝 Marker、C3a 拒绝未知整乐器根、当前正式读者拒绝 C2 内置 1/1/1 试验体，拒绝前后文件摘要一致，换回可识别读者再验证。不涉及旧单例版。 |

构建：`dotnet build eng/CoordinationProbe -c Release --no-restore -m:1`，各专项执行 `dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll <上表单一参数>`。换版用 `pwsh -NoProfile -NonInteractive -File eng/Testing/Test-MusicSlotVersions.ps1`。自动化筛选（含既有故障向量）：

```powershell
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~Music|FullyQualifiedName~Coordination|FullyQualifiedName~Clipboard|FullyQualifiedName~SingleApplicationInstance|FullyQualifiedName~ProjectFileSession"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "(FullyQualifiedName~DesktopWindowLaunchTests|FullyQualifiedName~ClipboardSelectionRoutingTests|FullyQualifiedName~ProjectFileSessionTests|FullyQualifiedName~WorkspaceNavigationRecoveryTests|FullyQualifiedName~SharedSettings|FullyQualifiedName~Startup|FullyQualifiedName~WpfInteractionRegressionTests|FullyQualifiedName~MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces)&Category!=Interactive"
```

### 3.1 写入账本和读者

- 正式时间线 X/Y 同名、不同 Key，4,097 音符、197,840 B，按 Tick、Key、NoteOff velocity、顺序比对；结构 X/Y 是同名、不同 RootNote 的整乐器，各 1,440 B。竞争 Z 为另一类。前六点中断后仍为 X，Switched 后为 Y；竞争者已提交 Z 时不回滚 Z。另以托管取消和回执异常逐点对照七屏障的 Cut 来源及历史；已切换但未可靠完成仅复制，不误删。
- 登记前创建 .part，.register 刷盘改名 .hold（128 B），Reserved 预留完整长度。FirstPage：时间线 .part 197,712 B、剩余 128 B，短结构因缓冲可见长度 0、仍全额预留。Flushed/Verified 后 .part 达声明长度。Placed/BeforeSwitch：既有正文、新正文、.hold、.index（192 B），预留已抵扣；Switched 消耗候选指针，current 始终 192 B。最终一代且预留 0。七屏障始于登记后；未把 .register 写入中途算作同等强退验证。
- 四参与者覆盖持 X 第一页、跨页、读完未释放、已脱离槽待提交、确认和切换回执。C 清掉 Y 后，已持 X 的 B 仍能读完 X 或被终止，未持租约者不改贴 Y；D 回收后无历史复活。重置在保全、隔离、切换后分别终止，重开不擅自执行旧确认。三次恢复保留指针与截断前已损坏正文合计 1,631／3,262／4,893 B，预留 0。

### 3.2 拒绝与未验证边界

- 复用既有 golden、重新签名的非法引用、顺序、表达式 ABI、页、计数、长 opaque、取消、溢出、修订与目标过期、播放锁和预算测试。新覆盖未知索引／头字段、独立版本轴、断头、正文缺失、证据冲突、繁忙项、失效确认、硬链接、同名新物理目录。无权限、来源或版本不明时不得提示重置。没有把所有载荷与所有 API 做笛卡尔积，也未用实盘写满、硬断电或创建需要系统授权的重解析点。
- **EG-C1-09～12、E02/E03**：本机历史协调程序跨版本、不同物理根及同路径换根有自动证据。跨 Windows 账号、跨登录会话、注销与真实 Windows 重启、不同版本完整 WPF 包原地更换、真实弹窗及系统剪贴板隔离体验未测。由有隔离环境的操作人分项复验：同一实际程序根先复制再完全退出，原账号重新登录或重启后粘贴；换账号和换物理根不可读取或清掉原代，切回原主体后再确认原件。遵守 [06h §8～9](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-gates) 的授权及放行限制。
- **EG-C1-13、E01/E04～12/E14**：此处是槽级故障和关联回归，非 C4d 全能力、受限内存、长会话或真实产品入口验收。不能推断任意时刻退出均即时零残留；持续持锁、预留不足或归属不明时必须保守保留。普通入口、AGENTS 范围和发布不在本轮。
