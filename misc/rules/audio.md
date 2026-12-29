# 音频与原生｜任务规则

[根约束](../../AGENTS.md) · [按原条号查找](../maintenance/instructions.md) · [文档导航](../README.md)

覆盖播放、试听、渲染、SoundFont 与原生调用。对照 [SRS 13](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、[15](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md) 和[音频索引](../audio/README.md)；涉及发布、ABI 还要读[交付](delivery.md)，输出文件还要读[导出](midi.md)。

## 4. 音频后端的严格约束

早期阶段描述留作溯源，不能据此判断当前成熟度或授权重写；后半句的验证要求持续有效。

> 当前 BASS/BASSMIDI/BASSWASAPI 代码只是可发声验证，可以重写。不得把“测试能听到声音”等同于时序、状态、资源和容错正确。

<a id="r4-1"></a> **§4.1 原生层隔离。** BASS 是渲染实现细节，不是 Project/Compiler 领域模型。领域层不得暴露原生 handle、BASS 常量或设备回调约束。

<a id="r4-2"></a> **§4.2 Unit 投影和池化。** 正式 canonical 仍保留物理 Port / Channel 分配；音频投影在 canonical 成功后按抽象 Channel Unit 拆分。每个 Unit 以干净的 1-channel BASSMIDI decode stream 语义渲染，由有界可复用 stream pool 执行；不得为 Project 中每个 Unit 永久保留原生 stream。

<a id="r4-3"></a> **§4.3 音色列表冻结。** 所有实际 Port 使用任务开始时冻结的同一程序级 Enabled SF2/SFZ 有序列表及目标 Bank/Program 映射。`.midora`、Project Domain 和 canonical 不得保存或引用 SoundFont。无 Enabled SoundFont 时允许打开、保存、编译和 MIDI 导出，但必须阻止播放、预览和音频渲染。

<a id="r4-4"></a> **§4.4 复用前清理。** 每次 stream 创建、重建和复用前都要清除旧 mode/state，并按 canonical Unit descriptor 显式建立 Melodic 或 Percussion 状态。只有完成精确 NoteOff、Reset 与状态清理后才允许复用。

<a id="r4-5"></a> **§4.5 采样级时序。** 不得用 `Thread.Sleep`、UI 定时器或“调用 API 的瞬间”承担正式 MIDI 时序。事件必须从 Canonical Compiled Result 经统一 tick→sample 映射后做采样级调度；同 tick 顺序必须保留。

<a id="r4-6"></a> **§4.6 NOFX、FIFO 与边界释放。** 所有正式 BASSMIDI Stream 必须启用 `BASS_MIDI_NOFX | BASS_MIDI_NOTEOFF1`。Event Instrument/SubVoice 不得创建或映射 CC91/CC93；Pure MIDI Track 必须允许它们进入 Project、canonical 与 MIDI 导出，音频投影确定性忽略其 Reverb/Chorus 效果且不报一致性 Error。同 Port、Channel、pitch 的重叠 Note 实例按 FIFO 与逐个 NoteOff 配对，硬边界必须按活动实例数完整释放。

<a id="r4-7"></a> **§4.7 插值、复音及预载。** 所有正式 BASSMIDI Stream 固定 `BASS_ATTRIB_MIDI_SRC = 1`（8-point sinc）和 `BASS_ATTRIB_MIDI_CPU = 0`。实时与离线 `Maximum Sample Voices per Unit Stream` 分别配置，默认均为 500；同一任务全部 Unit Stream 使用同一冻结值。Preparing 必须用 `BASS_MIDI_FontLoad` 预加载计划引用的 presets/fallback，不得对实时事件 Stream 调用 `BASS_MIDI_StreamLoadSamples`。

<a id="r4-8"></a> **§4.8 Master 和 Limiter。** 实时链固定为：实际 Port stereo 输出求和 → Playback Master Volume → Limiter v2 → WASAPI；预览也走该链。Limiter v2 固定 stereo-linked、5 ms look-ahead、4× 16-tap inter-sample detector、线性 ceiling `0.8912509`、10 ms hold、100 ms release、无 makeup gain；UI 只显示 `Limiter`。离线整曲链语义相同但补偿前瞻并保持精确 frame 数，不依赖 WASAPI 或物理设备。

<a id="r4-9"></a> **§4.9 回调实时约束。** WASAPI 回调不得编译、分配常规托管对象、阻塞、等待锁、做文件/网络 I/O 或让异常越过 native 边界。回调只消费已准备好的连续 float32 frame，正确处理短读、静音、停止和设备丢失。

<a id="r4-10"></a> **§4.10 活动线程分配。** Playing、Buffering、实时预览和文件 Rendering 阶段的 callback、调度、合成协调、混音、buffer 搬运及文件采样写入线程不得产生托管堆分配。Preparing / Finalizing 可以分配；同进程其他非音频线程可以分配和触发 GC。

<a id="r4-11"></a> **§4.11 frame 协议。** 音频缓冲协议以 frame 为基本单位，显式携带采样率、声道数、sample format、frame count；不得混淆 byte count、sample count 和 frame count。

<a id="r4-12"></a>

**§4.12 设备范围与失效**

**失效边界。** §13.12.8 是 Stream 的严格失效口径；§13.14.5 对实际格式完全一致、已完成且与设备连接无关的 Unit raw PCM 另有“可以保留”的限定。切勿据此保留旧连接、Stream、调度或跨格式 PCM；原约束按严格失效保留。本次不批准更宽复用，涉及调整先列冲突。DX2 短留还须满足 §13.14.9 / INV-137。

> 原约束（按上面的适用范围读取）：必须列出全部 enabled output device 并排除输入、loopback input、disabled、unplugged 和 not-present 端点。实时音频按设备初始化后报告的实际采样率生成；设备或实际采样率变化时丢弃全部 sample-domain 缓存。

<a id="r4-13"></a>

**§4.13 可调参数与归属**

**归属勘误。** 下条“离线 sample voice 上限属于 Project”是旧口径。按 [§15.20.1 归属](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md#15201-归属)、INV-080 和 ADR-CORE-048，仅归本次 Audio Render Dialog / Task Draft，不能恢复 Project 默认值。其余数值、实时设置和缓存约束保留。

> 原约束（按上面的适用范围读取）：Application Preferences 的可调实时参数为：Render-Ahead 20–2000 ms（默认 100）、Device Request 5–200 ms（默认 50）、Realtime Maximum Sample Voices per Unit Stream 1–16,777,216（默认 500）。离线 sample voice 上限属于 Project 的 Audio Render Settings，取值范围相同、默认 500。Session 音频缓存 root 固定为 `<ProgramRoot>\.tmp\AudioCache`，用户只配置 reusable 上限（默认 16 GiB，允许 0）；实时 PCM 不跨进程，不提供 IPC Audio Buffer 设置；设备实际 buffer、callback period 和工作 block 只读。

<a id="r4-14"></a> **§4.14 生命周期及错误码。** BASS/BASSMIDI/BASSWASAPI 的全局初始化、线程相关 device context、原生 handle、callback delegate/GCHandle 和卸载顺序必须集中管理。所有原生调用都要检查返回值，并立即读取当前线程的错误码。

<a id="r4-15"></a> **§4.15 原生固定基线。** 正式原生基线固定为 BASS `2.4.18.3 / 0x02041203`、BASSMIDI `2.4.16.0 / 0x02041000`、BASSWASAPI `2.4.4.1 / 0x02040401` 以及 `bass-native-baseline.win-x64.json` 中的 SHA-256。仓库不保存 DLL；正式构建只接受操作员提供且逐文件匹配 manifest 的二进制，运行时校验完整版本码，不得只校验 API 主版本或自动采用 vendor current/latest。

<a id="r4-16"></a> **§4.16 RIFF 文件事务。** 音频文件渲染输出普通 RIFF/WAVE、stereo、interleaved IEEE float32 little-endian；采样率是用户选择的 8,000–192,000 Hz 整数，默认 48,000 Hz。文件专用 OutputDevice 直接按目标采样率生成，不依赖 WASAPI。超过 RIFF 大小上限时 Preparing 失败，不拆分、不回退 RF64。流式分块写入并使用临时文件—校验—原子发布事务。

<a id="r4-17"></a> **§4.17 延迟基准。** 约 200 ms 端到端实时延迟只是性能测试和架构选择基准，不是 Target Latency 设置，也不决定播放成败。若采用内部音频子进程，IPC 延迟必须计入。

<a id="r4-18"></a> **§4.18 未定语义先决策。** 尚未由规格/ADR确定的音频语义或发布参数不得隐藏在实现默认值里；已确认的 Limiter、tick→sample 取整、WASAPI 模式、工作 block、进程拓扑和 `win-x64` 架构不得重新开放为可选分支。

<a id="r4-19"></a> **§4.19 分发条件。** Midora 初版是免费、开源、非商业软件，但该定位不把 BASS/BASSMIDI/BASSWASAPI 纳入 Midora 的开源许可证，也不自动满足其免费使用条件。正式分发第三方二进制前必须按实际发布主体、收入方式、平台、分发方式和发布时有效条款完成核验并提供 notices；条件不明或商业化时必须先联系权利人确认或取得适用许可。仓库不提交 BASS DLL。

## 7. 已确认规则（原编号）

<a id="r7-3"></a> **§7.3 禁用效果。** 初版正式音频后端启用 `BASS_MIDI_NOFX`；Event Instrument/SubVoice 完整拒绝 CC91/CC93，Pure MIDI Project/canonical/MIDI 导出保留它们，音频投影不解释其效果且不报错。

<a id="r7-4"></a> **§7.4 RIFF 与采样率。** 普通 RIFF/WAVE 取代 RF64；文件采样率可选，实时采样率跟随设备实际值。

<a id="r7-5"></a> **§7.5 重叠 FIFO。** 正式 BASSMIDI Stream 启用 `BASS_MIDI_NOTEOFF1`；同 Port、Channel、pitch 的重叠 Note 实例按最早开始者优先逐个释放。

<a id="r7-6"></a> **§7.6 合成属性。** 正式 BASSMIDI Stream 使用 8-point sinc、CPU 属性 0；Realtime/Offline Maximum Sample Voices per Unit Stream 分别配置且默认均为 500，完美音频一致性测试以未触顶为前提。

<a id="r7-11"></a> **§7.11 音色与预热。** SoundFont 只属于 Application Preferences：保存最多 256 个有序 `{stable application SoundFontEntryId, absolute local .sf2/.sfz path, enabled, optional target Bank MSB/LSB/Program}` 项；稳定 ID 只关联程序级 Instrument Catalog，不进入音频等价性、Worker 重建或缓存身份，也不在 UI 展示。SFZ target 必填，SF2 target 可省略，三字段只能整体出现且均为 0～127。设置 Draft/持久化阶段不复制、不读取完整 SoundFont、不计算内容 SHA-256，也不解析、快照或监控 SFZ 的 sample/include 依赖；只有用户显式 `Scan Presets...` 可流式读取 SF2 `phdr` 元数据并写 `<ProgramRoot>\Data\Catalogs`，不得读取 sample 或隐式触发。音频相关设置成功持久化后必须在 `Saving Settings` 运行时阶段销毁旧 Worker，直接以原路径交给 BASSMIDI（仅 SF2 使用 `BASS_MIDI_FONT_MMAP`），按列表顺序和映射设置 Font handles 并保留新 Worker供后续复用。新建/打开/命令行打开/MIDI 导入形成 Project 会话及 Reset Playback Engine 必须在前台任务结束前接管或预热 Worker，不得延迟到首次 Play；Project 已提交后的预热失败保留 Project、明确报告并允许后续重试。缓存只使用有序配置、主文件长度和 UTC 修改时间的小型描述符身份；它不是内容或 SFZ 依赖校验。
