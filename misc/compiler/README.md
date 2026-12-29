# 编译、稳定 ID 与事件乐器

[文档入口](../README.md) · [当前交接](../STATUS.md)

从 [§12 编译与 Canonical Compiled Result](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) 和 [任务规则](../rules/core.md) 入手。INV-009/010 要求全量与增量等价；消费者不能重释正式结果。

## 辨别仍有效的决定

[ADR-CORE-035](Midora-Core-Architecture-Decisions.md#37-adr-core-035稳定-id-部分仍有效mapping-部分已由-adr-core-052-取代q-nui-024q-nui-025单-long-稳定-id-与历史-mapping-abi-v2) **没有整条作废**。共享单调正 long 身份看 INV-040、§16.13.2 与 [Q-NUI-024 原问答](../history/Midora-Non-UI-Decision-Question-Library.md#q-nui-024midoraid-改为单个-long-的稳定-id)、[025 编码](../history/Midora-Non-UI-Decision-Question-Library.md#q-nui-025单-long-稳定-id-的-v1-精确持久化编码)；其中历史 Mapping ABI v2 已由 [ADR-CORE-052](Midora-Core-Architecture-Decisions.md#54-adr-core-052已接受mapping-function-使用受限表达式-abi-v3) 的受限表达式 ABI v3 取代（§9、INV-029）。这不决定 Batch Edit 的表达式合同。

- [ADR-CORE：核心、格式与语义决定](Midora-Core-Architecture-Decisions.md) · [全链 long 稳定 ID](Midora-Stable-Id-Long-Refactor-Requirement-Trace.md)：对照稳定 ID 落地；历史 C# 签名不是可执行入口。
- [Mapping 编辑、音符放置与表达式收缩](Midora-Mapping-Editing-and-Note-Placement-Requirement-Trace.md) · [Mapping Function 单行弹窗与函数白名单](Midora-Mapping-Function-Modal-Editor-Requirement-Trace.md)：先看前篇 §6 的能力收缩，再看弹窗与省略 Math 前缀；勿从早期资料恢复自由 C#。

## 逻辑编译结果与退化复查

参照 [LC 探针口径](../../eng/LogicalCompiledMemoryProbe/README.md)。定位时间退化要保留初版数据、后续实现与失败重试。

- [LC-T3：紧凑表示、对照与验收](Midora-Logical-Canonical-Compact-Implementation-2026-09-10.md)：最终紧凑记录与来源 sidecar，LC-T3 已独立落地并获验收。
- [LC 时间退化分析与候选路线](Midora-Logical-Canonical-Time-Optimization-Analysis-and-Plan-2026-09-10.md) · [LC-T1/T2 时间回收与验证](Midora-Logical-Canonical-Time-Implementation-2026-09-10.md)：分析不是实施记录；T1/T2 达标不表示 T3 取消。
- [逻辑编译结果的内存设计](Midora-Logical-Canonical-Memory-Design.md) · [逻辑编译产物的消费者](Midora-Logical-Canonical-Consumers-Design.md) · [逻辑编译首轮内存实测](Midora-Logical-Canonical-Memory-Verification-2026-09-10.md)：首轮内存方案和时间回退证据，不是最终时延。

## 生命周期与编译边界

- [事件乐器生命周期及编辑修复](Midora-Event-Instrument-Lifecycle-and-Editor-Fixes-Requirement-Trace.md) · [Loop 端点草稿与编译约束](Midora-Event-Instrument-Loop-Draft-Requirement-Trace.md) · [短于模板时仍须进入 Loop](Midora-Loop-Entry-Requirement-Trace-2026-09-07.md)：草稿允许缺端点，编译需验证；Loop 进入条件按 INV-081/114，不以模板总长作起点。
- [逻辑参数定义原子迁移](Midora-Logical-Parameter-Definition-Migration-Requirement-Trace.md)：定义迁移不放宽 Step 限制。
- [增量编译与 Full 对照](Midora-Incremental-Compiler-Requirement-Trace.md) · [乱序集合输入的确定性](Midora-Compiler-Unordered-Input-Requirement-Trace.md) · [Int64 时间裁剪](Midora-Compiler-Int64-Clipping-Requirement-Trace.md)：回归查重编译、乱序输入与数值边界。
- [损坏乐器占位的编译边界](Midora-Damaged-Placeholder-Compilation-Requirement-Trace.md) · [损坏占位仍保留稳定 ID](Midora-Damaged-Placeholder-Stable-ID-Requirement-Trace.md)：编译失败与身份完整性分开；渲染见 [音频消费者](../audio/Midora-Audio-Render-Damaged-Binding-Requirement-Trace.md)。
- [领域与编译器符合性矩阵（旧模型）](Midora-Domain-Compiler-Conformance-Matrix.md) · [作用域校验与旧 Folder 限定](Midora-Scoped-Semantic-Validation-Requirement-Trace.md) · [Library Folder 诊断作用域（历史）](Midora-Compiler-Folder-Diagnostic-Scope-Requirement-Trace.md)：可追踪历史作用域，Library Folder 不是现行模型，改看 §§23～24。
