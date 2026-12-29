# 内存、分页与大工程验证

[文档入口](../README.md) · [当前交接](../STATUS.md)

**先看覆盖索引 §11 和各阶段最终报告**，再查对应设计。M1～M6 是内存阶段，不是编辑器八阶段、EP 批次或首次发布门。测量要区分对象、进程峰值、工作集和释放后的保留；工具见[验证包与探针](../verification.md)。

## 先看结论及替代关系

- [六阶段覆盖索引与签收范围](Midora-Memory-Optimization-Coverage.md) · [六阶段执行与验收计划](Midora-Memory-Optimization-Execution-and-Acceptance-Plan-2026-09-08.md)：2026-09-09 收尾记录说明 MEM-A/B/C 与后续范围。
- [11 GB 现象的起点调查](Midora-Stage8-Memory-Investigation-2026-09-08.md)：最初调查，不能把这里的峰值当作当前预算。
- [M6 Pure MIDI 范围反例与失败证据](Midora-Memory-Stage6-Pure-MIDI-Range-Blocker-2026-09-09.md) · [Pure MIDI 范围修复设计](Midora-Pure-MIDI-Range-Correctness-Repair-Design.md) · [范围对照验证与 MEM-C 结论](Midora-Pure-MIDI-Range-Correctness-Repair-Validation-2026-09-09.md)：先有范围反例，再有独立修复及 3,157 项回归；MEM-C01～07 人工通过。保留阻塞时的失败测试。
- [M6 Int64 诊断原暂缓方案](Midora-Memory-Stage6-Diagnostics-Design.md) · [Int64 诊断与 README 截断设计](Midora-Int64-Diagnostics-and-Bounded-Readme-Design.md) · [诊断实现、复测与原样本索引](Midora-Int64-Diagnostics-and-Bounded-Readme-Verification.md)：暂缓已被实际实施取代。INV-117 的完整诊断与 MIDI README 前 1000 条是不同输出；总体人工通过不等于 D01～05 逐项重测。

## M1～M3：只读值、生命周期和页

- [M1 验证与 A 组交接](Midora-Memory-Stage1-Validation-Report-2026-09-08.md) · [M1 只读值设计](Midora-Memory-Stage1-ReadOnly-Values-Design.md)：先看验证，再查设计。
- [M2 验证、A 组及焦点复验](Midora-Memory-Stage2-Validation-Report-2026-09-08.md) · [M2 生命周期与释放设计](Midora-Memory-Stage2-Lifecycle-Design.md)：含 A 组与切页焦点复验。
- [M3 总验证](Midora-Memory-Stage3-Validation-Report-2026-09-08.md) · [M3 预算与租约](Midora-Memory-Stage3-Budgets-and-Leases-Design.md) · [M3 代管 opaque payload](Midora-Memory-Stage3-Opaque-Payload-Design.md)：M3 预算、租约及大载荷。
- [M3 构页与回读](Midora-Memory-Stage3-PageBuilder-Design.md) · [M3 稳定 ID 校验](Midora-Memory-Stage3-Stable-ID-Validation.md)：构页和稳定 ID 的独立证据。

## M4～M6：流式保存、编辑历史与回收

对应的成功逻辑编译结果有独立的[LC-T1～T3 线](../compiler/README.md)。

- [M4 验证与 B 组交接](Midora-Memory-Stage4-Validation-Report-2026-09-09.md) · [M4 Conductor 流式处理](Midora-Memory-Stage4-Conductor-Streaming-Design.md) · [M4 M11 值根与修订](Midora-Memory-Stage4-M11-Value-Roots-Design.md)：M4 总报告与 Conductor / 值根。
- [M4 工程包流式读写](Midora-Memory-Stage4-Package-Streaming-Design.md) · [M4 Protobuf 流式读写](Midora-Memory-Stage4-Streaming-Protobuf-Design.md)：包级与消息级边界分开。
- [M5 总验证](Midora-Memory-Stage5-Validation-Report-2026-09-09.md) · [M5 安全探针与测量修正](Midora-Memory-Stage5-Probe-Results-2026-09-09.md) · [M5 逻辑音符与历史设计](Midora-Memory-Stage5-Requirement-Trace-and-Design.md)：M5 结论先于探针过程；校正前的测量不能混算。
- [M5 M13 共享历史](Midora-Memory-Stage5-M13-Shared-History-Design.md) · [M5 紧凑诊断](Midora-Memory-Stage5-Diagnostics-Design.md)：Undo 共享与诊断对象分别核算。
- [M6 总验证与 MEM-C 签收](Midora-Memory-Stage6-Validation-Report-2026-09-09.md) · [M6 设计与范围](Midora-Memory-Stage6-Requirement-Trace-and-Design.md) · [M6 操作覆盖及待补 oracle](Midora-Memory-Stage6-Operation-Coverage-Audit.md)：M6 当前结论覆盖当时阻塞状态；并非所有历史 oracle 都已追加。
- [M6 异常关闭资源回收](Midora-Memory-Stage6-Cleanup-Design.md) · [M6 清理故障回归](Midora-Memory-Stage6-Cleanup-Validation.md)：回收故障单独复核。
