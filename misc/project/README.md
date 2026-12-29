# 工程格式、会话与工作区

[文档入口](../README.md) · [当前交接](../STATUS.md)

**当前写入：Project 4、manifest 4、独立视图 5。** 前两项看 [§16.35 Format 4](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md#1635-format-4instrument-change-编辑关联)；后一项看 [§16.7.5 视图](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md#1675-project-presentationjsonformat-3)、INV-091/124 和 [ADR-PRESENTATION-TRACK-001](Midora-Project-Presentation-and-Format-3-Architecture-Decisions.md#adr-presentation-track-001)。实现交叉检查 [PersistenceContractV4](../../src/midora-core/Midora.Persistence/PersistenceContractV4.cs#L5-L10) 与 [writer](../../src/midora-core/Midora.Persistence/MidoraProjectPackageV1.cs)。软件版本另见 [§21.7 产品版本](../Midora-SRS-Initial-Release-v0.1/21-Initial-Release-Scope-Boundaries-and-Change-Control.md#217-产品版本发布标识与规格基线)。

## 版本轴不要混用

旧外层 1/2/3 只读并 detached 迁移；原路径升级须确认、创建或复用逐字节一致的可见永久副本再原子替换。视图读取兼容 1～5，坏区按规格隔离；Instrument Change 关联是必须的音乐源文件，不能套用视图降级。[旧发布清单 §2](../delivery/Midora-Release-Checklist.md) 的 3/3/3 是历史快照，不是当前写入值。INV-116 只限定混合显示与来源语义，视图版本指向 INV-091。

- [版本及兼容策略](Midora-Versioning-and-Compatibility-Policy.md) · [版本控制初次实施](Midora-Version-Control-Requirement-Trace.md)：软件版本、开发快照和兼容承诺，不用 SemVer 代替 Project 格式。
- [Presentation 格式演进与 TRACK 修订](Midora-Project-Presentation-and-Format-3-Architecture-Decisions.md)：B2 分区 → B3 导航 → TRACK 侧栏与段条；同篇前半的 Format 3 是历史设计。
- [程序根及便携存储设计](Midora-Portable-Program-Root-Architecture-Decisions.md) · [会话数据清退](Midora-Session-Storage-Automatic-Cleanup-Requirement-Trace.md)：§16.34、INV-093/094；目录所有权、未知文件与跨进程租约另看[协调](../coordination/README.md)。

## 从启动到保存

现行入口查 [R04 OPEN](../Midora-Next-Development-Requirements-2026-09-11/execution/06i-Unified-File-Opening-OPEN.md)、[§19 文件与任务](../Midora-SRS-Initial-Release-v0.1/19-Project-File-Output-and-Task-Workflows.md) 和 [工作指令](../rules/storage.md)。

- [新建工程历史流程](Midora-New-Project-Workflow-Requirement-Trace.md) · [打开工程历史流程](Midora-Open-Project-Workflow-Requirement-Trace.md) · [保存与副本的历史流程](Midora-Project-Persistence-Workflow-Requirement-Trace.md)：历史文档的 Embedded/External 音色路径已由程序级列表取代（INV-031/079）。
- [前台任务协调与失败归属](Midora-Application-Task-Coordination-Requirement-Trace.md) · [关闭与退出历史流程](Midora-Project-Close-Exit-Requirement-Trace.md) · [最近工程的历史实现](Midora-Recent-Projects-Requirement-Trace.md)：原始任务边界；文件写权、Recent 合并查 INV-125/126。
- [单实例转发（已由 C 系列取代）](Midora-Single-Application-Instance-Requirement-Trace.md)：旧 ADR-APP-001 不能用来恢复单实例。

## 轨道与历史

- [平铺 Arrangement、共享 Usage 与 W7 追加决定](Midora-Flat-Arrangement-and-Shared-Usage-Architecture-Decisions.md) · [平铺层级、共享状态及预览](Midora-Arrangement-Hierarchy-and-Preview-Requirement-Trace.md)：§24 与 W7 补充优先核对：Track 与组监听仅随独立视图显式保存。
- [Undo/Redo 事务与旧 Folder 限定](Midora-Project-History-Requirement-Trace.md) · [分配稳定 ID 的历史事务](Midora-ID-Allocating-History-Requirement-Trace.md)：引用身份、撤销与分割；不沿用旧 Folder 结构。
- [SubVoice 事件 Lane 与会话状态](Midora-SubVoice-Event-Lane-and-Editor-Session-State-Decision.md)：会话记忆后续演进查 [B2](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md) 和 [B3](../Midora-Next-Development-Requirements-2026-09-11/execution/06b-Workspace-State-Restore-B3.md)。
