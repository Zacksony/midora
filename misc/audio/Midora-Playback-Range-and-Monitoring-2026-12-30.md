# PM｜中途起播、跳转与轨道静音：复现、归因及修复边界

[音频索引](README.md) · [已确认的规格差异](../maintenance/srs-consistency.md#实现差异) · [实测方法](#method) · [建议实施与复验](#plan) · [决策记录](#questions)

2026-12-30（本机日期）｜仓库 `435fbfe`，软件最近变更 `a68110a`。**本轮只调查和记档。以下是现版的失败证据和修复建议，不是已交付修复。** 未改 SRS、ADR，也未启动已延期的 VI-f～i。PM 编号关联原有 GAP，不重复计入该轮 25 组。

**后续记录（非下文调查基线）：** PM-02 已通过 [GP1 工程复验](../Midora-Correctness-2026-12-30/01-Monitoring-Commands.md#gp1-evidence)和[人工验收](../Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-01-result)，[ADR-AUDIO-029](Midora-Audio-Backend-Architecture-Decisions.md#gp1-handoff) 记录正式修法。[GP3 工程复验](../Midora-Correctness-2026-12-30/03-Channel-State.md#gp3-evidence)已核对原 11 个切点和相邻位置。两首实曲的弯音范围已恢复；Start、Seek 各 7,429 项通道读数与连续离线解码一致。用户已确认[02.a～c 及 eek、Cyber Night 补听](../Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-02-result)全部通过。PM-01 已完成 [GP4、GP5 映射、音色与预载合测](../Midora-Correctness-2026-12-30/05-Program-and-Projection.md#gp5-evidence)，[人工 03](../Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-03-result) 已通过；PM-03、04 已完成 [GP6 工程复验](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md#gp6-evidence)，[人工 04](../Midora-Correctness-2026-12-30/10-Acceptance.md#uat-gp-04-result) 已通过。下文保留修前异常、原符号与对照数据。

## 先看结论

| 用户看到的现象 | 结论 | 处理性质 |
|---|---|---|
| [PM-01](#pm-01) 从中间播或跳过去，控制和弯音听起来不对 | 两首都复现。最明显的差别不是弯音轮位置丢了，而是**相同位置对应的音程变了**。另有最小例证明普通 CC 和弯音值本身也可能恢复错。 | 已有缺陷，主要关联 GAP-SRS11、14、15、19。逻辑轨另有手写 CC 边界。 |
| [PM-02](#pm-02) 关闭 Mute 或 Solo 报 `command` 参数错 | 正常播放会跳过的混响、合唱控制器（CC91、93），解除过滤时却被塞进音频命令。发送端在入队前就拒绝。 | 违反 §13.12.6，独立阻塞项。可以先修，不等监听改制。 |
| [PM-03](#pm-03) 静音后，别的共享轨仍应听到这条轨写的控制 | 现版确实滤掉了这些事件；**现行规格就是如此**。用户已明确要改成静音不截断可播放非音符事件。 | 新需求，待同步规格与实现，不是对旧条文的误读。 |
| [PM-04](#pm-04) 额外发现：即使切换不报错，也可能把别轨的长音切掉 | 在滚动预备路径中，只静音一条没有当前发音的轨，也能让另一条独立轨的持续音消失。逻辑轨亦复现。 | 违反 §13.10.6、§13.10.8、§13.10.10 和 INV-060；只放行 CC 或修正入队都不能解决。 |

**三个动作不能混为一谈。** 跳转是从新位置冷启动，不补此前的 Note On；解除静音也不追播此前错过的 Note On；但调另一轨的 M/S 时，一直可听的轨不是重新起播，不能因此掐断它。以上均不要求中途启动复原旧音的采样相位、混响或尾音。

<a id="method"></a>

## 怎样区分丢事件、顺序错和合成器状态错

**输入。** 桌面 Release 同目录的 .NET 程序集和 `audio-worker` 下配套原生库。用 [MidiProjectImportService.ImportFile](../../src/midora-core/Midora.Application/MidiProjectStreamingImportService.cs) 导入指定文件，每次只用对应的一份音色，不复用用户设置。

| MIDI / SF2（只读） | TPQN | 结束 Tick | 纯 MIDI 轨 / Root |
|---|---:|---:|---:|
| eek.mid / gm dls remastered version 2.1 alternative.sf2 | 96 | 16,896 | 10 / 9 |
| cyber-night.mid / i2D4BM-NoFx.sf2 | 192 | 86,016 | 47 / 16 |

**复测入口。** 在仓库根以 `dotnet fsi --nologo --readline- --quiet`（SDK 10.0.404，.NET 10.0.16）读取标准输入，用 Roslyn 在内存加载临时探针，隔离运行目录。不是新增常驻测试命令。以下为复现步骤和断言，后续应收进静默测试。未启动 UI、真实 Worker 子进程或 WASAPI；没有录音、回写样本、另存工程或生成音频文件。

1. 用真实 `ProjectCompilationSession`、`PlaybackController`，仅替换设备后端为可控的帧位置和计划接收器。48 kHz，立体声，`BassMidiRendererSettings(256, 256)`，BASS 解码设备 0，NOFX。分页计划走实际 `MidiRenderEventStreamProducer` 和描述符；直接读取流的状态时关 Master limiter，PM-04 滚动对照单独打开。
2. 从 0 连续解码，取 `TempoSampleMap.TickToSampleFrame(T, 0, 48000)` 所在帧；另起一次 `Start(T)` 拉取首帧，另一路 `Start(0) → 推进后端报告位置 → Seek(T)`。逐条比较后两者首帧的消息、顺序与来源；比较从头与截入时 BASSMIDI 各物理 Unit 的单通道状态。**读到的是处理 T 自身事件后的值**，关掉前瞻后，内部虽可预取同一事件间隔的音频块，但在下一事件帧前停下。另查 T 之前的恢复序列和 T 当刻的原始事件；同帧多 Tick 须按正式调度，不把帧当成 Tick。
3. 通过 `BASS_MIDI_StreamGetEvent` 查询 Program、Channel Pressure、弯音及范围、鼓模式、微调/粗调、Bank 两分量、调制、音量、声像、表情、延音、截止、共振、Release、Attack、Decay 共 19 项。PB 数值按 MIDI 原始 0～16383 报告，中心 8192。**这不是全部控制器，也不是基于响度猜状态。**
4. 监听实验冻结消费位置，截取控制器实际提交的命令，交由新建的真实共享控制区入队、读回比对。滚动实验另测实际渲染类。故能判断入队前错误和指定路径的渲染后果，不能断言每台设备、每个缓存分支都走了该路径。

<a id="pm-01"></a>

## PM-01｜从中间听，弯音轮没变，弯音范围变了

### 两首真实样本

全部轨可听。11 个起点的直接起播与播放中 Seek **首帧事件序列逐条相同**。与从头连续解码比较，141 个“通道 × 起点”中有 77 个不一致，19 项里实际差异都落在弯音范围。不要将此计数外推到整首所有 Tick 或所有 CC。

| 样本及 T | 范围异常通道数 | Ch.1 从头 → 截入（半音） | Ch.1 PB 原值（两边相同） |
|---|---:|---:|---:|
| eek：1、768、5,632、10,101、15,555 | 每次 9 / 9 | 12 → 2 | 8,478 |
| Cyber Night：1 | 0 / 16 | 2 → 2 | 8,192 |
| 同上：768 | 0 / 16 | 48 → 48 | 8,192 |
| 同上：769 | 2 / 16 | 48 → 2 | 8,192 |
| 同上：26,112 | 6 / 16 | 48 → 2 | 10,892 |
| 同上：40,000 | 12 / 16 | 48 → 2 | 4 |
| 同上：78,000 | 12 / 16 | 48 → 2 | 727 |

以 Cyber Night 的 Ch.1 为例：CC101=0、CC100=0 先选中“弯音范围”（RPN 0），CC6=48 才表示写 48 半音。这组原始消息在 Tick 768。恰从 768 播，会执行原消息；晚一个 Tick，从历史恢复却变成 **CC6=48 → … → CC100=0 → CC101=0**，先写值再选择，合成器仍是 2。Tick 78,000 先恢复 PB 754，再按原消息变成 727；音量、声像、表情同为 107、113、127。只核对“弯音消息有且相等”会漏掉这个错误。

**因果对照。** 取首帧 Ch.1 的非音符序列，在独立解码流上只把第一条 CC6 移到最后一对选择器之后，未改值、没补 CC38。eek 5,632 从 2 回到 12；Cyber Night 769、26,112、78,000 从 2 回到 48；768 原本就为 48。只证明这几处因果，**不是正式修法**。例如先写两个不同参数再解除选择，末一对 CC100/101 只表示“已解除”，把所有 CC6 排到它后面仍错误。

### 普通 CC、PB 和逻辑轨不是一概失败

以下为合成工程，TPQN 480，T=120。对照从头、直接开始和播放中跳转。没有特别标注时，后两者一致。

| 输入 | 从头到 T | 从 T 播 / 跳到 T | 判定 |
|---|---|---|---|
| 纯 MIDI：写 CC7/10/11/1/64 和 PB，无后续重置 | 84 / 39 / 42 / 23 / 127，PB 12288 | 相同 | 普通独立值基线通过 |
| 先有 PB 12288，25 处 CC121 重置，未再写 PB | PB 8192 | PB **12288** | 旧值被错误复活 |
| 同上，30/40/45 重写 CC11=58、CC1=44、CC64=127，50 再写 PB 10240 | 58 / 44 / 127，PB 10240 | **127 / 0 / 0**，PB 10240 | 历史重置被排到新 CC 后；7、10 仍为 84、39，不能简单清空所有字段 |
| 同 Root，选择器和数据分轨，写 RPN 0=12 | 12 | **2** | 即使跨轨末值都找到，组合仍错 |
| Channel Pressure=77 | 77 | **0** | GAP-SRS15；不等于应恢复过去的单键压力 |
| 共享 Fixed / Auto：控制轨写 CC7/10/11、PB，音符轨另存 | 81 / 30 / 47，PB 11008 | 相同 | 跨轨取历史本身并非全坏 |
| 逻辑模板普通 CC、PB，逐音符隔离关 / 开 | 同第一行 | 相同 | 两种均通过 |
| 模板使用专用 Pitch Bend Range=12 / 改用独立 CC101、100、6、38 写入 | 各为 12 | 专用 **12**，手写 **2** | 后者还会被另一组默认范围 2 覆盖 |
| 逻辑参数 Step 覆盖 CC11 或 PB：0 为 60，70 改 35；另一组 120 正好改 82 | 35 或 PB 8227；当刻改写得 82 或 PB 8274 | 相同 | 验证普通映射与 T 自身写入；另测共享 Usage 和隔离的 CC11 正常 |

另有三个区分条件：

- 把 CC101/100、6/38 分在两轨，写范围 12，Tick 11 处 PB 10240、13 处 CC121，15 处连续 16,417 条 CC1（依次 0～127 循环，最后为 32）跨过检查点，18 处写 CC11=41，19 处通道压力 73。从头 / 跳转读到的（范围、PB、调制、表情、压力）分别为 **(12,8192,32,41,73)** / **(2,10240,0,127,0)**。表情写在本轨或另轨、常驻或分页结果一致。另去掉重置和 18 处表情写入，PB、调制和表情一致，范围与压力仍错。
- A 段 [0,80) 写入，B 段从 79 开始延续共享 Root，T 仍保有 A 的值；改从 81 开始则回到新生命周期基线。不能只取起点仍活动的段，也不能跨断开的区间继承。
- 逻辑参数一直保持 60，模板随后写 20：从头、截入、跳转都变成 20（PB 8212），不符合保持 60（PB 8252）的目标。这是上游 GAP-SRS05，不是多一次 Seek 才发生的错误。模板显式写 CC121/91/93 的对照在编译即被拒绝（MIDORA1255、1242），不能拿它们当可播放逻辑样本。

### 根因和修复位置

[SeekCore](../../src/midora-core/Midora.Playback/PlaybackController.cs) 走 Restart 和[新范围准备](../../src/midora-core/Midora.Playback/PlaybackController.Preparation.cs)，两者共用 [CompileForPlayback](../../src/midora-core/Midora.Playback/ProjectCompilationSession.cs)。偏差在产生范围消息时已经存在，不需要设备、蓝牙、界面或音色库故障才能复现。

- [SemanticTargetForMessage / ApplyRange](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs)、[GetStateAt](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs)、[AppendRootRangeState / RestoreCategory](../../src/midora-core/Midora.Compiler/PureMidiRangeBoundaries.cs)：分轨对独立目标记末值，再按类别和目标号输出，能恢复互不影响的旋钮，却丢掉选择器、数据、重置分界之间的关系。逻辑高级目标有自己的展开路径；需另补独立 CC 与高级目标竞争时的有效状态，不能把用户写的原始点改成高级源对象。
- [现有 Cyber Night 测试](../../src/midora-audio/Midora.Audio.Bass.Tests/CyberNightStateDiagnosticsTests.cs)和[早先的跨轨恢复记录](Midora-Cross-Track-Range-State-Restore-Requirement-Trace.md)能检查来源、目标末值或是否发声，不能证明接收器按序执行后等价。保留这些用例；把“每个目标键至多一条”的断言限定在独立值，不能禁止多个参数重复使用 CC6。另加合成器状态和后续写入断言。

<a id="pm-02"></a>

## PM-02｜解除过滤为什么报 command，而正常起播没问题

原文：`The audio worker MIDI command payload is invalid. (Parameter 'command')`。这是一个可以在**不启动子进程**时稳定复现的发送端错误，并非必须靠设备故障、负载高或共享内存读写竞争才会发生。

### 失败矩阵

从 0 播，固定在 T 对应的消费帧，对每条轨单独打开再关闭 Mute；另选一条轨打开再关闭 Solo。每次失败后，只在测试接收器剔除 CC91/93 再调用同一个解除动作，检查是否可完整入队、逐条读回。

| 样本 / T | 解除 Mute 失败 / 尝试 | 解除 Solo | 失败批次特征 |
|---|---:|---|---|
| eek：0、1、5,632、16,895 | 每处 0 / 10 | 每处通过 | 阴性对照 |
| Cyber Night：0 | 0 / 47 | 通过，46 条 | 起点没有历史恢复 |
| 同上：1、26,112、78,000 | 每处 16 / 47 | 每处失败，392 条中有 32 条 CC91/93 | 逐轨失败批次各有两条 |
| 同上：86,015 | 1 / 47 | 失败，68 条中有 2 条 | 随当时仍活动的来源改变 |

Cyber Night 合计 49 / 235 次解除 Mute 失败。T=78,000 可用 `CC 1-1` 直接复现；`CC 1-2`、`NOTE 1` 单轨解除不报这个错误。只 Solo `NOTE 1` 再取消会让多条控制轨一起回来，从而报错。**看的是重新可听的来源，不是用户按的是哪个按钮。** 所有上述失败在仅剔除这两类消息的对照中均通过了原校验；没有证明之后的声音正确。

**最小复现。** TPQN 480，两个共享 Root 成员，控制轨在 10 写 CC11=43，40 写 CC91=40（或 41 写 CC93=36）；另一轨有长音。帧 6000 / Tick 120 解除。CC91 单独、CC93 单独、两者并存、值均为 0 均失败；只保留 CC11 成功。即使两条首次用户写入都放在 150，120 截入也能收到自动建立的 0 值而失败。不能让用户靠把 Send 值调到 0 来规避。

- 组 Mute、批量替换、Reset All、控制器已经处于 Buffering 的用例也失败。只恢复正常逻辑轨通过；**取消逻辑轨 Solo** 若连带启用上述 MIDI 轨则失败。不能概括为逻辑模板也合法产生 CC91/93。
- 协议 v10 命令环为 1,024 项。对照生成 1,053 条禁用命令触发的是容量不足，不是这条参数异常；392 条已足够复现原错。大批量溢出应另测，不能用扩容、重试或分批裸写解决参数错误。

### 两条投影分叉

1. [常规计划](../../src/midora-core/Midora.Playback/MidiRenderPlanAdapter.cs)的 `IsSupportedByInitialReleaseAudioProjection` 与[分页投影](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.cs)执行 NOFX 边界。Pure MIDI 源和 canonical 允许有这两个 CC，正式 BASSMIDI 合成不执行。
2. [桌面监听入口](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs)调用 `ReplaceMonitoringStates`。[ApplyMonitoringChange](../../src/midora-core/Midora.Playback/PlaybackController.cs)在 Playing 或 Buffering 用首个未消费帧求 Tick，求新增可听来源，调用范围编译、取 `EnumerateRangeRestores`。按来源筛出、重新路由到活动 Unit 后直接 `WithChannel → MidiMonitoringCommand.Send`，**绕过了常规音频投影**。
3. [持久会话](../../src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerSession.cs)送到 [SharedAudioWorkerControl](../../src/midora-audio/Midora.Audio/SharedAudioWorkerControl.cs)；`ValidateMonitoringCommandForWrite` 明确拒绝这两个 CC，批次写入前就抛出原错。没有证据说明子进程因此崩溃。

**应先独立修。** 在仍知道来源、角色和消息种类的地方共用音频投影规则，保留合法 Pure MIDI 源、canonical、SMF 和其他消息相对顺序；别放宽 IPC 读写校验或让合成器误收，别吞掉真正无效的逻辑消息。只剩开关时仍提交开关。先整体校验、容量预检，失败时 UI、控制器、事件需求和 Worker 不可半切换。危险批次需原子替换或明确拒绝。未来改变 PM-03 后仍保留这道边界，用于必要的冷启动与其他命令入口。

<a id="pm-03"></a>

## PM-03｜静音音符，不截断原有的非音符控制

**用户原话（本轮）：**

> 即使轨道被 Mute，或因 Solo 被间接 Mute，也应传非音符事件。
> 例如，两个共享的MIDI轨道，第一个被Mute，第二个轨没被Mute，第二个轨在播放时应该仍然感知第一个轨道的非音符事件。不然禁用启用Mute时的听感会不一样，不好。

这是已提出的**新行为**。旧 §13.10.4 明列禁止，§13.10.10 和 §23.13.3 按仍可听来源恢复。以下同时列出现状和目标；没有按旧规格否决新需求。

### 实际影响

Cyber Night，T=78,000，Ch.1，起播前设置 M/S。单独比较传入合成器的控制，不把 PM-01 的弯音范围错误算成静音效果。

| 设置 | CC7 音量 | CC10 声像 | PB | 共振读数 |
|---|---:|---:|---:|---:|
| 全部可听 | 107 | 113 | 727 | 77 |
| Mute CC 1-1 | 107 | 64 | 8192 | 0 |
| Mute CC 1-2 | 100 | 113 | 727 | 77 |
| Solo NOTE 1 | 100 | 64 | 8192 | 64 |

第三行即使首帧事件总数仍为 358，音量也已回到默认。新目标是后面三行与第一行**控制状态相同**，并同时修复 PM-01 的范围；并非必须听见相同的音符。

### PM-01 与 PM-03 相交：相同内容、不同存储路径，静音下结果不同

合成 A、B 共享同一通道，B 在 60 写 20，A 在 70 写 35。起播前静音 A，或只 Solo B，两种结果相同。另做 PB 组和独立 Unit 负对照。T=120，直接从 120 播和 Seek 到 120 分别测。

| 输入与实际执行路径 | 全开，连续 / 截入 | 静音 A 后连续 | 同样静音后截入 | 按新要求均应为 |
|---|---:|---:|---:|---:|
| Fixed / Auto，共享，常驻小工程 CC11 | 35 / 35 | 20 | **127** | 35 |
| 同一数据转 Content Pack 分页，CC11 | 35 / 35 | 20 | 20 | 35 |
| Fixed / Auto，共享，常驻 PB | 10240 / 10240 | 10112 | **8192** | 10240 |
| 同一数据转分页，PB | 10240 / 10240 | 10112 | 10112 | 10240 |
| 共享 Usage，模板写 20，A 映射到 35 | 35 / 35 | 20 | **127** | 35 |
| 共享 Usage，模板 PB +20，A 映射到 +35 | 8227 / 8227 | 8212 | **8192** | 8227 |

**两个错误层次。** 即便按旧规则，20 也不该因 Seek 变成 127。常驻路径在全体来源里已只留下 A 的 35，合成时再按来源关掉它，B 的 20 已找不回来；分页路径可在查历史前排除 A（实测 canonical 仍为 35，带需求查询返回 20）。逻辑轨恢复组同样只剩 A。新规则下不应再做一次“仅可听来源”的恢复，应自始至终保留两轨有序控制流。

逻辑组的具体构造：同一 Usage，触发 Tick 分别 0、40，模板相对 20 写 20，A 的 Step 更新在 70 覆盖为 35；PB 组用同样的偏移。启用逐音符隔离后 B 在自己的 Unit 上始终读到 20；纯 MIDI 改用不同 Root、独立 Unit 也一样。**只在已有的共享执行边界内相互影响**，不能把所有同名乐器或同 Channel 数字的轨道广播到一起。

### 应当拆开的三种判断

1. **音符事件保持原样。** 本轮不改 Note On、Note Off（含速度为 0 的 Note On）的过滤、配对或释放规则，不新增跨轨关音追踪。组 Solo、轨 Solo 与 Mute 的优先级继续按 §13.10.2 执行。见 [Q-PM01](#q-pm01)。
2. **哪些控制仍然有效。** 保留所有参与主播放来源的正式非音符流，包括初始值、恢复、普通 CC、Bank/PC、PB、RPN/NRPN、通道压力、逻辑参数及实例产生的映射结果、已准入的 Part Mode。连续播放与截入应等价，不是先删一轨再补几个合成器默认值。禁止扩大至被排除的源、无效窗口、任意 SysEx/Meta 或合成端 NOFX 所排除的消息；单键压力不追历史。按 [Q-PM02 A](#q-pm02)，即使来源被静音，用户写入的 CC120/123 也在原 Tick 正常执行；中途起播或跳转不补放过去的清音命令。监听器仍不得为清理单轨擅发全通道清音命令。
3. **是否需要解码或合成。** 有效状态不等于一定传一份冗余 IPC。全静音 Unit、精确 PCM 已覆盖的片段仍允许按合同省工作，前提是没有可观察的状态和命令遗漏，再进入合成时能在正确边界恢复。不可为一个静音成员漏掉仍在发声的共享通道的控制。

对应检查点：[源需求和 owner](../../src/midora-audio/Midora.Audio/MidiRenderEventStream.cs) → [QueryAudioWindow 与起点历史](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs) → [窗口投影](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.cs)及[滚动游标](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.RollingReader.cs) → [ShouldSubmitScheduledEvent、UpdateOwnerAudibility 与缓存旁路](../../src/midora-audio/Midora.Audio.Bass/Internals/BassMidiPort.cs)。只改最后一道开关，会放行已经拿到的事件，却无法找回上游根本没读取的页或恢复组。

### 复现记录：音符关音与控制器清音的区别

在共享 Root 上分别启动全开、Mute B、只 Solo A。A 在 10 发原始 Note On，B 在 120 发同 key 的原始 Note Off（另测 Note On 速度 0）。T=150 时 BASS 活动音符数依次 **0、1、1**。再将 B 改为 120 处的 CC123 或 CC120，A 改成长音，结果仍是 **0、1、1**。另测静音 B 时 B 的踏板、Channel Pressure、XG 模式控制均被挡下。后两种 CC 不是普通音符终点；不能按“看起来能关音”一概归类。

上述 Note On/Off 对照只保留为调查证据，不是本轮改动或新增验收项（[Q-PM01 不适用](#q-pm01)）。CC120/123 属非音符控制，纳入 [Q-PM02 A](#q-pm02)。

<a id="pm-04"></a>

## PM-04｜另轨无声也能打断长音

**不用 CC91/93 就能复现。** 仍用第一个 SF2。开始、从头静音 B、在 Tick 120 才静音 B 三种方式，前两种是对照。第三种拿真实控制器的批次，经事件流需求切换（有分页时）及真实 `RollingPreparationRenderSource.TryResetForMonitoringColdStart`，将渲染位置锁到第 6,000 帧。开启 limiter，跳过切换后的 1,200 帧，统计双声道 [7,200,14,400) 的 RMS，避免把短淡入算成断音。

| A 始终发声；切换对象 B | 不切换 | 从头静音 B | 中途静音 B |
|---|---:|---:|---:|
| MIDI，Fixed 共享 / Auto 共享 / 独立 Root，B 只有未来 CC；常驻和分页均测 | 0.001562426 | 0.001562426 | **0** |
| MIDI A + 逻辑 B，B 尚未起音 | 0.001562426 | 0.001562426 | **0** |
| 逻辑 A + 逻辑 B，独立或共享 Usage，B 尚未起音；另测 A 开逐音符隔离 | 0.004197565 | 0.004197565 | **0** |
| 共享 Usage，两个不同 key 同时发声 | 0.005618468 | 0.004197565 | **0** |
| 分页共享 Root，两个不同 key 同时发声 | 0.002357405 | 0.001562426 | **0** |

MIDI A：Tick 1，key 69、Gate 800；10/12/15 依次写 CC11=43、CC7=66、PB=10240。无发音的 MIDI B 只有 500 处 CC1。逻辑 A 为 0 处 Gate 480 的触发音，模板音至 400，B 的未来触发音在 500。另测独立 MIDI 的底层重置路径，未操作的 A 活动按键 1 → 0，CC7/11 从 66/43 变成 100/127，PB 从 10240 变为 8192。不是单纯停设备多等了几毫秒。

### 为什么只发一条禁用命令也会断

- 主播放默认[准备方式](../../src/midora-core/Midora.Playback/PlaybackController.Preparation.cs)经[子进程后端](../../src/midora-core/Midora.Playback.BassWasapi/BassWasapiChildPlaybackBackend.cs)启用滚动预备。[Worker.RunPlayback](../../src/midora-audio/Midora.Audio.Bass.Worker/Program.cs)在有滚动源或事件流描述符时取实际输出边界，撤销端点已排队的旧未来、暂停生产、重置 ring，再切代。撤销旧未来是必要保护，不应直接删除。
- [滚动源](../../src/midora-audio/Midora.Audio.Bass/RollingPreparationRenderSource.cs)调用底层的 [SeekForMonitoringColdStart](../../src/midora-audio/Midora.Audio.Bass/Internals/BassMidiPort.cs)。这里逐个重置**所有** Unit，发送 NOTESOFF、SOUNDOFF、RESET，丢弃预取并重新定位。控制器只给“新启用”的来源发送恢复，单纯关闭 B 并不会给 A 补状态；即使补齐控制，也不能还原 A 正在发声的样本。上述实验故意让计算位置与实际重置位置完全相同，排除位置误差。
- [MonitoringNoteBalance.Read](../../src/midora-core/Midora.Playback/PlaybackController.cs)按轨统计常驻和逻辑消息，未涵盖分页纯 MIDI 的全部实际按键；它也不是实际提交与踏板释放的履历。分页两音对照中只拿到禁用 B，没拿到该音的精确 Off。**只把全局重置去掉会留下另一种错误**。现有全局重置在旧预取已推进时还承担消除“未来已经按下的音”的职责。

### 对照：修好全局误停后仍需验证什么

下列均为实际控制器命令加底层重置的隔离实验，**不是实机端点测量**。

| 边界 | 复现与结果 | 说明 |
|---|---|---|
| 恢复位置 | CC11 在 40/110/130 依次为 36/73/51。控制器收到的消费位置固定在 120，解除静音生成 73。模拟实际切换在 100/120/140，读到 73/73/73；连续参考是 **36/73/51**。推进到帧 7,600 时最后一组仍为 73。常驻、分页相同。 | 实验刻意设置 ±1,000 帧差。回调已取走、端点已播到、生产预取到不是同一位置。事件页从较早处准备只保证不漏页，不会重算按旧位置取出的恢复值。未测具体设备偏差概率。 |
| 跨轨先后 | 同 Root 三轨，C 在 30 写 CC7=75，另两轨分别在 60 写 CC121、70 写 CC11=35。只 Solo C，120 时取消。交换后两条控制的所属轨，保持不同 Tick 不动。连续均为 75/35，解除后分别是 **100/35、100/127**；常驻、分页相同。 | 始终可听的 C 没得到恢复。控制器按新启用来源分桶再按 ID 发包，能再次打乱时间依赖。直接跳转对照两版均为 75/127，另有 PM-01；不能靠碰巧正确的轨序修复。 |
| 模式恢复 | 单独的 XG Part Mode 在 Tick 10 或 119 设鼓，120 处连续和跳转均读到鼓，从静音恢复却是**旋律**。改在 120 写则当刻正确；121 写则稍后正确。 | 现有 [MidiMonitoringCommand](../../src/midora-audio/Midora.Audio/MidiMonitoringCommand.cs) 只有来源开关和普通 MIDI，不携带正式的有类型 Part Mode；只遍历普通恢复事件不够。实测 XG，GS 同入口须复测，未据此宣称两者全部组合已验证。 |

主端 [EnqueueMonitoringCommands](../../src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerSession.cs) 取 `PositionFrame − ActualDeviceBufferFrameCount`（下限 0）作为事件代预备下界；Worker 在收集合并命令后通过 `StopAndResetBufferedOutput` 取最终边界。**未来建议**：分开“提前准备哪些事件”和“最终在哪一帧生效”；以同一次确认的边界裁剪恢复、活动音、首批事件、缓存和旧未来，不能从预备下界或 UI 指针直接提交状态。

<a id="plan"></a>

## 建议怎么修、按什么验收

与 GAP-SRS 合并后的排期建议见 [GP 总表](../Midora-Correctness-2026-12-30/README.md#order)：P1 → GP1，P2 → GP2～5，P3 / P4 → GP6。下文保留调查时的分工和对照，人工验收按 [UAT-GP](../Midora-Correctness-2026-12-30/10-Acceptance.md) 执行。

只建议以下顺序，不代表已排期或同意改动 ABI。输入始终为当前项目修订、正式编译范围、已冻结的来源/分配/顺序及本次监听请求；输出为带来源的有效恢复序列、与实际切换帧一致的事件代和音频，或可定位的失败。**不从 Project 在播放器重译，不改音乐源、工程格式、普通 MIDI 原序或导出选轨。** 修正 canonical 的恢复结果自然也要复核范围导出和离线渲染；不能让监听状态参与两者。

| 顺序 / 规模（估计） | 动手边界 | 不可省的门 |
|---|---|---|
| P1 · 小，先解 PM-02 | 统一合法 Pure MIDI 的 NOFX 音频投影；不先重构 Worker | 真实共享区写读，恢复/批量/拒绝原子性；非法 payload 仍拒绝。 |
| P2 · 大，PM-01 | 编译器提供按有效执行域有序求值的状态与恢复组。先通重置、参数和压力，再核对音色与逻辑映射。 | 前缀参考与有界查询一致；常驻、分页、增量、区间边界、后续第一笔写入一致。 |
| P3 · 中到大，PM-03 | 先对齐规格；只调整非音符状态传递和相应 PCM 需求，沿用音符过滤逻辑。先验起播、跳转及回绕，再接动态切换。 | 初始 M/S、同源交错、显式 CC120/123、活动与断开生命周期、合法模式及隔离；不接受只改最后一级。 |
| P4 · 最大风险，PM-04 | 以真实边界和来源为单位做切换原子性及连续性原型，先证明能保住不受影响的音，再决定 Worker 交接协议。 | 同时核对持续音、状态、预取内容、原生流、端点和缓存。与 [VI-f1/f2](../Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#monitor) 共用约束，不借此恢复其延期的响应速度目标。 |

### 技术方案和不能省掉的代价

**P2：把恢复做成有上下文的编译结果，不是重放整曲。** 以真实 Root/Usage、连通区间、有效 Unit 生命周期为界，合并正式顺序；保留已采用音色和待用 Bank、参数选择及有效数据、重置影响、普通控制、压力、模式和各自在来源中的位置。先产生 T 之前的最小充分恢复组，再执行 T 的原消息一次。不要逐号补零、猜增减步幅、重放过去的 CC120/123 或擅自重置选择。可确定的分量要恢复；仍无法确定的残余影响按 §12.4.3 每 Root 一条 Info。与 GAP-SRS09～12、14～15、19 联动，区分 GAP-SRS05/07/08/16～18 的上游映射与合法性；SMF 的承载轨不改真实来源。

候选实现是在正式合并顺序上做稀疏检查点，记录依赖和值的增量或共享快照，间隔不超过 16,384 条通道事件。注意一轨的 CC6 可能依赖另一轨的选择器，不能先把各轨压到只剩末值。避免每页复制全参数表；按内容、顺序、生命周期及入出状态失效，局部重编译到收敛。复测冷查询、反复跳转、常驻内存和临时存储上限。逐次从 0 扫到 T 只适合作为测试参考，不满足正式有界要求。

**P3/P4：保留音符处理，分开非音符状态恢复和监听切换。** 恢复组按执行域一次成形，不按新启用 Track 分桶拼接。已连续生效的控制不要解除时重复触发。确需冷启动时覆盖相关域全部必要状态和模式，路由回播放计划的实际 Unit。按命令代次冻结修订、有效集合和真正生效点，先准备可撤销候选；发布前被取代可丢弃，发布后失败必须有界恢复或显式失败。回调不查项目、不编译、不读盘、不分配。

- **不受影响的 Unit**：先验证保留其原生连续状态、复用从切换帧至既有预取位置的独立 raw PCM 并在原生产位置续接，或采用能证明等价的有界方案。不是把已推进到未来的合成器直接当成过去的状态，也不能从已混合、已限幅的 PCM 中减去单轨。预取跨度 × Unit 数的开销要先估算和设硬上限，不容许给每个 Unit 复制整段曲子。
- **受影响的共享 Unit**：仍用一个合并流。PM-04 检查的是切换时误重置其他来源的问题，不改写音符事件的归属、配对或关音时刻。现行 §13.10.10 的受控 Buffering 和限定域冷启动只是无法安全恢复时的兜底，不能默认为每次全局重置。若解决误停必须改动音符事件处理，另案讨论。
- **缓存与锁**：继续执行命中免查、混合命中只供给缺失域、失效后当代不回旧 PCM、追加式代次切换、Reader 与 Seek 同锁、Seek 下界持续有效、Stop 抢占、旧代和未完成物不发布。全局 Master/Limiter 只能执行一次，按正式前瞻边界验证。评估 [Unit key](../../src/midora-audio/Midora.Audio/MidiUnitPcmCacheKey.cs)、[Span key](../../src/midora-audio/Midora.Audio/PlaybackSpanCacheKey.cs) 的算法版本和恢复上下文；同一输入和监听掩码在新旧语义可能不同，不能直接命中旧结果。当前[分页计划不进整段 Span staging](../../src/midora-audio/Midora.Audio.Bass/PlaybackSpanCacheStaging.cs)，不等于没有 Unit 缓存风险。**本轮未测冷热缓存收益，也没有清除任何用户缓存。**

### 未来验收，不是本轮通过记录

1. **PM-T01 / 02**：重跑本页 11 个点及前后各 1 Tick，首个代表音用截入后同条件新起音对照，不用截入前尾音判错。跨轨/跨页拆写 RPN、NRPN、仅写高位、解除与续写、相对命令、CC121 前后、Bank 与 PC、压力和模式；同时断言正确值、顺序、来源及重复次数，不能只断言非静音。全量 / 增量、分页 / 常驻、同 Tick 多事件、多 Tick 同帧、空范围、段裁剪、断开重用、Pre-Roll 都应一致。
2. **PM-T03**：两首逐轨、组合 M/S、组 M/S、Reset All、批量、Buffering、Tick 0 / 首帧 / 终点；对照合法 FX、确实非法消息、环满及 Stop 抢占。验证可见开关、消费状态与实际输出一致，零半提交、零旧代泄漏。回查纯 MIDI 导出的 CC91/93 与用户原值。
3. **PM-T04**：固定同一组可听音符，移动控制到静音成员，比较从头、起播前设置、跳转、播放中切换和解除。验证踏板、GS/XG、逻辑共享与隔离、组叠加、全静音后再启用。显式 CC120/123 应在原 Tick 执行一次，起播或跳转到其后不再补发；不得污染独立 Unit。
4. **PM-T05**：带真实输出边界的 Worker、冷热两级缓存、无滚动/仅事件流/滚动、快速反向切换与 Buffering 交错、接近自然终点；测未操作轨的长音、状态与新音，不只看进度继续跑。保留 16～400 轨负载、起播/切换延迟、资源上限、回调零分配和恢复水位。实窗、实机、外部样本须另获当次授权。**本轮未做这一层，未判定硬件发生率。**

### 规格与历史衔接清单

- PM-01：按 [§12.4.3～4、§12.10.4、§12.25.3](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) 与 [§13.7～8](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 修正；独立输入与高级目标见 [§8.56～57](../Midora-SRS-Initial-Release-v0.1/08-SubVoice-and-MIDI-Event-Editing.md)。保持 §23.7.5 的 SMF 归属与监听来源分离。
- PM-02、04：§13.10、13.12.6～7、13.17、13.19、13.30；[INV-016、050～053、060、065、067～071、073、087](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md#221-跨系统不变量)。调整交接前复核 [ADR-CORE-006、029](../compiler/Midora-Core-Architecture-Decisions.md) 及 [ADR-AUDIO-005、012、016～019、021～022](Midora-Audio-Backend-Architecture-Decisions.md)。保留历史决定和取代关系，不以旧协议的示例为现行 ABI。
- PM-03：按 [§21.4 变更控制](../Midora-SRS-Initial-Release-v0.1/21-Initial-Release-Scope-Boundaries-and-Change-Control.md#214-范围变更规则) 及[长期授权](../../AGENTS.md#1-事实来源与语言)，在 [GP6a](../Midora-Correctness-2026-12-30/06-Live-Monitoring.md#gp6a) 实施时同步已确认的范围。主定义放 §13.10，校正 §13.10.4～13.10.10、13.12.2、[§23.4.3、23.13.3](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md)，核对 §12.6.2、13.19.10～13、[§24.9](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、文控、主题索引、INV-011/060/070/087 和 VI-f 接续条件。监听仍只属运行时；开关仅按 §16.7.5 显式保存至独立 presentation，不进入音乐源、Undo、Modified 或 canonical。§13.24.2 显式 Segment 预览保持独立。

<a id="questions"></a>

## 决策记录（第一轮）

Q-PM01 不适用，Q-PM02 选 A。本轮无待答项。下列原问题与备选方案仅供追溯。

<a id="q-pm01"></a>

### Q-PM01｜静音时，跨轨的关音跟谁走？

**场景。** A 和 B 共用一个通道。A 负责按下，B 负责松开。若只听 A，还要不要按 B 写的时间松开？反过来，B 在 10 先按下、A 在 20 又按下同音高，A 在 120 发关音、B 在 240 发关音。全开时按通道 FIFO，120 释放 B 的先发音，240 才释放 A。静音 B 后，常驻和分页实测 A 都在 120 就停了。注意这里说的是纯 MIDI 有序消息，不改变导入时源 MTrk 内的音符配对。

- **A（建议）：** 尽量保持全开时每个起音实际得到的结束时刻。按原通道 FIFO 确定关音对应哪个起音，再按该起音是否实际发声处理。第一例仍要松开 A；第二例 120 不误杀 A，240 再松。要跟踪被抑制或已提前清理的起音，成本更高。原始无配对消息继续保留，不能借监听改写 canonical。
- **B：** 先按所在轨过滤两端，再让剩余音符消息配对。符合把每条轨当独立消息开关的直觉；第一例可能延音至清理，第二例 A 提前停。若选此项，需明确共享监听的例外和硬终点保护。

**用户回答：** Q-PM01 不适用。不要管音符事件

**确认状态：** 不适用，不选择 A 或 B。不调整音符事件处理，也不把跨轨 Note On/Off 配对列为本轮验收项。

<a id="q-pm02"></a>

### Q-PM02｜静音轨原本写的“让整个通道停下”也照发吗？

**场景。** A 仍在拉长音，静音的 B 在 120 明确写了 CC120（立即清音）或 CC123（全部关音，受踏板等状态影响）。这两者不是单音 Note Off，却会影响 A。不是问系统为了静音额外发的消息；后者仍禁止误杀其他来源。

- **A（建议，按本轮“非音符照传”的字面范围）：** 在原时间照常执行，保留作品的停顿。静音 B 并不屏蔽它写的共享通道命令。中途起播不补放过去的清音命令。
- **B：** 仅将静音来源显式写的这两类清音命令排除，其他可播放非音符照常。这样 A 可以继续，但切换监听会改变原有停顿；必须与系统硬终点清理区分。

**用户回答：** A

**确认状态：** 已确认 A。静音来源显式写入的 CC120/123 按原时间执行，不补发历史清音命令，也不授权监听器额外清音。
