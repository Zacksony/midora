# 文档与工作指令重构｜迁移与核验记录

[总入口](../README.md) · [逐文件去向与原始校验值](migration.tsv) · [指令对照](instructions.md) · [后续维护](README.md)

2026-12-29，输入 `main` / `a68110afbced1e595acfadc4a574e011b0ae7e3d` 的工作副本。**一次性记录，不是新基线、永久台账或发布放行。** 适用 SRS [§21.4 范围变更规则](../Midora-SRS-Initial-Release-v0.1/21-Initial-Release-Scope-Boundaries-and-Change-Control.md#214-范围变更规则)、[§22.3 推荐引用方式](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md#223-推荐引用方式) 及原 AGENTS 全文。目标是让人从入口追到规定、原答、当前范围与验证证据，且工作指令不再把安全规则截在尾部。

## 1. 范围与结果

- **文档归位**：4,488 个受控文件中登记 327 份材料。原 319 篇 Markdown（`misc/` 295 篇）及 8 份非 Markdown：根 LICENSE、两个 OFL、Batch III 的 HTML 和说明、C4 VM 操作说明、非 UI JSON 基线、私有草稿文本。5 份 `misc/user/` 只登记路径和核对未变，其一在开始前已有本地修改。未把草稿内容编入索引。
- **主题归位**：原 `misc/` 根层 200 篇散篇全部移入 11 个主题目录，保留文件名，不放镜像或跳转页。前六批 179 篇；用户追加授权后，第七批移入其余 21 篇。原 SRS 25 篇、Next 34 篇（含 execution）、EP 32 篇不改文件位置；工程资料随工具、模块及发行物。
- **增量**：新增 26 篇 Markdown（5 个顶层入口、11 个专题索引、7 份任务规则、3 份维护资料）、1 张 TSV 和 1 个可选只读脚本。最终全仓 345 篇 Markdown，`misc/` 321 篇、根层只留 README、STATUS、alignment、verification、workstreams 五篇及脚本固定读取的 JSON 基线。没有删并原件、丢弃失败证据、变更产品或增加发布门。
- **保护面**：SRS 只更新第 00 章的引用路径，不改需求语义、审批、配置、测试、基线、ADR 决定、许可或发布流程；不写入产品数据或运行时状态。除新增的文档检查工具外，非文档路径修改 **0**。无暂存、提交、推送或发布。安全规则的重排不扩大本次或后续权限。

### 怎样反查

[迁移表](migration.tsv) 每行一个原件，UTF-8，按制表符分列。原路径基于仓库根；“原位”表示路径不变。用旧路径或文件名搜第一列，关联入口列给出可点到原件的索引；片段保留原编号，除下文两处修正。旧的站外深链和书签不会自动改写，未探测外部使用者。例：

```powershell
Import-Csv misc/maintenance/migration.tsv -Delimiter "`t" -Encoding utf8 |
    Where-Object 原路径 -like '*Memory-Stage6*' |
    Select-Object 原路径, 目标或原位, 关联入口
```

“原入／原出”是迁移前显式本地 Markdown 引用次数，按出现计、不含同页；无解析输入记为“—”。Git 对象按基准树登记（LFS 为指针），SHA-256 取本机原始工作字节，受换行与 LFS 展开影响；草稿不刊布本地摘要。除草稿外未发现字节完全相同的重复原件。结论相似不表示可删：以专题索引和[规格衔接](../alignment.md)辨别替代范围，而非以年龄、标题或哈希推断权威性。

核查覆盖每份资料的文件身份、目录、引用及职责；按章节、状态段、首尾追加、交付与失败记录定位混合内容，关键条文回查 SRS、原答与消费者。不是对每条历史叙述、测量或当前全软件符合性的重新背书。旧命令能否原样运行、仓库外资产是否尚在、未重跑的历史结果仍待对应环境核实。

## 2. 七批迁移与保护

先冻结旧图和原始哈希，检查大小写、NFC、重名、目标目录及文件属性、链接和忽略规则；限制同一工作区，拒绝重解析路径。发布资料选 `delivery/`，因为 `release/` 会被现有规则忽略。原件目标绝对路径最长 130 个字符（本地根计入）。无新增路径落入 Git 忽略或 LFS；不改变 `.gitattributes`。

| 批次 | 本批归类 | 累计迁移 / 剩余散篇 | 当时相对原树的改链篇数 / 处数 |
|---|---|---:|---:|
| 1 试迁 | [P](../editing/Midora-Bulk-Edit-P3-P5-2026-12-17.md)、[R](../editing/Midora-Post-Edit-R1-R5-2026-12-18.md)、[EC](../editing/Midora-Edit-Selection-Correctness-2026-12-18.md)，含工具和 C4 交叉引用 | 3 / 197 | 7 / 50 |
| 2 | 编辑 11、MIDI 10 | 24 / 176 | 13 / 70 |
| 3 | 多实例 11、桌面 15 | 50 / 150 | 39 / 322 |
| 4 | 编曲 23、内存 33 | 106 / 94 | 50 / 356 |
| 5 | 编译 21、工程 16 | 143 / 57 | 53 / 371 |
| 6 | 音频 29、历史 4、交付 3 | 179 / 21 | 56 / 384 |
| 7 追加 | 桌面 9、历史 4、编曲 2，编译、音频、工程、多实例、交付、MIDI 各 1 | 200 / 0 | 88 / 525 |

每批都以工作树为准，不用会隐式暂存的移动命令。前六批先核对原件与已做批次，再按源文件及目标的新位置修改需要变化的 URL；只逆转这些 URL 后核对全部 327 个原哈希，比较 4,146 处引用的来源、行号、目标和片段。前六批均回到原问题集合，无额外断链；桌面查根测试 3/3 与 10 组台账逐批复核。某些中间链接因源和目标最终同目录又恢复原样；表内是各批净量，不能纵向求和。若后续工作中断，先对照表与 Git 核查现存路径、用户变更及读取方，不从头重放或全树回滚。

第七批先冻结前六批及新增导航的工作副本。实际调整 74 篇的 255 个 Markdown 链接和 10 篇的 15 个行内路径，合计涉及 80 篇。反向移除这些路径改动后逐字节恢复本批输入。4,971 处本地引用逐项匹配，含 A1、B1 共 3 处未纳入 Git 的旧产物。表中第七批的 525 只计原有链接相对初始树的净变化，不是 384 与 255 之和。

### 最终差异（含导航与勘误）

| 原件 | 字节未变 | 仅调整引用 | 另有整理 | 合计 |
|---|---:|---:|---:|---:|
| 改路径 | 141 | 55 | 4 | 200 |
| 原路径 | 84 | 41 | 2 | 127 |

“链接替换数”只计迁移前已有链接因改路径产生的净变更，行内路径及其他处理另列。前六批后在 11 份资料中把 17 处指路用的行内文件名加上新链接（包含两个内存探针、核心与音频 ADR），原字面量不删。6 份另有整理：根指令；[旧续接词](../history/Midora-Continuation-Prompt.md)、[路线图](../history/Midora-Implementation-Roadmap.md)、[非 UI 台账](../history/Midora-Non-UI-Implementation-Tracker.md)、[发布清单](../delivery/Midora-Release-Checklist.md)各一段独立编者注；[B1 任务表](../Midora-Next-Development-Requirements-2026-09-11/execution/05-Workspace-State-and-Track-Navigation.md) 两处旧片段修正。路线图也包含改链。逐项反向还原这些引用和编者注，除单独核对的根指令外 **326/326** 匹配迁移前字节，包括混合行尾、原答与历史失败。没有批量格式化或改日期。

## 3. 指令发现与实际阅读量

[根指令](../../AGENTS.md)直接链接[任务规则](../../AGENTS.md#按任务补读动手前)和[维护办法](README.md)。[逐条对照](instructions.md)覆盖原 §§1～9：13、9、5、19、6、10、32、7、29 项，共 **130**。原引言和 §§1/2/3/5/9 整段保留（§1.10 仅更新路线图路径），含执行主线和 9.1～9.7；§4 引语、§§4/6/7/8 各条核对原文字段，仅规范列表标记、行尾及 §7.32、§8.2 中两处文件位置。历史口径与有效例外并列标明，不改决定。旧 `AGENTS.md §8`（如 [UI ADR](../desktop/Midora-WPF-UI-Architecture-Decisions.md)）对应[桌面规则](../rules/desktop.md#r8-1)；旧发布追踪引用的 §4 见[音频规则](../rules/audio.md#r4-1)。早期问卷所述单实例时期限制不覆盖 C4e。

### 自动发现（静态核对，UTF-8 字节）

按任务书所引[项目指令发现说明](https://learn.chatgpt.com/docs/agent-configuration/agents-md)的 **32 KiB = 32,768** 默认链预算估算，同一目录优先 `AGENTS.override.md`。根到启动目录合计，而非每文件预算。检查工作树内受控文件及非忽略新增文件的 141 个目录前缀（含根），只有根指令。项目级 `.codex/config.toml` 未指定容量、备用名或根标记；未探查私人配置，未启动新会话，不把默认值当实机已知有效值。没有额外的局部指令或覆盖文件。启动目录不覆盖待编辑子树时，要主动查目标路径。

- 原根 **38,100**，按默认上限超出 5,332；前 32 KiB 仅到 §9 开头。
- 新根与最长链均 **15,699**，余 **17,069**。§9 全文位于前 5,838 字节，§1、路由和权限在前 11,849 字节内。以上为本地工作副本（CRLF）；转 LF 后根为 15,568。根、桌面、音频 Worker、测试、文档子目录均相同。

### 还要主动读什么

取三个限定任务，按文件整篇保守计，所有场景都含 SRS 00 + 22（00 由 79,897 变为 80,025；22 仍为 61,680）。旧版按应完整读取而不是截断后的错误量比较。两类软件任务前后都算[工程分组说明](../../eng/Testing/README.md)；新版再算[验证规则](../rules/verification.md)、[验证包入口](../verification.md)和列出的专业指南。纯文档例只改索引，另读维护规则。源码、各次具体原答、命令、定向测试与目标文档按变更另计，不是固定的上下文预算。

| 启动与演练任务 | 主动阅读路径（另加 00、22） | SRS 合计（新） | 主动读：旧 → 新 | 含完整根：旧 → 新 |
|---|---|---:|---:|---:|
| 根 → 主窗通用文字按钮的焦点外观 | [桌面](../rules/desktop.md) → §17、20 → 控件状态与静默门 | 294,026 | 308,900 → 322,747 | 347,000 → 338,446 |
| `src/midora-audio/Midora.Audio.Bass.Worker` → 编译与播放共享的同帧顺序 | [音频](../rules/audio.md) + [核心](../rules/core.md) → §4、5、12、13、15、19 → 帧边界和等价性 | 442,437 | 457,311 → 479,496 | 495,411 → 495,195 |
| `misc/maintenance` → 维护索引，不改规范 | [维护](README.md) → §21（含 21.4）、22.3 → 引用核验 | 152,534 | 152,406 → 156,591 | 190,506 → 172,290 |

自动指令缩短，主动阅读量反而略增；跨模块音频的总量接近不变。收益是安全规则完整、无关材料无需跟读，不是消除 SRS 成本。若将来只读 00/22 的部分条目，需独立决定如何保证跨章不变量、最新修订与引用不漏；本次不改变必读范围。

## 4. 本地引用

[只读检查工具](../../eng/Testing/Test-Documentation.ps1)用 Git 受控及未忽略新路径（去已删除）和 PowerShell 自带 Markdig，大小写按 Git 拼写；不读草稿正文。工作环境 PowerShell 7.7.0，Markdig.Signed 1.3.0.0。按同一口径排除 4 份草稿 Markdown。检查两端实际目标、查询前路径、片段、图片和引用式链接、显式 HTML id、行号范围，按来源和目标的多重集复核。校验的是可定位性，不代表所有网页渲染器或站外书签均兼容；不爬链接，不执行示例。

| 指标 | 之前 | 之后 |
|---|---:|---:|
| 解析 Markdown | 315 | 341 |
| 本地引用（含同页） | 4,146 | 4,971 |
| 无来自其他页的入链 / 完全孤立 | 113 / 105 | 0 / 0 |
| 已发现问题 | 14 | 12 |
| 外部 URL（未联网复核） | 72 | 73 |

旧图每条边按原路径映射复核；仅修正 [B2 §4.1](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md#41-t-state-04codecschema-与预算) 与 [§4.2](../Midora-Next-Development-Requirements-2026-09-11/execution/06-Workspace-State-Persistence-B2.md#42-t-state-05savesave-copy-与原子发布) 的片段：原文标题的顿号删除后不产生连字符。源文件行号片段只断言行号存在，不能证明符号仍在旧行上；原有 10 处 Markdown `#L…` 按源码行复核，不保证在渲染页直接跳行。GitHub 风格自动标题 ID 采用本地近似；未核实站点差异、动态拼接和未识别的非标准 HTML。内存样例覆盖中文、空格、重复标题、同页、显式 ID、引用式链接、图、缺失、大小写、越界、外部与代码围栏。

字面路径另查，不把代码片段当可点击链接。对六批改链后的原 Markdown，按 179 个迁移文件名复查普通链接外的 84 处提及（其中 44 处带旧 `misc/` 前缀）；补上前述 17 个导航链接。其余含同目录文件名、原答、历史机器路径与命令、旧报告及快照；保留原记录，按 [TSV](migration.tsv) 反查。另核对第七批 21 个文件名：27 处非链接提及中 15 处更新路径、3 处同目录文件名无需改、9 处历史续接词保留原样。未发现需修改的仓库内程序或测试读取方，不排除外部依赖。

SRS 第 00 章有 12 个链接指向其中 11 篇，另有 2 个行内文件名指向编曲目录的两篇。仅更改上述 14 个路径，保留显示文字、片段与编号。还原路径后与基准树逐章核对，25 章正文一致；Q-NUI 问题编号无需改写。

<a id="old-links"></a>

### 存量 12 处，零新增

均为 Git 文件集以外的本地历史产物。保留原引用，未读取或重建原产物，不能据此断言用户机器上没有文件。

| 原记录（此次行号） | 无受控目标 | 条数 |
|---|---|---:|
| [A1](../desktop/Midora-A1-Common-UI-and-Editing-Implementation-2026-09-14.md) 139 | `artifacts/acceptance/a1/` 验收工程 | 1 |
| [A2a](../desktop/Midora-A2a-Instrument-Changes-Implementation-2026-09-14.md) 140 | `artifacts/uat/a2a/` 两份工程与 README | 3 |
| [B1](../desktop/Midora-B1-Workspace-State-Implementation-2026-09-18.md) 103～104 | `.tmp/uat/b1/` 工程与 README | 2 |
| [诊断](../memory/Midora-Int64-Diagnostics-and-Bounded-Readme-Verification.md) 63～64 | `.tmp/int64-diagnostics/wpf-final-result/` 两份工程 | 2 |
| [M6 反例](../memory/Midora-Memory-Stage6-Pure-MIDI-Range-Blocker-2026-09-09.md) 50～52、58 | `.tmp/memory-stage6/` 两个 TRX、守护结果及 stdout | 4 |

已确认严格运行会因以上项目返回失败，不能把它写成“全仓无断链”。根目录复跑下列命令可看每条原 URL；按有序的“来源、种类、URL”比较，保留重复次数，不依赖行号或机器路径。从根目录及音频 Worker 目录按脚本相对位置分别运行，结果一致。此次摘要为 `3657E33F735E2D1328A60D12FB568377F8CAD14C348041D8D4A3AB93D4BEFB36`。不同则核实详情：可能是修好了旧链接，也可能是新问题；这不是白名单或发布门。

```powershell
& ./eng/Testing/Test-Documentation.ps1 -SelfTest
$r = & ./eng/Testing/Test-Documentation.ps1 -PassThru
$r.Issues | Format-List Source, Line, Kind, Url
$keys = [string[]]@($r.Issues | ForEach-Object { "$($_.Source)|$($_.Kind)|$($_.Url)" })
[Array]::Sort($keys, [StringComparer]::Ordinal)
$raw = [Text.Encoding]::UTF8.GetBytes(($keys -join "`n"))
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($raw))
```

## 5. 工程依赖与复测

- [桌面测试查根](../../src/midora-desktop/Midora.Desktop.Tests/TimelineGenerationDialogTests.cs#L205)：向上找首个 AGENTS 后定位 XAML。保持根处唯一；Release 静默构建，目标测试 3/3 通过，最终重跑亦通过。
- [播放脚本第 13 行](../../eng/Testing/Test-PlaybackBaselineLedger.ps1#L13) → [表格原件](../Midora-Editing-and-Playback-2026-12-21/16-Batch-VI-Observations.md)。固定路径及字节未变，10 组 4/25/105/156/96/48/42/12/48/68 行共 604 行均 Matched。历史测量未重做。
- [非 UI 门第 37 行](../../Test-NonUIRelease.ps1#L37) → [原 JSON](../Midora-Non-UI-Test-Baseline.json)。结构、10 个项目路径、合计 1,150、SDK 10.0.404 与 global.json 一致；这是静态核对，不是本轮执行 1,150 项。定向持久化 JsonSchema 测试 4/4 通过。
- 核对受控脚本、测试、项目、配置、发布清单及字面/组合路径；保留原生 manifest、schema、descriptor、冻结期望、换行属性、实验脚本及 `eng/Testing/Baselines/` 2,505 项（含中断记录、CSV）原位。没有重新生成冻结数据或改动期望哈希。字体文档随 `assets/**` 使用 LFS，`misc/lfs/**` 保留 LFS 规则（本次无受控文件）。未将构建目录、设计草稿目录或发布产物纳入扫描。
- 只做静默定向验证。未跑全量套件、完整发布门、真实窗口/设备、Skydive、外部样本、新会话注入或站点渲染。本次不验收产品功能，不变更用户签收状态。

本地复测命令（仓库根，已有依赖）：

```powershell
dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter 'FullyQualifiedName~TimelineGenerationDialogTests.DialogMarkupUsesSharedActionsAndOneExplicitEscapeTarget'
dotnet test src/midora-core/Midora.Persistence.Tests/Midora.Persistence.Tests.csproj -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter 'FullyQualifiedName~JsonSchema'
pwsh -NoProfile -NonInteractive -File eng/Testing/Test-PlaybackBaselineLedger.ps1
```

## 6. 从总入口走查

对 Markdown 解析图做最短路径检查（不把文内文字或 TSV 当边）：[入口](../README.md)到原 327 份登记材料均不超过两跳，含原位文件、非 Markdown 目标及只登记的草稿。对照表的“关联入口”均有直链。下表列具体阅读顺序，第二跳之后按问题查证，而非默认通读整条链。

| 要回答的问题 | 从入口开始的实际路径 |
|---|---|
| Project / manifest / presentation | [工程](../project/README.md) → §16.35、§16.7.5、INV-091/119/124 及 writer 常量。4/4/5；[旧清单 §2](../delivery/Midora-Release-Checklist.md) 保留 3/3/3 快照，不能用来签发。 |
| ADR-CORE-035 还生效吗 | [编译](../compiler/README.md) → 035、Q-NUI-024/025：稳定 ID 仍有效；Mapping 按 052。旧路径搜 TSV，原答仍在原问卷。失败可从[内存](../memory/README.md) → [M6 反例 §1.1](../memory/Midora-Memory-Stage6-Pure-MIDI-Range-Blocker-2026-09-09.md#11-独立范围反证) 再对照修复；不要只看成功摘要。 |
| DX2 证据 | [音频 → DX2](../audio/README.md#dx2停止后很快重播) → §13.14.9、INV-137、ADR-AUDIO-028、[实测 §3～5](../Midora-Editing-and-Playback-2026-12-21/31-DX2-Stopped-Output.md#3-纯音高与正式任务交接定位改法和最终对照)、[用户签收 09.f/h](../Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#uat)。09.g 不是其签收范围。 |
| 下一步及缺口 | [当前交接](../STATUS.md) → 09.a～d/g 待验、VI-f1/f2 与 g/h/i 延期、a3 未触发；同页可找 TRACK 之后的 D 及 C4 §5.3 的同账户并行会话 VM-07。 |

**结案边界**：无待决定的文件去向。需后续单独确认的是规格变更而非此次迁移；已定位的差异见[规格衔接](../alignment.md)。
