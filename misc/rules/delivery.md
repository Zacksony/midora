# 构建与分发｜任务规则

[根约束](../../AGENTS.md) · [按原条号查找](../maintenance/instructions.md) · [文档导航](../README.md)

构建、原生基线、版本与分发适用。查 [SRS §21.6～7](../Midora-SRS-Initial-Release-v0.1/21-Initial-Release-Scope-Boundaries-and-Change-Control.md)、[交付入口](../delivery/README.md)。分发音频后端另见[§4](audio.md)，本页不授予发布、下载或改动基线的权限。

## 7. 已确认规则（原编号）

<a id="r7-7"></a> **§7.7 架构与 AOT。** 初版产品 CPU 架构固定为 `win-x64`；音频 Worker 只允许以该 RID Native AOT 发布。

<a id="r7-8"></a> **§7.8 原生版本。** 初版三项 BASS DLL 的完整版本和 SHA-256 固定；仓库保存 manifest 而不提交 DLL，升级必须显式变更基线并完成全回归。

<a id="r7-18"></a> **§7.18 许可。** Midora 初版定位为免费、开源、非商业软件；Midora 自有源代码固定使用根目录 `LICENSE` 中未经自定义修改的标准 MIT License，版权署名固定为 `Copyright (c) 2026 Midora contributors`。项目自身非商业不得转化为限制下游商业使用的附加条款。该许可证不覆盖 BASS/BASSMIDI/BASSWASAPI，也不自动证明满足其免费使用条件；正式分发前必须按实际主体、收入、平台、分发方式和届时有效条款完成核验并提供第三方 notices。
