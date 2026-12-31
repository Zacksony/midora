# Midora 初版音频后端架构决策记录

状态：实现中（2026-08-05）  
适用范围：BASSMIDI 合成、正式音频链、WAVE 文件输出、BASSWASAPI 实时输出及内部音频子进程
上位规范：`Midora-SRS-Initial-Release-v0.1`。本文不是需求规范；若与 SRS 冲突，以 SRS 为准。

## 1. Requirement trace

### 1.1 输入

- 正式音乐语义只能来自 Canonical Compiled Result。
- 音频后端接收 Preparing 阶段冻结的、由成功 canonical Execution Projection 确定性派生的抽象 Unit/Root 绝对 sample-frame MIDI 事件与 Channel Mode descriptor；同一 Unit 内同 frame 的事件保持 canonical 稳定顺序。物理 Port/Channel 仍保留在 canonical 中，但不单独构成 PCM 身份。
- 输入同时包含精确总 frame 数、目标采样率、任务开始时冻结的程序级有序 SF2/SFZ 配置与目标 Bank/Program 映射、Playback Master Volume 和版本化 Limiter 参数。
- tick / absolute-seconds 到整数 sample frame 的转换不属于 BASSMIDI、WASAPI 或 WAVE 输出端职责。

### 1.2 正式输出

- 每个抽象 Unit 以独立、stereo、float32、decode-only、`BASS_MIDI_NOFX` 的 1-channel BASSMIDI stream 语义渲染；实际 native stream 由有界可复用 pool 提供。
- Unit raw PCM 按稳定顺序求和，再依次应用 Playback Master Volume 和唯一的全局 Limiter。
- 同一正式链输出到 BASSWASAPI 或普通 RIFF/WAVE（stereo、interleaved IEEE float32 little-endian）。

### 1.3 边界

- Canonical 最多 16 个实际 Port、每 Port 16 Channels。Logical/Event Instrument Unit 的 Channel 10 为 melodic；Pure MIDI Root 使用显式 Melodic/Percussion mode。音频投影把任一 canonical Unit 归一化为 1-channel stream 的 channel 0，并显式建立 descriptor mode。
- 所有缓冲和接口以 frame 为单位；格式中显式携带 sample rate、channel count 和 sample format。
- 实时采样率使用设备初始化后报告的实际采样率；文件采样率为 8,000–192,000 Hz 的任意整数。
- 渲染严格生成请求范围的精确 frame 数；范围结束无 effect tail。

### 1.4 失败条件与诊断

- Preparing 拒绝无效/缺失 SoundFont、非法 Port/Channel/mode、负 frame、越界或乱序事件、Event Instrument 路径非法 CC91/CC93、非法采样率、非法总长度和不可由 RIFF 表示的目标。合法 Pure MIDI CC91/CC93 不失败，正式 NOFX synth 路径忽略其效果。
- Rendering 将 BASS/BASSMIDI/BASSWASAPI 原生失败、短读、非有限样本、设备丢失、IPC 故障和文件写入失败记录为结构化故障码；活动音频线程只写入预分配状态，不构造异常、字符串或集合。
- Finalizing 在非音频线程把故障码转换为用户诊断，包含阶段、原生函数、原生错误码，以及可用时的 Port、frame 和目标路径。
- Whole Mix 只有一个目标，失败则任务失败（SRS §15.13，2026-12-31 Q-GP05）。失败输出的临时文件不得发布为最终结果。

### 1.5 所有权

- `.midora` 只持久化源数据，不保存本文所述 sample-domain 计划、BASS handle、音频 buffer、session cache、IPC 状态或输出结果。cache root 与 reusable quota 只属于 Application Preferences。
- 主应用拥有 Project、Compiler、Canonical Compiled Result、UI、文件事务授权和任务协调；音频子进程拥有 SoundFont、BASS/BASSMIDI、Limiter、Render-Ahead、BASSWASAPI、设备 callback 和文件专用 OutputDevice。
- Preparing 创建并拥有渲染计划、SoundFont、stream、固定工作缓冲和输出事务；Playing / Buffering / Rendering 只消费；Stop / Finalizing 负责按反向顺序释放。
- 内部音频子进程只能接收已编译的帧事件和运行参数，不能打开或解释 Project，不能显示 UI。

### 1.6 明确非目标

- 后端不解释 Project、Event Instrument、Mapping、Lifecycle、Segment、tempo 或资源分配规则。
- 初版不提供 Reverb/Chorus 音频效果、effect tail、语义级 Voice Stealing 策略、传统 MIDI OUT、MIDI 2.0、每 Project/Port/Track/Instrument 独立 SoundFont、DLS、录音或用户可见的进程拓扑切换。程序级有序多 SF2/SFZ 列表属于正式输入。Pure MIDI CC91/CC93 只保留 MIDI 文件语义；opaque imported SysEx/Meta 不送入 synth。已确认的 BASSMIDI sample voice 上限不属于语义级 Voice Stealing。

## 2. ADR-AUDIO-001：绝对 sample-frame 消费协议

决定：音频后端公共输入采用绝对 `Int64` sample-frame 位置和紧凑 MIDI 1.0 消息。Preparing 必须一次完成合法性校验，并冻结每个实际 Port 的连续事件数组。活动音频线程只维护数组索引。

渲染器在当前 frame 立即提交该 frame 的全部事件，然后仅通过 `BASS_ChannelGetData` 推进到下一事件边界；不使用 BASSMIDI 的定时预约、不用 `Thread.Sleep`、UI 定时器或调用时钟承担正式时序。一个调用块跨越事件时必须在边界处分块，因而结果不依赖输出 block 大小。

依据：该协议直接匹配未来 Canonical Compiled Result 的稳定 Port/event 序列，避免消费者复制或重新解释音乐模型，同时把 BASS 保持为渲染实现细节。

已决定：tick→sample frame 使用完整 Tempo Map 在 `[originTick, targetTick)` 上的 decimal 分段积分；总时长乘采样率后只执行一次 `AwayFromZero`。不得逐 Tempo 段取整，也不得先取整绝对 sample 位置再相减。算法位于 Compiler 的 sample-domain adapter，不由音频后端重新实现。

## 3. ADR-AUDIO-002：Limiter v2（取代 v1）

决定：版本号为 2 的 stereo-linked look-ahead Limiter 破坏性取代旧 v1：

- ceiling：线性 `0.8912509f`（-1 dBFS）；
- detector：每个原 sample 及 `1/4`、`1/2`、`3/4` 相位的固定 16-tap、a=8 归一化 Lanczos-windowed sinc 重建值，左右声道取共同绝对峰值；
- look-ahead / attack：5 ms，按实际采样率向上取整为 frame；窗口内每个未来峰值的 required gain 都按其距离独立形成线性约束，当前 gain 取全部约束的最小值并仍受自身 required gain 约束；禁止用“原始振幅最大的一个未来 frame”代替最严格约束，因为较近的中等峰值可能要求更早开始 attack；
- hold：10 ms；每次进一步降低 gain 时重新开始；
- release：100 ms 单极指数恢复，系数由实际采样率计算，恢复不得越过当前允许 gain；
- makeup gain：无；Limiter 后不追加硬削波或自动归一化；
- 状态跨工作 block 连续，Reset 时清除 detector history、前瞻、hold 并回到 unity gain；
- 算法、参数和版本进入渲染任务兼容性及 playback-span cache key，但不进入 `.midora` 源数据；UI 只展示 `Limiter`，不展示版本号。

实时 producer 在发布 frame 0 前先合成完整分析窗口；该前瞻属于 producer 内部 raw frontier，不插入前导静音、不改变设备消费 frame。离线渲染在末尾用零值补足 detector 上下文但不输出补足值，因此输出范围和文件 frame 数保持不变。Held Preview 只可替换 raw frontier 之后的未来；monitoring cold start 丢弃旧预取并重置 Limiter。

理由：实机对比确认把 Master Volume 降至 -16 dB 后爆音明显改善或消失，而把每 Channel sample voice 上限提高到 4096 无改善，问题位于总线峰值/旧零前瞻增益高速调制，不是 voice stealing。5 ms 前瞻、hold 与较慢 release 降低密集事件造成的增益抖动；4× inter-sample detector 与 -1 dBFS ceiling 为重建峰值提供保护余量。实现审计进一步发现，若只追踪窗口内原始振幅最大的峰值，较近但较小的峰值会被忽略，直到到达时才骤降 gain，形成宽带瞬态；v2 的正式含义因此明确为逐未来 frame 求严格最小 attack 约束。修正后的最终 playback-span 输出必须使用新的缓存代际，禁止命中旧错误实现生成的结果；pre-Master/pre-Limiter Unit/Segment raw PCM 不受影响。

旧 v1 历史定义为 stereo-linked、zero-look-ahead、sample-peak、ceiling 1.0、50 ms release。它只用于解释旧测试和缓存失效原因，不再是正式输出算法；不得提供运行时回退或 UI 版本选择。

## 4. ADR-AUDIO-003：BASSMIDI Unit stream 与 pool 策略

决定：

- BASS 以 no-sound device 初始化，只承担 decode stream 所需的全局环境。
- 只有全局 canonical 成功后才派生抽象 Unit 音频投影；每个 Unit 以 1-channel stream 语义渲染，flags 固定包含 `BASS_SAMPLE_FLOAT | BASS_STREAM_DECODE | BASS_MIDI_NOFX | BASS_MIDI_NOTEOFF1`。
- Native stream 由有界 pool 按需创建和复用；不得为 Project 中每个 Unit 永久持有 stream。复用前必须完成精确 NoteOff、CC120、Reset、状态重建和当前 SF2/采样率/voice policy 复核。
- stream 采样率直接等于本次实时设备实际采样率或文件目标采样率。
- Unit stream 的 channel 0 由统一例程先清除旧 state/mode，再按 canonical descriptor 显式建立为 Melodic 或 Percussion，并应用 Reset 后的规范初始值和正式 SoundFont；物理 Channel 10 的 BASSMIDI 默认鼓语义不得替代 descriptor。
- SoundFont handle 在 pool stream 间共享，并晚于所有 stream 释放。
- 同一 frame 的 MIDI 消息紧凑打包后立即批量提交；提交和 `ChannelGetData` 都检查返回值并立即捕获当前线程 BASS error code。
- 活动阶段不执行 sample loading、路径转换或托管内存分配。
- `BASS_MIDI_NOTEOFF1` 固定启用；同一 canonical Unit、pitch 的重叠 Note 实例由 velocity `0` 或普通 NoteOff 按最早开始者优先逐个释放。物理 Port/Channel 到 Unit 的投影不得合并原本不同的 Unit。
- 插值固定为 `BASS_ATTRIB_MIDI_SRC = 1`（8-point sinc），不使用含义不够精确的旧式 `BASS_MIDI_SINCINTER` 开关。
- CPU 属性固定为 `0`。官方含义是 automatic；在 Midora 主动拉取的 decode Stream 拓扑中不由 BASS update thread 处理，因此不启用 CPU shedding。拓扑改变时必须重验。
- Preparing 从冻结计划提取实际 Note On 使用的 Bank MSB / Program，并对共享 SF2 调用 `BASS_MIDI_FontLoad`；缺失组合保持 BASS fallback，并预加载 fallback。不得对实时事件 Stream 调用 `BASS_MIDI_StreamLoadSamples`。
- 实时与离线分别配置 `Maximum Sample Voices per Unit Stream`，范围 `1..16,777,216`，默认均为 `500`；同一任务所有 Unit 使用同一冻结值。达到上限时允许 BASSMIDI 固定 voice-limit 行为；完美音频一致性测试必须未触顶。修改设置失效相应全部 PCM/cache generations 和 native stream，不失效 tick-domain canonical。

