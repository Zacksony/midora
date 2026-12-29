# SMF 导入与 MIDI 导出

[文档入口](../README.md) · [当前交接](../STATUS.md)

先查 [§23 Pure MIDI 与导入](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md)、[§14 导出](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md)、[§24.12 顺序](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md#2412-smf-导入与导出顺序)。处理实际文件还须核对[编码与命名规则](../rules/midi.md)。播放端收到的事件不是 SMF 导出字节的镜像。

## 超长时间和大文件

[Q-NUI-021](../history/Midora-Non-UI-Decision-Question-Library.md) 与 ADR-CORE-010 的“超长 delta 一律拒绝”已被专项决定取代，只限相应问题。

- [SMF 编码边界决定](Midora-SMF-Export-Timing-Padding-and-Size-Limits-Architecture-Decisions.md)：决定和检查归属；尾部“待实施”指设计日。
- [SMF 长 delta、MTrk 上限及验证](Midora-SMF-Encoding-Boundaries-Implementation-2026-09-10.md)：实现与验证，含计数流和真实写出的区别。单个 MTrk 数据区上限不是整文件上限。
- [导出 spill 来源身份修复](Midora-SMF-Spill-Source-Identity-Repair-2026-09-11.md)：Golden Hour 大样本、落盘读取和稳定 ID，不能通过放宽 ID 校验解决。

## 从源到轨道

- [Pure MIDI 分轨及 SMF 导入设计](Midora-Pure-MIDI-Tracks-and-SMF-Import-Architecture-Decisions.md) · [SMF 导入与 Root 模型实现](Midora-Pure-MIDI-Tracks-and-SMF-Import-Requirement-Trace.md)：Root 身份、按有效 Port/Channel 拆分及 opaque 归属；文本兼容查 ADR 内 Windows-31J 修订。
- [TPQ 取值范围](Midora-TPQ-Range-Requirement-Trace.md) · [拍号与 TPQ 兼容](Midora-Time-Signature-TPQ-Compatibility-Requirement-Trace.md)：TPQN 数值上限与拍号可表达性分开；极端计算见 [Tick 防护](../editing/Midora-Extreme-Tick-Overflow-Protection-Implementation-2026-09-10.md)。

## 导出产物

相关工程会话的文件操作查 [§19 输出与任务](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md)。

- [导出起始效果控制器归零](Midora-MIDI-Export-Effects-Off-Initialization-Requirement-Trace.md)：§14.12.7 / INV-085，起始 CC91/CC93 与用户事件按序共存，不改 canonical。
- [导出 README：Note On 准确计数](Midora-MIDI-Export-Readme-Note-Count-Requirement-Trace.md)：INV-084；超量诊断的摘要另见 [Int64 诊断与 README](../memory/Midora-Int64-Diagnostics-and-Bounded-Readme-Design.md)。
- [Unit 分轨的历史实现](Midora-MIDI-Export-Unit-Track-Requirement-Trace.md)：Logical Unit 部分仍有参考价值；不可把 Pure MIDI 同 Root 的多条 Track 折成一个 MTrk。
- [已取消的项目导出默认值](Midora-MIDI-Export-Settings-Requirement-Trace.md)：被 [ADR-CORE-048](../compiler/Midora-Core-Architecture-Decisions.md#50-adr-core-048已接受playback-归属-application-preferencesexportrender-参数仅为任务-draft) 取代，任务参数不回写工程。
