# 大量编辑、选择与时间线性能

[文档入口](../README.md) · [当前交接](../STATUS.md)

先区分命令准备慢、提交后慢和选择结果错。三者使用不同的[回归包](../verification.md)。约束查 [§20 通用交互](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md) 与 INV-077、095～100。整轨、跨实例和 TPQN 转换另见[协调专题](../coordination/README.md)。

## 按症状复现

三个签收批次独立。性能样本与正确性反例不能代替彼此，也不能推定所有机器或规模均通过。

- [P3～P5：结果选区、分割与 CC 粘贴](Midora-Bulk-Edit-P3-P5-2026-12-17.md)：UAT-P-01～05；大选区生成、Split 端点与事件点，前序是 [C4d P1/P2](../coordination/Midora-C4d-Direct-Note-Paste-2026-12-17.md)。
- [R1～R5：编辑后重绘与编译](Midora-Post-Edit-R1-R5-2026-12-18.md)：UAT-R-01～05；编辑后 Note、Vel、编译与撤销恢复，和粘贴命令本身分开计时。
- [EC：碰撞后的存活选区与属性回归](Midora-Edit-Selection-Correctness-2026-12-18.md)：UAT-EC-01～03；发生碰撞后，用属性和后续命令验证结果 ID，而非只看染色。
- [粘贴后选区与命令路由修复](Midora-Clipboard-Selection-Routing-Repair.md)

## 理解事务成本

旧实现里的“等待验收”仅描述当时。手势和跨宿主编辑还须对照[八阶段](../composition/README.md)与 [EP](../Midora-Editing-and-Playback-2026-12-21/README.md)。

- [批量事务、取消与历史](Midora-Bounded-Bulk-Editing-Requirement-Trace.md) · [有界编辑的桌面命令接入](Midora-Bounded-Bulk-Desktop-Entry-Trace.md)：事务与桌面入口互补；进度窗时机以后续 [W1](../Midora-Editing-and-Playback-2026-12-21/09-Batch-I-Implementation.md) 为准。
- [Direct MIDI 有界事务与资源验证](Midora-Bounded-Direct-MIDI-Verification.md) · [大选区读取、量化后查询修复](Midora-Bounded-Bulk-Read-and-Query-Repair.md)：资源门和准备耗时分开。
- [同工程剪贴板与批量编辑起点](Midora-Project-Clipboard-and-Batch-Editing-Requirement-Trace.md)：早期同工程边界不能代替 C3h。

## 查大规模与极值边界

- [极端 MIDI 分页与规模测试](Midora-Extreme-MIDI-Scalability-Requirement-Trace.md) · [超大时间线编辑与渲染测量](Midora-Extreme-Timeline-Performance-Requirement-Trace.md) · [时间线编辑覆盖审计](Midora-Extreme-Timeline-Edit-Coverage-Audit.md)：早期压力与覆盖范围；后来的观测先查 R1～R5。
- [极端 Tick 溢出与边界验证](Midora-Extreme-Tick-Overflow-Protection-Implementation-2026-09-10.md)：合法 Tick 运算不等于 SMF 文件编码一定成功，另查[导出上限](../midi/README.md)。
- [边界伸缩的 Snap 最小量](Midora-Snap-Aware-Resize-Minimum-Requirement-Trace.md)：边缘伸缩与 Note 创建的 delta 对齐（INV-099）不是同一规则。
