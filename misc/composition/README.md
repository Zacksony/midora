# 八阶段编辑与可视化扩展

[文档入口](../README.md) · [当前交接](../STATUS.md)

这是 2026-08-31 发起的八阶段计划，不是后来的 A～D 或 EP。总计划开头记录阶段 1～8 及 Loop、Onion 追加验收；正文里的“等待”保留其发生时点。阶段签收不代表完整作品或发布验收。

## 决定与阶段 1～4

- [八阶段需求、答复和交付计划](Midora-Major-Editing-and-Visualization-Expansion-Implementation-Plan-2026-08-31.md)：原始问题与回答看 §9；分阶段以各自交付记录为证。
- [1 便携存储与 Format 3 迁移](Midora-Stage-1-Format-3-Portable-Storage-Requirement-Trace.md)：Format 3 是当时里程碑；[presentation 后续修订](../project/Midora-Project-Presentation-and-Format-3-Architecture-Decisions.md#adr-presentation-track-001) 与[当前版本](../project/README.md)另查。
- [分页选择与事务决定](Midora-Paged-Selection-and-Edit-Transaction-Architecture-Decisions.md) · [2 分页选择和直接操作](Midora-Stage-2-Paged-Selection-and-Direct-Manipulation-Requirement-Trace.md)：阶段 2 的分页和直接操作合同；最新成本见[大编辑](../editing/README.md)。
- [Catalog、绑定与轨道颜色设计](Midora-Instrument-Catalog-Quick-Mapping-and-Track-Color-Architecture-Decisions.md) · [3 Catalog、快捷绑定与轨道颜色](Midora-Stage-3-Catalog-Quick-Mapping-and-Track-Color-Requirement-Trace.md)：阶段 3 的方案与签收。
- [4 类人化、分割、结合和量化](Midora-Stage-4-Humanize-Split-Join-and-Quantize-Requirement-Trace.md) · [工具表达式配置与边界](Midora-Tool-Expression-Profiles-Architecture-Decisions.md)：阶段 4 的数值变换和表达式配置，与项目 Mapping Function ABI 分开。

## 阶段 5～7：按实施、选择依据、验证、人工清单查

- [5 实施范围](Midora-Stage5-Generation-and-Segment-Conversion-Requirement-Trace.md) · [5 批量创建和 Segment 转换决定](Midora-Stage5-Generation-and-Segment-Conversion-Architecture-Decisions.md) · [5 验证与性能实测](Midora-Stage5-Validation-and-Performance-Report.md) · [5 人工检查清单](Midora-Stage5-Manual-Acceptance-Checklist.md)：阶段 5：批量创建和转换；工具表达式沿用上方配置文档。
- [6 实施与验收](Midora-Stage6-Conductor-Requirement-Trace.md) · [6 Conductor 设计](Midora-Stage6-Conductor-Architecture-Decisions.md) · [6 实测与 UI 调整](Midora-Stage6-Conductor-Validation-Report.md) · [6 Conductor 人工清单](Midora-Stage6-Conductor-Acceptance-Checklist.md)：阶段 6：Tempo、事件列表和缩放，含后续 UI 调整。
- [7 时间线对象列表](Midora-Stage7-Timeline-Object-Lists-Requirement-Trace.md) · [7 验证与性能实测](Midora-Stage7-Timeline-Object-Lists-Validation-Report.md) · [7 List 验收与复核](Midora-Stage7-Timeline-Object-Lists-Acceptance-Checklist.md)：阶段 7：对象列表与 SubVoice；List 筛选、定位另查 [EP 批次 III](../Midora-Editing-and-Playback-2026-12-21/12-Batch-III-Implementation.md)。

## 阶段 8：洋葱皮与 All Tracks

用户操作先看使用说明；当前投影看 §18.11、INV-115/116，最新视图 schema 看 INV-091/124。

- [8 洋葱皮用户指南](Midora-Stage8-Onion-User-Guide.md)：单项使用指南，后续 Tracks 侧栏见 [TRACK 交付](../Midora-Next-Development-Requirements-2026-09-11/execution/05b-TRACK-Delivery-and-Acceptance.md)。
- [8 来源模式、持久化与跳转](Midora-Stage8-Onion-Source-Modes-and-Navigation-2026-09-08.md) · [8 混合显示与跟随调整](Midora-Stage8-Onion-Refinement-2026-09-08.md)：补充修订分别处理来源命令、保存与显示语义。
- [8 洋葱皮与 All Tracks 初版决定](Midora-Stage-8-Onion-Requirement-Trace-and-Decisions.md) · [8 原始验证与性能报告](Midora-Stage8-Onion-Validation-Report.md) · [8 人工验收及补充](Midora-Stage8-Acceptance-Checklist.md)：初版“全部按编译事件索引”等描述不覆盖后续混合显示；历史峰值转到 [内存调查](../memory/Midora-Stage8-Memory-Investigation-2026-09-08.md)。
