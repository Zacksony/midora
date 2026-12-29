# 维护文档与指令

[文档入口](../README.md) · [根指令](../../AGENTS.md) · [旧条号对照](instructions.md) · [迁移记录](migration.md) · [旧路径表](migration.tsv)

## 先找原件

1. 在[专题索引](../workstreams.md)、代码和测试中用编号、术语或旧文件名查重。先看 Git 状态和使用它的读取方，再改同一份原件。历史报告、旧提示词、草稿和局部实测不能替代规定。
2. 先按根 §1 读 [00 文控](../Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md)、[22 索引](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 和相关正文。按 [§22.3 推荐引用方式](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md#223-推荐引用方式) 写章节号加标题或 INV 编号，附相对链接；代码位置优先用稳定符号，行号注明基线。
3. 变更正式范围按 [§21.4 范围变更规则](../Midora-SRS-Initial-Release-v0.1/21-Initial-Release-Scope-Boundaries-and-Change-Control.md#214-范围变更规则)：记录事实、失败条件、受影响条文、方案和用户可见代价。需要决定时在原任务页提问；未经授权不改 SRS。已确认未衔接的差异标在[衔接说明](../alignment.md)，修订后注明替代范围和去处，保留原文。

本轮跨章核对、已确认决策与实现差异见 [SRS 一致性修订](srs-consistency.md)。同一条规则只指定一处正文为权威定义，其他章节写适用范围、必要例外和交叉引用。更新时一并检查 00、INV、主题索引、关联决定和读取方；修订摘要、旧检查单和实现记录不得反向充当现行条款。

## 只同步变动处

- `misc/` 根层只留五个导航页和非 UI 测试脚本固定读取的 JSON 基线。单篇放到最合适的主题目录，在该目录 README 加用途和入口。大型独立专项可用 `misc/<稳定短名>/README.md` 和同目录子页；在[工作索引](../workstreams.md)登记一次。仅顶层分类或入口改变才动总页。不要因完成或延期再搬家。工具说明跟工具走。
- 保持问题和验收编号不变。写清场景、要决定什么、选项、推荐与代价；按问卷版本分开保留原答和补充。明确哪些已批准、哪些未定、哪些被部分替代。不能改写回答、把推荐当批准或用新版覆盖失败。
- 记录实现范围与非目标；实测写基线、条件、命令、结果和未跑原因。人工项给操作与预期，记录实际反馈和复验；开发通过不代表发布放行。只有待办、依赖、待答、待验或缺口实质变化才更新[当前交接](../STATUS.md)。路径表是一次性快照，勿手工增量维护。
- **例：新专项**。在所属目录建任务页 → 记录问题与原答 → 按决定关联条款、ADR 与实现 → 附失败和复测证据 → 逐项记录用户 UAT；交接只链接仍未收尾的内容。
- **例：小修复**。修正某按钮对齐，在原交付页同一 UAT 下追加复现、修复、定向验证和复验结论，不另建报告，不重写首次失败。

## 改入口或指令时

先检查根到启动目录、目标目录的指令和同级覆盖文件，跨任务合读[适用规则](../../AGENTS.md#按任务补读动手前)。安全与授权完整留在根；专业规则放普通指南。不要随意在 `src/` 增加同名指令文件，测试会向上找首个 AGENTS。复核每条去向、UTF-8 链长度及默认余量；不得借配置或覆盖文件绕开限制。

移动前排查 SRS、源码、测试和命令中的路径、锚点、机器输入、LFS、忽略和重名。只改确需更新的链接；历史命令和数字不动。核对工作树含未跟踪文件，比较改前改后问题的来源和目标，不能只看总数。根目录用 PowerShell 7 运行：

```powershell
& ./eng/Testing/Test-Documentation.ps1 -SelfTest
$r = & ./eng/Testing/Test-Documentation.ps1 -PassThru
$r.Issues | Format-Table Source, Line, Kind, Url -Wrap
git diff --check
git status --short --untracked-files=all
```

[检查脚本](../../eng/Testing/Test-Documentation.ps1)只解析仓库内文本；直接运行严格报告所有问题，包括[旧材料缺口](migration.md#old-links)。按影响补[静默验证](../verification.md)；不以通过文档检查代替工程验证。