固定原生修订由 ADR-AUDIO-006 定义；本节不得改回“同 API 主版本即可”的宽松策略。

## 5. ADR-AUDIO-004：WASAPI shared event-driven 与无锁缓冲

决定：shared、event-driven、stereo interleaved float32；请求采样率为 0，让设备选择 mix format，period 请求为 `0`；Device Buffer Request 使用用户的毫秒值。初始化后以 `BASS_WASAPI_GetInfo` 的实际 sample rate、buffer 和 format 为准，并据此重建所有 sample-domain 计划和 stream。不得静默回退到 exclusive、polling/push、整数 sample format、mono/多声道或另一采样率。

WASAPI callback 只从预分配的单生产者/单消费者连续 frame ring 复制。它不调用 BASSMIDI、不编译、不分配、不加锁、不等待、不做 I/O；异常由 native callback 边界完全截断。可消费 frame 不足时，本次 callback 整块输出静音且不推进音乐位置，进入 Buffering；重新达到启动阈值后继续。

underrun 发生时在失败音乐位置 `F` 锁存；callback 持续静音且光标、音乐位置和 ring read position 均不推进。恢复区间由自然小节计算：`F` 在小节起点时取当前完整小节，位于小节中途时取当前剩余部分加下一个完整小节，随后以播放终点和从 `F` 起 16 个四分音符裁剪。只有整个连续恢复区间完成并原子可读后才恢复播放，不能“填约 200 ms、播约 200 ms”。

`AudioPullResult.FrameCount` 表示实际消费并推进的音乐 frame，不是本次物理 callback 请求或输出的 frame 数。underrun/Buffering 固定返回 `FrameCount=0`，ring read position、WASAPI `ConsumedFrameCount` 与播放 tick 全部保持；物理设备请求的整个 buffer 仍填充静音并返回完整 byte length。任何 Buffering source 返回非零消费数都属于协议一致性故障，callback 清零整块并标记 fault。producer 完成后的合法短尾仍按实际消费数推进，其余部分静音。

`AudioPullStatus` 是闭合协议，只接受 Continue、Buffering、EndOfStream、Fault；未知值、负数、超请求帧数、正请求下的 Continue(0) 与 Buffering(nonzero) 都是协议故障。Render-Ahead producer 对合法 Buffering(0) 使用与 ring 背压相同的短等待后重试，不写 ring、不推进 frame；Fault 或非法结果立即原子标记 producer fault。WASAPI callback 对非法结果始终清零整个物理 buffer 并标记 callback fault，异常不得越过 native 边界。

正式实时合成与 Render-Ahead producer 最大工作 block 固定为 256 frames；事件边界和任务末尾允许短块。Render-Ahead ring 容量按 `ceil(actualSampleRate × RenderAheadMilliseconds / 1000)` 计算，不按固定 block 数配置。

## 6. ADR-AUDIO-005：完整独立音频子进程与 Native AOT

决定：主进程负责 Project、Compiler、Canonical Result、UI 与任务协调；单个无 UI 音频子进程独占 BASS、BASSMIDI、Limiter、子进程内 Render-Ahead PCM ring、BASSWASAPI、设备 callback 和文件专用 OutputDevice。实时 PCM 不跨进程传输，因而不再存在 IPC Audio Buffer 用户设置。

Preparing 通过固定版本的二进制计划格式传递冻结的 sample-domain 事件；运行时命令与状态使用固定版本、固定布局、有界的共享内存 ABI。协议不得使用 JSON、文本消息或逐消息对象反序列化。命令生产/消费和状态读写在 Playing、Buffering、Preview Playing 与 Rendering 热路径不得产生托管堆分配；队列满、版本不匹配、损坏字段或非法命令均为任务 Error，不允许丢弃后继续。

子进程不得自行读取 Project 或重建音乐语义。序列号、格式、frame 位置或校验不一致均为任务 Error；子进程退出或无响应不得回退为进程内或混合拓扑。

正式实时客户端与正式文件客户端都只接受现存的 `.exe` Worker 路径并按绝对路径启动；托管 `.dll` 仅能通过程序集内部的测试入口显式放行，任意其他扩展名始终拒绝。实时 Worker 退出必须同时满足 exit code 0 与共享状态 Stopped/Completed；非零退出、Faulted，或 exit code 0 但仍停留在 Preparing/Playing/Buffering 等非终态，均为任务错误。显式 Stop 也必须在等待进程后校验这两个信号，不能因进程已经退出而跳过失败报告。

冻结计划文件当前为 MDAP v8。它在写入任何 payload 前计算 source、disabled source、Port、内嵌 event、Unit fragment、Segment/cache binding、Root source binding、preset summary、rolling event-stream descriptor 与 SHA-256 的完整有界大小；读取时先用剩余 payload 长度验证计数，再分配对应数组。source ID 使用正 `Int64` little-endian，其他版本一律拒绝，不迁移单次任务临时文件。Port/fragment/Segment/Root-binding record 的 reserved 字段必须为零；即使攻击者重新计算出正确 SHA-256，非零保留位、不可能计数、截断、溢出、非法 Port/MIDI/来源、非法缓存 payload 范围、非法 rolling descriptor 与 trailing payload 仍统一作为 `InvalidDataException` 拒绝，不能进入 Worker 渲染阶段。极端 Project 的完整事件集不内嵌进 MDAP；v8 只携带其有界描述符并交给滚动事件流。

共享内存 ABI v4 的 command ring 读写位置必须满足 `0 <= read <= write` 且 `write - read <= 1024`，任何损坏都必须在取模和指针运算前失败。Stop/Monitoring/Held Preview/Buffering Recovery 及其子类型是闭合集；source/Port/message/boolean、路径与 mode 相符的 CC91/CC93 合法性、held plan generation、recovery end frame 和每条 command 的 reserved 字段在写入前整批校验、读取后再次校验，批次失败不得发布前缀。Event Instrument/SubVoice 命令仍拒绝 CC91/CC93；Pure MIDI 执行命令必须允许并按 `NOFX` 音频语义忽略其效果。状态枚举与全部非负计数同样在读取边界校验；映射长度、固定 header 和 reserved header 不匹配时 Open 整体失败。Dispose 后的所有状态/发布/命令入口只抛 `ObjectDisposedException`，不得解引用已释放映射。Worker 可以按原顺序合并连续 Monitoring records，并在一个稳定 producer frontier 只执行一次 cold start；Stop 终止整个会话，因此允许抢占并丢弃排在它之前、尚未形成可观察输出的 Monitoring/Buffering Recovery records。该调度不改变 ABI v4 的字节布局。

Monitoring cold start 建立干净 BASSMIDI Unit Stream 时，必须在回退事件游标前依次发送 `MIDI_EVENT_NOTESOFF`、`MIDI_EVENT_SOUNDOFF`、`MIDI_EVENT_RESET`，再按 canonical descriptor 发送 Melodic `MIDI_EVENT_DEFDRUMS(0)` 或正式 Percussion mode 初始化，并检查每次原生调用。原因是 `MIDI_EVENT_RESET` 只实现 CC121 Reset Controllers，不会释放 Rolling Preparation 已提前提交的未来按键，也不能替代 Root mode。该修复保持 ABI v4 布局及字段含义与 canonical、MDAP、缓存及持久化格式不变；新增 mode 字段/版本由 ADR-AUDIO-012 和 Pure MIDI 实施变更单独冻结。

