# GP8｜未分配轨、文件预检与往返保真

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 05](10-Acceptance.md#uat-gp-05)

**状态：未实施。** 接 GP2、GP5、GP7。把“本次有无地址”“如何装入文件”“同文件内的竞争”分开验证。只消费正式结果，不能靠导出时回查工程补救错误分配。文件风险修正不改变音频。

[§14.3～4、14.10～17、14.19](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md) · [§19.5.4～9 选轨、Review 与严格门](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md) · [§23.7～8、23.12](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [INV-036、045、052～055、085、118](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) · [未分配的对照](../maintenance/srs-consistency.md#无通道空轨与资源边界复核) · [跨轨对照](../maintenance/srs-consistency.md#共享通道与空轨对照)。

<a id="gp8a"></a>

## GP8a · GAP-SRS20｜在编译出口明确表示未分配

**GP2 实测交接（2026-12-30，尚未修复）：** [EmptySharedAutoWindowsEncodeBothTracksWithoutPhantomCleanup](../../src/midora-core/Midora.MidiExport.Tests/MidiExportPagedSourceIdentityTests.cs) 中，共享 Auto 的音符、CC11 两段均为 [0,100)，从 0 开始取空请求。编译无 Unit 和通道事件，实际写出后却各有通道初始化。GP2 只检查零占用、零音乐与清理、全部 EOT 为 0；导出专属的 CC91/93 零值例外不是正确期望。GP8a/b 改造时在 0、22、99、100、101 均恢复严格断言：每轨均无任何 ChannelVoice（包括 CC91/93）、无虚构路由，并补上分文件及回读。

1. 从 [FreezeSmfTrackDescriptors](../../src/midora-core/Midora.Compiler/PureMidiCompilation.cs) 追到全量、增量、分页和导出缓存。按本次选轨、范围与路由结果，冻结每条入选轨的身份、原序、名称、组、模式、自身 EOT 和互斥的“实际 Unit / Auto 未分配”。明确未分配不能与分配失败、遗漏描述混同。检查比较器、指纹、缓存失效与所有读取者，禁用地址、上次结果、零哨兵均不算分配。未分配轨不占执行资源、不产生初始化或清理。
2. A、B 共享 Auto，A 仅有 `[110,120)`，B 无段，请求 `[22,96)`。Conductor、A、B 的 EOT 应为 **74、0、0**。分别做部分相交、段在请求前、空请求、空成员与有段成员同组、长度不同和保留尾白。逐轨按真实交集重基，不把全曲终点给所有成员。
3. A 改为相交正长空白段：两轨全选时 B 也有路由，单选 B 时无；正长空白段在 B 本身时单选也有。Fixed 入选仍预留。对照历史恢复承载与原事件、Compact / Preserve、换序、改变选择与反复移动段，不能从事件条数猜路由。

<a id="gp8b"></a>

## GP8b · GAP-SRS20（续）｜随文件归档，不给地址

按 [Q-SRS26 A](../maintenance/srs-consistency.md#q-srs26) 先写版本化结构标记设计及读写对照；这是 SMF 私有结构，**不是项目格式升级，也不是逐条消息来源标记**。检查[导出规划](../../src/midora-core/Midora.MidiExport/MidiExportCompilationCoordinator.cs)、[编码与 BuildMidoraTrackMetadata](../../src/midora-core/Midora.MidiExport/CanonicalMidiFileExporter.cs)、文件清单、冲突预检、README 与 [GP7 双入口](07-Routing-and-Import.md#gp7b)。

| 场景 | 文件断言 |
|---|---|
| 整曲 | 每条入选 Pure MIDI 一条 MTrk；未分配仅有轨名、明确未分配的结构标记、EOT，全在相对 0。无 Port、通道、GS/XG、CC91/93、恢复或清理；已获配组空成员照常写初始化 |
| 按 Port，甲无、乙 6、丙 3、丁无 | 按文件内归一化前的实际编号，`Port 03.mid` 收甲丙丁，`Port 06.mid` 收乙。若最小实际 Port 仅有 Logical，也由该文件归档一次；改选后重新计算 |
| 按 Port，仅选无通道成员 | 只建 `Unassigned.mid`，含 Conductor；没有此类轨不凭空创建文件。按 Logical Track 的导出永不带入 Pure MIDI |
| 重新打开 | 按文件实际顺序和合法身份恢复已有组、名称、模式，不恢复缺席成员，不按同名或“都无地址”合组，不因归档文件补段或占用 Unit。新工程身份仍唯一；旧有路由、未知版本、矛盾内容和打散组走 GP7 正反例 |

257 个无段 Auto 组、258 轨：0 个 Unit、259 个 MTrk，回读仍为 257 组，不因无通道请求地址映射。让其中 256 组有参与段应仍可消费（MIDORA2250），第 257 组真正需要 Unit 则 MIDORA2203。按**归档后单文件**测含 Conductor 的 65,535 / 65,536 轨；单 MTrk 数据区 `0xFFFFFFFF` 上限独立，不拆分，不事后挪轨。

<a id="gp8c"></a>

## GP8c · GAP-SRS13｜按实际文件报告 MIDORA2251

[原 36 例](../maintenance/srs-consistency.md#gap-srs13跨轨兼容检查漏报误报且汇总缺少计数)补到实际写出。用 `AppendPureMidiExportCompatibilityDiagnostics` 核对导出编译可见的风险；预检采用编码器同一份计划，把文件专属的初始化与已有位置合并。以最终文件、同 Root、不同 MTrk、同工程绝对 Tick 为单位，保留各轨内部顺序。用按 Tick 归并和有界目标摘要代替全轨两两比较，独立小样本可穷举合法交错作判据。

- 先证明跨轨先后可改变结果。应覆盖：起点恢复 PC 对另一轨 Note On、Bank 对 PC、参数选择对数据、重置对控制、同地址同键关开、模式针对同伴事件、相同目标不同值。纳入实际保留的关音端点和清理。只识别规定模式，不能猜测其他 SysEx 或重复计算音频投影。
- 加上适用的模式与每轨 CC91/93=0。A 在起点 22 写或恢复 80，B 只有同目标初始化 0，计 22 一处。22 上再有其他风险仍一处；38、40 各有两轨写不同 CC11，应合计 **3 处，首处 22**。单测 `[22,38)` 去掉起点风险，38 的普通写入不能触发。没有先后影响的同值零、不同文件、未选轨、同一承载轨内部有序的恢复组不单独报警。
- 每 Root 一条 Warning。先按位置取并集、给出数量和最早位置，再做报告展示上限。不得把两个计数相加或先截断到千条。预检、任务执行、诊断与 README 一致。诊断级别仍是 Warning；严格门看合并结果，不能只看编译首条；不得把严格失败结果交给写出器。默认可导出，严格时发布前整体拒绝。仅风险检测前后同输入文件字节一致，不移动事件、不污染普通编译、播放或 WAV。

<a id="gp8d"></a>

## GP8d · 检查实际交付物和剩余缺口

扩充[协调器](../../src/midora-core/Midora.MidiExport.Tests/MidiExportCompilationCoordinatorTests.cs)、[逐轨编码](../../src/midora-core/Midora.MidiExport.Tests/CanonicalMidiFileExporterTests.cs)、[编码上限](../../src/midora-core/Midora.MidiExport.Tests/MidiExportEncodingBoundaryTests.cs)及[输出事务](../../src/midora-core/Midora.MidiExport.Tests/MidiExportOutputTransactionTests.cs)测试。解析实际产物，与计划逐轨核对；再以 GP7 两个入口重读。对严格拒绝、覆盖取消、尾个文件失败、路径冲突、写入取消，均检查原文件和整个结果集，不留半套新文件。

**交付条件：** 附分文件清单、轨尾、两路回读、风险与性能证据，交人工 05。最后按[主责表](README.md#coverage)逐项标注工程与人工状态；若 GP6 尚未验证，单列 PM-03/04，不以文件链通过代替监听验收。
