# 桌面与编辑｜任务规则

[根约束](../../AGENTS.md) · [按原条号查找](../maintenance/instructions.md) · [文档导航](../README.md)

适用于 UI、交互、预览图和渲染。按 [SRS 17～20](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、[24](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md) 原章核对。界面涉及编辑语义另读[核心](core.md)；记忆与剪贴板另读[存储](storage.md)。[桌面专题](../desktop/README.md)给出已验收的局部修订。

## 8. 已批准的 UI 样式基线

[评审与范围](../desktop/Midora-WPF-Style-Gallery-Requirement-Trace.md) · [Style Gallery notices](../../src/midora-desktop/Midora.Desktop.StyleGallery/THIRD-PARTY-NOTICES.md)

<a id="r8-1"></a> **§8.1 视觉批准。** 产品所有者已于 2026-08-08 完成 WPF 样式样例的三轮视觉评审，并批准其作为后续 Midora 正式 UI 的默认视觉基线。除非用户明确修改视觉方向，正式 UI 默认采用暗色、黑色与红色主色、简约且低视觉噪声的样式。

<a id="r8-2"></a> **§8.2 组件来源。** 基线实现位于 `src/midora-desktop/Midora.Desktop.StyleGallery/`；需求、边界和验收记录位于 `misc/desktop/Midora-WPF-Style-Gallery-Requirement-Trace.md`。正式 UI 应复用或迁移其中的 Palette、通用 ControlTemplate、Fluent System Icons Geometry 和 WindowChrome 行为，不得另建一套视觉 token 或复制后静默分叉。

<a id="r8-3"></a> **§8.3 窗口图标。** 标题栏最小化、最大化、还原和关闭图标使用样例中的四个窗口控制 SVG/Geometry；其布局为 `10 × 10`、启用 Layout Rounding，按钮为直角方形，三个图标视觉亮度一致，悬停时指针保持 Arrow。按产品所有者要求，不记录这四个文件的来源，也不为其建立单独授权核验项。

<a id="r8-4"></a>

**§8.4 控件状态**

**区分控件与命令区域。** 通用控件基线不覆盖已确认的区域高亮例外。按 [C3g D-MI10.d 方案 B](../Midora-Next-Development-Requirements-2026-09-11/execution/06f-Command-Focus-and-Region-Highlight-C3g.md#uat-c3g) 使用四角短线，相关控件不叠加虚线，不全局取消焦点样式。

> 原约束（按上面的适用范围读取）：通用控件必须保持样例已经通过评审的状态区分和布局边界：文本不得裁切；输入框内边距不得重复；图标、数字徽标和增减符号视觉居中；焦点使用低强调虚线轮廓；Pressed 与静止态可辨；一级菜单文字居中并贴合底部分割线；滚动条完整显示；最大化时窗口严格使用当前显示器工作区、移除外框和 resize border。

<a id="r8-5"></a> **§8.5 图标 notices。** Fluent System Icons 的上游 revision 与 MIT notice 继续由样例的 `THIRD-PARTY-NOTICES.md` 记录。正式 UI 若增加图标，应优先沿用同一图标体系并同步 notices。

<a id="r8-6"></a> **§8.6 样例边界。** 该批准只固定视觉与控件行为基线，不把 Style Gallery 的静态展示数据、布局占位或交互假实现提升为正式业务需求。正式 UI 仍必须遵循 SRS 第 17～20 章和本文件规定的领域、状态、持久化与消费者边界。

<a id="r8-7"></a> **§8.7 层级与概览。** Arrangement 的当前正式导航与高性能概览额外服从 SRS 第 24 章：无 Project Panel，Conductor 固定第一行，Logical/Pure MIDI Track 按唯一全局顺序平铺，共享 Usage/Auto Root 以连续 brace block 呈现而不占空行；Pure MIDI event preview 必须位于 Note 上层且为 50% 透明度，Conductor/Segment 极端内容使用可视瓦片缓存和局部失效。

## 7. 已确认规则（原编号）

<a id="r7-22"></a> **§7.22 平铺导航。** Arrangement 正式结构固定为 Conductor 第一行与全局混排的 Logical / Pure MIDI Track 平铺顺序；Event Instrument Definition 由 Arrangement 内独立管理栏维护，Event Instrument Usage 与 MIDI Channel Root 只是不可见共享执行身份。删除 Project Panel 与独立 parent/child 顺序。完整规则见 SRS 第 24 章与 INV-058～064、INV-073～074。

<a id="r7-24"></a>

**§7.24 监听与跨类型复制**

**监听例外。** 下条“不得持久化”不再适用于显式保存的独立 presentation。按 [§24.9 监听](../Midora-SRS-Initial-Release-v0.1/24-Arrangement-Hierarchy-and-Preview.md#249-mute--solo)、§16.7.5、INV-011/060/091，只能在该视图区保存；不得作为音乐状态持久化。组/轨分离、Undo、canonical 与剪贴板限制不变。

> 原约束（按上面的适用范围读取）：Arrangement 的实际 Track 与共享 Usage/Root block 可分别拥有独立的运行时 Mute/Solo；这些状态不得持久化、进入 Undo 或修改 Project/canonical，且 group 开关不得改写成员 Track 开关。Logical/Direct Note 跨类型剪贴板只转换共同字段；Direct NoteOff velocity 在 Direct 数据链和 SMF 中必须保留。

<a id="r7-25"></a> **§7.25 概览。** Pure MIDI Segment preview 的 event 线绘制在 Note 上层、固定 50% 透明度、至少 1 device pixel，并与 Note 使用独立 tile cache；Conductor 第一行使用按类型着色的固定 device-size point tile。两者不得堆 WPF Controls、不得从 bitmap 反推命中或音乐语义。

<a id="r7-26"></a>

**§7.26 轨道副本**

**单轨与多轨分开。** 下条指单轨（§24.8.1～3）；多轨按 §24.8.5 的共享子集及插入位置规则，不套用单轨逻辑。

> 原约束（按上面的适用范围读取）：Logical Track 普通 `Duplicate` 深拷贝 Track subtree 并创建引用同一 Definition 的新独立 Usage；只有显式 `Duplicate and Share State` 保留源 Usage。普通副本位于完整源 Shared block 之后，共享副本位于源 Track 之后且留在 block 内。Definition Browser 的普通 Duplicate 只复制 Definition；Track/Usage 上下文不得恢复 `Duplicate Instrument Only`。

<a id="r7-27"></a> **§7.27 属性与入口。** 主窗口不得恢复 Global Inspector、Bottom Panel、Details/Tasks 展示表、对应菜单入口或布局偏好。Project-backed 属性编辑必须归属对象所在 Workspace、专用 Dialog 或显式 `Properties...`；Dialog 内只编辑 draft，只有 OK 才通过一个正式原子 Project command 提交，Cancel/关闭不得产生 Project 变更。多选 Mixed 字段须先显式启用统一赋值，并允许逐字段恢复打开窗口时的原值。用户界面不得展示 Stable ID。
