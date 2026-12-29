# 导入与文件输出｜任务规则

[根约束](../../AGENTS.md) · [按原条号查找](../maintenance/instructions.md) · [文档导航](../README.md)

覆盖 SMF 导入、导出和两类文件的共同命名。依据 [SRS 14](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md)、[15](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md)、[23](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) 及 §24.12。参见 [MIDI 索引](../midi/README.md)。

## 7. 已确认规则（原编号）

<a id="r7-13"></a>

**§7.13 SMF 编码**

**编码特例。** “清理”不含 §14.11 及 §14.12.7 明定的起始初始化（INV-034/085），也不含长 delta 占位。不可擅加终止清理或把这些编码步骤搬到 canonical。

> 原约束（按上面的适用范围读取）：初版 SMF Type 1 导出固定：Tempo 以十进制 `60,000,000 / BPM` 后只执行一次 `AwayFromZero`，24-bit 越界即失败；Time Signature 固定 `cc=24`、`bb=8`；Bank 顺序固定 CC0→CC32→Program；Channel Event 显式 status；文本 Meta 严格 UTF-8；导出器不得在 canonical 之外追加 Channel 清理。Track 顺序为 Conductor→global Arrangement order 过滤出的 Pure MIDI Tracks→Logical Unit Tracks（Port/Channel 顺序）；Pure MIDI 每 Track 一个 MTrk 并保留名称与自身 EOT，Logical 每 Unit 一个 MTrk 并使用统一 endTick。导入单独支持合法 Running Status，但不保存其 wire 表达。

<a id="r7-14"></a> **§7.14 Channel 10 初始化。** MIDI 导出的 Channel 10 melodic 初始化固定为每个 Logical Channel 10 Unit MTrk 与 Melodic Channel 10 Pure MIDI MTrk，在相对 tick 0、Track Name/MIDI Port/结构 Meta 后、canonical 事件前各写一次 Roland GS Normal Part `F0 41 10 42 12 40 10 15 00 1B F7` 与 Yamaha XG Normal Part `F0 43 10 4C 08 09 07 00 F7`，顺序 GS→XG。Percussion Root、不使用 Channel 10 的 MTrk 和 Conductor 不写；不得发送 GS/XG/GM Reset 或改变 canonical Bank/Program。

<a id="r7-15"></a> **§7.15 文件名。** MIDI 导出和音频文件渲染必须共用确定性的 Windows 安全文件名合法化与冲突检测服务：NFC、SRS 14.17.4 固定不安全字符表连续段替换为 `_`、设备保留名前缀 `_`、255 UTF-16 code unit、text-element 安全截断、NFC + OrdinalIgnoreCase 冲突键、稳定 ` (n)` 后缀。任务开始前预览并冻结全部最终路径；合法化不修改 Project 源名称、不进入 Undo / Redo，已有目标不参与后缀分配且仍须明确覆盖授权。

<a id="r7-16"></a>

**§7.16 输出模板**

**命名范围。** 下面的 Port/Channel 名用于 Logical Unit。Pure MIDI 事件轨使用冻结用户轨名及 §14.8.2 回退；不要把文件名合法化应用到 Track Name（INV-036/045）。

> 原约束（按上面的适用范围读取）：初版输出模板固定：整曲 MIDI / 音频为 `<ProjectStem>.mid/.wav`，ProjectStem 依 Project 名称、当前 `.midora` stem、模式 fallback 选择；分 Track 为 `<NN> - <LogicalTrackDisplayName>.mid/.wav`，NN 使用整个 Project 的一基手动顺序且至少两位；逐 Port MIDI 为 `Port <PP>.mid`；Readme 为 `README.md`。MIDI Conductor Track Name 使用任务准备时冻结的 Project Name，空白时回退 `Conductor`；事件 Track Name 为一基 `Port <P> / Channel <C>`，不经过文件名合法化。多文件模式选择完整输出目录，不自动增加嵌套目录。

<a id="r7-20"></a>

**§7.20 导入范围**

**输入入口。** 此条限定 SMF 内容；外部单文件请求的四种扩展名路由另按 INV-130，不扩大可接受的 MIDI 格式。

> 原约束（按上面的适用范围读取）：`Open MIDI as New Project` 只接受 SMF 1.0 Format 0/1 + TPQN，支持 Running Status、MIDI Port、多 Channel MTrk 拆分与 opaque SysEx/Meta 保留，并 detached/原子提交；不支持 Import into Current Project、Format 2、SMPTE division 或字节级 round-trip。

<a id="r7-21"></a> **§7.21 opaque 归属。** SMF MTrk 按 Port/Channel 拆分时，opaque SysEx/Meta 必须按 source MTrk/effective Port 恰好保留一次；没有 Channel bucket 但需要保留 opaque/空结构时使用确定的 structure-only Pure MIDI Track。不得把 opaque 复制到每个派生 Track、静默丢弃或虚构 Channel Event。

<a id="r7-32"></a> **§7.32 SMF 容量。** 2026-09-10 已实施的 SMF 编码边界：超长 delta 仅由导出器插入空 Text Meta `FF 01 00` 分段，Compiler 不增加间隔扫描，Project/canonical/音频不包含占位。每个 MTrk 数据区最多 `0xFFFFFFFF` 字节（4 GiB − 1 byte，不含 8 字节 chunk 头），不因大小拆分，超限只令本次 MIDI 导出原子失败，编译不感知；不能误作整个 `.mid` 文件上限。保持其他 MIDI 硬限制，填充前做安全字节预算，有界流式写入且可取消，成功只给导出级 Info/README 汇总。完整规则见 SRS §14.12.2/8/9、§14.15.7、§14.19.8 与 INV-118；实施与验证见 `misc/midi/Midora-SMF-Encoding-Boundaries-Implementation-2026-09-10.md`。不得恢复旧超长 delta 一律拒绝行为，不得把计数流验证等同于真实 4 GiB 文件 I/O 验证。

[SMF 上限实际验证与未测边界](../midi/Midora-SMF-Encoding-Boundaries-Implementation-2026-09-10.md)
