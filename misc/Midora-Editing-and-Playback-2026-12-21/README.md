# 编辑体验、批量操作与播放可靠性｜新批次工作台

**2026-12-29｜[DX2](31-DX2-Stopped-Output.md) 人工验收通过。** VI-0～VI-e 进入收尾验收，VI-a3 未触发。[合并批 7 项](19-Batch-VI-Verification.md#uat)中，UAT-EP-09.f、09.h 已通过，09.a～d、09.g 共 5 项待验。[VI-f～i 延期](17-Batch-VI-Implementation-Plan.md#deferred)，[09.e 和原第三批 10.a～d](19-Batch-VI-Verification.md#uat-deferred)随对应阶段延期。

2026-12-21 · 独立编号 EP · 初查源码 `ec01c75` · **前五轮共 57/57 项已答（30 + 14 + 7 + 5 + 1）。** [批次 I（W0、W1）人工验收通过](09-Batch-I-Implementation.md#uat)。[批次 II（W2、W3）人工验收通过](10-Batch-II-Implementation.md#uat)；[Segment 概览修复后 UAT-EP-04.d 复验通过](11-EP07-Preview-Performance.md#uat)。[批次 III（W4、W5）验收通过](12-Batch-III-Implementation.md#uat)，[三项追加调整](12-Batch-III-Implementation.md#follow-up)与 [05.g 浮动工具](12-Batch-III-Implementation.md#selection-tools)均复验通过。[批次 IV（W6）人工验收通过](13-Batch-IV-Implementation.md#uat)。[批次 V（W7）人工验收及两项界面复验通过](14-Batch-V-Implementation.md#uat)。[批次 VI 专项复现与实验](15-Batch-VI-Investigation.md#results)已交付；[实施方案](17-Batch-VI-Implementation-Plan.md#order)已按修订 6～11 的答复整理，[VI-0 配对基线](21-Batch-VI-Baseline.md)已建立，[VI-a1 停止接收](22-Batch-VI-a1.md)、[VI-a2 异步停止](23-Batch-VI-a2.md)、[VI-b1 端点排尽](25-Batch-VI-b1.md)、[VI-b2 采样边界](26-Batch-VI-b2.md)、[VI-c 主窗提示](27-Batch-VI-c.md)已实施。

本轮未延期的工作优先于阶段 D 的后续开发。它不是阶段 D 的改版，也不重排或关闭 [既有任务](../Midora-Next-Development-Requirements-2026-09-11/execution/00-Execution-Plan.md)。已有 OPEN / TRACK 行为是回归基线。这里不排入 FOLLOW、KEYCOLOR、WINDOW、MENU、HOTKEY、FX，也不重开已延期的逻辑参数数据模型问题。本组是计划和逐批实施记录，不替代 SRS。

**[VI-d0 · 11/11 项已确认](24-Batch-VI-d0-Startup.md#decisions)。** [修订 11](24-Batch-VI-d0-Startup.md#preview-questions)：29 A，从可用入口接下合法手势起保留正常短按；30 A，事件乐器和指定 SubVoice 底部键盘统一按真实按住时长计算映射；31 B，纳入有安全前提的[采样预载实验](24-Batch-VI-d0-Startup.md#sample-preload)。[VI-d0 正式改动与实验结果](28-Batch-VI-d0.md)已分列。[VI-d 冷播事件供给](29-Batch-VI-d.md)已实施；[VI-e 热播读块](30-Batch-VI-e.md)已实施（[中断和拒绝单列](30-Batch-VI-e.md#reboot)）。

**[Q-AUD32 选 A](28-Batch-VI-d0.md#follow-up)｜[DX2 设备短留](31-DX2-Stopped-Output.md)：** 主播放和正式试听实际使用后，可在停流、清空并解绑后复用同一兼容输出连接，满 5 秒失效。首次、到期及纯音高反馈均不享受这个复用。不包含静置渲染或按键预编译。

**修订 1～11 共 87/87 项已确认（57 + 11 + 7 + 1 + 4 + 4 + 3）。** 其中批次 VI 修订 6～11 的 30 项均已确认。[修订 8：Q-AUD20 选 A](20-Batch-VI-Follow-up.md#q-aud20)。先受理跳转、随后缩短或关闭循环时，用仍有效的待播目标判断下一步，不把它当作播放进度。详见 [H4 工程复测](19-Batch-VI-Verification.md#handoff-order)。

**[修订 6：11/11 已确认](18-Batch-VI-Decisions.md)。** Q-AUD06、07 选 A；[VI-b2](17-Batch-VI-Implementation-Plan.md#zero) 同时修局部零帧段拒绝整份计划及分页同帧漏事件，[Z1～Z6](19-Batch-VI-Verification.md#zero-cases) 记录修前证据与复测范围。W9 产品实施已延期；恢复后，自动循环不得回退为逐圈重启。Q-AUD12 仅授权明确实施对应阶段时同步必要规格。修订 6 仅整理文档；既有回答不覆盖下一轮或测试授权。

**[修订 7：7/7 均选 A](20-Batch-VI-Follow-up.md#questions)。** 定长预览零帧提示后结束，整份 WAV 零帧则准备阶段拒绝。手动切换和自动回绕分开验；[等待、一次重开、拒绝与停止](20-Batch-VI-Follow-up.md#transitions)已区分。[VI-a1](22-Batch-VI-a1.md) 已改为读取连续目录；[VI-a2 异步停止](23-Batch-VI-a2.md) 将设备和缓存等候移出界面线程。

[Q-TR26 选 A](08-Track-Properties-Decisions.md#q-tr26)，已并入批次 V 的 [旧项目监听恢复](03-Paste-List-and-Tracks.md#saved-monitoring) 与 [UAT-EP-08.i](03-Paste-List-and-Tracks.md#uat-ep-08)。

**首轮更正与补充：** Draw 单点也按 500 ms，不是绝对禁用；“轨道头”指时间轴；取消文件选择也希望记目录；力度影响普通音符的填充、边框和极短亮线；跨类型粘贴仍用原命令；局部组参与外排允许确认带整组。原 29 条不改号，追加统一轨道属性为 EP-30。EP-xx 为诉求，Wn 为工作包，Q- 为跨文档稳定决策号。

**第二轮补充：** 段内循环随段移动、按裁剪取交集；文件选择器取消不覆盖其他窗口更新的同用途目录。独立数值点支持 MIDI Segment、逻辑 Segment、SubVoice 两两跨窗口互贴，按值取底层数值，弯音显示 −8192 对应 0。明确共享只迁移选中成员；普通多轨副本有集中和就近两种位置，Ctrl+D 就近。追加批量换绑：部分组选中先问影响范围。

**第三轮及 EP-30 追加：** [粘贴](03-Paste-List-and-Tracks.md#paste-values) 按完整值域及转换规则决定是否询问；先判越界再按目标取整。[换绑](03-Paste-List-and-Tracks.md#w7d) 逐组确认，迁出子集保留内部共享；MIDI 支持单字段、统一设置和连续分配，断裂参数可修复时警告后保留，M/S 沿用显式保存时的视图记忆。[统一 Properties](03-Paste-List-and-Tracks.md#w7e) 包含逐字段 `+` / Restore，单行设置与多选入口分开。

**第四轮 5 项均选 A。** 仅全 Fixed 可单改 Port 或 Channel；由此产生的新合并须确认，不放宽连续分配的占用检查。[拆组](03-Paste-List-and-Tracks.md#group-monitoring) 看最终成员数，原组只剩一轨时清组开关，成员自身 M/S 不动。[分色与编号](03-Paste-List-and-Tracks.md#combined-preview) 看最终绑定和最终顺序；[解除绑定](03-Paste-List-and-Tracks.md#w7e) 只允许实际解绑的轨道均无 Segment。

**第五轮补充：** 打开旧项目时，只忽略单成员组遗留的组静音或组独奏，并一次性说明可能的听感变化。保留单轨自身及多成员组的开关，包括分散的 Fixed。只记视图变更，不自动写盘。

## 1. 需求索引

| 编号 | 要解决的事及不应丢失的细节 | 去向 |
|---|---|---|
| EP-01 | 点击空白区、所属滚动条切命令焦点；含 Arrangement 轨道栏上沿、水平和垂直滚动条 | [W1](01-Commands-and-Feedback.md#w1) |
| EP-02 | 三种宿主独立数值点双向互贴，含跨窗口、多来源、异域三种策略；只投当前有效 Lane | [W4](03-Paste-List-and-Tracks.md#w4) |
| EP-03 | Draw 单击加一个事件点通常不闪窗；首轮明确慢任务也按 500 ms | [W1](01-Commands-and-Feedback.md#w1) |
| EP-04 | 移动两个音符等小编辑不闪窗；按整次操作延迟 500 ms 显示 | [W1](01-Commands-and-Feedback.md#w1) |
| EP-05 | 比较普通 Lane 阶梯线和 Tempo 从点可见到线可见的时间，先查慢在哪 | [W3](02-Rendering-and-Navigation.md#w3) |
| EP-06 | 无关音符编辑等不使 Lane Lines 消失或重算 | [W3](02-Rendering-and-Navigation.md#w3) |
| EP-07 | Arrangement 和 Segment 顶部概览红线在缩小时仍至少占一列设备像素 | [W3](02-Rendering-and-Navigation.md#w3) |
| EP-08 | 严重错误必须有明确、稳定的弹窗；复制、剪切与删除不能各行其是 | [W1](01-Commands-and-Feedback.md#w1) |
| EP-09 | 空音乐剪贴板粘贴不出现任务进度 | [W1](01-Commands-and-Feedback.md#w1) |
| EP-10 | 显式操作被拒绝、失败需要弹窗，不能靠角落信息猜结果；不限于剪贴板 | [W1](01-Commands-and-Feedback.md#w1) |
| EP-11 | 权限失败也要弹窗，右下角按错误标红 | [W1](01-Commands-and-Feedback.md#w1) |
| EP-12 | 白底任务管理器里应用图标边缘异常，核对实际取用的图标和缩放 | [W2](01-Commands-and-Feedback.md#w2) |
| EP-13 | 路径分用途共享；实际导航后取消可记目录，不盖掉同期同用途更新 | [W2](01-Commands-and-Feedback.md#w2) |
| EP-14 | 时间范围改为头部短条、左右端手柄和整体平移，不铺屏、不挪音乐对象 | [W6](02-Rendering-and-Navigation.md#w6) |
| EP-15 | 探索区间循环接缝无额外延迟，先验证可行性，不预设重写后端 | [W9](04-Playback-and-Defaults.md#w9) · [VI-g～i 延期](17-Batch-VI-Implementation-Plan.md#loop) |
| EP-16 | 旧项目有范围且开循环，打开新 MIDI 后无范围却仍开循环 | [W0](04-Playback-and-Defaults.md#w0) |
| EP-17 | 10 分钟以上项目自然结束易卡，区分最后一帧、停止、UI 解锁 | [W8](04-Playback-and-Defaults.md#w8) |
| EP-18 | 标尺数字间隔稳定，特别是两个指定拍号样本 | [W3](02-Rendering-and-Navigation.md#w3) |
| EP-19 | Cutoff 缺省改为原始 CC74 = 64，不是把界面上的 0 强改成 64 | [W0](04-Playback-and-Defaults.md#w0) |
| EP-20 | Select 在 Velocity 点上不切换鼠标形状 | [W1](01-Commands-and-Feedback.md#w1) |
| EP-21 | Tooltip 弹出瞬间播放指针停顿，分辨界面掉帧与音频中断 | [W8](04-Playback-and-Defaults.md#w8) |
| EP-22 | List 按类型、Tick 和字段值/范围筛选；可从图形选中项反查列表并看相邻事件 | [W5](03-Paste-List-and-Tracks.md#w5) |
| EP-23 | 同音符数/秒、同 16 Channels，只改轨道数，调查播放性能 | [W8](04-Playback-and-Defaults.md#w8) · [VI-d 查询优化](29-Batch-VI-d.md) · [VI-e 热播读块](30-Batch-VI-e.md) · [VI-f 监听优化延期](17-Batch-VI-Implementation-Plan.md#monitor) |
| EP-24 | Ctrl/Shift 轨道多选，移动/命名/颜色/剪贴板/两种普通副本与共享副本、共享/倒序/监听；追加批量改事件乐器和 MIDI Route | [W7](03-Paste-List-and-Tracks.md#w7) · [换绑](03-Paste-List-and-Tracks.md#w7d) |
| EP-25 | 蓝色编辑虚线在播放线上层，相同位置也能看见两条线 | [W3](02-Rendering-and-Navigation.md#w3) |
| EP-26 | 所有同类时间轴水平滚动条左右端拖动缩放，保留中部平移 | [W6](02-Rendering-and-Navigation.md#w6) |
| EP-27 | 音符亮度随力度；洋葱皮排除；必须对比性能 | [W3](02-Rendering-and-Navigation.md#w3) |
| EP-28 | 逻辑参数 Directory 不列未创建的 Lane；不要误隐藏已建空 Lane | [W1](01-Commands-and-Feedback.md#w1) |
| EP-29 | 顶部 Segments 增加到下方钢琴卷帘的反向 Locate，保留原方向 | [W6](02-Rendering-and-Navigation.md#w6) |
| EP-30 | MIDI Properties 并入路由，删普通菜单重复项、保留 Route Tag；逻辑轨增加乐器换绑；两栏 M/S 左侧设置按钮只打开该行 | [W7e](03-Paste-List-and-Tracks.md#w7e) |
| EP-31 | 主播放首次、停后重播、中途、编辑后起播与各类试听分别提速；验证首帧、短按、换音、松键与开头欠载，另测提前准备和设备复用 | [W8 · VI-d0](24-Batch-VI-d0-Startup.md) · [实施及数据](28-Batch-VI-d0.md) · [DX2 设备短留](31-DX2-Stopped-Output.md) |

## 2. 建议实施与验收顺序

工作包不是十次强制停顿。每个子任务独立复测；同批的人工检查合并。W8 的原始基线须在相关修改之前保留；前三项性能调查可与无关编辑改动交错，不必等整批开发完才测。

| 批次 | 工作包与内部顺序 | 人工验收入口 | 主要风险 | 决策进度（修订 11） |
|---|---|---|---|---|
| I | W0a 循环状态 → W0b Cutoff；W1a 焦点和小交互 → W1b 反馈结果 → W1c 延迟呈现 | [UAT-EP-01.a、01.b、02 · 全部通过](09-Batch-I-Implementation.md#uat) | 可听默认值、任务互斥、失败丢失 | [已答：段内局部锚](06-Follow-up-Decisions.md#q-loop02) |
| II | W2a 文件路径 / W2b 图标；W3a 标尺和指针 → W3b 辅助线与红线 → W3c 力度着色 | [UAT-EP-03～04 · 全部通过](10-Batch-II-Implementation.md#uat) | 多实例覆盖、像素丢失、百万级重绘 | [已答：取消弱更新](06-Follow-up-Decisions.md#q-file03) |
| III | W4a 粘贴合同与转换 → W4b 入口与取消；W5a 先做定位 → W5b 再加筛选 | [UAT-EP-05～06 · 原清单通过](12-Batch-III-Implementation.md#uat)；[05.b+、05.c+、05.f 复验通过](12-Batch-III-Implementation.md#follow-up)；[05.g 浮动工具复验通过](12-Batch-III-Implementation.md#selection-tools) | 改错值、隐藏选择误删 | [已答：何时询问与取整顺序](07-Remaining-Decisions.md#q-paste10) |
| IV | W6a 反向定位 → W6b 滚动条缩放 → W6c 范围编辑；依赖 W0a | [UAT-EP-07.a～d · 全部通过](13-Batch-IV-Implementation.md#uat) | 坐标系、手势抢占、循环范围失配 | 无新增；W0a 的范围锚点共用 |
| V | W7a 操作选轨 → W7b 移动与监听 → W7c 副本和完整剪贴板 → W7d 换绑与影响预览 → W7e 统一属性与单行入口；依赖 W1，复用 W4 安全检查 | [UAT-EP-08.a～i · 已通过](14-Batch-V-Implementation.md#uat) | 单行误改多轨、共享影响、地址冲突、部分提交 | [已答：单成员组旧开关](08-Track-Properties-Decisions.md#q-tr26) |
| VI | [W8 停止、提示、起播与试听、多轨与 DX2](17-Batch-VI-Implementation-Plan.md#order) | [研究证据](15-Batch-VI-Investigation.md) · [VI-0](21-Batch-VI-Baseline.md) · [VI-a1 停止接收](22-Batch-VI-a1.md) · [VI-a2 异步停止](23-Batch-VI-a2.md) · [VI-b1 端点排尽](25-Batch-VI-b1.md) · [VI-b2 采样边界](26-Batch-VI-b2.md) · [VI-c 主窗提示](27-Batch-VI-c.md) · [VI-d0 起播与试听](28-Batch-VI-d0.md) · [VI-d 冷播事件供给](29-Batch-VI-d.md) · [VI-e 热播读块](30-Batch-VI-e.md) · [DX2](31-DX2-Stopped-Output.md) · [合并批 2 项通过、5 项待验](19-Batch-VI-Verification.md#uat) | 曲尾判定、首帧与欠载、设备交接与资源回收；[监听与连续循环延期](17-Batch-VI-Implementation-Plan.md#deferred) | [修订 6 · 11/11](18-Batch-VI-Decisions.md) · [修订 7 · 7/7](20-Batch-VI-Follow-up.md#questions) · [修订 8 · 1/1](20-Batch-VI-Follow-up.md#q-aud20) · [修订 9 · 4/4](24-Batch-VI-d0-Startup.md#questions) · [修订 10 · 4/4](24-Batch-VI-d0-Startup.md#follow-up) · [修订 11 · 3/3](24-Batch-VI-d0-Startup.md#preview-questions) |

## 3. 共用验收门（拟）

1. 需求与证据分开：**已核对** 表示源码、规格或指明的只读探针结果；**反馈** 表示用户观察；**待验证** 表示候选原因或后续实验。没有做真实窗口、实时音频、系统图标或长曲复现的项目不得宣称已定位根因。自动验证结果与人工验收结论分开登记。
2. 统一风险边界：音乐编辑按稳定 ID、校验当前 owner/revision，预检后原子提交；取消、失败、不适用、无变化、部分成功区分。Undo/Redo 验证真实结果与选区；剪切与粘贴仍为两个命令。交互临时状态不进入音乐数据、编译指纹或音频缓存。涉及 SRS、ADR、持久化或剪贴板合同变更时，须先取得相应授权并对齐规格，再开发。
3. 用现成 [编辑正确性包](../../eng/Testing/EditCorrectness.md)、[批量性能包](../../eng/Testing/BulkEditPerformance.md)、[编辑后性能包](../../eng/Testing/PostEditPerformance.md) 做可比基线，缺的案例单独补入；它们不等于屏幕帧或真实音频测试。按 [测试分组](../../eng/Testing/README.md) 默认仅静默，实窗与实时发声分别另获当轮许可。
4. 同一机器/构建配置、输入、DPI、缩放、视口、缓存冷热和配置对照；重复运行、记录样本量和原始分布。交互记录输入至首个正确画面、稳定帧、最长 UI 停顿、p50/p95（帧量足够再报 p99）、分配/峰值私有内存、后台积压、取消回收。小工程、密集段和反复 Undo 均测，不靠放宽断言、不通过翻倍并行或无界缓存换速度。大型用例分级递增，接近既有约 9 GB 警戒或系统余量不足提前停测。
5. 完成一包回填：代码基线、自动通过/失败/跳过、性能前后、人工批次及遗留项。如实测暴露新的用户工作流、可听语义或兼容性取舍，再按原编号体系单列。W8 的原始计时、W3c 的同格代表力度与可调亮度范围成本是实测项，不由问卷预判。

## 4. 文档入口

- [13 批次 IV｜双向定位、概览拖边与 Time Range](13-Batch-IV-Implementation.md)
- [14 批次 V｜操作选轨、整轨剪贴板、监听与统一属性](14-Batch-V-Implementation.md)
- [15 批次 VI｜停止、Tooltip、多轨与连续循环专项调查](15-Batch-VI-Investigation.md)
- [16 批次 VI｜逐次读数附录（10 组，含缺失值和异常样本）](16-Batch-VI-Observations.md)
- [17 批次 VI｜分步实施方案、依赖与规格影响](17-Batch-VI-Implementation-Plan.md)
- [18 批次 VI｜修订 6 已确认决策](18-Batch-VI-Decisions.md)
- [19 批次 VI｜工程复测与人工验收清单](19-Batch-VI-Verification.md)
- [20 批次 VI｜修订 7 已确认决策与手动切换设计](20-Batch-VI-Follow-up.md#questions) · [修订 8 已确认：待播跳转与新终点](20-Batch-VI-Follow-up.md#q-aud20)
- [21 批次 VI｜VI-0 配对基线、实测、已知失败与缺测](21-Batch-VI-Baseline.md) · [验证包使用说明](../../eng/Testing/PlaybackBaseline.md)
- [22 批次 VI｜VI-a1 直接 PCM 缓存接收、对照与剩余等待](22-Batch-VI-a1.md)
- [23 批次 VI｜VI-a2 异步停止、回执与界面响应](23-Batch-VI-a2.md)
- [24 批次 VI｜VI-d0 主播放起播与试听响应](24-Batch-VI-d0-Startup.md) · [修订 9 原答](24-Batch-VI-d0-Startup.md#questions) · [修订 10 原答](24-Batch-VI-d0-Startup.md#follow-up) · [修订 11 原答](24-Batch-VI-d0-Startup.md#preview-questions) · [结论与采用条件](24-Batch-VI-d0-Startup.md#decisions)
- [25 批次 VI｜VI-b1 端点排尽、监听换代与主动打断](25-Batch-VI-b1.md)
- [26 批次 VI｜VI-b2 采样边界、无帧生命周期与事件窗口](26-Batch-VI-b2.md)
- [27 批次 VI｜VI-c 主窗提示、光标与09.a～c 样本与操作](27-Batch-VI-c.md)
- [28 批次 VI｜VI-d0 主播放起播与试听响应 · 实施与验证](28-Batch-VI-d0.md) · [Q-AUD32 原答](28-Batch-VI-d0.md#follow-up) · [DX2 独立任务](17-Batch-VI-Implementation-Plan.md#dx2)
- [29 批次 VI｜VI-d 冷播事件查询 · 实施与验证](29-Batch-VI-d.md) · [可复测入口](../../eng/Testing/PlaybackBaseline.md#rolling) · [监听重置对照](29-Batch-VI-d.md#monitor-review)
- [30 批次 VI｜VI-e 热播同一已校验块复用 · 实施与验证](30-Batch-VI-e.md) · [复测入口](../../eng/Testing/PlaybackBaseline.md#verified-blocks) · [交错复算](../../eng/Testing/Read-PlaybackBlockPairs.ps1)
- [31 批次 VI｜DX2 主播放与正式试听的停流设备复用](31-DX2-Stopped-Output.md) · [复测入口](../../eng/Testing/PlaybackBaseline.md#stopped-output)
- [12 批次 III｜独立事件点粘贴、List 定位与筛选](12-Batch-III-Implementation.md)
- [11 批次 II 追加｜EP-07 概览性能回归修复与复测](11-EP07-Preview-Performance.md)
- [10 批次 II｜W2、W3 实施、复测与人工检查](10-Batch-II-Implementation.md)
- [09 批次 I｜W0、W1 实施、复测与人工检查](09-Batch-I-Implementation.md)
- [01 命令、进度、错误和文件入口](01-Commands-and-Feedback.md)
- [02 视图渲染、标尺两个样本及导航](02-Rendering-and-Navigation.md)
- [03 事件转换、对象列表和多轨编辑](03-Paste-List-and-Tracks.md)
- [04 播放状态、Cutoff 与专项实验](04-Playback-and-Defaults.md)
- [05 首轮 30 项：原答与归并结果](05-Decisions.md)
- [06 第二轮 14 项：原答与归并结果](06-Follow-up-Decisions.md)
- [07 第三轮 7 项：原答与归并结果](07-Remaining-Decisions.md)
- [08 第四轮 5 项原答](08-Track-Properties-Decisions.md) · [第五轮 1 项：Q-TR26 原答与归并结果](08-Track-Properties-Decisions.md#q-tr26)
