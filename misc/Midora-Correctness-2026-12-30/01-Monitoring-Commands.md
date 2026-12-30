# GP1｜解除 Mute / Solo 时不再误拒绝控制消息

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 01](10-Acceptance.md#uat-gp-01) · [下一阶段](02-Scope-and-Boundaries.md)

**状态：GP1a/b 已完成，静默工程复验和[人工 01.a～b](10-Acceptance.md#uat-gp-01-result) 均通过。** [复验记录](#gp1-evidence)针对 [PM-02](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-02) 以及批次交接。**不承诺本步能消除切换断音或恢复错误**。原异常：`The audio worker MIDI command payload is invalid. (Parameter 'command')`。

## 输入和底线

- [§13.12.6 Reverb / Chorus 禁用](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) · [§23.13.2 音频特权](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [§14.12.5、7 文件保留和初始化](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md) · [INV-011、016、060、070](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。本步无需先改监听规格。
- 基于当前播放修订、有效 M/S 集合、正式恢复组和**已经在用的 Unit 路由**，提交一批完整可执行的监听命令，或明确失败且原状态可用。只处理消费侧，不改项目、历史、编译指纹、MIDI 文件或混响/合唱支持范围。不把“投影忽略”等同于“数据非法”。

### 2026-12-30 实施约束与 SRS 同步检查

**无需更新。** 这是按上列现行 NOFX 条款和 §13.10 的监听边界修正消费路径。Playing / Buffering 按第一未消费帧取正式恢复消息；识别角色和 Pure MIDI Root 来源后，复用常规音频准入条件，在组成 IPC 批次时排除不执行的效果发送量（含显式与派生零值）。保留来源开关、清音、合法恢复的相对次序与活动 Unit；真正无效的消息、缺失路由和容量不足仍应拒绝，不增设重试或降级发送。

仅影响当前运行时的命令构造与完整交接。沿用单写者、先验证与容量检查、同步事件需求、最后一次发布写指针的事务；不改命令 ABI、缓存格式、源数据、项目展示持久化、编译及导出。不在本步改变范围恢复内容、静音轨的事件筛选、声音连续性或 Stop 规则。

**GP1b 补充边界。** 接收侧复现：已取 1,023 条、下一次完整发布 2 条时，原合并会只取来源开关。按 [ADR-AUDIO-029](../audio/Midora-Audio-Backend-Architecture-Decisions.md#gp1-handoff) 将同一写指针快照内的连续监听命令视作不可拆的前缀。另测换代未预填满、Stop 抢占与持久会话过期写入，不能让接收端等待已不再生产的旧数据。

<a id="gp1a"></a>

## GP1a · 用真实发送端复现，再统一投影

1. TPQN 480，A/B 共享 Root，A 在 10 写 CC11=43，40 写 CC91=40、41 写 CC93=36；B 有持续内容。冻结消费帧到 Tick 120，分别解除 A 的 Mute、取消 B 的 Solo。[PlaybackTests](../../src/midora-core/Midora.Playback.Tests/PlaybackTests.cs) 的假设备可给出位置，但接收器必须接到真实 [SharedAudioWorkerControl](../../src/midora-audio/Midora.Audio/SharedAudioWorkerControl.cs) 写入与读回，不能只检查构造成功。
2. 逐项交换：仅 91、仅 93、两者、两者均 0、两条首次都在 150（起点仍可能有系统零值）、只剩 CC11、两条消息来自不同轨、取消逻辑轨 Solo 间接恢复 MIDI。旧版失败先留存。命令环未满也会失败，不归因于设备、Worker 退出或重试次数。
3. 对照 [常规计划](../../src/midora-core/Midora.Playback/MidiRenderPlanAdapter.cs) 与[分页投影](../../src/midora-core/Midora.Playback/CanonicalMidiRenderEventPageProvider.cs)，在 [PlaybackController.ApplyMonitoringChange](../../src/midora-core/Midora.Playback/PlaybackController.cs) 仍保有消息角色、来源和路由时共用准入规则。只有允许忽略的消息不产生发送命令；其他合法消息保持原顺序、来源和活动路由。只剩来源开关仍须提交。非法逻辑目标仍在原门拒绝，不得放宽 IPC、吞异常或让后端执行效果。
4. 对照同一输入的编译事件、逐轨 SMF 与最终音频命令。前两者仍有用户原值和重复，SMF 专属零值仍单列；不会把显式 BASS 忽略推广到所有未识别消息。

<a id="gp1b"></a>

## GP1b · 失败原子性与重试

- 逐轨、组、批量、Reset All、已在 Buffering、开头无历史、最后一帧、Stop 抢占均测。对照 [共享区的拒绝与优先级测试](../../src/midora-audio/Midora.Audio.Bass.Tests/SharedAudioWorkerControlTests.cs)、[桌面批量监听](../../src/midora-desktop/Midora.Desktop.Tests/TrackMonitoringBatchTests.cs)及持久会话。分别断言 UI、控制器开关、事件需求、队列、消费端最终状态。修合法输入不能导致命令落在上次播放。
- 按投影后的真实批次做容量预检。空余刚好、少一位、绕环、非法内容放在末项、并发 Stop、下一次合法替换。调查基线协议 v10 的 1,024 项和 1,053 条反例是**另一条失败路径**；若无法完整提交就按约明确拒绝，不能先发布一半、扩容掩错或静默丢控制。失败后原过滤不变且下一次可正常操作。
- 原调查中 Cyber Night 有 49/235 次解除 Mute 被拒，另有 Solo 反例；获当次授权才复跑同一表。目标是这些合法批次不再出现该异常，保留 eek 与 Tick 0 阴性对照。样本不可用时用自包含合成例做自动门，外样本单记未跑，不拿合成结果顶替。

**交付条件：** 给出修前拒绝、修后实际命令、故意非法批次无半提交、正式 MIDI 未改四类证据。交 [01](10-Acceptance.md#uat-gp-01)；后续 GP3 改恢复内容、GP6 减少冗余恢复时都重跑。若新路径不再需要恢复包，另留直接投影用例，不能以“没走到”证明修好。

<a id="gp1-evidence"></a>

## 2026-12-30 · 工程复验

| 步骤 / 来源 | SRS 同步 | 版本、环境、输入与复跑入口 | 修前 → 期望 → 修后 | 正反例、性能与资源 | 结果、缺口与下一步 |
|---|---|---|---|---|---|
| GP1a / PM-02 | 无需更新，§13.10.7、§13.12.6、§23.13.2；§14.12.5、7 保持文件行为 | `338086e` 上的 GP1，Release win-x64，48 kHz；Playback.Tests 的 `MonitoringProjection` 系列，外样本见下表 | 最小组修前 7 例中带效果的 6 例报原错；只保留 CC11 的阴性例通过。修后全部按预期读回，不需要失败重试 | 常驻、分页、显式和派生零值、纯开关、混合 Solo、Buffering；编译和逐轨 SMF 仍保留发送量、重复和独立初始化 | 静默通过；交 01.a。中途控制状态另按 GP2～5 处理 |
| GP1b / PM-T03 | 无需更新，§13.10、INV-011、016、060、070；见 [ADR-AUDIO-029](../audio/Midora-Audio-Backend-Architecture-Decisions.md#gp1-handoff) | 同版 Native AOT Worker、控制协议 v10。共享区、滚动源、原生离线解码和两视图的测试入口见下 | 原合并在 1,023+2 时拆批；精确终点有未消费命令。修后同一已发布前缀整取或留队，终点无积压 | 1,024 项 × 24 字节，不扩容；过载、末项错误、绕环、换代、Stop、重播；热循环零托管分配 | 静默通过；交 01.b。无实窗和实际端点结论，声音连续性与静音轨控制交 GP6 |

### 指定实曲：同一离线消费位置的前后对照

本轮获准只读两份 MIDI。导入、编译、从 0 启动可控后端，固定第一未消费帧；使用正式控制器、两个独立映射视图和正式 IPC 校验。逐轨先 Mute 后解除，另对 eek 第一轨 / Cyber Night 的 `NOTE 1` 单独 Solo 再解除。分母是解除次数。未读用户音色库，未播放或回写。

| 输入 / Tick | 解除 Mute 失败：修前 → 修后 | 解除 Solo 失败：修前 → 修后 |
|---|---:|---:|
| eek · 0、1、5,632、16,895 | 0/40 → 0/40 | 0/4 → 0/4 |
| Cyber Night · 0 | 0/47 → 0/47 | 0/1 → 0/1 |
| Cyber Night · 1、26,112、78,000（每处） | 16/47 → 0/47 | 1/1 → 0/1 |
| Cyber Night · 86,015 | 1/47 → 0/47 | 1/1 → 0/1 |
| **Cyber Night 合计** | **49/235 → 0/235** | **4/5 → 0/5** |

- 修前先记录真实拒绝并检查队列仍空，**仅在探针内**去掉这两类发送量再恢复现场。修后正常提交，不重试。以 T=26,112 的 Solo 解除为例，原 392 条中有 32 条发送量，新版一次提交 360 条。两曲共 568 批、3,486 条，发送与实际读回逐条相同；9 个位置的有序命令摘要与修前剔除后的对照相同。
- 扩展另跑：在帧 0、1、表中各曲的 5,632 / 26,112 Tick 对应帧、末帧分别模拟 Playing 和 Buffering，另验精确终点（仅 Playing）。逐轨与每个 Root 的 M/S、批量静音、批量 Solo、组合、Reset All。eek 747 批 / 10,856 条，Cyber Night 2,331 批 / 138,588 条，均完整读回；同位置两状态的命令摘要一致。这是命令对照，不是实际端点欠载或实曲听感对照。

### 固定回归与复跑入口

Windows x64，SDK 10.0.404，Release。验证脚本 `Run-MidoraDesktop.ps1 -PrepareOnly` 仅用于准备配套正式 Worker，另构建 `Midora.Desktop`，0 警告、0 错误。按 [静默规则](../../eng/Testing/README.md) 为各测试项目显式传 `-e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0`。原生组设置同版 `MIDORA_BASS_NATIVE_DIR`、`MIDORA_TEST_NATIVE_AOT_FILE_WORKER`，`MIDORA_TEST_SOUNDFONT_PATH` 使用隔离合成测试音色；不要求指定曲目或用户音色库才能跑固定用例。

| 工程门 | 复验结果和重点 |
|---|---|
| Compiler.Tests 605、MidiExport.Tests 91（全项目） | SubVoice 的 CC91、93 仍报 MIDORA1242；不变更文件消费者。 |
| Playback.Tests 312（全项目） | `MonitoringProjectionTests.cs`：Mute、Solo、组、批量、Reset、Stop 和常驻/分页。CC11=43、CC74=91、来源顺序、活动路由与清音保留，只有 FX 的轨也有启用命令；未补旧 Note On。逐轨解析 SMF，核对开头每轨各两条零值、原发送量及重复、终点清理归属。 |
| Audio.Bass.Tests 162（定向） | `SharedAudioWorkerControlTests`、`MidiRenderEventStreamProtocolTests`、`WorkerBufferingRecoveryTests`、`RollingPreparationRenderSourceTests`、`PlaybackSpanRenderSourceTests`，并含原生监控、NOFX、控制轨与缓存、子帧、模式消息、持久主机及策略等。 |
| AudioDevice.BassWasapi.Tests 93（全项目）、Desktop.Tests 8（定向） | 设备层静默单测；`TrackMonitoringBatchTests`、`RejectedMonitoringRevertsTrackAndSharedSwitchesInBothViews` 核对单轨、组、多选、Reset 被拒时的两个视图与重试，音乐修订不变。 |

**最终合计 1,271 通过，所选范围 0 失败、0 跳过。** 并发绕环、零分配、终点、事件代交接及两种滚动解码 6 例另连续复跑 3 轮，均通过，不重复计数。不是完整实时发布门。

1. **容量与回滚。** 真实 1,053 条组禁用被整批拒绝；先单静音 A 后另 1,052 条也被整批拒绝，随后 Reset 只需启用 A。分页例：空余少一位时读写位置、需求与过滤不变，腾出一位可整批绕环并正好填满，代次 0 → 1 → 拒绝仍为 1 → 2，在帧 9,000 重新读到 CC11=75。直接注入非法末项或破坏第二条线格式均不提交有效前缀。协议容量为硬限制，不能把“队列满”误报为已修复。
2. **收发与生命周期。** 12,000 对开关与控制消息并发绕环不拆对、不乱序。1,023+2、1,024+1,024、恢复答复和 Stop 交错分别验证。预热后 10,000 轮单取、整取与恢复消息传输测得当前线程 0 B 托管分配。双持久主机 24+39 次用刻意无效的计划路径在访问设备前结束，验证过期写入失败、下一代隔离，不作为实际播放成功计数。
3. **合成音源离线 PCM。** `BassMidiRendererIntegrationTests.Monitoring*`：待换代的旧源没有可产 PCM 时，已应用其开关仍能继续接收新批，4,096 帧逐样本对照通过。真实控制器在帧 6,000 解除预先静音，常驻与分页均经写入、读回和滚动预填；后续 18,000 帧双声道位级等于同处显式写 CC11=43 的参考，且区别于 127。终点测试修前返回结束但命令未消费；修后倒数一帧仅交付 1 帧，精确终点连续 6 批各 1,024 条不新增帧、不滞留。非法和超容量请求在冷启动重置位置前拒绝。

既有工程无需迁移、重编保存或调整发送量。两份手验副本均重开、无诊断、复测 Stop 与重播。工程复验未开实际桌面窗口、未输出到 WASAPI；[人工 01.a～b 的结果](10-Acceptance.md#uat-gp-01-result) 单列。
