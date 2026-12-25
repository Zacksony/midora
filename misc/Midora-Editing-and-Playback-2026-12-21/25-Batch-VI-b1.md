# 25｜VI-b1：自然播完与主动打断

2026-12-25 · [工作台](README.md) · [任务](17-Batch-VI-Implementation-Plan.md#end) · [决定 03、12](18-Batch-VI-Decisions.md#q-aud03) · [验证 S3 / M3](19-Batch-VI-Verification.md#stop)

**采用结论：** 按 Q-AUD03 A，已在本机 48 kHz 输出上通过末帧交付和端点排尽验证。自然播完比旧版晚报告约 70 ms，是在等本来仍排队的有效内容，不是给所有操作加了延时。主动 Stop 不等该边界。未做物理回录，不据此承诺所有驱动或扬声器的表现。

**读数入口：** [正式结果、打断和故障](#tail-evidence) · [20/5 ms 起播仍会欠载](#first-block) · [监听回退多读 960 帧](#rewind-check) · [10 分钟实窗](#window-end) · [复算步骤](../../eng/Testing/PlaybackBaseline.md#endpoint-drain)。

## 1. 需求追踪

- **输入：** 同一任务当前有效的 sample-domain 计划、实际设备格式、生产者完成、ring 绝对坐标、每次回调的设备请求数及真实内容数、设备排队估计，以及有序的 Stop、监听、预览计划与设备失效通知。沿用 [§13](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 和 [§19.10](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md)。
- **输出：** 只有同代最终有效帧完整提交、端点可观察前沿经过其排他终点，才允许自然完成。首个 Completed 和末次回执的实际内容位置都要正确。主动打断仍及时作废旧未来；保留 VI-a2 的异步停止、回执、编辑锁及重启锚。
- **边界与故障：** 不按振幅识别静音，不把填零算成内容，不以 ring 空、提交量、固定时间或驱动队列变空代替排尽。监听冷启动要同时回退内容、ring 和设备提交历史，清除上代尾部证据。设备不可用、读数不可信、无进展超时或计数不相符进入明确故障/设备丢失清理，不能伪造终点。
- **归属与非目标：** 全为播放进程的运行时状态；不进 Project、canonical、缓存身份、设置、Undo 或导出。不新增交互状态或后台接收队列；不实施 b2 的正 Tick 零帧投影、d0 的起播优化、f 的监听提速或 g～i 的连续循环。当前冷重启的一次有限输出与将来同任务的连续换圈不同。

## 2. 为什么要分别检查两个反例

1. [少 480 帧](23-Batch-VI-a2.md#early-completion)：回调在 PullFrames 中先推进 ring 读位置，返回后才登记真实提交；旧 Worker 此间可只凭生产结束且 ring 空就报告完成。即便提交已齐，[端点实验](21-Batch-VI-Baseline.md)也表明还有在队内容。
2. [多 960 帧](23-Batch-VI-a2.md#monitor-overrun)：历史行只保留峰值。必须独立检查监听停机、暂停、回退、换代与首次回调，不能把峰值差推断为已捕获的某次回调，更不能在 UI 或协议层把消费计数截到总长。

验证按自动化、目标设备与外部回录分别列证。设备读数不证明物理扬声器已经播出。

## 3. 同一次输出中分别记三把尺

- [设备提交记录](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/OutputSubmissionTimeline.cs)：以输出初始位置为原点，回调请求 N 帧、有效内容 C 帧。给设备的累计量 D 增加 N，计划消费位置 M 只增加 C。若 C > 0，最后有效帧的**排他终点**改为原 D + C，后续纯补零不再改写它。末尾全静音也是内容。保留 4,096 个有内容的回调区间（约 96 KiB，设备释放后可回收），只在监听需要退回时从后向前查。若证据不足则显式失败，不猜测位置。
- [输出设备](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/BassWasapiOutputDevice.cs)：控制线程只在 ring 生产已完、内容已全部取走后短暂使用 [BASS_WASAPI_Lock](https://www.un4seen.com/doc/basswasapi/BASS_WASAPI_Lock.html) 排除在途回调，在锁内取得同代提交记录与 [DATA_AVAILABLE](https://www.un4seen.com/doc/basswasapi/BASS_WASAPI_GetData.html) 字节数。按整帧换算 Q，允许队列包含驱动延迟，不能把 Q 截到设备 buffer 大小。正常证据是 D − Q ≥ 排他终点，未必 Q = 0。轮询间不持锁，回调本身不轮询、不等锁。
- [完成判定](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/OutputDrain.cs)：先等 ring 读位置推进，后等 D − Q 推进。无进展限额取报告的设备缓冲与末次回调较大者的 4 倍时长，限制在 1～5 s；总预算为初始限额两倍，再加初始剩余量估算时长的两倍（附加部分最多 8 s）。等待缓冲恢复和预览暂停不计作设备停滞。读数不可信报 fault 2、停滞报 fault 3；时间只会拒绝，不能证明排尽。上限针对可返回的观测，不能承诺强行终止卡在原生调用中的驱动。

## 4. Stop、监听和预览的交接点

1. [Worker](../../src/midora-audio/Midora.Audio.Bass.Worker/Program.cs) 在可证排尽后复查 Stop、设备和已发布命令。首次自然终态同时公布真实提交与渲染位置；设备释放、缓存收口和请求回执仍按原来的停止事务完成。在最后观测前收到主动停止，不要求自然排尽。若 Stop 和设备丢失同时发生，仍把失效交还上层，不能直接重启。
2. 监听丢弃旧未来：[设备重置](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/BassWasapiOutputDevice.cs)在锁内取得实际回退点，暂停期间的迟到回调只能交付静音，不再读旧 ring。外层和[滚动预备层](../../src/midora-audio/Midora.Audio.Bass/RollingPreparationRenderSource.cs)重置到同一绝对位置，解除上代 EOS 等待。新代从零重记设备提交；每次回调核实内容与 ring 读位置相等。相差一帧也报错，不以总帧数裁剪。
3. 虚拟键盘预览续期是另一种情况。若旧计划已经生产到末尾，但旧前缀仍在 ring 中，新计划必须在已暂停且写位置与拼接点精确相等时[续接](../../src/midora-audio-device/Midora.AudioDevice/AudioRenderAheadWorker.cs)，不清掉此前缀。若确认同代替换完成，即使很短的续接已经播完也能收到回执；若终态先于尚未执行的暂停命令，则立即拒绝，不要为不可能到来的应答等满超时。
4. [控制环](../../src/midora-audio/Midora.Audio/SharedAudioWorkerControl.cs)沿用协议 9；接单时清上代故障码；闲置主机忽略已结束播放的迟到命令，已交还主机的会话不再接受下一批操作。无新增磁盘和 IPC 格式。

<a id="tail-evidence"></a>

## 5. 短尾与主动停止

对照基线 `889e23c7`。产品候选和诊断副本是同一提交加同一份产品改动；差异、SDK、Worker、主端、探针和原生库摘要保留在[结果包](../../eng/Testing/Baselines/Playback-VIb1/index.json)各报告内。固定设备为 48 kHz，默认 100/50 ms，实得 buffer 2,400 帧。只读数、不录音。每种输入每轮独立开控制器，任务连续复用持久 Worker。超短段和长曲、诊断版和非插桩组分开，不把观察时长差当成算法用时。

### 5.1 控制器 → 真实 Worker → WASAPI

[正式组](../../eng/Testing/Baselines/Playback-VIb1/drain.json.gz)和[逐回调诊断组](../../eng/Testing/Baselines/Playback-VIb1/drain-trace.json.gz)各 3 轮 × 20 次。每组 54 次完成、6 次主动打断，**两组各 60/60** 初次读数、终态、同代回执、渲染/回调分配 0 B、欠载 0、停止解锁均通过。含 1/24 帧已经 Completed 才发 Stop，以及较长段交完最后一帧但尚未排尽就 Stop 两种，前者仍算自然完成。

下表仅为诊断组。余量指初次末段观察时距最后有效帧还有多少**设备帧**，不是 Q 本身；已重建的情况从最后一代算。时长从回调写入末段记录至首个排尽证据，单位 ms，列最小 / 中位 / 最大。观察线程排队与取样间隔也计入，不是声卡物理延迟。

| 场景 | 次数 | 初次余量中位 | 排尽观察 ms |
|---|---:|---:|---:|
| 1 帧 | 12 | 1 | 12.834 / 16.872 / 27.135 |
| 24 帧 | 12 | 24 | 12.777 / 23.563 / 27.000 |
| 7,925 帧 | 9 | 3,061 | 64.661 / 65.660 / 66.396 |
| 21,432 帧 | 9 | 3,130 | 66.294 / 66.889 / 72.935 |
| 距终点不足一块设备缓冲时切换，或交完内容后再切换 | 12 | 1,304 | 24.586 / 37.334 / 62.879 |
| 主动 Stop | 6 | 3,085 | 未过排尽点，按请求打断 |

- 6 次主动打断从末段提交到 Worker 开始 Stop 是 5.475 / 10.644 / 14.684 ms，不是从用户按键开始。正式组这 6 次从上层发起到同步停止返回为 50.187 / 65.307 / 66.719 ms；包含释放和回执。WPF 走异步交接，另测。
- 诊断组 54 次自然完成，从首次可证排尽到进入 Completed 发布的观测差为 0.5～2.2 微秒。原生 Stop 为 0.307 / 0.430 / 1.584 ms；其返回至释放后标记为 8.649 / 39.353 / 112.990 ms。主动打断 6 次对应 0.340 / 0.356 / 0.616 ms 和 29.986 / 39.560 / 68.319 ms。后半段还包含停止生产和缓存收口，**不是**单个 Free 调用时长。可用复算器的 `stopMs` 与 `1000 × (release − cut) / QPC频率 − stopMs` 分别核对。
- 切换共 12 次，包含多命令与静音后恢复。对每次回调独立累加请求/有效帧，按队列长度从本代开头重算回退点，核实重新预填、设备重启与各块位置。完整账本见[复算器](../../eng/Testing/Test-PlaybackDrainTrace.ps1)。此组检查提交位置和先后关系，不是对监听语义的全量逐个 MIDI 事件验证。

### 5.2 直接中断对照与故障实验

[旧版立即打断](../../eng/Testing/Baselines/Playback-VIb1/direct-before.json.gz)与[新版立即打断](../../eng/Testing/Baselines/Playback-VIb1/direct-after.json.gz)用同一直接输出实验，**故意不经过 Worker 自然结束判定**。每版立即打断 36/36 都有内容未过可观察边界。1、24 帧各 9 次全部在排队。两种较长样本的旧版排队内容中位 3,037 / 3,133 帧，新版 3,042 / 3,141 帧。各版另 36 次等 80 ms 后打断均未见残留；这只是设备对照，正式实现没有 80 ms 固定延时。

[设备观测故障](../../eng/Testing/Baselines/Playback-VIb1/drain-faults.json.gz)在隔离 Worker 内注入，真实 7,925 帧任务，5 类各 3 轮。非整帧读数和停滞分别归到 2 / 3；进度冻结时主动 Stop 仍为 Stopped；观测期间失去设备和 Stop 调用中失去设备均回报 OutputDeviceUnavailable、要求重选。15/15 未误报完成，回执和解锁符合预期，重置后重播均到 7,925 帧。不是物理拔插。

<a id="first-block"></a>

### 5.3 双下限配置：保留已知失败

[20/5 旧版](../../eng/Testing/Baselines/Playback-VIb1/min-before.json.gz)和[20/5 新版](../../eng/Testing/Baselines/Playback-VIb1/min-after.json.gz)的同设备 16 轨各 3 冷 + 3 热均各欠载一次，最终 192,000 帧。**两版均未过健康门。** [小缓冲逐块证据](../../eng/Testing/Baselines/Playback-VIb1/drain-min.json.gz)另测 48 次：1 / 24 帧合计 24 次在开机前生产已完，首次请求能按末块合法短读；另 24 次较长输入每次恰好一次欠载，恢复后再无缺口，完成及主动打断位置正确。读数不能作为新基准放宽以后的断言。

- 48 kHz 下 20 ms 使 ring 容量 960 帧，3/4 启动水位 720。工作块 256 帧，实际填 768 帧后只剩 192 帧空间。[预渲染线程](../../src/midora-audio-device/Midora.AudioDevice/AudioRenderAheadWorker.cs)已达到水位且余量小于工作块，于是等待消费。实得设备缓冲 1,056 帧，首次请求 960 帧，不能拿 768 帧表示请求已满足。
- 逐个回调复算：上述 24 次首次请求的有效内容均为 0；恢复前共 2～4 个等待回调，随后全部内容连续，没有尾部再欠载。启动预填与设备首个请求的匹配留给 [VI-d0](24-Batch-VI-d0-Startup.md)，未通过增加 ring、改默认值或少统计一次欠载掩盖。

- [调换顺序旧版](../../eng/Testing/Baselines/Playback-VIb1/min-reverse-before.json.gz)与[调换顺序新版](../../eng/Testing/Baselines/Playback-VIb1/min-reverse-after.json.gz)复跑仍各 6/6 首次欠载，各 6/6 到 192,000 帧。换序没有消除症状。

### 5.4 分离设备请求和预渲染上限

只把预渲染恢复到默认 [100/5](../../eng/Testing/Baselines/Playback-VIb1/drain-request-min.json.gz)，以及同时使用两个上限 [2,000/200](../../eng/Testing/Baselines/Playback-VIb1/drain-max.json.gz)。各 3 × 16 次，同设备首请求仍是 960 帧。两组各 42 次排尽、6 次主动打断，未欠载、未错报。

| 预渲染 / 请求 ms | 末次内容交付至首次排尽证据 ms | 末次内容交付至主动停止处理 ms |
|---|---:|---:|
| 100 / 5 | 15.018 / 26.488 / 38.834 | 7.648 / 9.992 / 14.282 |
| 2,000 / 200 | 15.337 / 27.131 / 224.983 | 10.834 / 13.732 / 18.842 |

长队列下同样不能用固定 80 ms 宣布排尽。反过来，不能要求所有短尾都等满 200 ms。

<a id="rewind-check"></a>

## 6. 两个历史反例和监听换代

- **少 480。** [确定性交错](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi.Tests/OutputDrainTests.cs)在 960 帧里先正常交付 480，再让回调只取完余下的 480 帧。此时生产完、ring 空、消费位置 480 的组合不准通过；即使登记到 960 也要等队列前沿。补 480 帧零后，队列还有 481 帧仍不可停，减到 480 才通过。实机另从控制器观测首次 Completed，不以回执修补过早终态。
- **多 960。** 同一测试文件强制制造一块 960 帧迟到：旧 ring 仍有内容，设备从 1,920 回退到 1,440 后、ring 尚未复位以及已复位尚未启动两处各触发一次。两次均只补零、不推进，重启后逐块核到 3,840；故意错代时显式拒绝。旧逻辑若在计数回退后读到旧 ring 的 960 帧，再从回退点重新填满整条后缀，累计就会多这一块。**这证明了具体的失配路径和防护，不证明历史那次正好发生了此交错。** 原行没有完整回调轨迹。另修正滚动准备层以重置后的 ring 绝对读位置报告进度；未用 clamp 消除错误。

### 6.1 强制迟到：同一输入，换回调实现

额外的临时离线探针直接调用两个冻结 Release 程序集中的 `BassWasapiProc`，未启动声卡。核对所加载 `Midora.AudioDevice.BassWasapi.dll` 摘要分别以前缀 `FBC92EA9ED95` / `073A3DC03225` 开头。仅构造回调要用的字段、ring 和计数；不运行设备构造器、不声称能控制真实驱动。480,000 帧的旧 ring 先交 250 × 960 帧；模拟队列 3,040 帧，原点改到 236,960，令回调恰好在设备计数重置后、ring 重置前进入一次。随后重填到原计划的终点并多次请求补零。两版的 ring 最后均为 480,000，均未报回调错误。

| 迟到请求帧数 | 旧版实际取走 / 最终消费 | 新版实际取走 / 最终消费 |
|---:|---:|---:|
| 0（对照） | 0 / 480,000 | 0 / 480,000 |
| 1 | 1 / 480,001 | 0 / 480,000 |
| 480 | 480 / 480,480 | 0 / 480,000 |
| 960 | 960 / **480,960** | 0 / 480,000 |

三种迟到请求中，旧版均交还旧样本，新版均按请求长度交付静音。日常回归由 `ADelayed960FrameCallbackCannotAdvanceAStoppedOrRewoundGeneration` 和强制错代用例覆盖，不把模拟调度的概率当成设备实际概率。

### 6.2 实机监听与重建

- [正式版实窗](../../eng/Testing/Baselines/Playback-VIb1/monitor-after.json.gz)和[逐块实窗](../../eng/Testing/Baselines/Playback-VIb1/monitor-trace.json.gz)按第 9～11 轮各跑 12 个任务。每轮有 400 轨冷播、同源热播执行 9 次批量及共享静音/独奏操作、1,056 轨冷播、同源热播 3 次队列超容量拒绝后再做小批静音与恢复。每任务共 480,000 帧，两组均无越界、欠载或活动线程分配。逐块组 36 次撤回重建，重算每一代的前沿、首块及全部有效帧；最终均为 480,000。包含上次的轮号，不等于能复刻线程调度。
- **跨进程时间交叉检查。** 用[复算脚本](../../eng/Testing/PlaybackBaseline.md#endpoint-drain)的 `-Monitor -Rewinds`。400 轨每轮的 9 次上层操作对应 6 次设备重建；两次重建之间的操作序号为 0 / 1 / 2,3,4 / 5 / 6,7 / 8。共 18 次重建，Q 为 2,895～3,317 帧，高于设备 buffer 的 2,400 帧。最后一个 batch 日志到队列快照相隔 32.6～49.5 ms，不能用 UI 点击时的设备位置代替之后的回退点。
- [主端滚动流](../../src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerSession.cs)按读取到的消费位置减实际 buffer 预留事件后缀。本组即使把日志后第一块回调也纳入可能已发布的消费上界，后缀预留点仍比实测重建点早 241 / 686 / 1,198 帧（最小 / 中位 / 最大）。**本组未发现因预留太短而在起点留下缺口的证据**。该计算不是命令日志，也不保证任意驱动的队列与发布时序都足够。1,056 轨没有同口径 batch 时间，未填该项。仍按 VI-f 独立验证流事件和监听语义。

## 7. 回归与时间对照

### 7.1 同一夹具、不同观测点

[仿真前](../../eng/Testing/Baselines/Playback-VIb1/sim-before.json.gz)与[后](../../eng/Testing/Baselines/Playback-VIb1/sim-after.json.gz)各 3 × 504：8,000 / 44,100 / 48,000 / 48,001 / 96,000 / 192,000 Hz，回调请求 1 / 257 / 480 / 960 / 2,400 / 4,096，含 0、1、24、8,195 帧标记、非整块、静音、速度变化及强制等待，对照一致。这里 0 帧指空输入，不是 VI-b2 的正 Tick 投影。[离线对照](../../eng/Testing/Baselines/Playback-VIb1/loops.json.gz)每轮 8 个参考、14 条对照，115,499,967 个输出帧逐帧零差异，3 轮拉取分配均为 0。每轮另有 1,024 次代际屏障和 205 次预期欠载。离线循环为测试夹具，未启用产品连续循环。

[常规旧](../../eng/Testing/Baselines/Playback-VIb1/smoke-before.json.gz)→[新](../../eng/Testing/Baselines/Playback-VIb1/smoke-after.json.gz)及[反向新](../../eng/Testing/Baselines/Playback-VIb1/smoke-reverse-after.json.gz)→[旧](../../eng/Testing/Baselines/Playback-VIb1/smoke-reverse-before.json.gz)：各轮独立 4 s，16 路，每秒 1,600 次起音。下表每格为同版两批共 6 个观测的中位数，单位 ms，旧 → 新。完成从后端启动返回计到探针观察到完成；同步收尾为最后一次控制器 Update，包括回执前后，不是窗口响应时间。回执两段的起止为后端 Stop 进入 / 探针观测回复 / 后端 Stop 离开。独立中位数不应相加。

| 轨数 / 缓存 | 完成 | 同步收尾 | 回执前 | 回执后 |
|---|---:|---:|---:|---:|
| 16 冷 | 3,947 → 4,013 | 131.5 → 144.8 | 52.3 → 67.5 | 72.4 → 71.4 |
| 16 热 | 3,948 → 4,020 | 58.9 → 43.6 | 40.0 → 32.2 | 18.7 → 18.3 |
| 400 冷 | 3,949 → 4,019 | 75.0 → 63.1 | 55.0 → 43.9 | 18.8 → 18.3 |
| 400 热 | 3,943 → 4,017 | 63.3 → 56.2 | 40.3 → 32.9 | 19.3 → 19.3 |

- 两版各 24 次均到 192,000 帧，健康检查通过。完成观测推后约 66～74 ms，与端点证据量级相符；这段不能算作界面停顿。16 轨冷播的同步收尾另有约 13～14 ms 增量，两轮均触发筛查（131.97 → 145.22、130.07 → 144.38），集中在等回执，不在接收结束后。三种对照未同向变慢。未证明该增量完全来自某一条原生调用。
- 只在反向对照触发的还有 16 轨冷 Worker CPU 95.04 → 124.66 ms/s、热启动 422.42 → 485.65 ms、400 轨冷主进程 CPU 71.16 → 109.29 ms/s。20/5 组首轮是热 Worker CPU 87.32 → 113.01，反向是热主进程 CPU 124.95 → 146.54 ms/s，健康失败已单列，不据此定性能基准。
- [真实 SF2 旧](../../eng/Testing/Baselines/Playback-VIb1/sf2-before.json.gz) / [新](../../eng/Testing/Baselines/Playback-VIb1/sf2-after.json.gz)只让 BASS 原地读取指定文件，各 3 次冷、3 次热，均通过，未触发同口径时间告警。未把合成样本比较与大 SF2 比较混合。

### 7.2 监听、同步中断与实窗跳转

[监听前](../../eng/Testing/Baselines/Playback-VIb1/monitor-before.json.gz) / [后](../../eng/Testing/Baselines/Playback-VIb1/monitor-after.json.gz)，[换序后](../../eng/Testing/Baselines/Playback-VIb1/monitor-reverse-after.json.gz) / [前](../../eng/Testing/Baselines/Playback-VIb1/monitor-reverse-before.json.gz)。四组各 12 次都在 480,000 帧结束。新两组 24 次末次内容与终态两次观测相差 56.84 / 68.33 / 72.25 ms。这是两个采样点，不是完整端点延迟。

- 400 轨热监听 Stopping → Stopped 首次中位 12.45 → 43.72 ms，换序 50.14 → 25.70 ms；Stopping → 首次输入同口径 25.01 → 53.00、58.70 → 34.14 ms。仅首轮触发 1,056 轨冷播 during / end 最坏输入排队中位 24.91 → 33.55、9.92 → 17.35 ms 和第 3 / 4 / 7 号操作 0.76 → 0.88、60.82 → 67.31、45.54 → 54.73 ms；仅换序触发 400 轨热 Worker CPU 106.25 → 128.57 ms/s、第 5 号操作 2.30 → 4.33 ms。1,056 轨拒绝组的回执 → 输入两次均触发，14.26 → 15.88、12.70 → 14.22 ms；保留约 1.5 ms 的差异，未据这两个三轮中位判定必然变慢。
- [同步控制器前](../../eng/Testing/Baselines/Playback-VIb1/interrupt-before.json.gz) / [后](../../eng/Testing/Baselines/Playback-VIb1/interrupt-after.json.gz)，[换序后](../../eng/Testing/Baselines/Playback-VIb1/interrupt-reverse-after.json.gz) / [前](../../eng/Testing/Baselines/Playback-VIb1/interrupt-reverse-before.json.gz)。每组两种输入、各 3 个进程内会话，共 48 次开始和 48 次停止。取消、四次监听、循环中 Seek、改范围、自然回绕、关循环、主动打断、模拟设备丢失及重选、短尾、再播和退出都通过，未见欠载。首轮 16 轨取消静音/独奏、回绕和 64 轨关循环另触发 20.06 → 22.13、19.01 → 22.11、427.11 → 470.78、408.50 → 471.09 ms，换序未重复。回绕用时从控制器观察到完成后计算，不含先前真实排尽。
- 分段可见短曲首次 Seek 本身仍慢。以下是 64 轨分页输入的分段中位数，不能把变化全算给排尽。16 轨非分页输入两批停止旧任务中位均为 52～53 ms，二者同时改变了轨数和数据来源，不作为单变量对照。

| 顺序 | 版本 | Seek 总 ms | 旧后端 Stop ms | Stop 后至新后端 Start ms | 新后端 Start ms |
|---|---|---:|---:|---:|---:|
| 先旧 | 旧 | 670.9 | 302.7 | 178.3 | 185.0 |
| 先旧 | 新 | 854.9 | 419.9 | 222.5 | 206.5 |
| 先新 | 新 | 804.5 | 422.1 | 186.8 | 190.7 |
| 先新 | 旧 | 886.0 | 439.7 | 205.4 | 237.2 |

[实窗时间尺前](../../eng/Testing/Baselines/Playback-VIb1/paged-before.json.gz) / [后](../../eng/Testing/Baselines/Playback-VIb1/paged-after.json.gz)，64 轨相同循环及 4 次监听后定位至 Tick 1,250，新范围终点 2,400。旧版观察到新任务推进 751 / 765 / 759 ms，新版 565 / 559 / 587 ms。新版处理器 9.51 / 10.32 / 9.44 ms 返回，首次 Input 17.14 / 17.86 / 17.97 ms，最长排队 16.93 / 23.78 / 17.69 ms。两版锚点、锁和任务次数正确。这是各 3 次的观察，不能据此承诺跳转提速。

### 7.3 同步 Seek 的时间究竟花在哪里

[隔离释放计时副本](../../eng/Testing/Baselines/Playback-VIb1/trace-release.json.gz)，每轮 64 轨导入与 16 轨非分页各 8 次启停，只列 64 轨首次 Seek。单位 ms。“控制至设备”是探针进入 Stop 到 Worker 开始停设备，**包含**发命令与跨进程响应；“观察取消”在 Join 内，不能相加。阶段 3 表示等请求/查完成，5 表示枚举，不能据此认定具体一行代码。

| 轮 | Seek 总 | 后端 Stop | 控制至设备 | 原生 Stop | 设备释放 | 缓存接收 | 观察取消 | Join | 取消阶段 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0 | 487.34 | 66.17 | 2.43 | 0.42 | 24.13 | 1.90 | 6.96 | 7.07 | 3 |
| 1 | 485.67 | 65.59 | 1.80 | 0.49 | 23.92 | 1.88 | 7.51 | 7.65 | 3 |
| 2 | 802.85 | 412.05 | 3.65 | 0.45 | 23.63 | 2.15 | 353.70 | 353.78 | 5 |
| 3 | 822.53 | 420.17 | 2.57 | 0.59 | 24.84 | 2.07 | 360.87 | 360.97 | 5 |
| 4 | 520.17 | 67.10 | 1.89 | 0.46 | 30.11 | 2.01 | 6.96 | 7.10 | 3 |
| 5 | 674.64 | 281.43 | 3.69 | 0.46 | 32.12 | 2.12 | 209.62 | 209.72 | 5 |

慢样本的额外时间随事件生产者观察取消而变，既不是自然播完等待，也没有随缓存接收一起增长。[a2 也记录过这一长尾](23-Batch-VI-a2.md)。保留给 d1 分拆。计时副本有自己的开销，不能替代非插桩交付。

**未能归因的中断实验异常。** [较早一次隔离计时第三轮](../../eng/Testing/Baselines/Playback-VIb1-InterruptedControl.json)（64 轨）在改范围后的 `ring not drained` 等待满 10 s。只有三条停止记录，不能据此判断当时是否卡在端点：旧夹具仅等 Completed，不驱动 Buffering 恢复，也未记录超时状态。该次不完整，不计通过，不入完整结果包。只调整 `-StopExperiment` 的中断计时副本：观察到新欠载时由控制器请求恢复，保留同一个超时与非预期欠载失败判据；超时/故障另带进度、失效与恢复现场。之后上述 6 轮共 96 次启停未再触发、欠载和恢复均 0。**这不能反证最初一次的根因**；常规中断对照未替换成计时副本。

**受控复现的是一种机制，不是对历史原因的认定。** 另用[相同正式 Worker 的隔离观测](../../eng/Testing/Baselines/Playback-VIb1-HeldRecovery.json)，20/5 ms，下限首块已知欠载。仅将端点探针看到 Buffering 后对 controller.Update 的首次调用推迟 target 毫秒，其余时间照常采样，等待上限只在此实验中另外容纳有意暂停的时间。序号 10 的 7,925 帧输入连续 645 次仍锁存一次欠载、位置 0；10,106.720 ms 后交回控制器，完整到 7,925，解锁。同样暂停约 360 ms 的 7,925 / 21,432 帧也都能在交还后完整交付。不驱动控制器确实可以跨过老夹具的 10 s 上限；这次不同的输入和缓冲配置不是对原现场的重放。16 次中 8 次欠载都按失败保留，单列，不并入下面的正式性能组。

### 7.4 实窗前置停止、故障与循环

- [普通版本](../../eng/Testing/Baselines/Playback-VIb1/commands.json.gz) 3 轮，准备、保存、重置、打开各一次，均只请求一次停止、等待时仍受锁保护、完成后才放开编辑。换工程和退出未恢复已退休的会话。键盘预览 3 次、预设预览 2 次与正式播放的切换也分别核对，返回主播放时光标为 Tick 175。
- [单独的屏障副本](../../eng/Testing/Baselines/Playback-VIb1/barriers.json.gz) 3 轮；分别在设备、接收、强制写回、回复和主端处理位置暂扣，15 个观测窗为 334.256～349.039 ms。窗口仍能排队处理输入和渲染，未重复停止或提前解锁。另验取消与设备丢失相遇、重新选择后恢复、无效回执或宿主退出后替换 Worker、另一个窗口不受影响。这些人为等待不是正式延迟。
- [当前循环路径](../../eng/Testing/Baselines/Playback-VIb1/windowloop.json.gz) 3 轮，每轮 1、317、893、2,000 Tick 各一组，均实际回绕至少 5 次，未欠载。这是每圈一次的**冷重启**，只能证明交接仍工作，不能当成 VI-g～i 同任务无缝回绕验收。

<a id="window-end"></a>

### 7.5 10 分钟实窗与短控制组

固定 16 轨、每秒合计 160 个音符、48 kHz、Follow，首轮从头播满 600 秒。以下是三次不同构建的**单次观测**，不是一个版本的三轮平均。时间均为 ms；起止点为主端采样，停止窗口按探针定义从 Stopping 前 30 ms 到首次输入后 40 ms。最后内容位置到终态与 Worker 内逐帧证据分列。

| 构建 | 先见完整位置 → 首见 Completed | Stopping → Stopped | Stopping → 首次输入 | 回执 → 首次输入 | 停止附近最长输入排队 | 播放期最长输入排队 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| [a2 对照](../../eng/Testing/Baselines/Playback-VIb1/windowend-before.json.gz) | 0.00 | 237.87 | 248.35 | 179.13 | 54.60 | 41.38 |
| [b1 中间版](../../eng/Testing/Baselines/Playback-VIb1/windowend-initial.json.gz) | 71.75 | 239.71 | 250.23 | 186.77 | 53.76 | 55.48 |
| [b1 正式候选](../../eng/Testing/Baselines/Playback-VIb1/windowend-after.json.gz) | 71.30 | 254.08 | 269.54 | 203.76 | 35.81 | 40.60 |

- 三次均渲染和消费 28,800,000 帧，Buffering、欠载、回调与渲染线程分配均为 0。a2 的 0.00 是同一次观测，并不说明端点队列为空。新版自然结束时 UI 的内容位置已经停止变化，3 次自然结束的 end/audio 没有可度量的间隔，**缺测**而非零时长。回执后输入和停止附近排队仍在 250 / 100 ms 筛查线内，不把整段异步 Stopping 当成输入阻塞。
- 同一正式窗口再取最后 10 s，停在当前位置 / 热播返回起点分别看到完整 480,000 帧，首见终态落后 73.14 / 71.85 ms，停止后 Tick 分别是 1,200,000 / 1,180,000。相同起点主动停止，消费 461,280 帧，未报自然完成，Stopping → Stopped 49.26 ms；三次都能继续编辑。
- 完整冷播 a2 → b1 主进程累计分配为 229.85 → 228.36 GiB，末次采样私有内存为 788.12 → 797.17 MiB，Worker 为 19.07 → 19.25 MiB。前者是测试进程内全部线程的累计分配，不是常驻内存、峰值或回调分配。两版均有较多临时分配，留给 VI-d 归因。
- [更早一次开发中观测](../../eng/Testing/Baselines/Playback-VIb1/windowend-outlier.json.gz)的播放期输入最长 **2,199.166 ms**，停止附近 34.227 ms，回执到输入 163.50 ms，28,800,000 帧、零欠载。异常在播放期，保留给界面性能调查；后两次没有重现，不等于已知原因或已修复。

[六项实窗控制旧版](../../eng/Testing/Baselines/Playback-VIb1/control-before.json.gz)与[正式候选](../../eng/Testing/Baselines/Playback-VIb1/control-after.json.gz)各 1 轮：

| 触发方式 | b1 消费 / 计划帧 | b1 完整位置 → 终态 ms | Stopping → Stopped ms（旧 → 新） | 回执 → 输入 ms（旧 → 新） |
| --- | ---: | ---: | ---: | ---: |
| 60 秒全程 | 2,880,000 / 2,880,000 | 70.68 | 253.02 → 271.18 | 101.08 → 90.22 |
| 临近尾部 Stop | 2,863,680 / 2,880,000 | 主动打断 | 72.56 → 46.87 | 28.13 → 19.75 |
| 提前 Stop | 145,920 / 2,880,000 | 主动打断 | 63.65 → 48.75 | 14.06 → 14.54 |
| 60 秒，最后 4 秒不再起音 | 2,880,000 / 2,880,000 | 65.04 | 88.87 → 45.65 | 28.57 → 24.50 |
| 10 分钟工程，末 10 秒，含静尾 | 480,000 / 480,000 | 71.56 | 41.89 → 35.35 | 18.12 → 21.48 |
| 30 分钟工程，末 10 秒，含静尾 | 480,000 / 480,000 | 66.94 | 67.57 → 25.86 | 19.50 → 18.67 |

末两项是跳到最后 10 秒，其中最后 4 秒不再起音，**不是全程 10 / 30 分钟**。均无欠载、Buffering、音频线程分配或未解锁；候选 4 次自然结束同样没有 end/audio 间隔。旧版 60 秒静尾用例播放期输入排队最大 1,492.48 ms，候选为 24.00 ms；帧数正确不代表解释了旧版卡顿。

## 8. 复核与交付验证

### 8.1 可复算记录

- [自动化包](../../eng/Testing/Baselines/Playback-VIb1/index.json)含 42 份完整报告、117 轮、4,967 行。运行 [§8.2 复算](../../eng/Testing/PlaybackBaseline.md#endpoint-drain)逐项验证字节数、摘要、配对、独立计数及资源清理。采集完整不表示全部工况健康。48 条健康违规全部来自 §5.3 的 20/5 ms 双下限：旧、新、换序旧、新各 6 条，诊断版短尾另有 24 条；没有删行或把欠载计为正常。上面的受控暂停与不完整实验另存，不计入该表。
- **60 个缺测指标**：54 个 end/audio、2 个 end/cursor、1 个 windowloop 的 all/audio 没有足够的位置变化间隔；3 个 steady 分别为 SF2 旧版 16 轨冷、热与首次常规新版 400 轨冷的主端/Worker 稳态快照不全。均不补 0，不以别轮数值代入。终态、回执、渲染与消费帧仍分别核对。
- [比较器负例](../../eng/Testing/Test-PlaybackBaselineComparison.ps1)识别 51 个反例，包括对逐块记录阶段 0～9 的篡改、停滞冒报成功、设备丢失被 Stop 覆盖、重复工况替代缺测、错误恢复后少 1 帧，以及单独的计时退化。[权限检查](../../eng/Testing/Test-PlaybackBaselineAccess.ps1)拒绝 21 个缺少授权的实测组与 31 个非法请求，无测试进程启动。
- 端点判据针对[桌面会话](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs)使用的[子进程后端](../../src/midora-core/Midora.Playback.BassWasapi/BassWasapiChildPlaybackBackend.cs)。内部 [in-process 原型](../../src/midora-core/Midora.Playback.BassWasapi/BassWasapiPlaybackBackend.cs)仅见控制台示例与策略测试使用，未将它的 ring 空判据当成正式路径证据。

### 8.2 构建、自动测试与本机 Worker

- 以当前 Release、win-x64 桌面路径构建，0 警告、0 错误；[PrepareOnly](../../Run-MidoraDesktop.ps1) 重新检查锁定原生版本并生成配套 Native AOT Worker，未发布 dist。冻结产品与本机 Release Worker 的 SHA-256 前缀分别是 `D37C945F6943` 和 `8AD4D2E93E7E`，分别验证，不假设字节相同。正式冻结清单的 21 份源码/测试差异摘要与当前文件逐一相符。
- 九项目各自末次静默全跑：**4,080 通过，18 跳过，0 失败**。Desktop 870、Application 1,859、Audio.Bass 318、AudioDevice.BassWasapi 61、AudioRender 37、MidiExport 91、Compiler 590、Midi 54、Playback 200。Audio.Bass 首次少配第二音色库，测试器把动态跳过报为失败；补充独立的测试正弦 SF2 后单项和整套复跑通过，无断言修改。
- 设备测试覆盖[尾部读取交错、边界、随机多代逐帧对照、历史环绕、超时与零分配](../../src/midora-audio-device/Midora.AudioDevice.BassWasapi.Tests/OutputDrainTests.cs)，并配合[ring 续接](../../src/midora-audio/Midora.Audio.Bass.Tests/AudioFrameRingBufferTests.cs)、[滚动预备](../../src/midora-audio/Midora.Audio.Bass.Tests/RollingPreparationRenderSourceTests.cs)及[预览回执](../../src/midora-audio/Midora.Audio.Bass.Tests/BassMidiAudioWorkerSessionPolicyTests.cs)。
- 另在授权内串行开启 `Device=RealtimeAudio`：本机 Release 的测试组 **15/15**，覆盖计划耗尽后续期、正式与托管测试 Worker、恢复、快速切换、Stop 抢占、真实/静音轨缓存、重复播放、分页、SFZ 与双 Worker 隔离。合成音色使用低振幅测试库，未调整系统音量。静默模式计 14 个音频跳过项：其中 1 个 Theory 启用后展开为 2 个参数用例，非漏测。另用指定大 SF2 + 冻结构建复跑其中 6 个无音符或静音路径，6/6；不能与 15 重复计数。另 4 个 Desktop 交互跳过项不属于本轮播放交接测试；§7 的专门实窗验证独立计数。

### 8.3 缓存、重建和尾部逐字节对照

[复测脚本](../../eng/Testing/Test-PlaybackStem.ps1)离线拉取 BASSMIDI 的立体声 float32 输出。每组第 0 次不使用缓存，此后分 4 次核对冷填、命中、只重建一路、重建后再次命中。每次从头至尾与本组第 0 次按字节比较，命中路数依次为 0 / 2 / 1 / 2。两组均无差异、无残余缓存文件。与端点结果[分开归档](../../eng/Testing/Baselines/Playback-VIb1-Stems/index.json)，不重复计入 §8.1。

| 输入 | 输出帧 | 每次比对字节 | 冷填卷数 | 进程树私有 / 工作集峰值 MiB |
|---|---:|---:|---:|---:|
| [指定 SF2 只读](../../eng/Testing/Baselines/Playback-VIb1-Stems/stem-sf2.json.gz) | 337,433 | 2,699,464 | 1 | 550.87 / 3,834.26 |
| [合成 SFZ 长曲](../../eng/Testing/Baselines/Playback-VIb1-Stems/stem-long.json.gz) | 139,009,433 | 1,112,075,464 | 2 | 572.30 / 605.12 |

两组全命中均为 0 合成帧。这里只验证缓存和无缓存输出的一致性，不代表端点实际播放了这两段，也不推断文件映射常驻量。

### 8.4 9KX2 编辑与视口对照

受许可只读 9KX2，不播放、不写回。与 §5～7 的实时测试错开。完整 [PostEdit](../../eng/Testing/Baselines/Playback-VIb1-PostEdit.json) 为 9 种场景各 3 轮（27 个受限进程），使用本次普通 Release 主端 `4E06BAFF128E`、探针 `105DD582621A`；不是声卡实验里隔离构建的二进制。进程树私有 / 工作集最大 1,241.54 / 1,281.75 MiB。检查关闭时监视的 225 个对象，保留 0 个，编辑缓存余额为 0，无预算中止。

各轮 89 项输出与 [VI-a2 已交付列](../../eng/Testing/Baselines/Playback-VIa2-PostEdit.json)一致。与更早的 [R1～R5](../../eng/Testing/Baselines/PostEdit-R1-R5.json) 相比仍有 32 项像素差异，另外 57 项相同；这些差异在 a2 已存在，**不更新旧基准**。相对变化和摘要复核见[测试包 §8.4](../../eng/Testing/PlaybackBaseline.md#endpoint-drain)。

下表为 10 项已有固定上限（ms，三轮中位数），每格列 a2 → b1，音符、力度按相同视口分列。

| 负载 | 音符 | 力度 | 每项上限 |
|---|---:|---:|---:|
| 类人化后 8,192 Tick | 134 → 144 | 197 → 191 | 350 |
| 类人化后 16,384 Tick | 245 → 244 | 260 → 244 | 600 |
| 量化后 8,192 Tick | 152 → 123 | 152 → 154 | 350 |
| 量化后 16,384 Tick | 220 → 223 | 220 → 226 | 600 |

另两项为增改 1 个对象的边界编译 111.32 → 125.08（上限 300），并发编辑编译 164.97 → 183.16（上限 1,000）。10 项均满足上限。

**唯一相对复核项。** 236 个中位数中，`human.original.32768.settled.ms` 从 742 到 989 ms（+33.3%）。它在[执行类人化之前](../../eng/PostEditProbe/Program.cs#L146)测量，且[两视图都连续两次空闲](../../eng/PostEditProbe/Presentation.cs#L163)才停表；同窗音符、力度完整可见分别为 175 → 194、369 → 462 ms。该项不同于编辑耗时，也不测音频。

为避免只与既有记录比，旧 A、新 B 重新同机交错，每次新进程，均用 `guard human` 完整百万音符用例。沿用同一探针源码，由两个冻结版本各自构建，核对各 25 个加载目录 DLL 与对应清单一致；主端摘要 `5ED7271ADA5C` / `20E83869AA47`，探针 `9AFD16140B49` / `B9415F8FB81A`。每次分别核对 22 项选择、查询与窗口指纹、6 GiB 进程树上限、3 GiB 预留、临时资源和关项目释放，8/8 通过。

| 同轮运行顺序 | 音符 A → B | 力度 A → B | 连续空闲 A → B | 空闲差 B − A（ms） |
|---|---:|---:|---:|---:|
| A、B | 214 → 174 | 444 → 347 | 1,070 → 754 | −316 |
| B、A | 197 → 166 | 419 → 372 | 868 → 854 | −14 |
| B、A | 205 → 179 | 412 → 431 | 984 → 992 | +8 |
| A、B | 188 → 177 | 410 → 355 | 1,051 → 918 | −133 |
| 各列中位 | 201 → 175.5 | 415.5 → 363.5 | 1,017.5 → 886 | −73.5 |

同机交错未复现持续性退化，原对照的相对超线仍保留。差值中位数按对计算，不等于两列中位数之差。样本数有限，不能反向推断“播放修复加速绘图”。

严格比较没有静默放行：与早期 R1～R5 对照在 `human.original.1024.pixels` 首先报错；以 a2 的全部结果作基准则 89 项输出相同，仅上述一项 Review，启用 `-FailOnRegression` 时两次均返回 1。[比较器自检](../../eng/Testing/Test-PostEditPerformanceComparison.ps1)的 13 个负例全部拒绝；额外只把 `edge.selection` 的结果数量 1,382,908 改成 1,382,907 的临时对照，也准确报出对应字段。另跑 [Quick / P3～P5](../../eng/Testing/Baselines/BulkEdit-Quick-P3-P5.json) 8,192 × 3 轮，每轮 16 条结果，指纹一致，性能信号 0。

### 8.5 历史结果仍可复算

使用同一份 `Export-PlaybackBaseline.ps1 -Check` 分别重读，下面各包索引、摘要及重算一致。健康违规和缺测为各包已记录的原值，不是新跑了这些轮数，也不等于历史组都通过。

| 数据集 | 报告 | 轮 | 行 | 健康违规 | 缺测 |
|---|---:|---:|---:|---:|---:|
| [VI-0](../../eng/Testing/Baselines/Playback-VI0/index.json) | 38 | 100 | 4,279 | 48 | 39 |
| [VI-a1](../../eng/Testing/Baselines/Playback-VIa1/index.json) | 112 | 308 | 7,515 | 40 | 58 |
| [VI-a2](../../eng/Testing/Baselines/Playback-VIa2/index.json) | 133 | 363 | 5,554 | 117 | 159 |
| [VI-b1](../../eng/Testing/Baselines/Playback-VIb1/index.json) | 42 | 117 | 4,967 | 48 | 60 |
| [VI-b1 独立缓存](../../eng/Testing/Baselines/Playback-VIb1-Stems/index.json) | 2 | 2 | 10 | 0 | 0 |

## 9. 验证边界与下一步

按 03 A 采用当前实现，结论限于软件逐帧、模拟排队和实测设备端点。证据不支持把“队列尚有内容”直接等同于人耳听到截尾，也不能保证未知驱动的队列估算精度。手动中断不补播未出队内容。保留 §5.3 的下限起播欠载给 VI-d0，§7 的播放中排队异常、同步停止和分页事件取消长尾按各自位置复查；未断定那次隔离计时超时已找到唯一根因。复测需要对照时，不要把缺测或异常样本替成零。

下一项为 [VI-b2：正 Tick、零帧范围及段边界](17-Batch-VI-Implementation-Plan.md#zero)，不属于本轮。自然结束的[人工验收 ①](19-Batch-VI-Verification.md#uat)按原计划到 VI-c 后合并进行，不在此处提前登记通过。
