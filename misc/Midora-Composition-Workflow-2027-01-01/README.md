# CW · 编曲工作流与项目管理

[决策总览](06b-Decision-Record.md#start) · [45～55 原题与原答](06b-Decision-Record.md#round3) · [待答页](06-Decisions.md#start) · [逐行查任务](#coverage) · [工程和人工验收草案](07-Verification.md) · [工作索引](../workstreams.md) · [当前交接](../STATUS.md)

**2027-01-02 · 决策已收齐，尚未实施。** [修订 1 的 01～27](06b-Decision-Record.md#round1)（02 分两问）、[补充 1、2 的 42～44](06b-Decision-Record.md#supplements)、[补充 3 的 45～55](06b-Decision-Record.md#round3) 均已回答。当前无待答项。建议从 CW1 开始，仍需用户另行明确开工范围。

原稿 31 条中，[CW8、CW9 已取消](06b-Decision-Record.md#cw-cancelled)，保留 29 条。补充 1 扩大 [CW-01 手柄范围](02-Timeline-and-Playback.md#cw-01-handles)；补充 2 新增 [CW-32 力度联动与提示](01-Editing-and-Feedback.md#cw-32)，并入 [CW-06 单事件点终值](02-Timeline-and-Playback.md#cw-06-value)。共 30 条任务，仍分 CW1～CW7。

**2027-01-02 · 独立前置已满足。** 独立的 [ORD 同 Tick 顺序与三种 List 已通过全部 8 项人工验收](../Midora-Same-Tick-Order-2027-01-01/03-Verification.md#uat-results)。各批的规格同步、兼容设计和验证仍须分别完成。

<a id="scope"></a>

## 范围与依据

- 输入是用户指定的[草稿](../user/midora-plan-pre-v1.0.txt)归档前的工作区版本，第 1 行标题，仅第 2～49 行的条目及续行。基线 `042a15e` 用于定位现有源码与规格，不是对未提交草稿的版本承诺。草稿已重新分段，下表保留立项时行号，以 CW 编号和任务正文定位；新“待办”不自动追加到本轮。
- 编号带横线的 CW-01～31 按原文顺序，CW-32 来自 2027-01-02 的聊天补充，补充 2 的源码核对基线为 `c629fed`；不带横线的 CW1～CW7 表示拟实施批次，已取消的 CW8、CW9 保留原编号，字母为可独立测试的步骤。问卷 Q-CW、人工 UAT-CW 分别编号，不能用“第 3 条”混指三种对象。
- 专题页分开记录草稿意图、已查实现、可能原因、拟做范围和依赖。没有实测的现象不定根因；建议的范围、默认值、先后次序和验收办法不算用户答案。本文档不启动旧 D 任务、延期的 VI-f～i、Step-only 强化或正式发布。
- 无新增项目外输入。本轮只做静态分析；不使用用户 MIDI/SF2、不改变程序、SRS、ADR、配置、项目或测试包。[待答页](06-Decisions.md)只列待答项，已定规则以[用户原答](06b-Decision-Record.md)为准，实施仍要独立授权。

<a id="order"></a>

## 建议次序和交接点

| 批次 | 实施次序和停止条件 | 工作量 / 主要风险 | 已定依据 | 送验 |
|---|---|---|---|---|
| CW1 | [输入与即时反馈](01-Editing-and-Feedback.md)：新建后右键、画后选择 → Vel. 绘线筛选、[联动直拖与提示](01-Editing-and-Feedback.md#cw-32) → Inst.、指针 → 试听、状态、导出布局。力度先核对三宿主大选区的预览与提交 | 中～大；选区命令、有界预览、异步试听 | [01～02](06b-Decision-Record.md#q-cw01)、[43～44](06b-Decision-Record.md#q-cw43) | [01.a～f](07-Verification.md#uat-cw-01) |
| CW2 | [少找少填](01-Editing-and-Feedback.md#cw-19)：一键填范围 → 统一 CC 查询 → 两处接入与最近记录。可与 CW1 独立安排 | 小～中；筛选兼容、双实例偏好 | [03～04](06b-Decision-Record.md#q-cw03) | [02.a～c](07-Verification.md#uat-cw-02) |
| CW3 | [时间轴与手势](02-Timeline-and-Playback.md)：a 统一坐标、蓝线和标记 → b 段条与标尺手柄拖中滚轮、终值（含单点事件值）、工具提示和避让。先固定 CW1 的命中和选择 | 中～大；捕获与焦点交错 | [05～09](06b-Decision-Record.md#q-cw05)、[42](06b-Decision-Record.md#q-cw42) | [03.a～f](07-Verification.md#uat-cw-03) |
| CW4 | [跟随、导航与视觉](02-Timeline-and-Playback.md#cw-30)：a 现有跟随和四按钮；b 先留缩放基线再改闪烁和亮度。两条分别对照，合验一次 | 中～大；帧稳定与播放定位 | [10～13](06b-Decision-Record.md#q-cw10)、[45 B](06b-Decision-Record.md#q-cw45) | [04.a～c](07-Verification.md#uat-cw-04) |
| CW5 | [Conductor](03-Conductor-and-Arrangement.md)：a 独立页先批量编辑已有点、再批量生成 → b 展开、对齐、焦点 → c 原位操作。先通过各步回归再合验 | 大；初始事件、时间映射和首行几何 | [14～19](06b-Decision-Record.md#q-cw14)、[46～47](06b-Decision-Record.md#q-cw47) | [05.a～c](07-Verification.md#uat-cw-05) |
| CW6 | [事件乐器](04-Instruments-and-Monitoring.md)：a 项目目录、版本与粘贴 → b 统一选择器、路径与搜索。先做目录／名称事务和旧项目迁移，再接全部入口 | 大；保存、顺序和身份 | [20～24](06b-Decision-Record.md#q-cw20)、[48～55](06b-Decision-Record.md#q-cw48) | [06.a～c](07-Verification.md#uat-cw-06) |
| CW7 | [组监听](04-Instruments-and-Monitoring.md#cw-11)：a 旧文件及真值表 → b 新命令、两栏和实时过滤。独立于目录树；若都涉及持久化，分别验版本 | 大；旧项目听感与实时交接 | [25～27](06b-Decision-Record.md#q-cw25) | [07.a～c](07-Verification.md#uat-cw-07) |

以上大小是按跨层数量估的相对投入，不是工时承诺。CW1～4 可先收一轮日常编辑反馈。CW5 复用 CW1 的画后选择和 CW3 的时间线规则；CW6 与 CW7 可独立推进。若多批改项目读写，分别验证 CW5 布局、CW6 项目源与剪贴包、CW7 监听的兼容性，并用同一项目作合验。工程用例、性能对照、人工结果分别归在[验收页](07-Verification.md)。

<a id="coverage"></a>

## 草稿逐项去向

每行对应一个主任务。任务名直达分析；“决策”列省略 Q-CW 前缀，“验收”省略 UAT-CW-。问题链接到原始问答，原题中的建议不覆盖用户回答。横线表示暂未发现需要新选择的产品语义，不表示已经实施。一次手验可覆盖多条。

| 原行 | 任务与依据 | 关键边界 | 拟批次 | 决策 | 验收 |
|---|---|---|---|---|---|
| 2 ＋ 补充 | [CW-01 段条与各时间标尺手柄拖动时滚动和缩放](02-Timeline-and-Playback.md#cw-01) | [手柄范围](02-Timeline-and-Playback.md#cw-01-handles)扩至本段尾部、SubVoice 四柄和已有时间范围两端；保持抓点和合法边界 | CW3b | [08 段体](06b-Decision-Record.md#q-cw08)、[42 A 手柄已定](06b-Decision-Record.md#q-cw42) | [03.b、e](07-Verification.md#uat-cw-03) |
| 3 | [CW-02 Tempo 点批量编辑](03-Conductor-and-Arrangement.md#cw-02) | 含生成、按所选极值翻转；允许首尾交换，批量移空 0 时留原速且不额外选中 | CW5a | [14～16](06b-Decision-Record.md#q-cw14)、[46 B](06b-Decision-Record.md#q-cw46) | [05.a、c](07-Verification.md#uat-cw-05) |
| 4～6 | [CW-03 Arrangement 原位展开 Conductor](03-Conductor-and-Arrangement.md#cw-03) | 默认固定、可解除，选区视角独立；保存展开、固定、高度和左表开关 | CW5b～c | [17～19](06b-Decision-Record.md#q-cw17)、[47 A](06b-Decision-Record.md#q-cw47) | [05.b、c](07-Verification.md#uat-cw-05) |
| 7 | [CW-04 长 Marker 悬停立即读全](02-Timeline-and-Playback.md#cw-04) | 同 Tick 多标记也要可读，不拦截标尺导航 | CW3a | — | [03.a](07-Verification.md#uat-cw-03) |
| 8 | [CW-05 标尺 X 坐标](02-Timeline-and-Playback.md#cw-05) | 覆盖全局、局部、模板和只读轴，不伪造 Y | CW3a | [05](06b-Decision-Record.md#q-cw05) | [03.a](07-Verification.md#uat-cw-03) |
| 9～11 ＋ 补充 2 | [CW-06 单对象拖动加最终 Tick 或 Gate](02-Timeline-and-Playback.md#cw-06) | [单个数值事件点另显最终值](02-Timeline-and-Playback.md#cw-06-value)，保留偏移和最终 Tick；多选只报偏移 | CW3b | — | [03.b、f](07-Verification.md#uat-cw-03) |
| 12 | [CW-07 Select 灰色虚竖线](02-Timeline-and-Playback.md#cw-07) | 单独指示层，不遮蓝线、不重绘音乐 | CW3a | [05](06b-Decision-Record.md#q-cw05) | [03.a](07-Verification.md#uat-cw-03) |
| 13～14 | [CW-08 对应工具的修饰键提示](02-Timeline-and-Playback.md#cw-08) | 替代原开关需求：只说明各工具适用的 Ctrl、Shift、Alt，不新增按钮或锁存 | CW3b | [06 自定](06b-Decision-Record.md#q-cw06)、[07 不适用](06b-Decision-Record.md#q-cw07) | [03.c](07-Verification.md#uat-cw-03) |
| 15～17 | [CW-09 自动浮动工具避开鼠标](02-Timeline-and-Playback.md#cw-09) | 从 Draw 切入时看当前指针；无空间才容许重叠 | CW3b | — | [03.c](07-Verification.md#uat-cw-03) |
| 18～20 | [CW-10 Add MIDI Event Lane 搜索与最近 10 项](01-Editing-and-Feedback.md#cw-10) | 编号和名称检索；标签换行、去重、跨重启，不绕过 CC 限制 | CW2 | [03](06b-Decision-Record.md#q-cw03)、[04](06b-Decision-Record.md#q-cw04) | [02.b](07-Verification.md#uat-cw-02) |
| 21 | [CW-11 组 M/S 改为直接设置成员](04-Instruments-and-Monitoring.md#cw-11) | 四个明确命令；不提示、不折算旧组位，保留单轨位和共享控制 | CW7 | [25～27](06b-Decision-Record.md#q-cw25) | [07.a、b、c](07-Verification.md#uat-cw-07) |
| 22 | [CW-12 建 Note 后立即右键菜单有误](01-Editing-and-Feedback.md#cw-12) | 待复现；对比命中、选区来源、菜单修订和重选路径 | CW1 | — | [01.a](07-Verification.md#uat-cw-01) |
| 23 | [CW-13 事件画完只选这一笔](01-Editing-and-Feedback.md#cw-13) | 复用 ID、同值与碰撞时以实际结果为据 | CW1 | [01](06b-Decision-Record.md#q-cw01) | [01.b](07-Verification.md#uat-cw-01) |
| 24 | [CW-14 卷帘缩放不闪烁](02-Timeline-and-Playback.md#cw-14) | 先逐帧定位空白、旧帧、错层或几何问题，单独复测 | CW4b | — | [04.c](07-Verification.md#uat-cw-04) |
| 25 | [CW-15 每个音色库支持多条 Mapping](05-SoundFont-Mappings.md#cw-15) | 不新增单份音色库的多条映射，现有设置不变 | CW8 已取消 | [28～33 已关闭](06b-Decision-Record.md#q-cw28) | [08 已取消](07-Verification.md#uat-cw-08) |
| 26 | [CW-16 事件选择不应阻止画 Vel.](01-Editing-and-Feedback.md#cw-16) | 绘线只过滤经过的柱；已选柱直拖另见 CW-32 | CW1 | — | [01.b](07-Verification.md#uat-cw-01) |
| 27～32 | [CW-17 Arrangement 内容框](03-Conductor-and-Arrangement.md#cw-17) | 不新增跨段内容框，保留现有整段操作；不影响 CW5 | CW9 已取消 | [34～41 已关闭](06b-Decision-Record.md#q-cw34) | [09 已取消](07-Verification.md#uat-cw-09) |
| 33 | [CW-18 Vel 亮度只改填充](02-Timeline-and-Playback.md#cw-18) | 现行规格相反；轮廓和极短音仍应清晰 | CW4b | — | [04.c](07-Verification.md#uat-cw-04) |
| 34 | [CW-19 新建逻辑参数一键复制范围](01-Editing-and-Feedback.md#cw-19) | 只复制 Legal 到 Display，非持续绑定 | CW2 | — | [02.a](07-Verification.md#uat-cw-02) |
| 35 | [CW-20 Set Edit Line At… / Here](02-Timeline-and-Playback.md#cw-20) | 按编辑线已有归属定位，不触发播放或误动别的区域 | CW3a | [09](06b-Decision-Record.md#q-cw09) | [03.d](07-Verification.md#uat-cw-03) |
| 36 | [CW-21 项目事件乐器文件夹树](04-Instruments-and-Monitoring.md#cw-21) | 项目源、树序、同层唯一；移入撞名先确认，粘贴副本自动避让 | CW6a | [20～22](06b-Decision-Record.md#q-cw20)、[24](06b-Decision-Record.md#q-cw24)、[48～49](06b-Decision-Record.md#q-cw48)、[51～55](06b-Decision-Record.md#q-cw51) | [06.a、c](07-Verification.md#uat-cw-06) |
| 37～39 | [CW-22 统一事件乐器选择器及侧栏搜索](04-Instruments-and-Monitoring.md#cw-22) | 目录命中带子树；两处轨道头始终显示路径、左侧省略 | CW6b | [23](06b-Decision-Record.md#q-cw23)、[24](06b-Decision-Record.md#q-cw24)、[50 A](06b-Decision-Record.md#q-cw50) | [06.b、c](07-Verification.md#uat-cw-06) |
| 40 | [CW-23 Inst. 标尺跳转与空白定位](01-Editing-and-Feedback.md#cw-23) | Draw 定位并创建；SubVoice 全部标尺只定位模板编辑线 | CW1 | [02.a](06b-Decision-Record.md#q-cw02-a)、[02.b](06b-Decision-Record.md#q-cw02-b) | [01.c](07-Verification.md#uat-cw-01) |
| 41 | [CW-24 Vel. / Inst. 的 Select 指针](01-Editing-and-Feedback.md#cw-24) | 十字而非调值或移动指针 | CW1 | — | [01.c](07-Verification.md#uat-cw-01) |
| 42～43 | [CW-25 选音色时试听提示过早消失](01-Editing-and-Feedback.md#cw-25) | 区分按住/释放、自动试听结束和过期请求 | CW1 | — | [01.d](07-Verification.md#uat-cw-01) |
| 44 | [CW-26 Preparing / Stopping 橙色](01-Editing-and-Feedback.md#cw-26) | 仅状态色，不改变播放状态机 | CW1 | — | [01.d](07-Verification.md#uat-cw-01) |
| 45 | [CW-27 Filter List 的 CC 下拉与搜索](01-Editing-and-Feedback.md#cw-27) | 保留并集、范围、空条件及隐藏选择 | CW2 | — | [02.c](07-Verification.md#uat-cw-02) |
| 46 | [CW-28 MIDI Export 关闭选轨时禁用列表](01-Editing-and-Feedback.md#cw-28) | 主题浅色、不可交互，不改选轨算法 | CW1 | — | [01.e](07-Verification.md#uat-cw-01) |
| 47 | [CW-29 两种导出窗的 Browse… 不截字](01-Editing-and-Feedback.md#cw-29) | 按实际字体和 DPI 检查可用宽度 | CW1 | — | [01.e](07-Verification.md#uat-cw-01) |
| 48 | [CW-30 手动调整后播放线仍可见就不回拉](02-Timeline-and-Playback.md#cw-30) | 处理当帧与下一帧，不替代 R10 连续跟随 | CW4a | [10](06b-Decision-Record.md#q-cw10) | [04.a](07-Verification.md#uat-cw-04) |
| 49 | [CW-31 前后小节、首尾四按钮](02-Timeline-and-Playback.md#cw-31) | 相邻小节线越界禁用，首尾精确到边界 | CW4a | [11～13](06b-Decision-Record.md#q-cw11)、[45 B](06b-Decision-Record.md#q-cw45) | [04.b](07-Verification.md#uat-cw-04) |
| 补充 2（聊天） | [CW-32 Vel. 直拖联动、预览与读数](01-Editing-and-Feedback.md#cw-32) | 命中已选柱时联动选中音符；单柱显示偏移与最终值，多柱只报偏移 | CW1 | [43 B、44 A 已定](06b-Decision-Record.md#q-cw43) | [01.f](07-Verification.md#uat-cw-01-f) |

## 规格衔接与后续记录

**SRS 同步：本轮只更新规划，不提前修改正式规格。** CW8、CW9 均为未实施的提案，取消后仍按 [§6.2](../Midora-SRS-Initial-Release-v0.1/06-SoundFont-and-Sound-Resources.md)、§18.1.2、§20.4.8 处理音色库映射和 Arrangement 编辑。其余草稿也不视为已批准规格。以下是未来实施前的核对点，不是已同步声明。

| 类别 | 开工前要做的事 |
|---|---|
| 可能的现有偏差 | CW-12、14 先复现；CW-16、23、24、25 看 [§18.2](../Midora-SRS-Initial-Release-v0.1/18-Editing-Workspaces-and-Editors.md)、[§20.1/3](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[§13.31](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 和各宿主例外。满足原条款的内部修复可判无需更新；新增点击、选择等语义另行同步 |
| 明确涉及原规定 | CW-02/03 对照 §4.8.1、§20.4.12.1、§20.4.17～19、§18.1.2、§3.11、§16.7.5；CW-11 对照 §13.10.2、[§24.9](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md)、[§16.7.5](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md)、INV-060；CW-18 对照 [§17.2.2](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、§18.2.4；CW-21/22 对照 §3.7.2、[§7.1～6、§7.13](../Midora-SRS-Initial-Release-v0.1/07-Event-Instrument-Library-and-Definition.md)、§16、§18.8、§20.6/9、§24。**适用的旧条款在正式修订前仍有效** |
| 手柄拖动补充 | CW-01：§20.1.3～5 区分标尺、滚动与缩放，§18.2.11、§18.4.4 和 INV-113 分别约束段尾与模板手柄。[42 A](06b-Decision-Record.md#q-cw42) 确定拖中普通滚轮水平平移、下滚往后看，实施前按原答补齐交互条款和 §22.2 索引，不改音乐边界 |
| 力度与单点读数补充 | [已确认的需求待实施前同步](../alignment.md#srs-pending)。CW1 先修订 §18.2.5 的“只调整命中的一个 Note”及单柱预览限制，区分 CW-16 轨迹与 CW-32 直拖，按 [43 B](06b-Decision-Record.md#q-cw43) 各自限界、[44 A](06b-Decision-Record.md#q-cw44) 从按下位置算多音偏移。CW3b 在 CW-06 补单数值点的终值。分别核对 §18.2.7/9、§18.4.2、§20.1.7、§20.3/4 和 INV-069/095/096/098/099，保留项目格式与事件数值语义 |
| 其它新增与细化 | 各任务页列出输入、可见结果、撤销/持久化位置和禁止误改项。对照 §4、§13、§17～20、§24 的具体规则，尤其区分用户临时手势、程序偏好和项目源；[已确认但未同步的内容](../alignment.md#srs-pending) 按批次登记，后续新增分歧再按稳定编号单列，不擅定新范围 |

各批实施前后按[同步清单](../maintenance/README.md#srs-sync)回查用户原答、[第 00 章](../Midora-SRS-Initial-Release-v0.1/00-Table-of-Contents-and-Document-Control.md)、[第 22 章](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)、[现有差异](../alignment.md#srs-pending)及相关 ADR；涉及格式、可听语义、公开接口、并发先记设计。批准的变更先修订主管条款、文控和索引，再改行为。保留被替代的原答、首次失败与复测结果。交付并不自动授权提交、推送或发布。
