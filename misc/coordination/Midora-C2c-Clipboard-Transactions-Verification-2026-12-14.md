# C2c · 同 TPQN 音乐剪贴板事务与验证

2026-12-14，Windows x64，Release。[任务 §6、§8](../Midora-Next-Development-Requirements-2026-09-11/execution/06d-Multi-Instance-and-Basic-Clipboard-C2.md) · [ADR §10](Midora-C1-Coordination-ADR-2026-12-14.md) · [C2b 正式载荷](Midora-C2b-Music-Verification-2026-12-14.md)

## 1. 交付范围

T-MI-08d～f 已实施，覆盖应用层命令、工作区事务及独立进程工程验证。**不是普通发行入口的双窗口验收。** 本轮不切换启动方式、编辑菜单、快捷键或系统剪贴板；不引入第二个持久槽。原本地 SubVoice 时间线粘贴现在取自己的编辑光标。项目格式、协议 2/2/2、SRS、编译、播放不变。D-MI07.a 方案 A 的入口切换、拒绝提示和两窗联调留 C2d。

- [Copy / Cut](../../src/midora-core/Midora.Application/MusicClipboard/MusicCopyRequest.cs)：冻结文档、单调修订、owner、不可变 ID 集。键入新选择不能改写本次删除。后台在同一有界编辑资源上下文内生成独立值、预备删除与选择投影；写入、回读均按真实页进度。完成验证后在跨进程门外封口 UI 取消，再在门内非阻塞复核源与取消，原子切换。切换前失败保留原槽；进入替换却收不到确认返回 `PublicationUncertain`，不得删源、重试或回滚。
- 确认发布才允许一次独立提交。普通复制返回 `Copied`；删除成功返回 `Cut`，源端只有一个历史项。源关闭、切换项目、过期或删除被拒返回 `CopiedNotCut`；不撤回已发布代，也不改写别人随后发布的内容。若历史已取得所有权而通知失败，保留实际剪切结果、异常及可用 Undo；通知错误不能当成“未删源”。
- [Paste](../../src/midora-core/Midora.Application/MusicClipboard/MusicPasteRequest.cs)：冻结所见代、目标文档、修订、正式类型和局部位置；取租约前若已换代则拒绝，持有后可读完旧代。验证到末页才交出目标暂存，先释放共享文件再生成目标自有的编辑页和选择。取消或目标过期丢弃暂存和编辑；正式提交一次。Undo/Redo 不需要源、槽或接收暂存。
- [Workspace 接缝](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.MusicClipboard.cs)：复用前台任务、文档命令、压缩选择、`ProjectClipboardPasteTarget` 与 `ClipboardSelectionProjection`。普通粘贴取各自的 Edit Cursor；可显式传入已冻结的右键局部 Tick，0 也有效，不再吸附或加项目起点。混选的分类操作只处理该类，保留其余项。SubVoice 同文档仍限同乐器；跨文档只在正式目标上追加已验证的独立值，不伪造本地来源。
- [碰撞与选择](../../src/midora-core/Midora.Application/BoundedClipboardNoteEdits.cs)：时间线使用有界追加直接返回最终选择，不按 ID 区间推测。`ProjectClipboardCreatedSelection.cs` 的旧结构树路径只用于在私有草稿 Apply 后才知道新增 ID 的命令，不套在时间线外层。全碰撞不推进分配器、不创建空历史，后选区为空；部分碰撞只选择存活对象。

## 2. 静默验证记录

| 范围 | 实际验证 |
|---|---|
| E08 | 准备前、验证后、封口时改源（含编辑后 Undo 回原历史位置）、关闭、六处取消、回执丢失、删除被拒、另一项目抢先换代、二次提交、通知失败。核对源音乐、历史、所见代和返回状态。 |
| E09 | 持 X 后另一个参与者发布 Y 或清空，已持有者提交 X；过期 Clear、尚未持有的旧请求拒绝。末页损坏、目标在读前／读中／提交前改变、关闭、换项目或取消，无部分写入；不撤回源 Cut。 |
| E10 | 同文档、两独立 Session 及独立子进程。重复粘贴不同 ID；源关闭、清槽、双端 Undo/Redo；正式包 Save Copy 后重开，对照 Direct 音符、身份、位置、力度与顺序。 |
| E11 | 三种钢琴卷帘部分／全碰撞、未命中导入重复保留；4097 条跨页同目标覆盖、Direct 与模板包装成员联动及撤销，最大可表示终点与越界拒绝；两种事件编辑器粘贴后按目标继续剪切，混选保留及恢复。 |

[应用事务测试](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Transactions.cs) 和 [桌面工作区测试](../../src/midora-desktop/Midora.Desktop.Tests/ClipboardSelectionRoutingTests.Music.cs) 使用真实文档和独立临时目录，不操作 Windows 剪贴板。强制暂存驻留页预算为 0：16,385 条 Direct 音符剪切发布后取消删除；连续三次在 Direct → Logical 预备完成后取消，工作和溢写计数均归零；最后成功提交、清槽、Undo/Redo。计数是编辑资源账，不是进程内存峰值。

- Release `Midora.Application.Tests` 全套 1,406 项通过，0 失败、0 跳过，含音乐专项 117 项，不重复计数。
- Release `Midora.Desktop.Tests` 筛选 `ClipboardSelectionRoutingTests|Stage4DesktopSelectionIntegrationTests`，51 项通过，0 失败、0 跳过。两组都显式传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。没有跑桌面全套或交互组。
- [CoordinationProbe](../../eng/CoordinationProbe/TimelineProbe.cs) Release 构建 0 警告、0 错误。`--transactions`：Direct / Logical Note、Direct Channel 点、模板音符／点共 5 种，发送进程 Cut、Undo、Redo 后退出，接收进程 Paste、Clear、Undo、Redo；另在 Reserved、FirstPage、Verified、BeforeSwitch、Switched、Reading、ReadComplete 7 个检查点终止探针自建参与者。切换前取旧代，切换后取新代，读者中断不妨碍回收，清槽后核对传输工作文件和快照。`--timeline` 原 5 种分离进程传值复测通过。

## 3. C2d 交接

仍须接普通窗口、同一命令路由及各类状态提示，包括 `CopiedNotCut`、`PublicationUncertain` 和已提交但刷新失败。当前代码有普通 Paste，未查到单独名为 Paste Here 的菜单处理器；这里验证的是已传入右键落点时的事务语义，实际右键采点、焦点和弹菜单时序归 E12。E12～16、C1 未核销项和 UAT-C2-01／02 不在此处签收。未运行实窗探针或真实音频，未做 40 万／百万、多进程大负载峰值和完整延时对照、真实磁盘耗尽或重启。未发布到 dist。
