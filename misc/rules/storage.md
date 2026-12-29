# 格式与会话｜任务规则

[根约束](../../AGENTS.md) · [按原条号查找](../maintenance/instructions.md) · [文档导航](../README.md)

项目读写、应用偏好、进程协调和剪贴板任务适用。按 [SRS 16](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md)、§§3、19～20 核对所有权与失败路径。格式对照见[工程与会话](../project/README.md)，跨进程另见[多实例](../coordination/README.md)及 INV-125～130。

## 7. 已确认规则（原编号）

<a id="r7-10"></a> **§7.10 持久化合同。** 初版持久化固定 JSON Schema Draft 2020-12、内部版本化 System.Text.Json source-generated DTO、protobuf Edition 2024、Google.Protobuf 3.35.1 与 Grpc.Tools 2.83.0；未知/重复字段严格拒绝，已发布 descriptor/字段号/golden bytes 必须保持兼容。文本、路径、opaque sRGB、UTC 七位小数秒和非负 int64 毫秒表示按 SRS 16.13 固定。

<a id="r7-12"></a> **§7.12 会话计时。** 工程总耗时按 Project 成功打开后的完整会话时间累计，包括空闲、最小化、失焦、Buffering、MIDI 导出和音频渲染；系统睡眠 / 休眠及关闭流程暂停。会话使用单调时钟；自动累计不单独标记 Modified，不进入 Undo / Redo，不影响编译或 canonical fingerprint。

<a id="r7-30"></a>

**§7.30 迁移与包装**

**版本分层。** Format 4 与独立 presentation schema 5 不同号。§16.7.5、§16.35、INV-091/119/124 分别管视图、包装关联与兼容性，不依据旧清单降级。

> 原约束（按上面的适用范围读取）：当前 `.midora` writer 固定为 Project Format 4，并要求唯一 `settings/project-presentation.json`。Format 1/2/3 继续只读并 detached migration；迁移会话普通 Save 必须在用户确认后先创建或复用来源逐字节一致的可见永久副本，再原子替换原路径。确认框显示并冻结副本路径；来源 identity 改变、路径被不同内容抢占或任一步失败均不得改变来源。Save Copy 写 Format 4，但不得清除 migration-dirty 或覆盖受保护来源。 新增必需 source `settings/instrument-changes.pb`（schema 1）保存显式包装与 raw 成员稳定 ID 关联；不复制音乐值、不从导入 raw 发现包装；坏关联不得按 presentation 回退。见 SRS §16.35。

<a id="r7-31"></a> **§7.31 便携目录。** Midora 自建正式数据只写 `<ProgramRoot>\Data\{Preferences,Recent,Catalogs,Presets,Diagnostics,SharedClipboard}`，可重建工作数据只写 `<ProgramRoot>\.tmp\{AudioCache,SessionContent,CompilerRuns,AudioWorkerExchange,SharedClipboard}`；同一实际 ProgramRoot、同一 Windows 用户的持久音乐单槽及完整快照归 `Data\SharedClipboard`，未完成准备归 `.tmp\SharedClipboard`。ProgramRoot 固定为 executable base directory。主窗口创建前必须验证本机 fixed drive、普通非 reparse-point 目录及 create/write/flush/atomic-replace/exclusive-lock/delete 能力，失败时 fail closed。当前版本不得 fallback、探测、读取、迁移或删除旧 `%LOCALAPPDATA%\Midora`。
