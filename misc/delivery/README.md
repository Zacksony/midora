# 版本、放行与第三方资料

[文档入口](../README.md) · [当前交接](../STATUS.md)

从 [§21.5～7 完成条件、许可与版本](../Midora-SRS-Initial-Release-v0.1/21-Initial-Release-Scope-Boundaries-and-Change-Control.md)、[工程格式](../project/README.md)和[交付规则](../rules/delivery.md)开始。[产品版本](../../eng/Version.props)、[SDK 选择](../../global.json)、Project Format 和组件 schema 分别核对；不能用历史文档标题或某次开发签收推断已正式发布。

## 准备候选

**先校正读法**：清单 §2 是 2026-09-09 的 3/3/3 快照。核验当前候选要对照 §16.35、§16.7.5 和 [V4 常量](../../src/midora-core/Midora.Persistence/PersistenceContractV4.cs)：4/4/5，仍测旧版本迁移和坏视图隔离，另测必需关联文件损坏拒绝。不能照抄旧值签字，也不把改读提示当成已更新发布门。

- [发布清单（核对时点见原文）](Midora-Release-Checklist.md)：未打勾不等于尚未实现。放行另看发布日证据、真实编曲及对应候选。
- [本地打包追踪（非发布授权）](Midora-Local-Release-Requirement-Trace.md)：仅追踪打包路径；不触发本地或远端发布。

## 检查工程证据和随附条款

原件：[变更日志](../../CHANGELOG.md) · [自有代码许可](../../LICENSE) · [第三方 notices](../../THIRD-PARTY-NOTICES.md) · [图库 notices](../../src/midora-desktop/Midora.Desktop.StyleGallery/THIRD-PARTY-NOTICES.md) · [字体说明](../../assets/fonts/README.md)（[Sora](../../assets/fonts/Sora/OFL.txt)、[JetBrains Mono](../../assets/fonts/JetBrainsMono/OFL.txt)）。[原生固定清单](../../src/midora-audio/bass-native-baseline.win-x64.json)证明版本约束，不是分发权证明。

- [早期非 UI 发布门](Midora-Non-UI-Release-Gate-Requirement-Trace.md)：按现用 [Non-UI 基线](../Midora-Non-UI-Test-Baseline.json) 和[验证包](../verification.md)复查；勿采用旧数字。
- [早期 SF2 自动门矩阵](Midora-SF2-Release-Gate-Matrix-2026-08-08.md)：只证明当时的自动结果，人工试听另查 [M-AUD](../audio/Midora-Manual-Audio-Acceptance.md)。
