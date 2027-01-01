# GP7｜MIDI 导入的归属、分组和真实轨尾

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 05](10-Acceptance.md#uat-gp-05) · [下一阶段](08-File-Fidelity-and-Review.md)

**状态：工程验证与 GP8 文件联验已过，[人工 05.a～d](10-Acceptance.md#uat-gp-05-result) 全部通过。** 目标是**同一份字节，无论从内存还是磁盘读入，留下相同的轨、段、消息、顺序和报告**。先决定真正的目标和组，再决定哪些结构可以消费，最后才能确定每条派生轨需要多长。GP8 新增无通道标记后的复验见下。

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

<a id="gp7-design"></a>

## 需求追踪与实施设计 · 2026-12-31

基线 `88772d6`。**SRS 同步：无需更新**。按 [Q-SRS27 A、28 B](../maintenance/srs-consistency.md#q-srs27)、§23.5.3、§23.6、§23.11、§23.12.3/8、§24.12 和 §19.11 修正实现偏差。已有 [ADR-PMIDI-006、010](../midi/Midora-Pure-MIDI-Tracks-and-SMF-Import-Architecture-Decisions.md) 规定两遍处理。以下仅细化接口与事务，不修改工程格式、旧工程段长、编译右界、播放或源 MIDI。无通道标记由 GP8b 单独扩展。

- **入口与输出。** 已有字节和文件共用两遍扫描、规划和配对；小型内存输入直接生成对象，大输入和文件按现有页包上限写入。扫描首遍只保留轨、目标、结构候选、原序前缀及 Conductor 所需内容，按源轨和有效 Port 冻结归属；第二遍不再猜测。按地址索引和源轨局部列表处理，避免对每一条轨重扫全部目标。
- **结构和身份。** 已识别模式与通道消息同时建址，普通 opaque 不抢占目标顺序。先审查标记和实际路由，再按拆分后轨序检查连续性；不合法信息回到普通消息，原地址及位置保留。只用采信标记决定可消费的固定对。新工程自行分配唯一 ID。未分配的回读另见 [GP8](08-File-Fidelity-and-Review.md)。
- **失败与资源。** 桌面端口审查期间保持同一只读句柄和计划；取消、源冲突、非法消息、段长溢出、页写入或验证失败均不替换活动工程，释放句柄、未完成页包与候选。按需创建写入器并在源轨结束时结清。FIFO 收尾也参与逐段尾点统计；偏移量用完整文件位置。整批延长提示、不连续组告警、每源轨未配对告警只属于本次导入，报告按文件顺序定位。
- **活动音符。** §23.11.6、§23.19.2：少量活动 Note On 仅走内存；分页输入每个当前源轨/端口/通道/键的等待记录最多保留队首、队尾两个 128 条块。超深重叠时完整块按需写入导入候选私有的单个 FIFO 临时文件，复用已读块空间并校验，队列只记顺序与块摘要。每个源 MTrk 结清后释放所有队列；文件随两遍事务完成或失败关闭，不进工程。收尾按 ≤128 个键的队首有序合并，不再复制并排序全部未关音消息。

<a id="gp7-evidence"></a>

## 工程记录 · 2026-12-31

- 基线 `88772d6` → GP7 工作区。首批 14 例在改前 9 败，涉及先见文本、打散 Auto、过度删除 GS/XG 与截去尾点。两路改为共用判定后，[归属与标记](../../src/midora-core/Midora.Application.Tests/MidiImportFidelityTests.cs)、[尾点与往返](../../src/midora-core/Midora.Application.Tests/MidiImportFidelityTests.RoundTrip.cs)、[深 FIFO 与故障清理](../../src/midora-core/Midora.Application.Tests/MidiImportFidelityTests.Paging.cs) 连同原内存、流式测试在 Release 静默跑通（62 个测试入口，其中 1 个外部样本入口另跑）。其中 65,993 个同键 On，关音与追加交替，逐条核对顺序、长短、起止力度及未配对收尾。已有完成页包和待配对临时文件时分别取消和注入异常，检查无候选残留、源文件可独占打开；超大后续记录定位原 MTrk/字节。桌面 FileOpen 20 例和端口审查样式/模型离屏测试 1 例通过，该阶段未启动实窗；后续在 [GP8 合验](08-File-Fidelity-and-Review.md#gp8-evidence) 中另测真实端口弹窗。
- 四轮均从实际 SMF 各用内存和完整磁盘两遍导入，保存、重开、编译，比较三份输出字节。起始 EOT 10，含 CC11=73 和文本的段输出 EOT **11/12/13/14**，该轨 Channel Voice 数 **10/22/34/46**；正长音符对照为 **10/11/12/13**、**6/14/22/30**，Gate 始终 10，Note Off 力度 51。导出 EOT 不额外延长，后续轮次由无法证明来源的真实清理点触发。旧工程不回写。
- 设 `MIDORA_FIDELITY_MIDI_PATH` 单独运行 `OptInSmfFidelityThroughBothImportsSaveReopenAndEncode`。eek、Cyber Night 只读本机样本分别得 10 轨 / 2,049 音符和 47 轨 / 200,000 音符，两路报告一致、保存重开后 SMF 字节一致，导出再导入仍为 10、47 轨，二次编码两路一致。不比较原 SMF 字节、不播放。
- 9KX2，Application.Tests 的 `OptInSampleImportAndCompileRemainPaged`（`MIDORA_SCALE_MIDI_PATH`），单进程树 8 GiB / 2 GiB 保护，串行。基线 37.29 秒，GP7 首轮 36.82 秒，复核 38.99 秒；均 17,999,999 音符、3,484 其他事件、2,565 页、起播窗 9,873 事件。页包 40 → 39，少 96 字节：临时逐包对照确认只省掉一条完全空白段的空包，复原同一空包后按文件名排序的整组摘要相同。测试进程工作集峰约 294 → 214 / 192 MiB。仅作导入成本观察，不据此声称加速；GP8 合验再查范围与导出。
- **SRS 同步：无需更新**，依据见上。GP8 合验见下，人工结果单独回填 [05](10-Acceptance.md#uat-gp-05)。

### GP8 联验 · 大规模合成样本（2027-01-01）

[ExtremeMidiScalabilityTests.OptInSyntheticSplitTailAndPagedExport](../../src/midora-core/Midora.Application.Tests/ExtremeMidiScalabilityTests.cs)：给单次静默测试传 `-e MIDORA_FIDELITY_NOTES=1000000`、`10000000` 或 `100000000`；进程树守护 8 GiB，系统余量下限 2 GiB，逐次单跑。不同规模的 Format 0，各 N 个一 Tick 长的 Note、2N+2 个源消息（不含 EOT）；同一 MTrk 末尾还有另一通道两条 CC11。只按固定块流式生成文件。采样如下，单轮不是时限承诺：

| 音符 | 页数 / 页包字节 | 导入含校验 | 导入后再次完整编译 | 48 kHz 起播窗 | 尾段导出 | 测试进程峰值 managed 采样 / WS |
|---|---|---|---|---|---|---|
| 1M | 142 / 19,981,383 | 3.66 s | 3.19 ms | 171.6 ms | 590.4 ms | 98.1 / 186.4 MiB |
| 10M | 1377 / 199,747,251 | 19.61 s | 2.36 ms | 161.6 ms | 557.2 ms | 91.6 / 179.9 MiB |
| 100M | 13736 / 1,999,093,377 | 178.69 s | 2.25 ms | 179.9 ms | 569.5 ms | 112.5 / 200.3 MiB |

- 三档全部通过。全曲 `Events` 不展开，Note On 计数等于 N，两轨段长分别为 N、N+1。仅构造起播计划并取前 96,000 帧的 3,842 个事件，不启动设备；再独立查跨页、中部、尾部三处各 64 个 Tick，逐项核对起点。四个窗口均合计新增 **10** 次页未命中，解码缓存未越界。首轨页包在导出后命中 / 未命中累计均为 5 / 18。无 Worker，IPC 在途不适用。
- 尾段仅指最后 65,537 个音符及后一 Tick，从建立导出任务至写完小文件；另做回读，尾部关音力度 51、CC11=73、74 的位置和次序一致。不是将一亿条写进单个内存结果，也不能外推成全曲写出速度。这组测的是导入页包与范围读取，极深同键重叠和取消另由前述正反例覆盖。

### 文件链复验 · 2027-01-01

- GP8 完成后复跑同两首 MIDI，两种导入、保存重开、编码与再导入断言均通过。eek / Cyber Night 的编码文件分别为 21,061 / 2,298,685 字节，解析 5,047 / 573,485 个事件，仍为 10 / 47 轨。不把导出后新增的真实文件消息当作源消息丢失。
- 9KX2 最终导入 37.37 秒，验证后再编译 44.24 ms，测试进程峰值工作集约 217 MiB。39 包、2,565 页，17,999,999 个成对音符、3,484 个其他事件、起播窗 9,873 个事件。该计时含单测自身的进度采样；不要与 [GP8 范围探针](08-File-Fidelity-and-Review.md#gp8-evidence) 对同样文件的不同计时混算。末点修复使该文件的 14 条派生轨各延长 1 Tick，新增 174 条本来应参与的事件。
- 重新导入可能多听到原先漏掉的模式或末点控制，也可能看到一次尾点延长提示。既有工程不自动重写，若当时导入已经丢掉消息，需从原 MIDI 重新打开才能取回。人工入口：[05.a～b](10-Acceptance.md#uat-gp-05)。
