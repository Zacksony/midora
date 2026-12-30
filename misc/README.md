# Midora 开发文档

**接手工作**：先读 [仓库指令](../AGENTS.md) 和 [当前交接](STATUS.md)，再按任务读 SRS、原答和对应证据。开工前核对 Git、当前源码与测试。旧续接词只供追溯，不能传递权限。

| 要查什么 | 从哪里开始 |
|---|---|
| 现在待验、延期还是未触发？ | [播放收尾、阶段 D 与补测](STATUS.md) · [VI 验收](Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat) · [阶段 D 交接](Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md#track-handoff) |
| 哪条规定生效？ | [SRS 文控与目录](Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md) · [主题与 INV](Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) · [衔接与历史读法](alignment.md) · [一致性修订与实现差异](maintenance/srs-consistency.md) |
| 每批怎样检查 SRS 同步？ | [授权与交付要求](../AGENTS.md#srs-sync) · [核对步骤及记录格式](maintenance/README.md#srs-sync) · [当前待衔接事项](alignment.md#srs-pending) |
| 当时怎么决定、做到了哪一步？ | [按编号查原答、实施与验收](workstreams.md) · [Editing and Playback](Midora-Editing-and-Playback-2026-12-21/README.md) · [Next Development](Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md) |
| 哪些可以复测？ | [验证包、探针与发布门](verification.md) · [测试分组](../eng/Testing/README.md) · [发布与授权](delivery/README.md) |

## 按主题找原件

- **架构与文件**：[编译、稳定 ID 与表达式](compiler/README.md) · [工程格式与视图 schema](project/README.md) · [多实例、共享粘贴板与 VM](coordination/README.md) · [MIDI 导入导出](midi/README.md)。
- **编辑与运行**：[WPF、交互与样式](desktop/README.md) · [编曲功能与乐器](composition/README.md) · [批量编辑与绘制](editing/README.md) · [分页与内存](memory/README.md) · [播放、设备与 DX2](audio/README.md)。
- **常用 ADR**：[CORE](compiler/Midora-Core-Architecture-Decisions.md) · [AUDIO](audio/Midora-Audio-Backend-Architecture-Decisions.md) · [UI](desktop/Midora-WPF-UI-Architecture-Decisions.md) · [MI](coordination/Midora-C1-Coordination-ADR-2026-12-14.md) · [PRESENTATION](project/Midora-Project-Presentation-and-Format-3-Architecture-Decisions.md)。按条目和适用范围读，不按整篇日期判断。
- **使用说明**：[洋葱皮与 All Tracks](composition/Midora-Stage8-Onion-User-Guide.md)。仓库暂无覆盖全软件的用户手册或根产品 README；测试包说明不是用户手册。

[历史入口与草稿](history/README.md) · [用旧路径反查](maintenance/migration.tsv) · [维护文档](maintenance/README.md) · [指令条文对照](maintenance/instructions.md) · [迁移与验证记录](maintenance/migration.md)
