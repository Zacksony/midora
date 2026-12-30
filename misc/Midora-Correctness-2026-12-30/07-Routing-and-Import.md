# GP7｜MIDI 导入的归属、分组和真实轨尾

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 05](10-Acceptance.md#uat-gp-05) · [下一阶段](08-File-Fidelity-and-Review.md)

**状态：未实施。** 可独立开始。目标是**同一份字节，无论从内存还是磁盘读入，留下相同的轨、段、消息、顺序和报告**。先决定真正的目标和组，再决定哪些结构可以消费，最后才能确定每条派生轨需要多长。GP8 增加无通道标记后重跑本阶段。

[§23.5.3、23.6、23.11、23.12.3/8](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [§24.12 文件轨序](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md) · [§19.11 导入反馈](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md) · [INV-054、057、061、085、087、118](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) · [导入对照及实测边界](../maintenance/srs-consistency.md#拆轨与尾点对照)。

## 双入口共用的处理步骤

- [内存 Import](../../src/midora-core/Midora.Application/MidiProjectImportService.cs) 和 [流式 ImportFile](../../src/midora-core/Midora.Application/MidiProjectStreamingImportService.cs) 共用判定规则与小型轨计划，不要求后者物化整条轨。先记录源 MTrk、有效 Port、地址首次出现次序、可核实的前缀位置及分组候选。保留标记被否决时的真实目标与原始位置。先完成拆分、组连续性和回退才交 Port 映射审查。
- 磁盘第二遍使用同一冻结源与计划，按原序决定结构、有效内容和单一归属，处理 FIFO 收尾、页写入和轨尾统计，验证独立候选后一次提交。不能因 EOT 为 0 提前跳过。两遍间源替换、审查取消、页写入失败、非法输入、长度溢出均保住当前工程，回收新候选的临时资源。禁止整轨暂存、第三遍扫描或以禁用流式路径求一致。

<a id="gp7a"></a>

## GP7a · GAP-SRS24｜先收全目标，再安放文本

核对分桶和 `BuildStreamingBuckets`。对同一源 MTrk、同一有效 Port，Channel Voice 与**已识别且有效**的 GS/XG Part Mode 目标均能建立目标，按首次出现排序。普通 opaque 仅归其中第一轨一次。不能把未知 SysEx 当作地址，也不能跨 Port 借轨。

| 原序（同 Tick 为主，另测跨页） | 必须得到 |
|---|---|
| Text → 指向 Channel 10 的 XG → Channel 9 的 CC7 | 10 在前，Text 属 10；CC7 属 9，无额外 1 |
| CC7 → Text → 该 XG | 9 在前，Text 属 9；XG 属 10 |
| Text → 换 Port → 该 XG | 各自归属；前一端口无目标时保留结构轨 |
| 单独文本、空轨、只有结构的首轨 | 普通结构轨挂有效 Port 现有最低 Channel Root，无则建 Fixed Channel 1 旋律；纯 Conductor 的 Format 1 MTrk 0 除外。有效标记单独判断 |

补 Format 0/1、合法 Running Status、Port 换回、同目标重复、校验无效的模式消息和无地址空轨。按[原反例](../maintenance/srs-consistency.md#gap-srs24文本先于模式消息时两种导入的归属不同)核对消息内容与顺序，不能只比轨数。

<a id="gp7b"></a>

## GP7b · GAP-SRS21｜打散 Auto 时保文件顺序

- `NormalizeMidoraMetadata` / `NormalizeStreamingMetadata` 都在**拆分后的实际轨序**检查组身份、版本、成员、冲突和连续性。有路由的合法旧标记继续支持。A、B 共享 Auto，C 另一组：ABC、BAC、CAB 原序恢复；ACB 保持 ACB，放弃受影响组的 Auto 恢复并按规定一次性 Warning，有路由按实际地址回到 Fixed，未分配按 §23.11.3 普通空轨处理。正确、独立的 C 不被连带改写。
- 补多组交错、同名异组、缺成员、重复身份、仅模式提供地址、空成员、拆轨后才不连续、标记冲突。不得挪轨、虚构缺轨、部分信任已否决标记或跳过正式工程的 MIDORA1424 检查。回退时重新核对 opaque 与固定开头。与 [GP8b](08-File-Fidelity-and-Review.md#gp8b) 双向验证。

<a id="gp7c"></a>

## GP7c · GAP-SRS23｜按位置只认一次可证明的初始化

按 [Q-SRS28 B 和固定开头对照](../maintenance/srs-consistency.md#固定开头与版本对照)，把 `RemoveAll` 和 `ShouldStripChannel10Initialization` 的按值判断换成已核实的**源记录位置**。只有结构、实际地址和完整顺序成立，才消费有路由 v2 旋律 Channel 10 在 Tick 0 轨名、Port、采信标记之后紧邻的规定 GS → XG 一组。后面的同字节消息以及用户鼓 → 旋律切换全部保留。

- 只一条、逆序、中间插入、延后、v1 无充分证据、标记缺失或未知版本、还有指向 Channel 9 的模式等均不得按此删除。能恢复结构不代表能证明初始化来源。采信标记属结构，未采信的合法 opaque 仍保留。
- v2 也无法证明 CC91/93 零值对来源；它们、末尾 CC120、合法空 Text（含长间距填充）均按文件实际内容保留。不加来源标记、不按相同值猜测去重。保留已有“只有自动模式对”正例。

<a id="gp7d"></a>

## GP7d · GAP-SRS22｜按派生轨容纳 EOT 同 Tick 的点

依 [Q-SRS27 A](../maintenance/srs-consistency.md#q-srs27) 检查 `CreateStreamingProjectStructure`、`AcceptChannelEvent` 与 `AcceptOpaqueEvent`。先按现有规则配对，确定哪些真实点需要保留，再对每条派生轨单独计算。设源 EOT 为 E：

- E=0、10 各测：恰在 E 的 CC、文本、模式、其他 opaque 和配对后留下的 raw 点使本段延长到 E+1；两条 CC11=73、74 只延一次、次序不变。只有正常正长音符在 E 关音，段尾仍为 E，力度 51 和 Gate 不变。两种情形放在同一个 MTrk 的两个 Channel，各取各的长度。
- 仅结构、无内容的普通空轨不因结构而延长；E 为正保留尾白，E=0 不造零长段。有效未分配 Auto 只建轨。原点不移动，默认终点按新工程求，显式 `[0,10)` 仍不包含 Tick 10 的普通点；不能放宽编译右界或重写既有工程。
- 全文件延长汇总**一条 Info**，列受影响派生轨数量、按文件顺序的首处源 MTrk、原 Tick 和源位置。未配对另按**每个源 MTrk**汇总一条 Warning。两路同报。构造无法表示 E+1 的边界，在可达的计数层验证带位置的原子失败，不要求制造巨型物理文件。

**交付条件：** 扩充 [内存测试](../../src/midora-core/Midora.Application.Tests/MidiProjectImportServiceTests.cs)与[流式测试](../../src/midora-core/Midora.Application.Tests/StreamingMidiProjectImportTests.cs)，同一输入真正跑完磁盘第二遍、打开候选、保存重开和再编译导出。旧调查的流式部分只覆盖首遍与局部过滤。按[四轮往返](../maintenance/srs-consistency.md#轨尾与重复导出对照)标出每轮事件数和本轨 EOT；允许无法辨认的消息累积或再延长，不允许原事件消失、Gate 变长或擅自增加导出 EOT。与 GP8 合交人工 05。
