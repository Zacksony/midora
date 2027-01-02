# CW · 编曲工作流与项目管理

[直接回答问题](06-Decisions.md#start) · [逐行查任务](#coverage) · [工程和人工验收草案](07-Verification.md) · [工作索引](../workstreams.md) · [当前交接](../STATUS.md)

**2027-01-01 · 需求分析，未批准开工。** 31 条草稿中，[CW8、CW9 已取消](06-Decisions.md#cw-cancelled)，其余 29 条分为 CW1～CW7 七批。建议先处理 CW1 的选择和反馈；只要先确定 [Q-CW01、02.a、02.b](06-Decisions.md#q-cw01)，就能明确第一批全部范围。其它题可分批回答。

**2027-01-02 · 实施前置已满足。** 独立的 [ORD 同 Tick 顺序与三种 List 已通过全部 8 项人工验收](../Midora-Same-Tick-Order-2027-01-01/03-Verification.md#uat-results)。CW 仍待自身决策及开工确认，内部批次、原答和取消项不变。

<a id="scope"></a>

## 范围与依据

- 输入是用户指定的[草稿](../user/midora-plan-pre-v1.0.txt)工作区版本，第 1 行标题，仅第 2～49 行的条目及续行。基线 `042a15e` 用于定位现有源码与规格，不是对未提交草稿的版本承诺。本文不改写原稿；下表保留当时行号，后续答复和补充另记稳定编号。
- 编号带横线的 CW-01～31 按原文顺序；不带横线的 CW1～CW7 表示拟实施批次，已取消的 CW8、CW9 保留原编号，字母为可独立测试的步骤。问卷 Q-CW、人工 UAT-CW 分别编号，不能用“第 3 条”混指三种对象。
- 专题页分开记录草稿意图、已查实现、可能原因、拟做范围和依赖。没有实测的现象不定根因；建议的范围、默认值、先后次序和验收办法不算用户答案。本文档不启动旧 D 任务、延期的 VI-f～i、Step-only 强化或正式发布。
- 无新增项目外输入。本轮只做静态分析；不使用用户 MIDI/SF2、不改变程序、SRS、ADR、配置、项目或测试包。新规则以[问卷修订 1 和后续原答](06-Decisions.md)为准，实施仍要独立授权。

<a id="order"></a>

## 建议次序和交接点

| 批次 | 实施次序和停止条件 | 工作量 / 主要风险 | 要答的题 | 送验 |
|---|---|---|---|---|
| CW1 | [输入与即时反馈](01-Editing-and-Feedback.md)：新建后右键、画后选择、Vel. 限制 → Inst.、指针 → 提示、状态、导出布局。无复现记录不宣称缺陷已修 | 中；选区命令、异步试听 | [01、02.a、02.b](06-Decisions.md#q-cw01) | [01.a～e](07-Verification.md#uat-cw-01) |
| CW2 | [少找少填](01-Editing-and-Feedback.md#cw-19)：一键填范围 → 统一 CC 查询 → 两处接入与最近记录。可与 CW1 独立安排 | 小～中；筛选兼容、双实例偏好 | [03～04](06-Decisions.md#q-cw03) | [02.a～c](07-Verification.md#uat-cw-02) |
| CW3 | [时间轴与手势](02-Timeline-and-Playback.md)：a 统一坐标、蓝线和标记 → b 段条与标尺手柄拖中滚轮、终值、修饰键和避让。先固定 CW1 的命中和选择 | 中～大；捕获与焦点交错 | [05～09](06-Decisions.md#q-cw05)、[42](06-Decisions.md#q-cw42) | [03.a～e](07-Verification.md#uat-cw-03) |
| CW4 | [跟随、导航与视觉](02-Timeline-and-Playback.md#cw-30)：a 现有跟随和四按钮；b 先留缩放基线再改闪烁和亮度。两条分别对照，合验一次 | 中～大；帧稳定与播放定位 | [10～13](06-Decisions.md#q-cw10) | [04.a～c](07-Verification.md#uat-cw-04) |
| CW5 | [Conductor](03-Conductor-and-Arrangement.md)：a 独立页批量 → b 展开、对齐、焦点 → c 原位操作。先通过各步回归再合验；若加入生成器，独立补验证 | 大；初始事件、时间映射和首行几何 | [14～19](06-Decisions.md#q-cw14) | [05.a～c](07-Verification.md#uat-cw-05) |
| CW6 | [事件乐器](04-Instruments-and-Monitoring.md)：a 归属、版本和目录编辑 → b 统一选择器与搜索。目录归属未定不动项目格式 | 大；保存、顺序和身份 | [20～24](06-Decisions.md#q-cw20) | [06.a～c](07-Verification.md#uat-cw-06) |
| CW7 | [组监听](04-Instruments-and-Monitoring.md#cw-11)：a 旧文件及真值表 → b 新命令、两栏和实时过滤。独立于目录树；若都涉及持久化，分别验版本 | 大；旧项目听感与实时交接 | [25～27](06-Decisions.md#q-cw25) | [07.a～c](07-Verification.md#uat-cw-07) |

以上大小是按跨层数量估的相对投入，不是工时承诺。CW1～4 可先收一轮日常编辑反馈。CW5 复用 CW1 的画后选择和 CW3 的时间线规则；CW6 与 CW7 可独立推进。不要为了凑批次把某一项未定行为混入其它功能。工程用例、性能对照、人工结果分别归在[验收页](07-Verification.md)。

<a id="coverage"></a>

## 草稿逐项去向

每行对应一个主任务。任务名直达分析；“决策”列省略 Q-CW 前缀，“验收”省略 UAT-CW-。横线表示暂未发现需要新选择的产品语义，不表示已经实施。一次手验可覆盖多条。

| 原行 | 任务与依据 | 关键边界 | 拟批次 | 决策 | 验收 |
|---|---|---|---|---|---|
| 2 ＋ 补充 | [CW-01 段条与各时间标尺手柄拖动时滚动和缩放](02-Timeline-and-Playback.md#cw-01) | [手柄范围](02-Timeline-and-Playback.md#cw-01-handles)扩至本段尾部、SubVoice 四柄和已有时间范围两端；保持抓点和合法边界 | CW3b | [08](06-Decisions.md#q-cw08)、[42](06-Decisions.md#q-cw42) | [03.b、e](07-Verification.md#uat-cw-03) |
| 3 | [CW-02 Tempo 点批量编辑](03-Conductor-and-Arrangement.md#cw-02) | 已支持画/移/复制；时间变换、值域、生成与初始点要分开 | CW5a | [14～16](06-Decisions.md#q-cw14) | [05.a、c](07-Verification.md#uat-cw-05) |
| 4～6 | [CW-03 Arrangement 原位展开 Conductor](03-Conductor-and-Arrangement.md#cw-03) | 从只读第一行扩成可调高的列表、图形和独立焦点；保持原编辑页 | CW5b～c | [17～19](06-Decisions.md#q-cw17) | [05.b、c](07-Verification.md#uat-cw-05) |
| 7 | [CW-04 长 Marker 悬停立即读全](02-Timeline-and-Playback.md#cw-04) | 同 Tick 多标记也要可读，不拦截标尺导航 | CW3a | — | [03.a](07-Verification.md#uat-cw-03) |
| 8 | [CW-05 标尺 X 坐标](02-Timeline-and-Playback.md#cw-05) | 覆盖全局、局部、模板和只读轴，不伪造 Y | CW3a | [05](06-Decisions.md#q-cw05) | [03.a](07-Verification.md#uat-cw-03) |
| 9～11 | [CW-06 单对象拖动加最终 Tick 或 Gate](02-Timeline-and-Playback.md#cw-06) | 显示同一次预览的最终位置，保留多选原提示 | CW3b | — | [03.b](07-Verification.md#uat-cw-03) |
| 12 | [CW-07 Select 灰色虚竖线](02-Timeline-and-Playback.md#cw-07) | 单独指示层，不遮蓝线、不重绘音乐 | CW3a | [05](06-Decisions.md#q-cw05) | [03.a](07-Verification.md#uat-cw-03) |
| 13～14 | [CW-08 Alt / Shift 显式开关](02-Timeline-and-Playback.md#cw-08) | 图标、提示与真实按键语义统一；不同工具不可串状态 | CW3b | [06](06-Decisions.md#q-cw06)、[07](06-Decisions.md#q-cw07) | [03.c](07-Verification.md#uat-cw-03) |
| 15～17 | [CW-09 自动浮动工具避开鼠标](02-Timeline-and-Playback.md#cw-09) | 从 Draw 切入时看当前指针；无空间才容许重叠 | CW3b | — | [03.c](07-Verification.md#uat-cw-03) |
| 18～20 | [CW-10 Add MIDI Event Lane 搜索与最近 10 项](01-Editing-and-Feedback.md#cw-10) | 编号和名称检索；标签换行、去重、跨重启，不绕过 CC 限制 | CW2 | [03](06-Decisions.md#q-cw03)、[04](06-Decisions.md#q-cw04) | [02.b](07-Verification.md#uat-cw-02) |
| 21 | [CW-11 组 M/S 改为直接设置成员](04-Instruments-and-Monitoring.md#cw-11) | 旧组 Solo 优先，不能简单并集；保留共享控制和切换正确性 | CW7 | [25～27](06-Decisions.md#q-cw25) | [07.a、b、c](07-Verification.md#uat-cw-07) |
| 22 | [CW-12 建 Note 后立即右键菜单有误](01-Editing-and-Feedback.md#cw-12) | 待复现；对比命中、选区来源、菜单修订和重选路径 | CW1 | — | [01.a](07-Verification.md#uat-cw-01) |
| 23 | [CW-13 事件画完只选这一笔](01-Editing-and-Feedback.md#cw-13) | 复用 ID、同值与碰撞时以实际结果为据 | CW1 | [01](06-Decisions.md#q-cw01) | [01.b](07-Verification.md#uat-cw-01) |
| 24 | [CW-14 卷帘缩放不闪烁](02-Timeline-and-Playback.md#cw-14) | 先逐帧定位空白、旧帧、错层或几何问题，单独复测 | CW4b | — | [04.c](07-Verification.md#uat-cw-04) |
| 25 | [CW-15 每个音色库支持多条 Mapping](05-SoundFont-Mappings.md#cw-15) | 不新增单份音色库的多条映射，现有设置不变 | CW8 已取消 | [28～33 已关闭](06-Decisions.md#q-cw28) | [08 已取消](07-Verification.md#uat-cw-08) |
| 26 | [CW-16 事件选择不应阻止画 Vel.](01-Editing-and-Feedback.md#cw-16) | 限制应看当前音符子集，不要求清除其它 Lane 选择 | CW1 | — | [01.b](07-Verification.md#uat-cw-01) |
| 27～32 | [CW-17 Arrangement 内容框](03-Conductor-and-Arrangement.md#cw-17) | 不新增跨段内容框，保留现有整段操作；不影响 CW5 | CW9 已取消 | [34～41 已关闭](06-Decisions.md#q-cw34) | [09 已取消](07-Verification.md#uat-cw-09) |
| 33 | [CW-18 Vel 亮度只改填充](02-Timeline-and-Playback.md#cw-18) | 现行规格相反；轮廓和极短音仍应清晰 | CW4b | — | [04.c](07-Verification.md#uat-cw-04) |
| 34 | [CW-19 新建逻辑参数一键复制范围](01-Editing-and-Feedback.md#cw-19) | 只复制 Legal 到 Display，非持续绑定 | CW2 | — | [02.a](07-Verification.md#uat-cw-02) |
| 35 | [CW-20 Set Edit Line At… / Here](02-Timeline-and-Playback.md#cw-20) | 按编辑线已有归属定位，不触发播放或误动别的区域 | CW3a | [09](06-Decisions.md#q-cw09) | [03.d](07-Verification.md#uat-cw-03) |
| 36 | [CW-21 项目事件乐器文件夹树](04-Instruments-and-Monitoring.md#cw-21) | 明确排序权威、保存/撤销、兼容与删除保护 | CW6a | [20～22](06-Decisions.md#q-cw20)、[24](06-Decisions.md#q-cw24) | [06.a、c](07-Verification.md#uat-cw-06) |
| 37～39 | [CW-22 统一事件乐器选择器及侧栏搜索](04-Instruments-and-Monitoring.md#cw-22) | 所有绑定入口共用定义树，文件夹也可检索 | CW6b | [23](06-Decisions.md#q-cw23)、[24](06-Decisions.md#q-cw24) | [06.b、c](07-Verification.md#uat-cw-06) |
| 40 | [CW-23 Inst. 标尺跳转与空白定位](01-Editing-and-Feedback.md#cw-23) | 修独立命中路径，明确与 Draw 创建的冲突 | CW1 | [02.a](06-Decisions.md#q-cw02-a)、[02.b](06-Decisions.md#q-cw02-b) | [01.c](07-Verification.md#uat-cw-01) |
| 41 | [CW-24 Vel. / Inst. 的 Select 指针](01-Editing-and-Feedback.md#cw-24) | 十字而非调值或移动指针 | CW1 | — | [01.c](07-Verification.md#uat-cw-01) |
| 42～43 | [CW-25 选音色时试听提示过早消失](01-Editing-and-Feedback.md#cw-25) | 区分按住/释放、自动试听结束和过期请求 | CW1 | — | [01.d](07-Verification.md#uat-cw-01) |
| 44 | [CW-26 Preparing / Stopping 橙色](01-Editing-and-Feedback.md#cw-26) | 仅状态色，不改变播放状态机 | CW1 | — | [01.d](07-Verification.md#uat-cw-01) |
| 45 | [CW-27 Filter List 的 CC 下拉与搜索](01-Editing-and-Feedback.md#cw-27) | 保留并集、范围、空条件及隐藏选择 | CW2 | — | [02.c](07-Verification.md#uat-cw-02) |
| 46 | [CW-28 MIDI Export 关闭选轨时禁用列表](01-Editing-and-Feedback.md#cw-28) | 主题浅色、不可交互，不改选轨算法 | CW1 | — | [01.e](07-Verification.md#uat-cw-01) |
| 47 | [CW-29 两种导出窗的 Browse… 不截字](01-Editing-and-Feedback.md#cw-29) | 按实际字体和 DPI 检查可用宽度 | CW1 | — | [01.e](07-Verification.md#uat-cw-01) |
| 48 | [CW-30 手动调整后播放线仍可见就不回拉](02-Timeline-and-Playback.md#cw-30) | 处理当帧与下一帧，不替代 R10 连续跟随 | CW4a | [10](06-Decisions.md#q-cw10) | [04.a](07-Verification.md#uat-cw-04) |
| 49 | [CW-31 前后小节、首尾四按钮](02-Timeline-and-Playback.md#cw-31) | 定义变拍、循环、有效终点和播放中跳转 | CW4a | [11～13](06-Decisions.md#q-cw11) | [04.b](07-Verification.md#uat-cw-04) |

## 规格衔接与后续记录

**SRS 同步：本轮规划无需更新。** CW8、CW9 均为未实施的提案，取消后仍按 [§6.2](../Midora-SRS-Initial-Release-v0.1/06-SoundFont-and-Sound-Resources.md)、§18.1.2、§20.4.8 处理音色库映射和 Arrangement 编辑。其余草稿也不视为已批准规格。以下是未来实施前的核对点，不是已同步声明。

| 类别 | 开工前要做的事 |
|---|---|
| 可能的现有偏差 | CW-12、14 先复现；CW-16、23、24、25 看 [§18.2](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)、[§20.1/3](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§13.31](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 和各宿主例外。满足原条款的内部修复可判无需更新；新增点击、选择等语义另行同步 |
| 明确涉及原规定 | CW-02/03 对照 §20.4.19、§18.1.2；CW-11 对照 §13.10.2、[§24.9](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、[§16.7.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md)、INV-060；CW-18 对照 [§17.2.2](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、§18.2.4；CW-21/22 对照 [§7.1、§7.13](../Midora-SRS-Initial-Release-v0.1/07-Event-Instrument-Library-and-Definition.md)、§18.8。**适用的旧条款在正式修订前仍有效** |
| 手柄拖动补充 | CW-01：§20.1.3～5 区分标尺、滚动与缩放，§18.2.11、§18.4.4 和 INV-113 分别约束段尾与模板手柄。拖中普通滚轮方向[待确认](06-Decisions.md#q-cw42)，实施前按原答补齐交互条款和 §22.2 索引，不改音乐边界 |
| 其它新增与细化 | 各任务页列出输入、可见结果、撤销/持久化位置和禁止误改项。对照 §4、§13、§17～20、§24 的具体规则，尤其区分用户临时手势、程序偏好和项目源；未答的只阻塞对应语义，按问卷补答，不擅定新范围 |

各批实施前后按[同步清单](../maintenance/README.md#srs-sync)回查用户原答、[第 00 章](../Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md)、[第 22 章](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)、[现有差异](../alignment.md#srs-pending)及相关 ADR；涉及格式、可听语义、公开接口、并发先记设计。批准的变更先修订主管条款、文控和索引，再改行为。保留被替代的原答、首次失败与复测结果。交付并不自动授权提交、推送或发布。
