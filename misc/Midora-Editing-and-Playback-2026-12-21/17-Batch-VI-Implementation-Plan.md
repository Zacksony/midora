# 17｜批次 VI 实施方案：停止、提示、起播、多轨与区间循环

2026-12-23 · [工作台](README.md) · [修订 6 · 11/11](18-Batch-VI-Decisions.md) · [修订 7 · 7/7](20-Batch-VI-Follow-up.md#questions) · [修订 8 · 1/1](20-Batch-VI-Follow-up.md#q-aud20) · [工程复测与人工清单](19-Batch-VI-Verification.md) · [调查](15-Batch-VI-Investigation.md#results) / [原始读数](16-Batch-VI-Observations.md)

**状态：[VI-0 工程基线](21-Batch-VI-Baseline.md)已建立，[VI-a1 停止接收](22-Batch-VI-a1.md)、[VI-a2 异步停止](23-Batch-VI-a2.md)已实施，a3 未触发。[VI-b1 端点排尽](25-Batch-VI-b1.md)、[VI-b2 采样边界](26-Batch-VI-b2.md)、[VI-c 主窗提示](27-Batch-VI-c.md)已实施；[VI-d0](28-Batch-VI-d0.md)已实施，[VI-d 冷播事件供给](29-Batch-VI-d.md)已实施；[VI-e 热播读块](30-Batch-VI-e.md)已实施（[中断和拒绝单列](30-Batch-VI-e.md#reboot)）。** W8 调查与 W9 实验已交付。修订 6～11 的 30 项决定均已确认，连同前五轮共 87/87。06、07 的原始占位和最终答复分别保留，两处正确性缺陷并入 [b2](#zero)。本表是计划，不登记 UAT-EP-09/10 通过。

**2026-12-25 追加 EP-31（原排期）：** 已确认 VI-c → [VI-d0 起播与试听](24-Batch-VI-d0-Startup.md) → VI-d → VI-e → VI-f。[修订 9 已确认 4/4](24-Batch-VI-d0-Startup.md#questions)，[修订 10 已确认 4/4](24-Batch-VI-d0-Startup.md#follow-up)，[修订 11 已确认 3/3](24-Batch-VI-d0-Startup.md#preview-questions)。[11 项结论及采用条件](24-Batch-VI-d0-Startup.md#decisions)已整理；[实施、实验和复测](28-Batch-VI-d0.md)独立保留。

**先冻结失败对照，修复会改变结果的边界，再比较速度。** 停止、提示、起播、多轨、连续循环分步交付。可先做 VI-0、a 和 b2 的独立对照；d 的分页优化不得建立在漏事件的参考上。W9 恢复实施后，手动交接按 15～20 A 设计，先做[输入次序对照](19-Batch-VI-Verification.md#handoff-order)，再接真实交付边界。

<a id="order"></a>

## 1. 实施顺序与交付边界

<a id="deferred"></a>

**2026-12-29｜排期调整（已确认）**

> 同意。请记录 VI-f～i 延期及人工验收批次调整

- VI-0～VI-e 当时进入收尾验收，VI-a3 未触发。[DX2 设备短留](#dx2) 已独立实施，见[实现和工程复测](31-DX2-Stopped-Output.md)。不依赖 VI-f～i。
- **延期，不取消：** VI-f1、f2（Mute/Solo 操作与声音切换），VI-g、h、i（连续循环与手动交接）。不设恢复日期，不阻塞本轮收尾。当前版本仍可能有监听切换延迟和逐圈重启间隙。恢复时沿用下文的决策、依赖、对照和验收要求。
- 原第一、第二批合为[一批 7 项](19-Batch-VI-Verification.md#uat)。[09.e 与原第三批 10.a～d](19-Batch-VI-Verification.md#uat-deferred) 随对应阶段延期，不计通过或失败。

**2027-01-01 收尾：** 用户补充确认 09.a～d、09.g 此前已通过，连同 2026-12-29 确认的 09.f、09.h，合并批 7/7 通过。VI-f～i 延期安排不变。

| 阶段 | 最小可交付结果 | 依赖与决策（Q-AUD） | 风险 / 工作量 | 人工验收 |
|---|---|---|---|---|
| [VI-0](#base) 基线 | 可复跑的对照、统一时间轴、版本与资源账本 | 首个修改前；[12](18-Batch-VI-Decisions.md#q-aud12) 管规格变更 | 低 / 中 | 无 |
| [VI-a](#stop) W8·EP-17 | 连续索引、停止期间主窗可响应；按实测决定是否延后接收 | 0；a3 取决于 [02](18-Batch-VI-Decisions.md#q-aud02) | 中高 / 大 | 合并批 |
| [VI-b](#end) W8/W9 公共边界 | 端点收尾、任务零帧、局部零帧段、同帧事件完整性 | b1 接 a2；b2 可从 0 独立开始。[03、06、07 已定](18-Batch-VI-Decisions.md)；[13 A、14 A](20-Batch-VI-Follow-up.md#questions) 分别处理定长预览与 WAV | 高 / 大 | 合并批 |
| [VI-c](#tip) W8·EP-21 | 常用文字提示不新开弹出窗 | 独立于音频；[04](18-Batch-VI-Decisions.md#q-aud04) | 中 / 中 | 合并批 |
| [VI-d0](#startup) W8·EP-31 · [已实施](28-Batch-VI-d0.md) | 主播放首帧与试听分别提速；验证供给、设备交接、落点和事件乐器预备 | b1、b2、c 后重建对照；[21～24 已确认](24-Batch-VI-d0-Startup.md#questions)，[25～28 已确认](24-Batch-VI-d0-Startup.md#follow-up)，[29～31 已确认](24-Batch-VI-d0-Startup.md#preview-questions) | 高 / 大 | 合并批 |
| [VI-d](#cold) W8·EP-23 · [已实施](29-Batch-VI-d.md) | 减少冷播小窗口分配和重复遍历 | 0、b2.2～3 与 d0 移交；先复用工作区，再测页和目录 | 中高 / 大 | 合并批 |
| [VI-e](#hot) W8·EP-23 | [已实施](30-Batch-VI-e.md)：热播按流复用已校验的整块 | 复跑 d0 起播；与 d 分开测；与 a1 的 Pack 读写互验 | 中 / 中 | 合并批 |
| [DX2](#dx2) W8·EP-31 · [独立实施](31-DX2-Stopped-Output.md) | 停流后短时复用兼容输出连接，最长 5 秒 | [32 A](28-Batch-VI-d0.md#follow-up)；以 D1 为对照，单独复测 | — | 09.f、09.h 已通过 |
| [VI-f](#monitor) **延期** · W8·EP-23 | 监听状态求值不拖主窗；输出切换另过验证 | d/e 后；f2 取决于 [05](18-Batch-VI-Decisions.md#q-aud05) | 高 / 大 | 延期 · 09.e |
| [VI-g](#loop) **延期** · W9·EP-15 | 单圈参考、时间坐标、配对协议与离线状态机 | b、[手动交接设计](20-Batch-VI-Follow-up.md#switch)；[08](18-Batch-VI-Decisions.md#q-aud08)、[09](18-Batch-VI-Decisions.md#q-aud09)、[20 A](20-Batch-VI-Follow-up.md#q-aud20) | 高 / 大 | 无 |
| [VI-h](#engine) **延期** · W9·EP-15 | Worker 短圈和长圈两条可独立否决的供帧路径 | g、d/e；[10](18-Batch-VI-Decisions.md#q-aud10)、[11](18-Batch-VI-Decisions.md#q-aud11) | 最高 / 很大 | 无 |
| [VI-i](#switch) **延期** · W9·EP-15 | 接入自动回绕、手动交接、失效与恢复；满足门槛后才启用 | h 和 f 的最终可用路径；回归 a～f | 最高 / 很大 | 延期 · 10.a～d |

“中”通常是局部替换，“大”跨模块或涉及并发，“很大”需要可替换实现和独立的真机验证，不用未经复测的工期承诺。**每个子步骤单独保留前后结果和可撤回边界，本轮只交付一个人工合并批。** b/c 可独立排期；d0 先于 d，d/e 可独立对照，但性能采样串行且对照只改变一个因素。f2 未过可退 f1，不要求先证明监听无中断才能研究正常回绕。08 A 要求短、长圈分别交付；09 B 增加[切换设计](20-Batch-VI-Follow-up.md#handoff)和实测；10 B 不许用逐圈重启代替任一路。

<a id="base"></a>

## 2. VI-0｜冻结可对照版本，分清三条时间轴

- **输入与输出：** 当前 Project 语义修订 → 正式校验/编译 → 对应范围的 canonical → 可听来源过滤与事件投影 → 单个 Worker 的 Unit 合成、混音、Master、Limiter、WASAPI。用户获得相同音乐、可解释的播放位置和停止结果。所有优化均服务这条链，不能从源轨重译、另造次序或从波形反推音乐。
- **边界：** UI 发出/接收命令、Worker 生成到哪一帧、设备提交及端点可观察推进分别计时。排队的有效帧、欠载填零、曲内静音要分开。累计分配不是驻留内存，逻辑读取不是物理读盘，UI 掉帧不等于声音中断。
- **所有权与失败：** 音乐与已批准的 presentation 照常保存；新状态仅属于任务、设备或 session，不进入工程、Undo、Modified、canonical、MIDI/WAV。缓存保留失败不等于音乐失败；损坏输入、失效设备、协议错误、不可恢复的合成错误不能伪装成未命中或永久 Buffering。记录原因、阶段和可执行的下一步，不暴露内部 ID。
- **非目标：** 不换音频后端、不改 Limiter、音色库、采样映射、硬边界和监听含义；不改 FOLLOW、音量、线程优先级、默认水位、用户缓存配额、MIDI 导出或工程格式。音频文件只涉及共享投影正确性与 [14 A](20-Batch-VI-Follow-up.md#q-aud14) 确认的整次零帧拒绝，不引入实时循环。不做全局软件渲染、第二台输出设备、常驻整曲缓存或新性能开关。
- **先交付基线：** [验证包](../../eng/Testing/PlaybackBaseline.md)与[实测报告](21-Batch-VI-Baseline.md)列明本次配对、已知反例和证据边界。 [15](15-Batch-VI-Investigation.md) 主测是 `3c6bf3b` 加 V 工作树，只有部分场景用末次重建产物复核；不是 `b9959c0` 全量基线。实施前以确认的干净版本重建配对主端/Worker，用同一输入复刻 [19 的基准组](19-Batch-VI-Verification.md#base)，保存版本、样本、异常和原始值。未复现的项目先保留探针和可证机制，不凭一次快测宣布已解决。

<a id="stop"></a>

## 3. VI-a｜长曲停下后及时恢复编辑

[现象与对照](15-Batch-VI-Investigation.md#end)：10 分钟、16 Unit 全长冷播一次，Stopping 至输入恢复 20,762 ms，Worker 回执约 541 ms，之后至 Stopped 另 20,209 ms。仅减小读取缓冲虽将读取字节减约 682 倍，仍要离散读约 2.8 万次，曾耗时 15.96 s。独立连续索引 25.74 ms 是解析时间，**不是预计停止时间。**

### a1 · 先消掉沿音频文件逐块跳读，暂不改停止顺序

1. [写端](../../src/midora-audio/Midora.Audio/AudioCachePackJournal.cs) 在缓存 I/O 线程按实际追加顺序复用已有 96 B 头输出版本化连续目录。每个分卷标明代次、顺序、载荷边界与实际长度；尾部封存记录数、目录完整性和分卷对应关系。延续 16,384 帧块、短尾、既有分卷和刷盘要求。按页流式写读，不再复制 PCM。把新目录的字节、临时峰值、刷盘次数计入账本，不能转嫁给启动或下一首。
2. [接收端](../../src/midora-audio/Midora.Audio/AudioCachePackStore.cs) 在仓库长锁之外校验格式、摘要、每卷实际范围、溢出、块次序/唯一性、key 与完整长度。目录来自同次成功写入，不能由未验证的路径或长度引导读文件。保留写前 checksum、读时真实块头与内容校验；目录与实体错配必须在交付前隔离，不让目录代替实际数据校验。为在途完整块、未完成 owner 和损坏卷分别构造反例。
3. 按 [staging](../../src/midora-audio/Midora.Audio.Bass/AudioSegmentCacheStaging.cs) 已完成且可发布的集合核对，而非把目录中出现过的键全接收。已绕过、部分写入、原命中不重新发布；正常跳过不伪报配额满。先冻结候选，短锁内重验 session、有效代次、同键胜者、租约和跨实例额度；同卷采用后原子发布。失败无部分命中，取消、旧版、损坏、未封存不抢救为有效条目。仅回收本会话确有所有权的文件。
4. 测试模式双读比对新旧目录和 PCM；正式路径不能再顺带扫描原文件。分开记录 [Worker 收尾](../../src/midora-audio/Midora.Audio.Bass/UnitPcmCacheIoBridge.cs) 的队列排空、强制落盘、设备释放和主端采用。若前移写入恶化回调或使冷播背压失控，先收回实现，不通过删掉刷盘解决。

### a2 · 异步等待，但停止语义不能提前完成

沿 [桌面会话](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) → [任务协调器](../../src/midora-core/Midora.Application/ApplicationTaskCoordinator.cs) → [控制器](../../src/midora-core/Midora.Playback/PlaybackController.cs) → [后端](../../src/midora-core/Midora.Playback.BassWasapi/BassWasapiChildPlaybackBackend.cs) → [持久会话](../../src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerSession.cs) 拆成单次请求、非 UI 等待、按代次完成三步。逐一迁移 UI Timer、Stop、自动 Stop、RestartAt、关闭与异常路径，非 UI 调用者仍可等待真正终态。不能简单把仍访问 UI / Project 的整个 Stop 包进后台任务，或在 Dispatcher 同步等待任务。

| 时点 | 必须保证 | 不允许 |
|---|---|---|
| 发起 | 冻结任务、原因、位置、初始锚与已有前置命令；只有一个完成者 | 自然完成、主动 Stop、关闭同时来时重复清理 |
| Stopping | UI 继续绘制、刷新状态；等有效尾部策略、停产、原生清理、回执、资源退出 | 提前编辑；再接或排队新命令；旧状态轮询触发第二次播放 |
| 收束 | 释放计划、事件流和恢复存储；缓存已提交/已安全移交/明确放弃。正常停止按原光标选项结算；内部重启不松音乐编辑锁 | 仅凭 ring 空、状态标记或进程仍存活判定成功 |
| 继续 | 仅延续停止前已获准的 Save / Open / Close / Export 等操作一次；后续取消不自动重播 | 后到的旧回执解除新会话的锁、覆盖新位置或操作别的窗口 |

失败按 §13.5.5、§19.10：尽力清理并保留错误与位置；保存可继续，打开/关闭/导出提示风险并确认。设备丢失、Worker 异常退出与普通缓存保留 Warning 分流。重测预览键盘、音色试听、自动停止、显式 Reset、连续换工程和同根两实例。

### a3 · 02 A 已许可，只有 a1+a2 后仍有接收长尾才实施

**本轮结论：未触发，保留条件，不实施。** [a2 正式冷播](23-Batch-VI-a2.md#cold-stop) 3 轮回执到可编辑输入最坏 216.35 ms、输入排队最坏 49.48 ms，另一次反向顺序复核 196.79 / 48.54 ms。不需要用后台延迟接收换取解锁，仍等待本代清理完成。后续 [b1 专项](25-Batch-VI-b1.md) 已分别覆盖 [Completed 先于完整消费计数的对照反例](23-Batch-VI-a2.md#early-completion)与 [400 轨热播消费位置越界](23-Batch-VI-a2.md#monitor-overrun)；监听重建交错也纳入 M3。

- 回执前仍有 `Flush(true)` 或设备 `Free` 的耗时，不是延后接收能消除的。只在[复测](19-Batch-VI-Verification.md#stop) 证明回执后主因仍是独立接收时才做。若慢在别处，保留 a1+a2，先重新归因。
- 候选：每会话串行接收，最多一份在执行、一份等待，受独立元数据预算和同 ProgramRoot 可用字节预留共同限制。只移交独立文件租约、只读目录和有效性凭据；不带可变工程、Worker 工作区、活动连接或旧 Window。Segment journal、普通 spool、playback span、compact 各自证明能否分离，不能整包无条件丢到线程池。
- 不可见的候选绝不是命中。立即重播可重新合成；同键竞态仅一次提交、一次计费。既有有效命中不驱逐。队列饱和只释放未承诺的新候选，记录真实原因，不覆盖既有失败分类。清缓存、相关内容失效、换工程与关闭撤销接收权，安全归还预留；失效不可复活，清理不能删其他实例或仍持有的文件。

<a id="end"></a>

## 4. VI-b｜先分清“尾部仍在排队”和“根本没有一帧”

### b1 · 自然到尾与主动打断走不同路径

**[实施与端点对照](25-Batch-VI-b1.md)。** 以下保留修复前的问题和判据。

[边界实验](15-Batch-VI-Investigation.md#loop) 在 ring 刚空后观察到部分尾部仍排队，不能断言用户已经听到截尾。先通过正式路径加最后有效帧标记和反例；若现有实现已安全，交付判据和测试，不凭排队读数硬加等待。

- [Worker](../../src/midora-audio/Midora.Audio.Bass.Worker/Program.cs) 区分“最后一段生产完”“ring 已交付”“最后有效帧通过端点可观察边界”“可以释放设备”。修复前 Worker 在生产完成且 ring 为空时就可发布 Completed，随后默认调用输出 Stop 并清队列。控制器也会据此收尾或重启，但[持久会话](../../src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerSession.cs)读到 Completed 后不再入队 Stop。所以必须改对完成判据，不能只让主端晚点轮询。
- [输出设备](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/BassWasapiOutputDevice.cs) 现有 StopAndResetBufferedOutput 会停输出，不作为轮询接口。另取一致的只读提交进度与排队估计；冻结最后一个有效音乐帧所处的设备提交区间排他终点，计入先前插入的等待静音，排除后续填零。不要等“队列字节为零”（回调会补零），也不能以波形值判断有效性。含 Limiter 的有效尾部只能交付一次；不追加 release、额外 5 ms 或虚构音乐帧。
- 自然结束由 Worker 非回调侧判定推进，保持可中断；主动 Stop、Seek、切换、设备异常优先作废旧未来。明确推进停滞的上限、错误码与清理策略，按实际设备周期与可观测进度校准；驱动失联或没有可靠读数不能永等或冒报自然成功。80 ms 仅为历史对照，不能用作定时停止。连续循环换圈不执行曲尾排空。

**03 A 的验收边界：** 软件逐帧、模拟排队和实际设备端点尾部试验都通过且没有反证，才可采用。无法判断是否推进的设备不得算通过；外部回录单列，不以没有外部回录否决已有端点证据，也不以端点读数证明扬声器输出。

<a id="zero"></a>

### b2 · 把任务零帧、局部零帧和同帧事件分开

**[已实施，Z1～Z6 证据与遗留项](26-Batch-VI-b2.md)。** 以下保留原任务分解与修复前问题。

**范围已确认。** [Q-AUD06、07 均选 A，另明确把两项已复现缺陷纳入 b2](18-Batch-VI-Decisions.md#q-aud06)。建议先冻结两组失败样本，再按 b2.1～3 分步修复与复测。主播放、定长预览、文件渲染分别负责自己的任务结果，共用正式投影；不让 UI、缓存、Worker 各猜一套边界。

#### b2.1 · 先判任务，再建计划

以该次正式编译范围的起点 O 为原点。用 [TempoSampleMap](../../src/midora-core/Midora.Playback/TempoSampleMap.cs) 对 O 到 t 之间的全部 Tempo 区间做 decimal 积分，乘本次实际采样率后只取整一次，记为 F(t)（最近整数，恰好半帧向远离零的方向）。播放/预览用实际设备率，文件用所选文件率。**判断零帧只看投影结果，不用“理论时长小于一帧”或“没有可听音符”代替。** 任务总帧数是 F(end)；内部裁剪后的 [a,b) 占 [F(a),F(b))，不能单独将 b−a 取整，也不能拿两个相对工程零点已取整的帧号算新冷启动的时长。

先保留输入合法性、音色、正式编译、设备和数值溢出等真实错误。在[主播放准备](../../src/midora-core/Midora.Playback/PlaybackController.cs)拿到采样率与范围依据后、建立段计划或恢复存储之前统一分流；不能通过捕获 `startFrame` 或 `bufferingRecoveryMemoryFrameCapacity` 猜测零帧。循环用各自原点检查整圈 [L,R) 与首段 [P,R)，不为预检扫描整首远端事件。切设备或采样率变化必须重算。

| 情形（先合法性，再整圈，再首段） | 已确认的处理 |
|---|---|
| 反向、起止 Tick 相等 | 仍按各入口原规则拒绝或无声结束，不混成“正 Tick、零帧”。显式 Seek 不借改范围的规则自动回 L |
| 普通主播放正 Tick、0 帧；或整圈为 0 帧 | 06 A：一次友好提示“范围在当前采样率下不足一帧，请扩大范围”，无声清理至可编辑 Stopped，按原停止光标策略、保留时间选区；整圈为零时关 Loop 并解除来源。即使 P 在 L 前且前导可播，也不先播前导。不改播整曲，不报编译 Error，不启动空的音频流 |
| 整圈有效，首段正 Tick、0 帧 | 07 A：直接从 L 进入第一段完整圈，不另插一帧、不重放历史音、不改原始 Stop 锚点；之后按完整圈长度算位置。若整圈不能连续播放，另按 10 B 判定 |
| 有 1 帧或以上，包括纯静音 | 有效；不补齐到 256 帧，不作零帧提示。单次播放与循环能否持续供给分开判 |
| 总帧数为正，仅内部段无帧或事件同帧 | 按 b2.2、b2.3 处理；既不退出整次任务，也不逐段打扰用户 |
| 整次定长预览正 Tick、0 帧 | [13 A](20-Batch-VI-Follow-up.md#q-aud13)：无声结束、释放预览和锁，非阻塞提示一次。不改变主光标、时间选区、Loop 和来源。按住琴键时的未知 Gate 不作定长判定 |
| 整份 WAV 正 Tick、0 帧 | [14 A](20-Batch-VI-Follow-up.md#q-aud14)：按文件采样率在 Preparing 拒绝，告知扩大范围或提高采样率。分轨用共同区间，全部未开始，不产生空文件、不替换已有输出，不报 RIFF 超限 |

所有主播放入口（Play、Seek、循环开关/改范围、重建播放计划）共用判定。普通欠载恢复沿用原时间轴，不将剩余局部重判为一次新任务。由[来源与选区](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.Loop.cs)、控制器和[任务锁](../../src/midora-core/Midora.Application/ApplicationTaskCoordinator.cs)共同处理一次结束通知。清除无效 Loop 时只解除当前任务的来源，不经会再次触发播放的用户 SetLoop 入口；不动别的标签页选区。发生在已播放任务内时仍需安全清旧输出，不能直接改 UI 状态。人工只需验一次可见行为。

**三个容易漏掉的入口（实现建议；[Z6](19-Batch-VI-Verification.md#z6) 单独复测）：**

1. [默认预热](../../src/midora-core/Midora.Playback/ProjectCompilationSession.cs)也会创建实时计划。零帧时不要生成空计划或污染缓存，不在后台发用户提示或改变 Loop；显式请求按当时修订、实际采样率和有效范围重新判定。工具栏、Space、回调和 UI 轮询对同一次结果不得重复提示。
2. [定长试听](../../src/midora-core/Midora.Playback/PlaybackController.cs)按最终可消费的预览范围算，不单看音符 Gate；[模板、Release 等可延长实际范围](../../src/midora-core/Midora.Compiler/PreviewCompiler.cs)。走现有任务入口，正确归还试听所有权，不新增操作按钮。音色选择器自动试听与按键分开，不能让旧 owner 的结束消息误停新请求。
3. [导出准备](../../src/midora-core/Midora.AudioRender/AudioRenderTaskRunner.cs)从[共同区间](../../src/midora-core/Midora.AudioRender/AudioRenderCompilationCoordinator.cs)和正式 Tempo 推导帧数，在创建音频段计划、准备渲染 Worker 和写临时文件之前判定。不能把“没有成功编译的输出”当作帧数为 0，也不能把任意投影异常都报作 RIFF 超限。拒绝沿用一次结果反馈，保留其他真实错误。

<a id="local-zero"></a>

#### b2.2 · BUG 1：有效任务被一个零帧段挡住

**修复前，已复现。** [Unit 片段](../../src/midora-audio/Midora.Audio/MidiUnitFragmentRenderPlan.cs)允许起止帧相同；[适配器](../../src/midora-core/Midora.Playback/MidiRenderPlanAdapter.cs)按 Track、Segment、Source 聚合后，用最早起点、最晚终点建[段计划](../../src/midora-audio/Midora.Audio/MidiSegmentRenderPlan.cs)，后者要求正帧数。若独立组只占 [243,243)，会在进入 PCM 缓存前抛 `startFrame`，即使整曲有 2,930 帧。不同于 06。文件路径还要避免把普通投影错误误报成 RIFF 上限。详见 [Z2～Z4](19-Batch-VI-Verification.md#zero-cases)。

1. **先保音乐语义，后安排存储。** 保持 [canonical Unit 投影](../../src/midora-core/Midora.Playback/CanonicalAudioUnitProjection.cs)和实际 Tick 连通区间：Fixed/Auto Root、Logical Usage 先合并共享状态与正式顺序。只因帧号相等不能把有间隙的两次生命周期拼在一起，也不能把无帧的子段从共享组移除。
2. **分离事件/边界归属与正长度 PCM。** 零宽片段保留必要身份、状态、模式、精确关音与清理次序，不生成空 PCM、空命中或写盘目录，不为其推进时钟。正长度共享组照常生成真实 PCM。若同一帧发生旧组结束、零宽组与新组开始，按原 Tick 和正式事件次序执行，不能用物理槽号或 ID 排出新音乐顺序。末端清理单独验证，不新开一帧。
3. **整链一致。** [计划校验](../../src/midora-audio/Midora.Audio/MidiRenderPlan.cs)要求片段有一致的 owner、来源和覆盖，不能只删掉 0 帧 Segment 项而留下无主片段，也不只放宽构造器。同步检查序列化/回读、流槽复用、[需求抑制](../../src/midora-audio/Midora.Audio/MidiRenderEventStream.cs)、[缓存接收](../../src/midora-audio/Midora.Audio.Bass/AudioSegmentCacheStaging.cs)、[实际调度](../../src/midora-audio/Midora.Audio.Bass/Internals/BassMidiPort.cs)和监控重建。全命中仍抑制对应源；未命中或混合时不得因无 PCM 区间而吞掉后续发声所需的同帧状态。

<a id="page-boundary"></a>

#### b2.3 · BUG 2：分页查询起点选中了同帧的最后一个 Tick

**修复前，已复现。** [事件分页器](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.cs)把光标反算用于页首。该反算取 F(t) ≤ 指定帧的最后一个 Tick，用来找第一条事件时会漏掉同帧前面的 Tick，连第 0 帧也可能受影响。只需一个长段即可复现；不能依赖缩小查询窗、调大 ring 或切回整曲预读解决。

- 对页 [u,v) 单独定义下界 LB(x)：在本次正式范围内第一个 F(t) ≥ x 的 Tick，无匹配则用排他终点。普通事件枚举 [LB(u),LB(v)) 并按真实帧二次核对；含首帧从正式起点恢复一次，分页中途、缓存切片和预取不重复恢复。无 Tick 的空窗也要推进已验证水位。按单调性做 Int64 安全的二分或等价游标，不逐个向前回扫。
- 恢复事件、CC、NoteOn/Off、Channel Mode SysEx、来源筛选与强制清理分别对照。不同 Tick 同帧仍按 Tick 升序，同 Tick 沿用 canonical 顺序。**不要把 F(t)=总帧数的所有记录都当成普通下一页事件或直接丢弃。** 区分范围内落在最后排他帧的事件、硬结束清理、真正位于 endTick 的范围外普通事件：前两者在终结处理中按序结算并核对等价释放，后者不进入范围。不得对外多输出一帧，不能把端点事件塞进只接受 [u,v) 的滚动记录。先比正式事件与终结语义，再比 PCM。
- 不全局改写光标、自然小节恢复、监听定位或 held preview 的帧反算。特别检查 [PlaybackController](../../src/midora-core/Midora.Playback/PlaybackController.cs) 的同名近似辅助逻辑、监听时的状态恢复原点；不把“看到的当前位置”当同帧第一条。保持 [实时流](../../src/midora-audio/Midora.Audio/MidiRenderEventStreamProtocol.cs) 的排他安全边界、Seek 等于下界保留及晚到早记录过滤。d1～d3 必须以本步修正后的结果为基线，含旁路和预取失败回退。

**两项共同出口：** 审计并隔离可能保留旧错误 PCM 的实现版本，覆盖 Unit / Segment / Root、Playback span、热计划和在途引用；等价身份覆盖相对时序与影响声音的无帧状态。证明不受影响的可沿用，不能通过清除用户目录或改 Project/canonical 指纹解决。执行 [Z1～Z6](19-Batch-VI-Verification.md#zero-cases)；保持原有界分页、零热分配与导出事务。

<a id="tip"></a>

## 5. VI-c｜把主窗普通提示留在窗口内

**[已实施，T1 对照及 09.a～c 样本与操作](27-Batch-VI-c.md)。** 以下保留立项基线与任务边界。

[同外观对照](15-Batch-VI-Investigation.md#tip)：21 次/方式，打开中位 180.84 → 0.03 ms，光标最大间隔中位 218.52 → 49.35 ms，静置对照 49.84 ms。两屏实际同为 96 DPI，未验证混合缩放。

1. 从 [主窗布局](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml) 和现有提示资源分出普通文本白名单。每窗一个不命中、不截键、不参与编辑区测量的展示层；以当前可见目标和工作区定位，靠边翻转、限宽。不能完整显示、原生子窗、复杂动态内容、菜单或其他窗口走原路径，避免双重提示。
2. 用同一处管理候选、显示、快速切换、收起、取消。保留初显 250 ms、原禁用规则、快捷键文本、键盘触发和辅助信息；离开、卸载、滚动、捕获、拖动、Esc、切 Tab、失焦、关闭、DPI 变化时重算或取消，迟到事件不得复活。不能借常驻透明 Popup、关闭全局硬件加速或光标插值掩盖问题。
3. [04 A](18-Batch-VI-Decisions.md#q-aud04) 确定在主窗始终启用普通文字提示，不限于播放时；验证包含原生退路，单列未迁移对象。不更换音频后端或设置。若耗时热点迁移到全窗重排，先取消该承载路径。

<a id="startup"></a>

## 5A. VI-d0｜主播放起播与试听响应，不能以开头欠载换首帧

[EP-31 细案](24-Batch-VI-d0-Startup.md#tasks)：d0.1 分别建立主窗命令与各试听入口到首帧的基线；d0.2 核查首批供给、超时、取消和首次欠载；d0.3 设备与 d0.4 编译/计划分开试验；d0.P 贯穿试听校验、短按和预处理；d0.5 复测组合并移交。不能用 Start 返回代替交付，不能预设重开设备是全部根因。

- [21 B：试听独立优化](24-Batch-VI-d0-Startup.md#audition)。纯音高、底部键盘、定长、音色选择器分测。按 [28 A](24-Batch-VI-d0-Startup.md#pitch-risk)，三种钢琴卷帘先静默核对输出保护；若不一致，先修再以正确参考做提速对照，不改变音色来源。
- [22、25 A、26 A：设备实验](24-Batch-VI-d0-Startup.md#devices)。单次只打开一次与跨次短留分开；再对比工程期持有、短留和工程期下正式试听间及主播放↔正式试听交接。均不提前占用输出，不靠持续静音保活；跨次方案**先报收益与代价，等用户确认再实装**。
- [23：最后一个稳定落点预备](24-Batch-VI-d0-Startup.md#preparation)可在合并既有工作之前或之后单独试；提速可复证且不损害正确性、资源和交互时直接采用。
- [27 B、29 A：从界面受理起保留正常短按](24-Batch-VI-d0-Startup.md#early-release)。P2 底部键盘与 P4 音色选择器手按都在等待设置、旧声清理或后台接手前配对输入；只有仍有效的同一手势可以继续一次，不为后来请求绕过停止锁。
- [30 A：实际手势时长](24-Batch-VI-d0-Startup.md#gate-timing)。P2 事件乐器与指定 SubVoice 短按和普通按键一并校正；映射长度取实际按下至松开，音频仍只从尚未渲染处变化。先重建正确性参考再比较速度，不改 P4 自动定长或 P1。
- [27 追加：d0.PW](24-Batch-VI-d0-Startup.md#preview-preparation) 在打开或编辑活动事件乐器后，独立比较共享上下文、键相关首窗的收益与浪费。与 23 共用后台总预算，不复用其直接实装授权。[31 B：PW3 单独验证原生采样预载](24-Batch-VI-d0-Startup.md#sample-preload)。先证实资源上限、可回收与前台让位，不能证明则记录具体限制，不运行原生组、不影响正式 Preparing 和 PW0～2。

[工程复测](19-Batch-VI-Verification.md#startup)保留修正前和正确参考。按 [24 A](24-Batch-VI-d0-Startup.md#q-aud24)，未达性能目标仍可继续：首批供给的查询/排序、PCM 读验分别交给 d、e，沿用 d0 对照复验；其他剩余问题单列。等待设备或试听预处理实验决定不阻断无关优化，未获批准的实验方案不进入后续正式基准。硬门不变。

[本机配对及未达项](28-Batch-VI-d0.md)保留。采用单次预约、供给与预填双条件、同键准备合并和试听手势修复。跨次保留、设备提示、推测落点、按键预编译及采样推测均不进入 VI-d0 正式对照。d/e 复测要区分首个工程与同进程后续工程、事件供给与热读。

<a id="dx2"></a>

### DX2 · 停流后短时复用输出设备（独立任务，人工验收通过）

[Q-AUD32 选 A](28-Batch-VI-d0.md#follow-up)。不阻塞 VI-d，不改 VI-d0 的 D1 对照。[ADR-AUDIO-028](../audio/Midora-Audio-Backend-Architecture-Decisions.md) 仅替代 ADR-AUDIO-027 的单任务持有约束。见 [SRS §13.14.9](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、INV-137、[独立实施和工程复测](31-DX2-Stopped-Output.md)。

- **可复用的范围：** 同一工程会话、同一 Worker 内，主播放、事件乐器底部键盘（含指定 SubVoice）、正式定长试听和音色选择器可依次复用同一兼容输出连接。纯音高提示 P1 仍单独让位。只有真实使用后才可短留，最长 5 秒；不提前开设备，不靠静音保活。
- **交接条件：** 自然结束或主动停止分别按原规则收尾。确认已停流、清空输出并解绑旧回调后，只保留连接，不保留旧音、合成器或 Limiter 状态；编辑解锁不等 5 秒。接管前复核端点和实际格式。超时、切换或关闭工程、相关设置改变、Reset、进程或设备异常时释放，旧任务不得误关新任务。
- **正式接入前：** 按[设备交接矩阵](24-Batch-VI-d0-Startup.md#devices)与 [M-device](19-Batch-VI-Verification.md#startup) 对照 D1，分报首次使用、短留命中与到期重开。单独验证双窗口、真实设备切换、异常清理及停止、到期与重播竞争。VI-d0 实验不能替代正式实现复测；实窗和实时音频验证仍须当轮授权。

<a id="cold"></a>

## 6. VI-d｜冷播按实际需求供给，少分配、少查页

[主矩阵](15-Batch-VI-Investigation.md#tracks) 固定 16 Channels、16,000 NoteOn/s，16→400 轨时主端 CPU 约 26→295 ms/s。临时合并查询实验另测 400 轨：主端分配 6,496→422 MiB，合计 CPU 450→316 ms/s；16 轨同档合计 310→315，**并非所有档位都能降低总 CPU。** 主矩阵没复现断音。不要把查询分配、热播重复读或监听重建混作“轨道越多设备越慢”。

- **d1 · 先控制小窗口成本。** [排序器](../../src/midora-core/Midora.Compiler/BoundedCanonicalMidiRenderEventSorter.cs) 与 [归并](../../src/midora-core/Midora.Compiler/CanonicalLogicalEventQueries.cs) 原先有需求时三组数组约 3 MiB 起步。采用本次读取器独占的小工作区、按需增长、归还时清引用，保留有界外排与最大读者数。记录租借和滞留峰值，不让一个极密窗永久撑大所有读者。共享组件要跑 Logical/Pure 混合、编译与导出回归。
- **d2 · 只在有需求时取相邻页。** [事件流](../../src/midora-audio/Midora.Audio/MidiRenderEventStream.cs) 先算 exact 覆盖与 bypass，再交 [投影](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.cs)；全命中不碰源，混合只查缺的 owner。候选页受当前需求有效范围、下一变化边界、Startup/High、时间 ≤250 ms 和记录/字节双限约束；先试单页 8,192 条（另计工作区），不是改变 Worker 要求。需求遮罩、来源、采样上下文、区间、版本或连续游标变化就作废。私有预取不得提前发布、扩大本次承诺或晚交已请求数据。比较短窗直取、自适应页和单页，若小工程回退，选择经实测的旁路。
- **d3 · 只裁剪已证明不用看的范围。** [分页源](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs) 复用已有局部端点、前驱与检查点目录，按 owner 查候选。空轨、真正空段、仅含关音、跨界延音、仅状态/opaque、Root 连通尾、硬边界清理不能混淆。目录惰性建立、按页逐出；不能在启动时建全工程索引。d2 后若已没有显著目录成本，留对照，暂不加第二套目录。

**过密时** 保留原有界归并游标或退回原查询，记住已溢出的范围，不能每个小窗重新预取同一失败大页。缩窗不是截断；同帧压力超过 reader ring 时仍按 §13.19.13 的排他安全边界推进，可分批排出事件但不能提前合成这一帧。[事件文件](../../src/midora-audio/Midora.Audio/MidiRenderEventStreamProtocol.cs) 仍按 24 B、16,384 条批次、262,144 条 reader ring、2 / 0.75 / 2 / 6 秒水位工作。每一步分别比完整记录和两进程总成本。

[实施记录](29-Batch-VI-d.md#3-路径和不变量)：没有额外生成一大页未来事件，而是在已访问的端点页中复用有限的定位信息。首窗读页可在有明确请求时并行；不提前渲染 PCM，不扩大请求范围。原候选与比较口径保留，复现见[测试手册](../../eng/Testing/PlaybackBaseline.md#rolling)。

<a id="hot"></a>

## 7. VI-e｜热播同一已校验块只读一次

[读块实验](15-Batch-VI-Investigation.md#readblocks)：400 轨高密度，约 26,735 次完整块读取降到 864 次，Worker CPU 853.80→84.78 ms/s；不是全程序提速 90%。原型只有 16 路，不能对每个项目条目都常驻一份。

- [缓存 I/O 桥](../../src/midora-audio/Midora.Audio.Bass/UnitPcmCacheIoBridge.cs) 读端以活动读取流为单位，在 Preparing 预留有限槽；优先复用已有块工作区。每槽至多一个已验证块，16,384 × 2 × 4 = 128 KiB；16 槽 2 MiB、256 槽 32 MiB。**这是新增音频块的上界，不是 Worker 总内存。** 全任务共享总槽上限，不按所有 Segment、Track、租约或下一圈另乘一份；超额走原读法。
- 键含租约、文件身份与代次、entry、块号、有效长度与校验。首次完整读并按原规则校验后才可命中；同块切片只复制有效范围，读端空间足够时优先整块直达、不多一次拷贝；空间不足时才保留未用完的部分供后续切片。跨块、短尾、错序定位、换代、监听绕过、租约释放或读失败不得串内容；读失败不能让部分块变热。不可变租约外不复用，绝不在 callback 里读盘。

- 单独验证直接 Pack、混合 hit/miss、冷写、换读流、回卷、坏页、同根并发清理，再与 d 联跑。对照全任务实际字节，区分 Start 前预读和播放期，验证不是把 I/O 移到 Start。若尾延迟或小工程回退，减槽或撤回本步，不影响 d。

**实施记录：** [VI-e 热播读块](30-Batch-VI-e.md) · [复测入口](../../eng/Testing/PlaybackBaseline.md#verified-blocks)。只改读桥，普通版同机主样本与换序重测：400 活跃轨高密度热播 Worker CPU 中位分别下降 90.65%、89.86%；独立计数版同一次冷填后，每次新读法完整读取 864 条（含 PCM 头），较对照下降 96.87%。按流借用，超过 256 路时总共 255 槽 + 1 个串行备用块。与首次起播、实际端点、主进程 CPU 和停播尾延迟分列，不能解释为软件整体快了 90%。

[最终普通版](30-Batch-VI-e.md#z-main)另合并了[试听松键和停止交接](30-Batch-VI-e.md#gate-handoff)与[最小缓冲首次补环](30-Batch-VI-e.md#opening-wake)。同样负载下两组换序，Worker CPU 下降 89.32% / 91.09%，独立计数版完整读验次数下降 96.93%。[完整复核](30-Batch-VI-e.md#completion)与[非正常重启、拒绝和中断](30-Batch-VI-e.md#reboot)分开。保留冷启、尾延迟和负载波动记录；监听命令的首轮停顿待 VI-f1 恢复后复核，不把它计入读块收益。

<a id="monitor"></a>

## 8. VI-f（延期）｜监听切换：先解决按钮卡，再验证声音能否更快切换

**接续更新（GP6）**：下述历史基线不作新行为依据。按[§13.10](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md#1310-track-mute--solo-临时监听状态)保留静音成员的非音符，先满足 [GP6](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md) 连续性与代际约束。本节性能工作仍延期。

[实窗](15-Batch-VI-Investigation.md#monitor) 12 次切换会话的后端位置最大间隔 127.73～263.83 ms，不切换 84 次不超过 26.09 ms。另捕获 [两次编译/JIT 尖峰](15-Batch-VI-Investigation.md#range)，不足以解释单次 1,086.76 ms 的全部原因。按输入、调用返回、实际切换边界、设备再推进分别取时，不把前三者任一当作“声音已换完”。

### f1 · 主窗上的范围恢复与事务

[VI-d 新增的监听复测](29-Batch-VI-d.md#monitor-review)：保留普通 400 轨九步序列，特别是解除组静音与紧接的重置全部。分开计时并保留同一趟合计、线程 JIT 与稳态；同时对照首个实际生效点。只在专用诊断中改变分层编译，不能拿诊断版替代用户设置。

1. 以 [Desktop 会话](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 与 [ApplyMonitoringChange](../../src/midora-core/Midora.Playback/PlaybackController.cs) 为入口，冻结本次项目修订、canonical 租约、来源集合、播放任务与监听请求序列。先分别测 JIT、编译、恢复枚举、等待需求发布和 UI 刷新，不以全局禁用 JIT 优化、启动时编完整曲或吞掉异常代替。
2. 以 [CompileForPlayback](../../src/midora-core/Midora.Playback/ProjectCompilationSession.cs) 的正式结果作参考，优先利用现有分段检查点和局部状态，求完整受影响 Root / Usage 闭包，包括仍可听、刚恢复和退出成员。先验证输出相同才可跳过无关遍历。精确释放退出来源、保留 sibling、恢复非音符先于普通事件，不重放历史 NoteOn。无法证明安全的共享状态按 §13.10.10 受控 Buffering，不扩大清理范围。
3. 耗时计算移出 Dispatcher，由同一个协调者按顺序提交结果；候选按稳定可替换帧和当前代次复核，已过期不能贴回旧 Tick。优先准备与时点无关的状态索引，再按最终边界取值；追不上要冻结安全边界处理，不能无限重算或推迟静音。明确区分未提交意图、已接受命令、已交付音频，既有 M/S 表现、显式保存的视图值与回滚一致，不擅自增加排队交互。
4. 保留 [批次 V](14-Batch-V-Implementation.md) 单写者事务：整批预检控制环和全部命令，槽位未发布前验证需求，先确保新事件代可用，再一次发布命令。容量不足整批拒绝，不变 UI、有效集、需求、bypass 或文件代。准备中真实故障明确失败，不能假装容量拒绝。Stop 优先，连续命令不饿死、不能拆开已接受批次。

### f2 · 05 A 已确认独立实验：减少停设备窗口，不直接删两个等待

[Worker](../../src/midora-audio/Midora.Audio.Bass.Worker/Program.cs) 的首轮合并时设备仍工作，不能把两次 40 ms 相加当静音。先对照原重置链，在同一时刻计算旧有效输出能消费到哪里、哪些已提交无法撤回、哪些可安全替换。只提前做不依赖最终位置的准备；不得播放到更晚的方便位置再切。若不能同时保证状态、限幅历史、旧输出撤销和控制延迟，不启用不断设备的方案。

- 已发声位置、已交付给回调的位置和 producer 位置不同。必须从实际可观察的可听边界开始替换。新事件后缀按代追加，不截旧文件；旧代可读至显式 Seek，同一锁内重设 reader，各次晚到记录仍受 Seek 持续下界约束，等于下界不能丢。已 bypass 的 owner 在本次播放代不因解除 Solo 就转回旧 PCM。
- 按 [05 A](18-Batch-VI-Decisions.md#q-aud05) 先验 f1，再单列 f2。未提交的候选可撤销，退回已验证重置路径；已发布后不能猜测回滚，按协议进入恢复或显式任务失败。连续切换、与 Buffering 相互抢占、停止和接近曲尾均需逐帧对照。保留 [ADR-AUDIO-016～019、021/022](../audio/Midora-Audio-Backend-Architecture-Decisions.md)，若改变重置顺序先立替代 ADR。

<a id="loop"></a>

## 9. VI-g（延期）｜循环基准与单设备协议（08 A 已定）

[实播与原型](15-Batch-VI-Investigation.md#loop) 说明原链每圈换代的末→首观测间隔为 234.1～356.3 ms；能连续供帧不等于原型可上线。按圈新建 renderer 的试验每圈约 95 KB 托管分配，不进入正式实时链。

**设计依据：** 09 B 要求覆盖手动切换。按[手动交接规则（15～20 A）](20-Batch-VI-Follow-up.md#handoff)建立离线对照，覆盖[先跳转后改终点](20-Batch-VI-Follow-up.md#q-aud20)。分别记录下一段的起点、真实播放位置和原始 Play 锚点，不能用同一光标代替三者。切换、拒绝和正常停止按[交接结果表](20-Batch-VI-Follow-up.md#transitions)核对。

### g1 · 先做可独立比对的参考

- 主端将已提交的范围投影到工程绝对 Tick。稳定循环为 [L,R)。**直接 Play / Seek** 越过当时有效终点时拒绝，恰好等于时按空 Tick 范围；**后续开启或改循环** 则按[输入规则](20-Batch-VI-Follow-up.md#handoff)取判断位置 X（有效待播目标优先，否则为实际交接点）。X ≥ R 时起点取 L，否则取 X。由此确定本次起播位置 P，不能先把旧范围下合法的跳转当作新范围下的非法输入。
- 首段为 [P,R)，P 在 L 前时自然经过 L，不在那里清状态；P 在圈内时从 P 冷启动。其后每一圈才是 [L,R)。首段与整圈分别按 b2 判定。
- 对首段和完整圈分别取正式 canonical 范围和起点状态。帧数 H、F（这里 F 指整圈帧数）分别按相对区间积分取整，不减两个已取整绝对时间。示例：48 kHz、TPQN 1,000、120 BPM，循环 [200,600)，P=500，H=2,400，F=9,600。P<R 且 H=0、F>0 时按 07 A 直接从首个完整圈的第 0 帧开始；F=0 已由 06 A 处理，绝不到此取模。首段之后第 n 个有效帧（从 0 起）读整圈 `n mod F`，不是持续加未取整秒数。变速例每圈 98,800 帧，千圈相对这一基准漂移必须为 0。
- 单圈参考先对 MIDI 状态、同 Tick 次序、NoteOff / Reset 和来源，再对真实 PCM。每圈末端按硬边界清理，下一圈恢复非音符，不补历史 NoteOn 或 Pre-Roll，不保留上圈音尾。所有 Unit 按原顺序混音、Master 后只过一个全局 Limiter，圈末零只补检测窗口，圈首干净预备；不混入下一圈前瞻、不插 5 ms、不中断原有音乐静音。

### g2 · 先定协议再接声音

- 同一主播放任务、一个 Worker、一个端点。主端负责范围、Tempo/自然小节、canonical、事件流与恢复计划；Worker 只消费冻结计划和帧位置。状态至少区分任务/计划代次、首段或完整圈、圈序、圈内已消费有效帧、缺帧序号及已准备位置。任务代次≠自然圈序≠监听事件代次，不能把下一圈生产完成作为已经听到。

- 一个回调可读首段尾加多个整圈和下圈头；只因有效消费改变圈序和光标，等待零填充不推动。位置用整除/余数和受检局部递增，不做可能溢出的“圈序 × F”，计数器临界换代或受控停止。UI 按一致快照定位，错过整圈也不逐圈补发 Stop/Start。正常回绕不增加设备启动次数，不解除编辑锁。
- 事件流仍是单会话内一个追加文件：不变圈复用已提交的同代记录范围和只读寻址信息，首段、完整圈、监听新后缀各证其起点身份。读游标在确认代与持续下界后重定位，不覆盖已发布记录、不混拼旧计数，不让首段的冷启动冒充整圈。固定输入长跑不能每圈再写一遍事件、journal 或创建文件。新一代尚未完成时只在已证明安全的前缀内前进。若现有格式无法容纳这两类跨度，先完成差异设计与确认，不能私加第二个不受控流。
- 全部演进以实际 v9 为起点，必要时同改主端与 Worker，严格校验握手、状态槽、命令字段、过期回复和故障，错版拒绝而非混用。先用仿真与离线逐帧对照，状态机和预算不通过就不接主窗。
- g2 同时验证手动交接：首段、完整圈、候选的生产和旧代消费按租约隔离；不为手动变化突破文件数量、单写者、预取、水位和实时线程预算。只有旧代退出或能证明互不覆盖才允许发布新代，停止和真实设备错误优先。允许保留设备连接不等于可以继承旧音或将未播旧帧偷算为已播。 主端与 Worker 要能区分“请求受理、候选就绪、首个有效音乐帧已交付”。用同一任务和请求代次核对交付点，不能仅凭候选已写入 ring 或主端最后一次轮询推断；具体发布方式先用 [H4](19-Batch-VI-Verification.md#handoff-order) 对照。

<a id="engine"></a>

## 10. VI-h（延期）｜先做短圈，再做长圈，均由生产端供帧

| 路径 | 候选边界与代价 | 不满足时 |
|---|---|---|
| h1 短圈 | 本次播放 Worker 内至多一份已验证完整圈；首段正常供给，不用首段余量冒充完整圈。先试 ≤48,000 帧、≤384,000 B，总启动等待仍受 Startup 规则限制；不要求任意采样率都缓存 1 秒 | 超出短圈预算或不等价则试已验证的 h2。[11 A](18-Batch-VI-Decisions.md#q-aud11) 允许配额为 0 或已满时也用这一份播放工作区 |
| h2 长圈 | 按需复用干净的池和工作区，在旧圈剩余的可消费时间内准备新圈有限首块。原型 ≤4,096 帧仅作对照，按实际设备水位/最坏生产耗时评估、预备时不额外推高输出延迟 | 无已验证路径可以处理时按 [10 B](18-Batch-VI-Decisions.md#q-aud10) 明确拒绝；运行中的偶发欠载仍走 Buffering |

- 短圈重用仅当与完整单圈参考一致。键必须包括修订、CompileContext、首段/整圈实际边界、音色与配置、设备实际格式与会话、有效监听版本、Master/Limiter、依赖和有效 PCM 身份。不能把旧状态的一部分当成从中途重播，也不能把经过 Master 的材料再限幅。任何影响等价性的变化先撤销资格；活跃监听导致的 bypass 未证明可复用前不能重新命中旧内容。短圈可在首次完整经过时，利用有界的生产端工作区留存一整圈并验证；不能为填满这一圈耽误首次供给。首次与完整圈身份不相同，不能用首段缓存冒充整圈。任务内短圈仅在 Worker 内存使用，不落盘、不跨次复用，失效或结束释放，不占恢复区、不改变输出 ring。
- 长圈必须量清同一时间在途的合成流、预载、事件页、旧尾、新头、Limiter 工作区、临时盘、读槽和恢复存储；优先在已生成的尾部可播放期间重用池，无第二套无限扩张的 renderer。不在回调初始化、读盘或按圈申请对象，不让为遥远下圈准备的计划抢占本圈 Startup。

- 两路共享一条有界 PCM ring。生产端连续拼有效帧，按最多 256 帧的工作块处理，可在块中间换圈；回调只消费已备帧和记录提交进度。严禁每圈经 UI 重新准备或刷盘。支持的路径、拒绝理由、临时等待和失败分别计数。

**10 B 的判定顺序：** 先排除原有非法范围和真正错误，再判整圈是否为 0 帧（06 A），然后检查工作区与连续能力。仅短圈路径不适用而长圈可用不叫拒绝。无一种已验证的连续供给方式可用则在开始循环前明确拒绝、保留范围供修改；不得先播前导、隐式改播整曲、转旧逐圈启动或无限显示 Buffering。按 [18 A](20-Batch-VI-Follow-up.md#q-aud18) 安全停止旧播放、保留有效新选区、来源和已开启的 Loop，提示一次并等用户修改或重试。这和 06 A 的关 Loop 相反，不得只看 Stopped 推断。运行中暂时跟不上按原恢复规则，不能把一次卡顿或用户 quota 为 0 当成不支持；不可恢复的设备、协议、缓存一致性故障按 Error。

<a id="switch"></a>

## 11. VI-i（延期）｜接入主窗，分开验证自动回绕和手动切换

以 [PlaybackController](../../src/midora-core/Midora.Playback/PlaybackController.cs)、[Loop 来源](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.Loop.cs)、[批次 IV 范围更新](13-Batch-IV-Implementation.md#uat) 为准。i1 先接自动换圈、时钟和恢复；i2 再接[手动切换](20-Batch-VI-Follow-up.md#handoff)，最后做 i3 交叉抢占与性能复验。先在测试路径接入，正常、欠载、突变和资源门都通过后才替代对应旧入口。

| 场景 | 处理与不可破坏的结果 |
|---|---|
| 自然回绕 | 不经 UI Timer 触发；光标按实际有效消费归圈。首次起播位置仍是 Stop 返回锚点。Tab 焦点不决定播放来源 |
| 显式跳转、启用 / 修改 / 关闭循环 | 09 B + [15～20 A](20-Batch-VI-Follow-up.md#handoff)：保持设备运行优先，按新起点冷启动，预览不生效、松手只提交一次。就绪则直接交接；否则冻结等待，不追加旧曲。仅在不能安全交接但独立起播可行时，允许一次手动重开。不得把它算成自动回绕或不断设备通过 |
| M/S、组合监听、恢复可听 | 沿用 f 的原子处理，不等换圈；本圈和预备圈同时作废不合格材料，保留当前仍可听来源。不能重新贴旧 PCM、提前清 bypass 或吞掉已发布状态 |
| Stop、关闭、换工程 | 停止优先，清退工作区、事件读者、预备圈与文件租约；旧完成/缺帧消息不能启动新圈。开新工程后无旧 Loop；换工程失败按原任务规则处理 |
| 设备失效、端点或实际格式变化 | 既有停止、清理、提示、重新选择和缓存失效策略；不自动回到旧圈或自选其他设备 |

**手动切换需要同时保留三项依据：**

1. **原始 Play 锚点与非循环终点。** 从一开始就开着 Loop 也要保留。终点先取原任务显式值，否则取 End Marker，再否则取同修订、相同 Track 范围的正式自然终点。用[编译会话](../../src/midora-core/Midora.Playback/ProjectCompilationSession.cs)的当前正式结果或等价计算；不能把显式循环终点、光标加已舍入帧数、最后一个源音符或当前可听轨道估成原终点。[19 A](20-Batch-VI-Follow-up.md#q-aud19) 在关闭或来源失效时恢复原终点 E。用下述判断位置 X 比较：X ≥ E 正常停止，X < E 从 X 冷启至 E；剩余正 Tick 却为 0 帧按 06 A。换 Tab 不是关闭来源。
2. **实际交接位置。** 以此次不可撤回的输出边界确定冻结位置；准备填零不算音乐，不能让旧圈完成消息、普通 Buffering 的恢复或 UI 轮询把它推进。停止光标按偏好取原始 Play 锚点或实际停止位置，不能取未交付的目标。等待时仍可 Stop，任务锁不中断，不进入允许再次 Play 的空闲状态。16 A 的单次内部重开不能借用对外的任务结束通知。
3. **最新有效意图。** [17 A](20-Batch-VI-Follow-up.md#q-aud17) 只合并未交付的可替换请求，保留来源与局部锚；按输入顺序重验，不吞已接受的 M/S 与 Stop。显式 Seek 基于当时有效的目标范围预检，不能因未显式填写 endTick 就略过默认终点。[20 A](20-Batch-VI-Follow-up.md#q-aud20)：后改范围或关闭循环时，仍有效的跳转若尚未交付第一帧，X 取其目标；否则 X 取实际交接位置。交接和新输入谁先发生按设备交付边界判定，不按准备完成、UI 通知或线程返回的先后。只对最终可播区间准备新计划；正常停止不提交反向区间。见 [H4](19-Batch-VI-Verification.md#handoff-order)。

**恢复尤其要测圈尾。** 在第一个未交付有效帧 U 锁存，同一发布快照取得圈序、位置和缺帧序号。若恰好跨界，归一为下圈 0；在圈尾之前仍按本圈判定。手动切换尚未发布的候选不是恢复内容，切换后旧回复必须失效。主端按 SRS §13.19.5 算本圈自然小节区间，裁至本圈终点及 16 个四分音符，Worker 不另算拍号。保留未消费 ring、未送完 replay 与后续材料的准确顺序，重复或迟到回复不能解锁新缺帧。

恢复区间必须完整可读，还要满足 ADR-AUDIO-022 启动水位/缺帧请求量的预填充，最多 ring 容量。**自然回绕不是播放任务结束。** 若本圈剩余不足启动水位，接上下一圈已验证的有效帧，不能拿几帧短尾反复试播。无法保证同代完整覆盖就继续受控等待，存储不可用按现有恢复错误停止；Stop 和监听可抢占。恢复位置与事件页首不要共用反算。沿用现有“映射帧不超过 U 的最后一个 Tick”定位小节，若 U 尚在有效区间内且映射单调，该 Tick 之后的任何更晚 Tick 必然映射到 U 之后。以此证明[自然小节恢复](../../src/midora-core/Midora.Playback/BufferingRecoveryPlanner.cs)的有效终点严格前进；若输入破坏前提，明确判错或按终点处理，不能忙等、改成事件下界或强补一帧。

<a id="contracts"></a>

## 12. 正式依据与回退界限

下表是实施前核对表，不是对规范的修改。[12 A](18-Batch-VI-Decisions.md#q-aud12) 已授权在对应阶段明确开工时，先同步必要 SRS、索引、不变量和 ADR；适用于已决定项，不自动批准新增选项或运行实机。任何未覆盖的听感、格式或交互变更先暂停相关步骤，另行确认。

| 涉及阶段 | 现行依据 | 需要先写明或对齐 |
|---|---|---|
| a、b1 | [§13.3～9、13.14、13.19](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、[§19.10](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md)、INV-021/042～044/086 | 自然结束判据、后台接收所有权/取消与额度。改变内部并发或 journal 格式先补 ADR-AUDIO-009/010/014 对应记录 |
| b2 | [§4.1.4](../Midora-SRS-Initial-Release-v0.1/04-Time-Conductor-and-Global-Musical-Events.md)、§12、§13.6～9、13.19.10/13、13.21～24、13.31、[§15.4～5](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md)、§23.7/10、INV-009/021/042/051/066～068/070/071 | 主播放正 Tick 零帧、局部无 PCM 的状态归属、同帧不漏、缓存身份及验证；13 A 定长预览非阻塞提示、14 A 整份 WAV 准备阶段拒绝；同步核对 §15.9.4、§19 文件工作流，静音不等于零帧 |
| c | [§20.15](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) | 展示承载与位置退路；不更改既有延迟、提示内容及焦点约定 |
| d0 | §6.4、§9.7.7、§12.2.4、§13.2～11、13.14～19、13.21～24、13.31、§18.2、§19.10、§20、INV-018/021/039/067/068/070/079/082/089/119/124/126/133 | 实际设备、起始供给、主播放/试听的首帧、按键与清理。变更前核对 ADR-AUDIO-010/011/021～024、ADR-UI-032 和[纯音高旧条文冲突](24-Batch-VI-d0-Startup.md#pitch-risk)，沿用已批准分工；修订 9～11 均已确认。核对 §13.22.3、13.22.7 实际时长与生效边界及 §13.22.6 力度输入差异；不借预备改 UI 或扩展常驻资源 |
| d～f | §13.10、13.19、[§24.9](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、INV-011/060/065/067/068/070/071/132 | 工作区与读取预算、监听真实切换位置、原子拒绝和安全退路；不改 canonical 合同。改变设备重置/发布先更新相关 ADR |
| g～i | [§4.1.4](../Midora-SRS-Initial-Release-v0.1/04-Time-Conductor-and-Global-Musical-Events.md)、§13.3～10、13.15～19、13.30、§17 状态栏与 §19.10、INV-018/021/043/067/068/070 | 首段与圈坐标、手动交接与待播跳转顺序、非循环终点、连续能力拒绝及来源保留、恢复边界、播放内存与配额、临时事件流复用、命令和状态版本。涉及正式合同才同步改正文、[定位表与不变量](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) |

**已发现的历史差异：** §13.30 原写控制 ABI v4、单副本 seqlock 和最多 1,024 次重试。[实际控制实现](../../src/midora-audio/Midora.Audio/SharedAudioWorkerControl.cs) 与 [ADR-AUDIO-021/022](../audio/Midora-Audio-Backend-Architecture-Decisions.md) 已到 v9：读者持有已发布快照槽，恢复命令带缺帧序号。VI-b1 已按 12 A 同步 §13.30 和 INV-134，未变更 ABI。后续按当前可工作行为保留，不能按旧描述回退。§13.19.13 事件文件的独立 seqlock 仍然有效。控制环的 **1,024 条命令容量** 和旧状态读取重试数也不是一回事。

**回退单位：** a1 的读写成对撤回、a3 单独撤回，c 回到现有提示；d0 各项独立撤回且保留起播测量与正确性断言；d 的三个步骤与 e 可分别撤回；f2 可退回已验证的 Worker 重置流程；g～i 任何一项不通过，对应路径不启用，主端与 Worker 必须一同回退到同版本。这里指开发版本成对撤回，不是允许运行时在连续循环不可用时偷偷切换到旧实现。b2 的正确性断言不能随性能优化撤回。均不得靠放宽阈值、取消既有验证、增大默认缓冲或引入新的项目持久化字段通过验收。
