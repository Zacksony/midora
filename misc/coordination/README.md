# 多实例、配置协调与音乐剪贴板

[文档入口](../README.md) · [当前交接](../STATUS.md)

查规则先读 [§20.6 剪贴板](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、§16.34、INV-093/094、125～130。查进展直接读 [C4 §9 普通版签收](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#uat-c4)。C4d 的阻塞表和候选程序路径是当时情况，不是当前验收入口。

## 当前结论与补证

[C4 §5.3 环境逐项结果](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)：VM-12 已修复并复测；VM-07 缺同用户双登录会话，保留补测、不阻塞。不同用户、普通双窗口和注销重登均不能替代。

- [C4e 正式开放与 UAT-C4 签收](Midora-C4e-Desktop-Rollout-2026-12-18.md)：普通入口、自动验证、[标尺缓存分配专项](Midora-C4e-Desktop-Rollout-2026-12-18.md#marker-cap-allocation) 与 UAT 的证据分开。
- [ADR-MI-001 及后续协调决定](Midora-C1-Coordination-ADR-2026-12-14.md)：架构与协议边界，含已批准的追加修订；旧单实例见 [历史转发方案](../project/Midora-Single-Application-Instance-Requirement-Trace.md)。
- [C1 基础设施与环境待测项](Midora-C1-Foundation-Verification-2026-12-14.md)：C1 原始交接，后续证据在 C4。

## 按业务查执行页

[多实例总任务](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Multi-Instance-and-Clipboard.md) → [C1](../Midora-Next-Development-Requirements-2026-09-11/execution/06c-Multi-Instance-Foundation-C1.md) → [C2](../Midora-Next-Development-Requirements-2026-09-11/execution/06d-Multi-Instance-and-Basic-Clipboard-C2.md) → [C3 签收](../Midora-Next-Development-Requirements-2026-09-11/execution/06e-Complex-Clipboard-and-TPQN-C3.md#c3-accepted)、[C3g 焦点](../Midora-Next-Development-Requirements-2026-09-11/execution/06f-Command-Focus-and-Region-Highlight-C3g.md#uat-c3g)、[C3h TPQN](../Midora-Next-Development-Requirements-2026-09-11/execution/06g-Logical-Clipboard-Time-Conversion-C3h.md#uat-c3h)。C3h 的复杂依赖换算取代 C3f 对应拒绝范围。外部启动和丢入文件另查 [OPEN](../Midora-Next-Development-Requirements-2026-09-11/execution/06i-Unified-File-Opening-OPEN.md#uat-open)。

- [C2a 窗口定位](Midora-C2a-Window-Verification-2026-12-14.md) · [C2b 音乐快照](Midora-C2b-Music-Verification-2026-12-14.md)：C2 基本通路。
- [C2c 剪贴板事务](Midora-C2c-Clipboard-Transactions-Verification-2026-12-14.md) · [C2d 候选与前台定位复验](Midora-C2d-Candidate-Verification-2026-12-14.md)：候选验证；不能代替正式端的 C4e。

## 复查环境与耗时

- [C4a 冻结兼容基线](Midora-C4a-Baseline-Verification-2026-12-17.md) · [C4b 共享槽与旧协议](Midora-C4b-Slot-Verification-2026-12-17.md)：基线和发布槽。
- [C4c 进程协调](Midora-C4c-Coordination-Verification-2026-12-17.md) · [C4d 整合实测与当时的阻塞](Midora-C4d-Clipboard-Verification-2026-12-17.md)：进程竞争及剪贴板；结合 [VM-12 状态发布](../audio/Midora-Audio-Worker-Status-Publication-2026-12-18.md) 看设备实测。
- [C4d P1/P2：独立音符粘贴](Midora-C4d-Direct-Note-Paste-2026-12-17.md)：后续 P3～P5、R1～R5 和 EC 见[大编辑](../editing/README.md)。