> 历史策略（GP6 后由 [ADR-AUDIO-030](#gp6-monitor) 取代）。主进程生成 Mute/Solo cleanup 与非 Note restore 命令时，以设备已消费 sample frame 映射当前 tick，不以可提前数秒的底层 Render-Ahead frame 解释当前音乐状态；Worker 收到命令后仍在自己的稳定 producer frontier 原子丢弃旧 prepared suffix 并冷启动。两者之间至多保守滞后一个有界 Render-Ahead 区间，不能超前读取尚未播放 Segment 的状态或补发范围前 NoteOn。

ABI v2 引入并由当前 ABI v4 保持：固定 header offset 68 是对齐 `Int32 statusSequence`，以单 Writer seqlock 发布整组状态。Writer 必须用 compare-exchange 将偶数序列变为奇数，发布全部字段后以 release 写入下一偶数；并发 Writer 或遗留奇数序列立即作为协议错误。Reader 只接受前后相同的偶数序列，最多无分配重试 1024 次，耗尽则报告 IPC 一致性错误；序列允许 two's-complement wrap。ABI v3 在 offset 88 增加 held preview plan generation；v4 保持 header 布局，在现有 16-byte command record 的 offset 4 通用 64-bit payload 上增加 `BufferingRecoveryPrepare(endFrame)`。Create/Open 只接受 v4，不提供 v1～v3 回退。状态发布与读取热路径、序列 wrap、并发压力和中断 Writer 均由自动门验证。

held Preview 在 ABI v3 引入、当前 ABI v4 保持 `HeldPreviewPause`、`HeldPreviewApplyPlan(generation)`、`HeldPreviewResume` 三条有界命令。Pause 只冻结 Render-Ahead producer，WASAPI 仍消费 ring 内 PCM；主进程把 checksum MDAP v8 计划写入会话私有目录后发布新 generation，Worker 只在 producer frontier 替换未渲染后缀并以状态 generation 确认，随后恢复 producer。计划文件和 generation 都是单次会话运行时状态；实时 PCM 仍不跨进程。

ABI v4 的 `BufferingRecoveryPrepare(endFrame)` 只在 ring 已锁存 Buffering 且已配置 transient recovery spool 时合法。主进程用统一自然小节映射计算 sample-domain `endFrame`；Worker 暂停 producer，在 spool 中完整生成并校验 `[F,endFrame)`，重置 ring 到 `F` 后连续回放该区间，再恢复正常 producer。命令 payload 不携带 tick、拍号或 Project 数据，Worker 不重新解释 Conductor。

实时 Worker 启动事务先验证并冻结现存 SF2、Worker 和原生目录的绝对路径，再依次取得私有计划目录、MDAP、共享控制区和子进程；任何一步失败都反向释放已经取得的资源并删除私有计划目录。子进程启动后立即并发排空 stdout/stderr，不能等到 `WaitForExit` 之后才读取而形成重定向管道背压死锁；Preparing 的 Faulted、探测完成和显式 Stop 均须在同一个有界期限内等待退出，逾期强制结束。Worker 内等待 producer frontier、Buffering recovery 完整区间或 recovery replay 预填充的循环必须协作检查 Stop，使正常 Stop 不依赖 renderer/cache source 先脱离 Buffering。监控线程自身的异常必须被截获并提升为任务故障，不能越过线程边界成为未处理异常或让父进程无限等待。

Worker 是独立的协议校验边界，不能只信任当前父进程会生成合法命令行。`probe/play/file-probe/file-render` 的文件与目录输入必须是现存的 fully-qualified 路径，文件渲染目标必须是 fully-qualified、父目录现存且尚未占用的新路径；协议布尔只接受精确 `0`/`1`。正式实时与文件模式只接受最大 256-frame 工作块、规定 buffer 值域和 Limiter v2 固定 ceiling/release；文件模式还强制 Limiter enabled 与 8,000～192,000 Hz。MDAP 解析与全部纯托管策略校验必须先于加载原生库，非法输入统一在 Preparing 失败并发布 Faulted。

主进程释放正式实时会话时，读取最终共享状态、采集 stderr/exit code 与释放进程/映射/计划目录是相互独立的清理步骤。状态读取因 ABI 损坏失败时仍必须执行会话释放；读取失败、原 Stop 失败与释放失败按发生顺序聚合报告，不能由后一个异常覆盖前一个，也不能因诊断采集失败泄漏资源。一次 `IsFaulted`/FaultDescription 判断只使用一个已读取的状态值，不在同一判断内重复轮询并混合多个时刻。

音频 Worker 固定以 `win-x64` Native AOT、自包含发布，正式运行不依赖 JIT；不生成或接受 x86、Arm64、AnyCPU Worker 作为初版正式产物。主应用、Worker 与 BASS/BASSMIDI/BASSWASAPI 必须全部为 x64。Native AOT 只消除 JIT 路径，不保证线程调度、原生库或设备行为确定，因此零分配、deadline、underrun、IPC 延迟和故障恢复门仍须独立验收。

状态：已接受并作为初版唯一正式拓扑。旧的进程内链和“子进程合成、主进程 WASAPI”链仅保留为开发期对照测试，不得成为产品回退路径。

## 7. ADR-AUDIO-006：BASS win-x64 固定原生基线

决定：初版固定 `bass.dll 2.4.18.3 / 0x02041203`、`bassmidi.dll 2.4.16.0 / 0x02041000`、`basswasapi.dll 2.4.4.1 / 0x02040401`，逐文件 SHA-256 以仓库 `src/midora-audio/bass-native-baseline.win-x64.json` 为唯一正式清单。

仓库不提交 DLL。正式发布由操作员提供官方二进制目录；发布目标先独立读取仓库 manifest 校验三个文件，再把 DLL 与 manifest 复制进 Worker 输出。运行时对三个 `GetVersion` 完整 32-bit 值做精确匹配。安装目录自带 manifest、机器 PATH、开发机缓存和供应商 current/latest URL 都不能替代仓库正式 manifest。

`Get-BassNative.ps1 -AcceptUnpinnedDevelopmentCandidate` 只产生标记为 `releaseBaseline=false` 的本地候选。候选即使 API 主版本兼容，也不能进入正式发布；只有其字节恰好匹配仓库正式 hash 时才可由正式校验路径接受。升级必须显式更新 ADR/SRS/manifest、完整版本常量和回归证据，不自动追随供应商更新。

本决定不授权重新分发 BASS。Midora 初版虽按 24A 定位为免费、开源、非商业软件，正式分发仍须核验发布主体、收入方式、平台、分发方式和届时有效的 BASS 条款，并随产物提供第三方 notices；条件不明或商业化时先联系权利人确认或取得适用许可。

## 8. ADR-AUDIO-007：离线文件 Worker 与双层原子发布边界

决定：正式音频文件渲染仍使用 ADR-AUDIO-005 的唯一 `win-x64` Native AOT Worker，不依赖 WASAPI 或物理设备。主进程只向 Worker 传递固定二进制 `MidiRenderPlan`、冻结 SF2、sample voice 上限、Master Volume、Limiter v2 和一个已授权的任务临时 WAV 路径；不传 Project，不跨进程传 PCM。正式客户端只接受 `.exe`，托管 `.dll` 启动入口只供测试。

公共 `file-probe` 在任务级 Preparing 验证原生基线、SF2 可加载性和固定输出链；每个 `file-render` 进程创建本文件实际 Port 的干净 BASSMIDI stream，按计划预加载实际 preset/fallback，以固定 256-frame 最大工作块执行“多 Port 求和 → Master Volume → Limiter v2”，直接流式写普通 RIFF/WAVE。Worker 内部先写其私有临时文件并最终化为主进程授权的任务临时路径；主进程随后独立校验 WAVE，再负责最终目标的移动/替换事务。Worker 不能直接获得最终覆盖权限。

共享内存状态协议只携带 Preparing/Rendering/Cancelling/Finalizing/Completed/Faulted、frame 进度、故障码和热路径分配计数；取消使用有界控制命令，不靠终止进程模拟正常 Stop。Preparing 超时可强制结束尚未建立正式输出的 Worker。正常取消等待资源安全释放，并扫描/清理 Worker 内层临时文件；任何无法删除的残留路径返回主任务诊断。

Worker 启动时先按绝对路径加载三项原生库，并为各 interop assembly 安装返回这些精确句柄的 DllImport resolver；不得让 AOT 发布目录与外部目录的同名 DLL 形成两个 BASS 全局实例。该选择已用真实 BASS/BASSMIDI 验证开发期托管 Worker 与正式 `win-x64` Native AOT `.exe`：两者均通过独立进程文件协议、非静音 WAVE、精确 frame/文件长度和 Rendering 零托管分配；AOT publish 同时通过固定 manifest/DLL 校验。剩余发布门是故障/取消压力、最终分发核验与人工试听。

## 9. ADR-AUDIO-008：WASAPI 设备枚举与 UTF-8 全局模式

决定：Windows 上任何 `BASS_WASAPI_GetDeviceInfo` 或 `BASS_Init` 之前，进程必须把 `BASS_CONFIG_UNICODE` 显式设为 enabled 并回读确认；独立 WASAPI probe 和 process-wide BASSMIDI runtime 都执行同一门。正式代码随后只按 UTF-8 解码 `BASS_WASAPI_DEVICEINFO.name/id`，不能用默认 ANSI 数据交给 UTF-8 解码器。配置读取的 `uint.MaxValue`、设置失败或回读仍为 disabled 均立即读取当前线程 BASS error 并在 Preparing 失败。

设备枚举只接受 `BASS_ERROR_DEVICE` 作为越过最后索引的正常终止；`BASS_ERROR_WASAPI` 或其他返回码表示枚举未完成，必须整体失败，不能返回部分设备列表。候选必须同时为 enabled、非 input、非 loopback、非 unplugged、非 disabled；没有 enabled/disabled/unplugged 任一状态的 not-present 端点因缺少 enabled 自动排除。设备 ID 必须非空且本次枚举内 Ordinal 唯一，mix sample rate 必须可表示为正 `Int32`。从列表到 Init 之间再次按 ID 查找时重新检查 eligibility；设备已移除/禁用必须失败并触发上层重新枚举，不能继续初始化旧条目。

`BASS_WASAPI_NOTIFY_DISABLED` 与 `BASS_WASAPI_NOTIFY_FAIL` 只有在通知 device index 等于本任务已冻结的输出设备时才标记 DeviceLost；其他端点变化只更新运行时观察标志。用户偏好为“系统默认”（未保存显式设备 ID）时，`BASS_WASAPI_NOTIFY_DEFOUTPUT` 表示当前选择已映射到另一物理端点，也必须使任务失败；显式选择固定设备时，仅默认端点变化不影响当前任务。正式 Worker 与进程内对照 backend 都必须把本设备 DeviceLost/默认映射变化与 callback/ring/renderer fault 一并提升为不可恢复实时任务错误，由播放控制器执行 Stop 类清理、失效 sample-domain 缓存并保留位置；不能等待一个已停止回调再次推进状态。

Requirement trace：输入为固定版本 BASS/BASSWASAPI、进程全局字符集配置和当前 endpoint 列表；正式输出为完整、UTF-8、只含当前可用输出端点的运行时快照，或带原生错误码的 Preparing 失败。边界是正常越界终止码与 WASAPI 不可用严格区分、设备选择按原始稳定 ID 做 Ordinal 匹配、实际采样率仍由 Init/GetInfo 冻结。配置、设备绝对 ID/名称、索引、默认标志和错误码只属于当前机器运行时，不写入 Project；Application Preference 仅持久化用户选择的设备 ID。明确非目标是列出输入/loopback/disabled/not-present 端点、ANSI fallback、返回部分列表、自动改选设备或把枚举 mix format 当作最终初始化结果。

## 10. ADR-AUDIO-009：五层 session 音频缓存与恢复存储

决定采用分层结构：canonical range cache、编译器内部 Logical Segment/Unit fragment 与 Pure MidiSegment/Root checkpoint cache、pre-Master/pre-Limiter Unit/Root PCM tile cache、post-sum/Master/Limiter playback span cache、精确 Render-Ahead ring。缓存只能位于 canonical 之后或编译器内部，不得成为新的正式语义来源。

相同 semantic revision、CompileContext、范围和完整渲染 key 的 exact replay，若 reusable entry 完整有效，则不得再次执行语义编译或 BASSMIDI 合成。Logical Segment/Unit PCM key 必须包含既有 fingerprint；Pure MIDI Root PCM key 必须包含 Root composite/start-state/mode fingerprint，并对其可听 Direct Note / Channel Event 的实际字段、分页源内容 identity 与 copy-on-write delta 做确定内容寻址，严禁用集合 `Generation`、编辑次数或仅 stable ID 代替内容 identity；二者均包含 SF2 hash、Tempo 投影、采样率/格式、固定 native 基线、voice policy 与 renderer version。playback span key 另包含 audible set、Master、Limiter、范围起点和 Limiter 状态。

缓存是 Project-open-session 范围的磁盘后备存储加有界 RAM hot set，不跨会话，不进入 `.midora`。已完成条目在 Project 打开期间不驱逐；Project 关闭时只删除由版本化 manifest 识别的本 session 目录。默认 root 为 `%LOCALAPPDATA%\Midora\AudioCache`，只接受可写本机绝对路径；reusable quota 默认 16 GiB，允许 0 到 `Int64.MaxValue` bytes。程序只能管理 root 下已知的 `session-*` 子目录，不得递归清空 root 或删除未知文件。

Project 音乐编辑只清除受影响的 sample-plan 派生索引，不重建当前 session cache store。Unit PCM 与 playback span 由完整内容 key 自然形成局部失效；旧 key 在本次 Project-open session 内保留到 Project 关闭，未变化 Segment/Unit 的完整条目继续可复用。只有 cache root 或 reusable quota 实际改变时才替换 session store；重复应用相同缓存偏好必须幂等，不能删除已完成条目。

reusable quota=0、配额满或普通写失败只产生 `AudioCacheRetentionDisabled` Warning，并停止新 reusable 写入；已完成条目继续可读，miss 现渲染。Buffering 的 transient recovery spool 不受 reusable quota 限制，使用后立即删除并单独报告当前/峰值占用。spool 不可用且预留 RAM 不足时在失败 tick 受控停止并报告 `AudioRecoveryStorageUnavailable`，不得退化为短块断续播放。

跨进程 recovery spool 使用显式所有权交接：主进程先创建、定长并计入 session transient 占用，启动 Worker 前关闭本进程文件句柄但继续持有逻辑租约；Worker 在整个活动任务内独占该路径的 memory mapping；Stop/失败清理后由主进程租约删除文件并扣减占用。不得让主进程保留打开句柄再要求 Worker 重新映射同一路径。命令协议同时携带等容量的 RAM fallback 上限，但只在 Worker 的磁盘 mapping 失败时于 Preparing 分配 unmanaged RAM；两种存储都失败才记录结构化 storage failure，并在实际 underrun 请求恢复时受控 Stop。

cache writer 位于专用 I/O 路径。WASAPI callback、BASSMIDI render/mix、ring 搬运热路径不做文件 I/O；完整 tile 写完、checksum/generation 验证通过后才原子发布。损坏条目隔离并重建，不能以半写或旧 generation PCM 命中。

初版 I/O hot-set 固定实现为：最终 playback span 使用一个 `16,384 frames` 顺序 SPSC ring；raw Unit 对本任务实际有 hit/miss 的 canonical Unit 分别使用 `16,384 frames` 读/写 ring。最大 256 Unit 时 raw 读/写 hot-set 各最多 32 MiB。每个 Unit 的 hit fragment PCM 在 staging 文件中建立连续虚拟 frame 流；Preparing 先填满首个有界读 hot-set，专用 AboveNormal I/O 线程随后按播放顺序跨 fragment 主动预读，且每轮先服务读取、后服务写入。fragment 的独立 header/文件偏移不能导致每个短 fragment 都进行一次 render-thread↔I/O-thread readiness 握手。

miss fragment 同样映射到每 Unit 连续虚拟写流；写 ring 达到 `4,096 frames`、fragment 结束或任务完成时刷盘。reusable capture 是机会性副作用：实时与离线正式渲染都不得因为 writer 初始化、切换、ring 满或普通写失败停在当前 frame；不能无等待入队时只使当前 capture generation 失效，正式 PCM 继续生成。只有已接受 hit 的读取尚未到达时才允许返回 `Buffering`；读取损坏或失败不得输出未验证 PCM。cache-hit 且未进入 monitoring cold-start fallback 的 fragment 不重复建立未被消费的 BASSMIDI 初始状态；一旦 monitoring 要求绕过 PCM，必须先显式恢复干净 stream 状态再合成。

一个实际 canonical Unit route 对应一个干净 1-channel BASSMIDI Stream；同 route 上时间不重叠的 Unit fragment 在精确 Reset 后顺序复用该 Stream。任务持有的 Stream 数等于 canonical 实际分配过的 route 数，也就是该任务的峰值并发 Unit 数，严格不超过 256；不会按 Project 历史 fragment 总数永久创建 Stream。任务结束统一释放，下一任务重新建立干净池，避免跨任务原生状态泄漏。

详细 requirement trace：[`misc/Midora-Segment-Unit-Audio-Cache-Requirement-Trace.md`](Midora-Segment-Unit-Audio-Cache-Requirement-Trace.md)。

## 10.1 ADR-AUDIO-010：Segment 逻辑缓存、代际 Pack 与滚动预准备

产品所有者于 2026-08-11 决定以 Segment 作为可复用 pre-Master/pre-Limiter PCM 的逻辑失效单元。Segment 内部固定划分为 16,384-frame stereo float32 block；block 只承担流式传输、校验、索引和背压，不建立独立文件，也不把缓存身份重新细化为 Note/Instance/SubVoice。一个 Segment 的任意可听输入改变时产生新的完整 Segment generation；未改变 Segment 的 generation 继续命中。

物理存储使用 session-scoped append-only generational Pack。单代最大 2 GiB，完整记录通过 checksum 和索引事务发布；半写记录、未提交索引和旧 generation 不得命中。live cache 默认上限仍为 16 GiB。dead ratio 至少 35% 且 dead bytes 至少 256 MiB 时具备重整资格，只在 Stopped 或持续 idle 10 s 执行，并至少保留 4 GiB 临时 headroom。重整只复制当前 Project 状态引用的 live generations；过时代际回收属于 generation compaction，不是对当前代际做 LRU。

这一点取代 ADR-AUDIO-009 中“旧 key 一律保留到 Project 关闭”的实现决定。现行 SRS 13.19.11 的不驱逐文句需要产品所有者后续同步：当前代际在 Project-open session 内仍不做 LRU，但不再要求无限保留已被新 Project 状态取代的 generation。`.midora`、Undo/Redo、canonical fingerprint 和跨 session 行为均不改变。

实时准备改为滚动水位：Startup 2 s、Low 0.75 s、Resume 2 s、Target High 6 s。开头存在超大 Segment 时，只要求全部活动 Segment 的连续 PCM 达到启动水位，不等待该 Segment 完整结束；随后渲染、Pack writer 与设备消费并行。writer backlog 使用 `clamp(physicalMemory / 64, 128 MiB, 512 MiB)` 的有界 RAM block pool。磁盘持续落后时通过水位进入受控 Buffering，不再以静默失效 capture、下一次重复渲染作为常规背压策略。硬 I/O 失败仍禁用新 retention、保留可继续的现场合成并发布可见 Warning。

初始 producer 并发为 `min(4, max(1, logicalProcessorCount / 2))`，同时限制在启动基准测得 writer bandwidth 的 50% 预算内。group commit 在累计 8 MiB、经过 1 s 或 Segment 完成时触发。正式硬件需求为本地 SSD，最低顺序读 200 MiB/s、写 100 MiB/s；低于门槛必须在诊断中明确报告，不能伪装成音频语义失败。

Stop 立即停止设备输出并禁止开始未来渲染；已完整 block 可由 I/O worker 排空，未完成 block 可丢弃。Project 关闭仍删除本 session 的已知目录。自然小节 underrun recovery、Segment 硬边界、Mute/Solo 运行时过滤、Master/Limiter 顺序和短 Render-Ahead ring 的职责保持不变。

详细 trace：[`misc/Midora-Segment-Pack-and-Rolling-Preparation-Requirement-Trace.md`](Midora-Segment-Pack-and-Rolling-Preparation-Requirement-Trace.md)。

2026-08-14 性能修正：精确 Segment 命中不再在 Worker 启动前从 Pack 全量复制到 transient staging。主进程批量更新 Segment generation 后，只发布本任务私有的有界只读 manifest；Worker 专用 cache I/O 线程在对应 Segment 实际进入准备窗口时按块读取并校验 Pack，音频热线程仍不执行文件 I/O。尚在后台 Pack writer 队列内的完整 Segment 通过有生命周期租约的原始 spool extent 直接读取，已发布 Pack 在当前播放租约结束前不得重整删除；cache miss 继续写预分配 sparse staging 并后台发布。超过 Target High 6 s 的完整 playback-span 不在启动前物化，交由按需 Segment Pack 命中或现场 miss 路径提供，因此远处 Segment 的数量与 PCM 大小不再决定播放启动等待。Pack 格式、cache key、`.midora` 和正式音频语义均不改变。

2026-08-14 启动修正：默认 `[0, effective Project end)` 播放复用当前完整 canonical 结果的事件、分配、诊断和 fingerprint，只生成 `Playback` consumer context，不能重复执行同一 revision 的语义编译。sample-domain 计划按 `(canonical fingerprint, start, end, actual sample rate)` 缓存在 Project-open session，并在 Project 打开及后台编译发布后由独立任务预热；投影本身不持有 session 编辑锁，过期 generation 不得发布。设备仍在正式启动前重新 Probe，若实际采样率改变则只接受对应 rate 的计划。canonical→sample 投影使用单次 source/Port/Unit 分组，不得按 16 Port、16 Channel 对完整极端事件流反复扫描；这只缩短 Preparing，不截断远处 canonical 事件，不改变滚动 PCM 的 Startup/High 水位、缓存 key、MDAP 或可听结果。

## 10.2 ADR-AUDIO-011：持久 Worker 响应发布代际与纯音高试听直接命令

决定：共享音频控制 ABI v7 在 header offset 104 增加单调 `PersistentResponseGeneration`，reserved 区从 offset 112 开始。Worker 必须先关闭临时响应写句柄并将完整 payload 原子发布为 `response-<generation>.maws`，随后才在 seqlock 状态快照中发布该 generation；Desktop 只在观察到相等 generation 后读取一次不可变 payload。这样删除了“看到文件名即尝试打开”造成的跨进程 writer/reader sharing violation，而不是用重试隐藏竞争。未来 generation、已发布但缺失 payload、非单调 generation 和协议版本不匹配全部受控失败。

首次 pure pitch audition 仍使用 generation 文件请求完成输出设备配置。输出已经配置后，pitch/value 更新和结束改用有界、固定 16-byte command record 的 `PitchAuditionUpdate` / `PitchAuditionEnd`，不得创建 response 文件或同步阻塞 WPF Pointer Move。直接命令仍按 FIFO 与后续 Probe/Playback 排序；Probe/Playback 销毁 audition output 后双方清除配置状态。ring 满、Worker 退出或原生命令失败是显式故障，不静默丢弃或重试。

Requirement trace：输入是持久 Worker 的 generation 请求、共享控制状态及纯音高试听手势；输出是不可变响应或有序瞬时试听命令。边界是正式播放/held Preview 继续消费 canonical，首次设备配置仍同步，热更新只在已配置的专用试听流上执行。故障诊断保留完整 Worker stderr/响应文本；所有 generation、响应门、试听活动标志和命令只属于运行时，不写入 Project、Undo/Redo、缓存或 `.midora`。明确非目标是改变 Event Instrument、Mapping、Program/Bank/CC、正式预览或 MIDI/音频导出语义。

SRS §13.30 仍写明 ABI v4；现行 v6 已由 ADR-MON-005 实施，本决定把当前 ABI 提升为 v7 并记录差异，不修改 SRS 原文。自动验证必须覆盖 v7-only open、响应 generation 初值/单调性/损坏字段拒绝、直接试听命令 round-trip、共享状态零分配，以及正式 Native AOT 环境下连续 pitch update/end 与响应文件竞争压力。

## 10.3 ADR-AUDIO-012（已接受）：Pure MIDI Root 单流合成与 Root PCM cache

决定：同一 MIDI Channel Root 的全部 Pure MIDI Tracks 必须先在 canonical Execution Projection 中按 `tick → Track order → event order` 合并，再进入一个抽象 1-channel BASSMIDI stream；不得逐 Track 独立合成后求和。stream mode 服从 Root Melodic/Percussion descriptor。Pure MIDI 音频缓存使用 normalized MidiSegment fragment → Root merged checkpoint → Root raw PCM generation；编辑只 dirty 所属 Root 的最早 causal tick，完整 state/active Note/allocation/suffix dependency 收敛后可复用旧后缀，其他 Root 与 Logical Unit 不连带失效。

合法 Pure MIDI CC91/CC93 保留在 canonical/SMF 投影，但 `BASS_MIDI_NOFX` 音频执行不解释其效果；opaque imported SysEx/Meta 不送入 synth。播放中 child Track Mute/Solo 通过来源追踪在稳定 producer frontier 精确关闭该来源 Note 并重建未来 Root suffix，不允许向整个 Root 发送 CC120、卡在 Playing 或保留旧 prepared suffix。

Requirement trace：输入为 Root Execution Projection、Channel Mode、Root lifecycle/checkpoint、SF2/Tempo/sample/native/voice profile 与 audible source set；正式输出为一个 Root PCM 流或结构化失败。Root mode/source/cache descriptor 属于 canonical/运行时；Root 源字段属于 Project；PCM/checkpoint 不进 `.midora`。详细领域和导出决定见 [`misc/Midora-Pure-MIDI-Tracks-and-SMF-Import-Architecture-Decisions.md`](../midi/Midora-Pure-MIDI-Tracks-and-SMF-Import-Architecture-Decisions.md)。

## 10.4 ADR-AUDIO-013（已接受）：Paged event plan 与滚动 IPC publication

决定把 ADR-AUDIO-010 的滚动水位前移到 canonical→sample投影和跨进程event transport。实时播放只为当前光标恢复状态与Startup 2 s窗口生成sample-domain records；随后按Low 0.75 s、Resume 2 s、Target High 6 s滚动。远处Segment/事件不在启动前全量投影、hash、写MDAP或由Worker `ReadAllBytes`。

初版采用每session一个append-only fixed-record data file：24-byte record保存frame、packed message、source index和Port；主进程按250 ms canonical窗口、16,384-record batch追加。Named MMF control以single-writer seqlock原子发布committed record count、through frame和state；Worker只读取稳定snapshot覆盖的prefix，并以262,144-record固定ring背压消费。一次merge最多64个sort-run reader；同frame顺序保持canonical，batch、sort-run和文件extent都不建立Reset、stream或缓存边界。producer落后只能在未消费frontier进入受控Buffering，不能截断或跳过。若一个committed窗口大于ring，reader必须先公布最后已装载record frame这一排他的partial safe frontier，使renderer能推进至该frame、分批排空current-frame事件并释放ring；只有整个committed prefix装载后才能公布published through frame，完整同frame后缀安全前不得生成该frame及其后的PCM。等待完整committed窗口与等待ring空间不得形成互锁。

Worker 的事件边界计算必须先消费当前 render frame 的全部滚动事件，再读取下一未消费事件并决定本次 native decode block 的末端。滚动 reader 只暴露下一条未消费记录；若先读取边界，当前 frame 的记录会遮住同一工作 block 内稍后的记录，renderer 会越过该记录并在下一轮把它误判为迟到事件。每个工作 block 还必须受 committed `SafeThroughFrame` 约束；只有完成上述顺序后仍出现小于当前 render frame 的记录，才属于正式的倒序/协议故障。

现有MDAP整计划文件保留给小型preview、golden与离线兼容入口，但其整计划aggregate limit不再定义正常Project容量。Seek在已提交prefix按frame二分，并让producer继续请求新窗口；monitoring在稳定producer frontier重建未来输出。Preset preload使用source/canonical摘要，不扫描每个NoteOn。Event data file允许按已访问范围线性增长，但每session文件数固定，释放session时删除。

理由是当前滚动PCM之前仍存在整项目 `Events.ToArray`、audio projection重复、全计划hash/serialize、Worker `ReadAllBytes`与preset全扫描，因此远处黑MIDI仍线性增加启动时间，并在MDAP边界直接失败。滚动IPC把容量限制从整Project改为有界working set，同时保留零分配audio hot path；event-file I/O与record解析只发生在专用producer/reader线程。

验证必须覆盖远处event数量不影响Startup、sort/batch边界同frame order、seek/loop/mute-solo、committed snapshot一致性、截断/倒序/producer fault、超过一整个ring的同frame背压、Native AOT worker以及1M/10M/100M级plan的bounded memory。详细trace：[`misc/Midora-Extreme-MIDI-Scalability-Requirement-Trace.md`](../editing/Midora-Extreme-MIDI-Scalability-Requirement-Trace.md)。

## 10.5 ADR-AUDIO-014（已接受）：Exact PCM demand suppression 与直接 Pack journal

缓存查询必须先于rolling event source query建立`source → cache owner → frame interval` demand schedule。完整exact PCM hit的owner在覆盖窗口内不查询canonical/source page、不排序也不写IPC event；混合hit/miss只生产miss owner。运行期Monitoring命令先使相关cache owner永久进入本次playback generation的synthesis bypass，再从实际可听frame重建事件suffix。Producer以append-only generation发布新suffix的generation ID、base record offset、committed count和through frame；旧generation在Worker显式Seek切换前保持可读，reader发现代际变化后不再把旧suffix新增record装入ring。这样即使producer已因PCM命中跳过数秒事件，也不会留下未来缺口或重新回到旧PCM generation。Demand优化不得改变canonical、Mute/Solo或cache key。

缓存miss不再写完整随机访问sparse spool后复制进Pack。专用cache I/O bridge把stereo float32 PCM按16,384-frame block顺序追加到generation journal，每个block携带既有96-byte header与SHA-256；2 GiB record边界轮换Pack文件。Generation完成时只扫描header/extent、验证completed key的block连续性并以同卷move采用文件，然后原子发布内存索引；payload checksum由writer在append前计算、reader在命中读取时再次验证，不为发布重新读取或复制全部payload。崩溃、取消和不完整key只留下不可达dead blocks，由既有代际重整回收。

专用cache线程允许有界等待SSD来保证缓存最终写入；callback与native decode仍不做文件I/O。诊断分别记录event queried/emitted/suppressed/lag、cache read/write wait、journal adopted entries/live bytes。SoundFont继续使用持久MMAP与引用Preset预载，本ADR不增加Preload All或完整`.mpk`常驻内存模式。

每次主播放在取得Project edit lock并确认canonical后重新冻结当前audible Track集合，不能复用Playback Controller构造时的Track快照。Pure MIDI monitoring/cache ownership统一从全部canonical SMF Pure Track descriptors建立`Track source → Root owner`绑定，不能只依赖分页内容metadata；因此新建的小型内存Track与大型分页Track遵守同一规则。初始不可听或运行期bypass的owner若未形成完整journal，不列入completed keys；跳过该entry不属于write failure或quota full。缓存retention一旦以明确原因禁用，后续异步batch只能跳过，不得改变失败分类。

验证覆盖全PCM hit零source query/零BASS synthesis、mixed hit/miss、Monitoring后单调bypass、在已抑制prefix之后从可听frame发布并读取新generation、journal多block/短尾/损坏/取消/配额、采用后byte-exact读取、原生BASS第二次播放PCM一致且synthesis frames为零。

## 10.6 ADR-AUDIO-015（已接受）：Buffering recovery 的有界进度发布

决定：在 `Buffering` recovery 区间内复用现有共享状态快照中的 `PositionFrame` 与 `RenderPositionFrame`，分别发布冻结的 consumer frame 和已连续准备到的绝对 frame；不增加 IPC 布局、版本或单独进度消息。Desktop 在进入 recovery 时冻结同一目标 frontier，只在共享状态仍为 `Buffering` 时计算 `clamp((prepared-start)/(target-start), 0, 1)`。Worker 完成恢复并发布 `Playing` 后，该字段解释立即回到既有播放位置/渲染位置语义。

发布发生在 recovery source 已实际复制或渲染出新的连续 PCM 后；数值必须单调且不得超过冻结目标。回调使用预先绑定的 method group，不在 Playing/Buffering 热路径分配托管对象、等待 UI 或执行额外 I/O。目标区间退化、快照不一致或状态已经离开 Buffering 时，UI 不显示百分比，而不是猜测进度。

该进度只用于状态栏与 transport spinner，不参与 producer 水位、恢复完成判定、canonical、音频缓存或任何可听结果。它属于当前 playback runtime，不进入 Project、Undo/Redo、日志协议或 `.midora`。验证覆盖起点、中间、完成、状态退出清除、seqlock snapshot 一致性与恢复热路径零分配。

## 10.7 ADR-AUDIO-016（已接受）：Paged event stream 的 Monitoring 代际冷启动

问题根因：极端 Pure MIDI Project 使用 `EventPageProvider → MidiRenderEventStreamProducer → EventStreamDescriptor` 分页传输事件，并关闭整段 playback-span staging，因此 Worker 不一定存在 `RollingPreparationRenderSource`。旧实现却只在存在该 rolling source 时执行 Mute/Solo cold start；主进程已经发布新的 event-stream generation，Worker 仅更新 BASS renderer 的 source enable 状态而没有让 `MidiRenderEventStreamReader` Seek 到新 generation。旧 generation 的 ring/PCM 消耗完后，renderer 无法读取新后缀，表现为播放先继续数秒，再永久停在 `Buffering 0%`，而非 BASS、磁盘或 canonical 编译失败。

决定：Monitoring 是否需要 cold start 由“存在 rolling PCM source **或** 存在 paged event-stream descriptor”决定，不能以 `RollingPreparationRenderSource` 是否存在代理整个滚动链。对 paged direct path，主进程必须先按新的 audible-source demand 发布 append-only event generation，再发布有序 Monitoring command；producer generation 的起点必须保守地不晚于可听 frontier。当前主进程用共享状态的 callback-consumed frame 减去完整实际设备 buffer frame 数作为 rewind 下界；Worker 随后以 `StopAndResetBufferedOutput()` 得到的精确可观察可听 frame 向前 Seek，因此保守前缀只会被跳过，不能形成 generation 缺口。

Worker 收到 Monitoring 后固定执行：停止并 reset WASAPI 已提交 PCM → 暂停外层 Render-Ahead producer → 把 PCM ring 重置到可听 frontier → 丢弃旧 recovery → 对 rolling source 或直接 `IMonitoringResettableRenderSource` 执行干净 stream reset、来源状态应用和 event reader generation Seek → 重启 producer generation并达到预填充水位 → 重启输出。快速连续切换继续在同一可听 frontier 合并；Stop 可抢占。新 generation 发布、Seek、refill 或原生 reset 任一步失败都必须成为显式播放故障，禁止静默重试、继续消费不匹配 generation 或维持假的 Playing 状态。

Requirement trace：输入为 canonical source table、当前 Shared Usage/Root 与 Track Mute/Solo 推导出的 Monitoring commands、event-stream generation 和设备可听 frontier；正式输出为同一播放任务内从该 frontier 开始、只包含最新 audible set 的连续 PCM，或结构化故障。generation、rewind frame、ring/reset 状态都只属于 runtime，不进入 Project、canonical fingerprint、PCM cache key、Undo/Redo 或 `.midora`。本决定不改变 Mute/Solo 语义、Logical rolling path、SMF/音频文件输出或共享 ABI 字节布局。

## 10.8 ADR-AUDIO-017（已接受）：Monitoring 抢占进行中的 Buffering recovery

问题根因：主进程必须先发布新的 event-stream generation，再把对应 Monitoring command 放入有界命令 ring；否则 Worker 可能先消费命令却看不到其 generation。若该发布发生在 Worker 同步准备旧 Buffering recovery 区间期间，旧 recovery source 已观察到代际替换并可能持续返回 `Buffering(0)`，而 Worker 又只有退出 recovery 后才能消费 Monitoring command，形成循环等待。手动 Stop 能打断该循环，但 Mute/Solo 本身不能生效，状态和进度永久停留在同一次 Buffering。

决定：未消费的 Monitoring command 与 Stop 一样，都是旧 recovery generation 的显式取消条件，但两者后续语义不同。Worker 以不消费命令的只读检查取消 producer pause、完整 recovery prepare 或 recovery prefill；Stop 继续按优先级出队并结束任务，Monitoring 则保留在 ring 中并立即回到既有 cold-start 命令路径。cold start 在同一可听 frontier 停止并清空旧设备输出、重置 PCM ring、丢弃已准备的 recovery replay、Seek 到最新 event generation、重新预填充并恢复输出。如果命令顺序相反，Monitoring 已先完成 cold start、清除同一旧 Buffering generation，则随后到达的旧 `BufferingRecoveryPrepare` 是确定性的 superseded no-op。不得释放旧 Buffering 后再晚一步应用 Monitoring，也不得把 Monitoring 误当 Stop、静默丢弃或另建第二条状态恢复逻辑。

Requirement trace：输入为已锁存的 Buffering failure/recovery target、按当前 Mute/Solo 状态发布的新 event generation、对应有序 Monitoring commands，以及可能并发到达的 Stop；正式输出为 Stop 终态，或从原可听 frontier 开始只含最新 audible set 的连续 PCM。命令观察、recovery replay 和 generation 都是当前 playback runtime；不进入 Project、canonical、cache key、Undo/Redo 或 `.midora`。共享 ABI 字节布局与协议版本不变。验证必须覆盖 Monitoring 的非消费观察、Stop 优先级、永久 `Buffering(0)` source 的可取消 recovery，以及 cold-start 后命令仍按原顺序可消费。

## 10.9 ADR-AUDIO-018（已接受）：Monitoring event generation 的 Reader/Seek 同锁快照

问题：极端事件流下，Reader feeder 曾在线程锁外读取 published generation，再等待 `_feederGate`；与此同时 Monitoring `Seek` 可在同一锁内切换 active generation 并清零 generation-local loaded counters。Reader 随后会把旧 published generation 的 committed count 与新 active generation 的 loaded count 混合，形成不可能成立的 record range，并可表现为 “render-ahead producer faulted while replacing a monitoring future”。这是必须独立消除的一处跨代竞争，但不是该通用故障文本背后的唯一可能原因。

决定：Reader 对 published generation、base record offset、committed count、through frame 以及 active generation 的 loaded counters 的一次判定，必须全部位于与 `Seek` 相同的 `_feederGate` 互斥域。若 published generation 与 active generation 不同，Reader 必须先退出互斥域并等待显式 `Seek`；不得继续装载、忙等持锁、拼接跨代计数、在 fault 后静默重试或吞掉错误。`Seek` 仍是唯一切换 ring cursor 和 generation-local counters 的操作。

Requirement trace：输入为当前 event-stream published snapshot、active generation、Reader loaded counters 与有序 Monitoring `Seek`；正式输出为只来自同一 generation 的连续 reader ring，或真实结构/IO 故障。互斥和 generation counters 仅属当前 playback runtime，不改变 Project、canonical、Mute/Solo 语义、PCM cache key、共享 IPC 布局、Undo/Redo 或 `.midora`。验证以高频发布/Seek/读取交错覆盖跨代竞争，并要求所有记录保持同代、有序且不丢失。

## 10.10 ADR-AUDIO-019（已接受）：Monitoring Seek 持续下界与 render-ahead 根因诊断

问题根因：Monitoring producer 为保证 generation 可及时切换，会先在保守 rewind frame 发布新 generation 的空 prefix，再渐进生成到 Worker 取得的实际 audible frontier。旧 Reader 只对 `Seek` 瞬间已经 published 的 prefix 做一次二分；若当时 prefix 仍为空，Seek 返回后才 appended 的 rewind-prefix 事件会被原样送进 ring。Renderer 已位于较晚 audible frame，于是把这些事件判定为过去事件并返回 Fault；音符越密集，Producer 追赶越慢，窗口越容易稳定出现。上一项同锁修复不会消除这个“同 generation、晚发布早事件”的问题。

决定：每次 `Seek(sampleFrame)` 都把 `sampleFrame` 冻结为 active generation 的持续读取下界。Feeder 仍顺序读取并计数 generation 的全部 committed records，但任何晚到且 `record.SampleFrame < sampleFrame` 的记录只推进 file/loaded prefix，不进入 reader ring；等于下界及更晚的记录正常入 ring。同 frame partial-safe-frontier 规则保持不变。该过滤发生在 Reader 传输层，不修改 canonical/source 文件，也不以重试掩盖错误。

同时，`AudioRenderAheadWorker` 在故障路径保留 source exception，或记录 source Fault、invalid pull result、destination rejection 三类明确原因；Worker 报错组合 producer 原因与 renderer fault。该诊断只在故障路径分配/格式化，不改变 Playing/Buffering 热路径零分配要求。

Requirement trace：输入为 Monitoring generation rewind frame、Worker audible `Seek` frame、后续 append-only records 与 renderer fault；正式输出为从 Seek 下界开始的同代有序 event ring，或携带 producer/renderer 原因的显式故障。下界、loaded prefix 和诊断只属 playback runtime，不进入 Project、canonical、cache key、Undo/Redo、SMF、音频文件或 `.midora`。验证必须构造“generation 已发布、demand query 被阻塞、先 Seek 后释放旧前缀”的确定性交错，并断言下界前事件不进入 ring、下界事件不丢失。

## 10.11 ADR-AUDIO-020（已接受）：Worker 应用身份、Job Object 生命周期与资源统计

决定：Desktop 与 Native AOT Audio Worker 在各自入口最早阶段设置同一稳定 Windows AppUserModelID `Zacksony.Midora`。该身份只用于 Windows shell 的应用归属提示，不进入 Project、Application Preferences、音频协议、缓存键或发布版本号；不能把 Task Manager 是否采用折叠展示当作正式功能保证。

主进程启动的全部正式、探测及文件渲染 Worker 必须立即加入一个由主进程持有的 Windows Job Object，并启用 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`。主进程正常退出或异常终止导致 Job handle 关闭时，仍存活的已加入 Worker 由操作系统终止；若特定宿主环境拒绝嵌套 Job，启动不得因此改变音频结果，但主进程必须跟踪该 Worker 并在退出时尽力终止。不得为了任务管理器视觉分组把 BASS、WASAPI 或实时音频迁回 WPF 进程。

Job 的累计 CPU accounting 与当前活动 Worker 进程的 Working Set / Private Memory 只作为 About 运行时观测数据。它们不得参与播放、Buffering、任务调度、性能自适应或诊断成败。CPU 百分比按全部逻辑处理器容量归一化；About 必须分别展示 Desktop、活动 Worker 总和及 Combined，并允许采样失败时显示 unavailable 而不影响应用。

理由：直接子进程关系本已存在，但 Windows Task Manager 的应用分组是系统 UI 启发式行为，单靠父 PID 或 Job Object 均不能保证折叠。共享 AppUserModelID 提供正确应用身份提示，Job Object 提供可靠生命周期边界，而应用内合计统计提供不依赖 Task Manager 分组策略的准确解释。

## 10.12 ADR-AUDIO-021：Worker 状态改为原子发布固定快照（2026-12-18）

C4 VM-12 证实 v7 单副本 seqlock 会在正常调度抢占时误报状态损坏。内部控制 ABI v8 将写者互斥与读者可见性分开，读者原子登记并持有已发布槽，写者仅复用已释放的历史槽。保留单写者、严格校验、有界空间及无分配读写；不同版本不得混用。详见[并发契约与复验](Midora-Audio-Worker-Status-Publication-2026-12-18.md)。不涉及 MIDI 事件文件的独立 seqlock。

## 10.13 ADR-AUDIO-022：连续缺帧的恢复身份与未消费音频（2026-12-21）

依据 SRS §13.19.4～9、INV-018/043/044、Q-NUI-011。输入是当前任务锁存的缺帧序号、消费帧 F 和由主端按原自然小节规则计算的排他终点 R；要求从 F 恰好继续一次，完整准备连续音频后才能解锁。两次缺帧之间不保证主端观察到 Playing，也不保证第一段 replay 已送完。不是因连续缺帧进入 Error，不能通过重试次数、强清旧 replay 或缩短自然段来规避。

- 主端从同一已提交快照取得状态、缺帧序号、F 和准备进度，按本次播放内的序号去重；即使 F 相同也要区分新缺帧。Worker 只接受匹配当前锁存的请求。内部控制 ABI v9 在 v8 每条命令后增加 8 字节，恢复命令携带正 Int64 缺帧序号，其余命令该字段必须为零。保留已发布槽算法、状态值布局、1024 条容量与 Stop 优先级；主端与 Worker 必须配对，拒绝旧版。沿用 ADR-AUDIO-021 与 §13.30 旧内部版本之间的差异说明，不修订 SRS。
- 在暂停的 producer 边界，未消费 ring、尚未送入 ring 的 replay、底层下一帧依次连续。已覆盖 R 时保留全部（包括超出 R 的尾部和已到 EOS 的 ring）；不足时只补缺口，在原定长 spool / RAM 内复用已送出的位置。进度只报告到 R。callback 不做合并或等待；Stop 或会重建未来的监听切换仍可抢占。存储不可用、格式/协议损坏、提前 EOF 或生产故障仍受控报错。
- 完整准备后，解锁前还须让 ring 达到原启动水位和本次缺帧请求量两者中的较大值（最多为 ring 容量；已到 EOS 时允许自然短读）。缺少不足一个工作块时允许短块填充，不调整用户设定的 ring 容量。仅重建监听未来且已停回调、重置 ring 时可在合并监听命令时跳过旧回复；空闲 host 不得将迟到回复当作新任务。
- 仅属于播放运行时，不改工程、编译、采样映射、音色、监听语义和缓存配额。验证：连续/跨小节/同帧缺帧、漏看 Playing、重复或过期请求、磁盘和 RAM、环绕、取消及曲尾；逐帧对照和活动路径零分配，静默测试不代替物理设备验收。

复验记录（2026-12-21）：常驻回归见 `WorkerBufferingRecoveryTests`、`AudioFrameRingBufferTests`、`SharedAudioWorkerControlTests`、`PersistentBassMidiAudioWorkerHostIntegrationTests` 及 `PlaybackTests`。另用临时静默探针从头导入故障样本，在 48 kHz 下用渲染器、共享控制区、播放控制器与 Worker 恢复逻辑，于 Tick 132519、133123、318066、319146、319986 强制缺帧，期间不轮询中间的 Playing。变长请求和带滚动预渲染的 480 帧缺帧请求均正常结束。单用指定 SF2 时原样本输出为静音，另在内存副本中把 Program 1 改为 0 做非静音对照（峰值约 0.891251）。每组均与各自不中断结果逐帧比较，10,283,657 帧双声道零差异，不包含等待时回调填充的静音。未模拟真实端点调度，不据此判断最初触发缺帧的外部原因。

## 10.14 ADR-AUDIO-023：VI-a1，直接 Pack 的封存目录与短事务接收（2026-12-23）

范围为 ADR-AUDIO-009/010/014 的 miss 发布实现。依据 §13.19.11、INV-072、[Q-AUD12 A](../Midora-Editing-and-Playback-2026-12-21/18-Batch-VI-Decisions.md#q-aud12)。只替换沿 PCM 跳读记录头的步骤，暂不异步 Stop，不延后接收。缓存内容、每块 16,384 帧、2 GiB 轮卷、Pack v2、编译、控制区 v9、设备排尽和工程格式不变。

- 输入是当前会话独占的 staging、Worker 已成功追加的记录和主端明确完成且允许发布的 key。专用 I/O 线程把每个 Pack 头直接追加到本代小目录，按卷记实际文件身份、边界和计数。先逐卷强制落盘，再封存目录及整体摘要并强制落盘。不会重复写 PCM。目录是本代运行时中间件，不能跨会话恢复；未封存、版本不符或内容损坏时不回退扫描。
- 接收端按 staging 的随机身份与受控文件名解析，在会话、仓库和额度长锁外流式校验，候选只包含可发布完整 key。提交时复核会话、卷、失效、同键胜者及共享额度，保留读租约；同卷移动和索引提交全部成功才暴露新命中。实际使用时仍须校验真实记录和载荷，不以目录代替。原有命中、已旁路及未完项不占本次新增额度。
- 失败时不得留下部分命中或悬挂预留。按既有策略区分缓存写失败和额度不足；跳过与正常取消不伪报额度告警。只清理已识别且确属本次持有者的中间件。目录字节计入临时成本，不计为 reusable live bytes。测试可双读，正式路径不逐块跳读。需求追踪和证据见[VI-a1](../Midora-Editing-and-Playback-2026-12-21/22-Batch-VI-a1.md)。

- 直接读取清单 MARM 从 v1 升到 v2，Pack extent 另带写端冻结的 32 B 摘要，原始未压实 slice 不附加。主端、Worker 必须成对构建；旧清单显式拒绝。校验失败不把错误块送入合成，沿用当次受控失败路径；Worker 在准备或专用读取线程可向本次交换目录回报首个坏键。关闭租约前仅隔离此会话当时租出的对应记录，不能使迟到回报删掉替代版本；本次不做播放中途重建、重试或热读合并。此回报和缓存一样只在运行时存在，写失败也不得放行坏块。

### 10.14.1 热读遇到空环与真正重新定位

VI-a1 的跨卷测试复现了旧版和初始候选共有的读环竞态。两路先统一检查就绪、再依次复制；旧逻辑在顺序读恰好追上生产位置时也会提交重定位。若稍后旧请求让第二路回退，第一路已经提交，重试还可能因为目标与上一次请求相等而永远等待。

每路只有一个拉取方和一个 I/O 线程。顺序读不足只报告未就绪；生产方可追加，不能改消费位置。非连续读取才用一个非负位置提交重定位，空槽为 −1；有未完成请求时拉取方不读环、不提交第二个请求。I/O 线程完成先前写入、重设两个游标后再释放槽；拉取方下次检查最新目标，不复用已完成的请求。正常的全部就绪检查至各路复制之间不会再发生异步回退。此修复不改变块大小、预取、校验、文件布局、监听语义或回调职责。验证连续多路一致性、跨环、重复跳转、读回首帧、实卷和失败路径；不加超时或放宽零分配要求。

## 10.15 ADR-AUDIO-024：VI-a2，异步等待同代停止事务（2026-12-24）

依据 §13.3～7、§19.10、INV-133，[Q-AUD02/12 A](../Midora-Editing-and-Playback-2026-12-21/18-Batch-VI-Decisions.md)。[需求及验证](../Midora-Editing-and-Playback-2026-12-21/23-Batch-VI-a2.md)。VI-a1 降低了接收成本，设备释放、强制落盘、Worker 应答、主端接收及事件生产者退出仍可能阻塞。

1. 控制器按实例串行受理，先取得停止所有权、冻结任务与消费位置、原因、最初锚和可选重启目标，再通知 Stopping。只有创建本次事务的一方能发布完成。停止期间 UI 不再轮询即将释放的后端、派发监听/重播或接受另一条命令。关闭资源可等当前事务退出，不能再建一个同代清理者。
2. 只将独占的后端操作、受锁保护的缓存访问和必要的资源等待移出 Dispatcher；不在后台操作 Window、绑定、编辑命令或切换工程。控制流异步返回拥有方完成状态、释放锁、报告失败和恢复前置命令。非 UI 同步入口可原地执行相同事务，不能把返回值改成“已发请求”。不靠嵌套消息泵或 Dispatcher 阻塞等待。
3. 仍按持久主机实际请求代次确认终态。成功必须包括已有缓存接收/放弃、生产者退出、暂存/恢复存储和旧计划引用释放。不能让回执前的进程退出等价于成功；一个清理错误不能跳过其他所有者。跳转与回绕保留锁和锚，不发布中间 Stopped；停止失败不重启。取消准备也需等在途持有者安全交还后端。
4. 保留底部键盘、普通预览和独立音色试听的边界。音色试听原有单生产者可在非 UI 线程执行，定时器不可与该生产者同时取得同一后端。任务准入与前置命令绑定实例/会话；因清理失败需要确认时只可续行原请求一次。没有新 IPC、缓存文件或项目字段，不在音频热路径插入等待或分配。

## 10.16 ADR-AUDIO-025：VI-b1，设备提交代次与自然完成（2026-12-25）

依据 [Q-AUD03、12 A](../Midora-Editing-and-Playback-2026-12-21/18-Batch-VI-Decisions.md#q-aud03)、§13.3、§13.6、§13.14、§13.19 和 [需求追踪](../Midora-Editing-and-Playback-2026-12-21/25-Batch-VI-b1.md)。补充 ADR-AUDIO-004/016/022/024；不调整 IPC 字节布局。

1. 每次输出有一个提交坐标系。一次回调实际内容为 C，设备请求为 N。设备累计 D 增加 N；内容累计 M 只增加 C；仅在 C > 0 时将尾标改为 D 旧值 + C。曲内静音计入 C，欠载与短尾的补零不计。用预分配的提交历史将设备位置映回 M。回调不查队列、不加锁、不等待。
2. Worker 控制线程区分生产完成、ring 读完、回调完成和端点排尽。只在末段读取同代一致的提交和待播帧 Q；以 D − Q 到达尾标为准，绝不把 Q 限在实际 buffer 内（[BASS_DATA_AVAILABLE](https://www.un4seen.com/doc/basswasapi/BASS_WASAPI_GetData.html) 还可能包含驱动延迟）。排尽时 M、ring 读写、当前计划终点必须一致。控制线程继续接命令与设备通知，设备周期和队列用于限制无进展等待，不用超时推定完成。
3. 主动 Stop/定位不等排尽。监听重建先隔离输出，用原生同步保证旧提交已结算；取回退点后在新未来预填完成前禁止回调推进，重新开启时校验内容起点。回退前的尾标不再有效。迟到的本次任务命令不得当作持久主机下一条文件请求。Held Preview 的有效终点取最后已接纳的计划。设备失效或端点证据异常走故障清理。
4. 验证排尽后重新查看命令队列；已发布的打断、重建与预览续期先按原流程处理，完成判定之后迟到的命令不延续到下个任务。Held Preview 若在旧计划已产完时接纳更长计划，只能在生产者暂停且上一计划写端精确对应拼接点时重开生产；保留旧前缀、回调与设备队列，不能套用监听的丢弃式重建。等长续接不重开。持久 Worker 接受下一代时清除旧故障码，维持原有 IPC 结构和回执序列。
5. 主端等待 Held Preview 命令时，先检查应答（匹配计划代的 Completed 可以是续接成功），再检查终态。若未取得暂停或本代确认而播放已终结或正在停止，不能在已回空闲的持久进程上继续等到超时，更不能把下一任务的状态当作这次暂停的应答。已有终态不因此改写。

## 10.17 ADR-AUDIO-026：VI-b2，区分任务帧数、生命周期及查询窗（2026-12-25）

依据 Q-AUD06/07/12/13/14 A、§4.1.4、§13.6～7、§13.19、§15.4～5 和 [需求追踪](../Midora-Editing-and-Playback-2026-12-21/26-Batch-VI-b2.md)。

1. 用正式范围原点和本任务采样率做一次取整。整圈与首段分别判定。正 Tick 零帧属于任务准备结果，不靠捕捉内部构造异常判断；后台预热不发布空计划。定长试听按最终范围；未知 Gate 不据此结束。零帧文件在 Preparing 整批拒绝。
2. 先按正式 Tick 连通性、Unit 和次序处理状态、模式和边界，再投影到帧。生命周期可无 PCM，存储及命中只能有正宽度。不能以相同的帧号合并生命周期，或把上一组的关音归给下一组。派生的热计划和 PCM 版本须隔离旧结果。
3. 使用独立单调下界查普通事件。覆盖只证明半开区间，末端另结算范围内尚未执行的事件和正式清理，不在回调或音频线程上重查工程、不增加帧或无限排队。显式终结不得开启范围外的普通事件。编译结果、音乐身份与工程格式不变。
4. 仅升级本机同版 UI / Worker 的临时计划 MDAP 和滚动事件协议。片段表对同一物理 Unit 按原 Tick 生命周期有序；在结束帧仍属该片段的记录以一基序号消歧，普通记录为 0，跨圈或跨计划不复用序号。滚动文件保留 24 字节定宽，末端独立标志只允许用于总帧位置的终结后缀，已提交并读完该后缀后才允许完成最后一次输出。旧版本明确拒绝；不改变控制命令、PCM 格式、编译 ABI 或项目格式。
5. MDAP 10 普通事件记录增加结束片段归属；滚动协议 5 复用 24 B 记录末四字节。替换 held 未来需按新计划对应已播放前缀的生命周期标注补发关音，后接同帧零宽生命不能接收它。缓存实现域 Unit / Segment 为 5、播放跨度为 7。文件端用同一 Segment 暂存与只读清单，私有 file-render 启动参数随配套 Worker 更新，不能混用旧 Worker。
6. 已验证的原生残音、混合命中求和和文件缓存偏差见[复现及验证](../Midora-Editing-and-Playback-2026-12-21/26-Batch-VI-b2.md#native)。在分配给下个独立生命周期前清除原生残余，不以排空 scratch 冒充交付。缓存开关、命中组合和物理槽号不得改变分组及求和次序。

## 10.18 ADR-AUDIO-027：VI-d0，启动承诺、单任务设备及试听输入（2026-12-26）

依据 [Q-AUD21～31](../Midora-Editing-and-Playback-2026-12-21/24-Batch-VI-d0-Startup.md) 和 [验证边界](../Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md)。

1. 先取得确切设备格式，再发布本次计划。只在同一 Worker、同一次启动内转交未开始输出的设备；探测、取消、准备失败、无任务、退出都要有归还路径。先核实请求身份和端点，除 ADR-AUDIO-028 的已停流连接外，启动后不得跨任务保留。实验设备不作为正式设置。格式已采纳后不匹配只能失败，不在原计划下换设备。
   - 持久探测、首次辨音和任务协商的成功回执携带实际端点标识，仅在运行期用来识别“跟随系统默认、相同采样率但换了端点”。不以空设备偏好代替实际标识，不进入项目、日志、缓存文件键或 UI。实际端点或格式改变时废弃旧采样域计划和在途准备；正式启动前再次核对端点、共享混音频率、实际格式和缓冲。回执私有格式随匹配 Worker 一起升级。
   - 持久命令只在新交换代首次到达时读取文件。单写、严格单调的请求号在接收后立即退休：重复或更旧的交换命令不能重新打开已删除文件、触发二次应答、停止当前播放或清理后继预约。新号仍校验请求文件、代号与配置；当前请求损坏仍失败。非交换命令的载荷不是请求号，不按此规则过滤。
2. 冷启动同时要求按需事件已提交至首 2 s（不足按终点）且 PCM 满足预填。提交指完整可读的发布，不要求所有记录同时进入定长消费队列；完整命中不补读。取消、故障及终结均能打断等待。首交付按回调实际内容帧计算，与电平、设备排尽、计时探针和界面状态独立。
   - 最小缓冲补充：遵守 §13.19.2 的精确容量和 256 帧最大工作块。在原预填下限上，将本次已知设备缓冲帧数作为启动、停流重建时的保守需求（不超过环容量）；尚未开设备时以既有最小 Render-Ahead 时长为保守需求。按需补最后一个不足工作块的空档。短曲仍在完成时直通，正常欠载仍须按原协议 Buffering；不靠增加容量、吞欠载或静音启动。
   - 主进程持有 Job，主进程退出时由系统回收所属 Worker；若未能加入 Job，持久 Worker 还持有本次启动方进程句柄并核实创建时间。空闲、接受、输出前及运行中均复核；不在设备回调中打开/轮询句柄，不把 PID 重用当作原进程仍在。
   - 回调身份与原生释放结果解耦：WASAPI 的 user 字段只传本进程单调、不复用的 64 位注册号，不传可被复用的 GCHandle 槽或原生数据地址。初始化期发布；回调按号取得本代短读权，退役后迟到的音频回调只填零、通知不生效。控制线程注销并等在途读权归零后才能释放源或 PCM 环，释放 API 失败也执行；仍报告原生故障，不能因隔离而报告成功。回调不取锁、不等待、不分配，注册项不跨 Worker。
3. P2/P4 以入口、所有者和单调手势代配对。允许按下时即登记，抬起只一次写入同代，不替换正在处理的按下；取消、失效及显式停止优先。键盘输入时间独立于音频帧，P2 的实际时长用于 Mapping，Gate End 的音频影响只从 producer 未渲染前沿开始。正式启动继续通过任务屏障，不跨入口抢占。P3 定长与 P4 自动请求不套用按住规则。
4. P1 仍是 ADR-UI-032 的纯音高提示，不编译工程。解码和输出保护在设备消费之外；换音与停止按命令序，不为每个指针位置做文件往返。与正式任务互斥，不能把活动的纯音高设备作为主播放热复用。预备失败不更改合法编辑。
   - 纯音高只在原 Worker 命令线程做流事件、合成与预填；无活跃键时不解码。固定三份有界交付区，回调只读原子公布的当前区并登记读取者。换音写非当前且非读取中的一份，再原子发布；松键先撤销发布再关音。不改已交给设备的帧，旧端点关闭后才释放。首次、配置更换和让位后都以本次实际格式重建；持续命令用共享控制环。
5. 验证用打点、未批准的跨次设备策略和推测准备只在独立实验构建或脚本内，不能借环境配置打开正式程序的实验路径。保留真实失败、缺测、开销和撤回条件。不得为提速减少预填、跳过配置/编译校验，或改变已确认的音乐、设备与缓存语义。

## 10.19 ADR-AUDIO-028：DX2，同一工程会话内短留已停流的 WASAPI 连接（2026-12-29）

依据 [Q-AUD32 A](../Midora-Editing-and-Playback-2026-12-21/28-Batch-VI-d0.md#follow-up) 与 [DX2](../Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#dx2)。只替换 ADR-AUDIO-027 的“每次 Stop 均 Free”，不改变正式声音、预填、可编辑回执和端点排尽条件。

1. **归属。** 每个工程会话的持久 Worker 至多一份闲置连接。只接收实际启动过的主播放或正式 P2/P3/P4 试听：自然结束已经排尽，或明确停止并成功清空。控制线程以 [Stop(reset)](https://www.un4seen.com/doc/basswasapi/BASS_WASAPI_Stop.html) 后的单调时间为起点，确认停止、排除旧回调并解绑。仅保留原生初始化和必要的回调壳；归还旧任务、提交时间线、环、PCM、合成及 Limiter 状态，绝不持续送静音。回调不参与租用、计时或回收。
2. **寿命。** 5 秒固定上限，无续期读。回收独立于旧任务缓存收尾；在同一个交接点串行裁决领取与到期。过期回调只能按当前闲置对象及其原始期限回收，不得释放已取走的连接或新代。回收线程须先设定自己的 [设备上下文](https://www.un4seen.com/doc/basswasapi/BASS_WASAPI_SetDevice.html)。退出、失效、切工程、换设备或音频配置、Reset、P1、纯探测、失败均归还；释放失败报告且禁止复用。未启动的预约、取消、零帧任务不得重新寄存。
3. **下一次。** 仍经原预约协议：先复核默认/指定策略、实际端点、共享事件模式、双声道浮点、实际频率和缓冲；无法证明兼容则先安全释放再常规协商。本次格式采纳后不匹配只能失败并清理，不能暗换设备或重试。旧任务成功收尾前不接下一代。运行期归属不写 Project、设置、缓存键或跨进程文件；不做预播、预编译、推测渲染或整会话持有。
4. **纯音高的独立打开。** 直接由正式任务让位给 P1，或 P1 让位给正式预约时，先释放旧输出；不传连接或回调。可在这一次命令内提示原端点的索引和描述，前提是原请求、配置相同，旧端点未失效且清理成功。从短留槽取提示仍须未过期。新工厂重新调用 [GetDeviceInfo](https://www.un4seen.com/doc/basswasapi/BASS_WASAPI_GetDeviceInfo.html) 核实指定/默认、ID、资格、频率、声道；无证据走完整选择，异常照常报告。随后仍按 ID 查找、独立 Init、核验实际格式并绑定新源；不用索引代替身份。提示不缓存、不进入交换文件、设置或下次请求。两侧都核验，避免仅将首次全表枚举的代价移到回主播放。
5. **验证。** 区分无设备并发/故障验证、真实双实例、端点切换、停止竞争和 D1/DX2 计时；不得将替身结果当作驱动实测，或把首次启动列为复用收益。

<a id="gp1-handoff"></a>

## 10.20 ADR-AUDIO-029：GP1，监听批次的投影和交接（2026-12-30）

输入为当前主播放的正式恢复事件、有效来源差集与活动路由。先核对来源、角色、路由，Pure MIDI CC91/93 与常规 NOFX 投影一致，不是合法的后端命令；保留来源开关和其余消息的顺序。持久会话在主机交接边界内复核代次并发布，不能在 Stop 交还主机后对新一轮写入。队列不足或验证失败时不改变事件需求或发布位置。

协议 v10 没有子批长度，但写指针只在整批末尾发布。Worker 播放控制线程按同一快照取出连续前缀，一次提交读指针；合并余量不足则原样留队，不拆开开关和恢复。预填期间遇到下一批放不下时，上批已交给渲染器后在同一已停输出边界继续接手，不能让旧事件代预填成为下一次接手的前提。保留 Stop 优先级、恢复答复的身份与过期条件、现有队列容量与回调约束。不以合并绕过容量限制，也不改变声音域、Note 规则、持久化或 MIDI 文件。见 [GP1](../Midora-Correctness-2026-12-30/01-Monitoring-Commands.md)；连续性与控制保留另见 GP6。

若监听冷启动的真实边界恰为排他终点，渲染器不会再取一块 PCM。在生产者暂停的重置入口完成该批交接，不为消费命令而延长计划或额外发起一次解码。倒数一帧仍走正常渲染。终点与普通位置共用消息和容量校验，不能把不合法请求当作成功。

<a id="gp6-monitor"></a>

## 10.21 ADR-AUDIO-030：GP6，监听不筛掉控制来源（2026-12-31）

[PM-03 和 Q-PM01/02](Midora-Playback-Range-and-Monitoring-2026-12-30.md#questions) 更新了 [§13.10](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md#1310-track-mute--solo-临时监听状态)。主播放候选只决定发声。已有音符配对与关闭规则不变，非音符由正式执行域全部成员提供，按执行投影而非 SMF 归属；音频准入与历史恢复集合不扩大。GP1 的协议合法性和批次原子性不变，但不能再用解禁成员按轨拼出的恢复包替代域内持续控制。真实生效位置与准备下界分开；不把控制轨的显式清音与监听自身的清理混为一谈。详见 [GP6](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md)。

GP6b 的需求快照对音符单独保留可听位。整源与关闭事件的需求只按缓存覆盖判定。分页端不解码不可听来源的成对音符端点；其余记录在投影、传输及原生提交时统一只筛 NoteOn / NoteOff（含零力度）。渲染层始终保留最终判断；常驻事件、Root 硬清理和模式不能绕过规则。初始静音涉及的原始 stem 仍整域旁路，不读写为干净命中；已混合整段键仅对带过滤的计划升级，不废弃无过滤结果。

<a id="gp6-frontier"></a>

## 10.22 ADR-AUDIO-031：监听的实际生效帧、执行域接续与配对协议（2026-12-31）

依据 [Q-GP06、Q-GP07 与隔离对照](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md#实施记录)。一次持续的键与已预取的混音无法通过补发旧 NoteOn、仅发 NoteOff 或减去成员 PCM 恢复；热缓存甚至没有对应的活动原生声部。主程序只原子发布按稳定身份计算的来源差分，不从 UI 位置推断已发声键，不按启用来源拼控制包。Worker 暂停输出并确认第一未消费帧 C，撤销尚未消费的旧未来。正常起播/跳转与试听不是这一接续流程。

- 内部共享控制 v11，双向拒绝 v10 混搭。分页事件 v6 保留原记录、追加、提交前缀和背压；另设 Worker 单写的有界请求槽，以完整来源状态、单调旁路位、需要恢复的 Unit 下界和 C 请求新代。主进程单写原发布槽，代号确认。重入请求可覆盖未完成请求，不能靠漏掉中间增量工作。锁定 Reader 切代和游标，早到/晚到的旧记录均不交付。环满、坏消息、旧版不推进需求。回调不进请求、读盘、重建或等待路径。重建等待以独立 Worker 状态公布 C 和原欠载计数；不伪造新欠载、不让主程序为它请求恢复区间。
- 未受影响的原生流优先接续，有限保存单 Unit 的未合成混音前样本，仅取尚未消费的部分，保留正式求和顺序。受影响的共享域，或无法直接接续时，从本任务相应活动生命周期的起点私下推进到 C（不含 C），按当前可听区间取音符，照常推进全部控制。不跨硬边界，不重触被过滤的旧音。旧帧不输出、不写入干净缓存、不重复进入全局处理。C 处执行正式事件，监控替换期间允许 Buffering，可被 Stop 或更新代次中断。
- 只有本次主播放用到的缓冲和按需事件可保留，随会话回收。不创建每轨常驻原生流或按播放长度增长的 RAM 索引，不改 Project、音色设置、导出及 canonical 语义。
- 回读只索引同任务已走过且已提交的普通原始事件区间（最近 64 段），在各代的实际边界截断；不采纳旧预取后缀。覆盖证明不充分（包括原先由 PCM 代替的活动域）则向生产端按需索取；不回退用户游标，不从已混合样本中拆轨。缓存可用性或索引淘汰不影响结果。
- 已证明不含任何音符消息的纯控制来源开关不替换声音，也不得打断仍持有设备的欠载恢复；Stop 始终优先。旧代事件页发布中，允许放弃回读优化、重新请求必要范围，不能在交接锁内等待旧代发布而阻塞切换或停止。
- 纯控制成员例外：仅在整个本次播放计划可证明某 MIDI 来源既无成对音符也无原始 Note On / Off（包含零力度和单独的释放）时，开关它不会改变声音。主程序仍验证并原子发送原批次；Worker 可跳过无声学变化的整批，混合批不因此多重建一个域。分页源复用编译期各段统计，在 v6 只读头按来源提供证明；常驻源按计划内消息核实。证据不足一律走正常重建。不从名称、是否有音符起点或当前活动键数推断。

## 11. 验证门

- 相同事件计划以不同工作 block（含非 2 次幂）渲染必须逐 sample 相同。
- 验证事件前静音、事件 frame 起音、真实 NoteOff velocity 0、同 tick 顺序、同音高重叠、Reset、硬结束和总 frame 数。
- 验证 Unit/Root 拆分、稳定求和、Logical Channel 10 melodic、Pure Root Melodic/Percussion、统一 SF2、NOFX、SubVoice CC91/CC93 拒绝与 Pure MIDI CC91/CC93 音频忽略。
- 固定 win-x64 ABI 快照必须验证正式使用的 BASS/BASSMIDI/BASSWASAPI C 结构大小与字段偏移、pointer/function-pointer/handle 宽度、精确 LibraryImport DLL/entry point、BOOL/handle 返回宽度和 Windows x64 统一默认调用 ABI；不能只靠“真实调用没有崩溃”推断声明正确。
- Limiter 验证峰值、左右联动、release 连续性、Reset 和 block-size 不变性。
- Rendering/Playing/Buffering 活动线程在预热后使用线程分配计数器验证零托管堆分配。
- WAVE 验证 8,000、44,100、48,000、192,000 和自定义采样率，以及 RIFF/fmt/fact/data 大小、frame 对齐、上限拒绝、取消和原子发布。
- WASAPI 验证短读、underrun/Buffering、设备移除、连续 start/stop、不同 callback block 和 callback 异常边界。
- 缓存验证 exact replay 零重复编译/合成、Logical Segment 与 Pure Root 局部失效、Root checkpoint 收敛、同 Root 不做 per-Track synth、quota=0/满/写失败、损坏隔离、spool 失败、Project 关闭清理、未知文件保留和设备同格式 raw PCM 复用。
- 子进程验证 Native AOT 发布、协议版本、损坏输入、命令 ring wrap、背压、进程退出、超时、吞吐、运行时 IPC 零分配和包含 IPC 的端到端延迟。
- 原生基线验证正式 manifest schema、三个精确 hash、完整运行时版本、缺失/多余/篡改文件拒绝、开发候选隔离，以及正式发布目录确实包含被校验的 DLL 与 manifest。
