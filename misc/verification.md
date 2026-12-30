# 验证入口｜按风险选包

[文档入口](README.md) · [必设验证门](rules/verification.md) · [测试分组、参数与复验](../eng/Testing/README.md)

优先读已有档案和失败记录。默认静默；历史命令不是本轮授权。交互、真实音频、私人样本和本地发布各有独立边界，按 [AGENTS §1、§9](../AGENTS.md) 与包内说明执行。实机、手验、未跑、失败、受限通过要分开记。阈值与样本清单只在原包维护。

| 要验证什么 | 入口 | 如何避免误判 |
|---|---|---|
| 选区是否只包含还存在的对象 | [编辑正确性包](../eng/Testing/EditCorrectness.md) · [EC 反例](editing/Midora-Edit-Selection-Correctness-2026-12-18.md) | 检查属性及下一次命令，不能只看红色高亮 |
| 操作本身 vs 编辑之后 | [批量命令](../eng/Testing/BulkEditPerformance.md) · [编辑后查询、重绘与编译](../eng/Testing/PostEditPerformance.md) | 把准备、提交、查询和 Undo 拆开；看同规模、同版本对照 |
| 很密的 MIDI 预览与小缩放 | [Segment 预览包](../eng/Testing/SegmentPreviewPerformance.md) · [EP-07 对照](Midora-Editing-and-Playback-2026-12-21/11-EP07-Preview-Performance.md) | 红线最小可见性和时间分别看，不靠移除绘制提速 |
| 播放、试听与终止 | [VI 按问题选测](../eng/Testing/PlaybackBaseline.md#按问题复测) · [只读结果](../eng/Testing/PlaybackBaseline.md#review) · [VI-e 档案](../eng/Testing/PlaybackBaseline.md#hot-archive) · [DX2](../eng/Testing/PlaybackBaseline.md#116-dx2-停流连接短留) | [十表历史输入](Midora-Editing-and-Playback-2026-12-21/16-Batch-VI-Observations.md)由 [台账检查](../eng/Testing/Test-PlaybackBaselineLedger.ps1) 读取。档案可重放不等于每次观测通过 |
| 启动、文件归属与权限 | [OPEN](../eng/Testing/README.md#open-文件打开回归) · [C4 VM](../eng/Testing/C4VM/README.md) · [操作说明](../eng/Testing/C4VM/Guide.txt) | [VM-07](Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm) 不能用单会话或切账号代替 |
| 候选与脚本依赖 | [C4a §2 冻结字节](coordination/Midora-C4a-Baseline-Verification-2026-12-17.md) · [Non-UI 基线](Midora-Non-UI-Test-Baseline.json) · [发布检查](delivery/README.md) | [完整非 UI 门](../Test-NonUIRelease.ps1) 含真实音频，非默认静默命令 |

## 资源与编译探针

从[内存阶段](memory/README.md)查交付证据，按问题选工具。旧探针可能使用 WPF、冻结程序集或本地大样本；即使标注为离线，也要先确认授权和资源守护。

- 值与分页：[M1 只读](../eng/MemoryStage1Probe/README.md) · [M2 会话](../eng/MemoryStage2Probe/README.md) · [M3 页面、ID、载荷](../eng/MemoryStage3Probe/README.md)。
- 文件与历史：[M4 流式包](../eng/MemoryStage4Probe/README.md) · [M5 受守护梯度](../eng/MemoryStage5Probe/README.md)。
- 生命周期：[M6 退栈](../eng/MemoryStage6Probe/README.md) · [M6 WPF](../eng/MemoryStage6WpfProbe/README.md) · [测量与复验](../eng/MemoryStage6WpfProbe/RESULTS-2026-09-09.md)。
- 专项：[Pure MIDI 范围与 VI-d 事件查询](../eng/PureMidiRangeProbe/README.md) · [逻辑编译结果](../eng/LogicalCompiledMemoryProbe/README.md) · [诊断分页](../eng/DiagnosticPagingProbe/README.md)。

## 人工与文档

按[工作页](workstreams.md)的 UAT 编号交给用户本人。历史批次 III [包说明](../eng/Testing/BatchIII/README.md)、[附带文本](../eng/Testing/BatchIII/使用说明.txt)和 [HTML 原件](../eng/Testing/BatchIII/Start.html)只作登记，不自动生成、更新或运行。

每批交付和提交前另做 [SRS 同步检查](maintenance/README.md#srs-sync)，即使本批没有改规格文件也应给出结论。文档改动见[维护与只读检查](maintenance/README.md)，不因修改链接运行完整发布或设备回归。
