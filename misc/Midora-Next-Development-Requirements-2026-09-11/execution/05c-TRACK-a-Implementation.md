# TRACK-a｜Segment Tracks 侧栏、定位、手选洋葱皮

2026-12-19，基线 `aed395c` + 工作区需求稿。[05b §2](05b-TRACK-Delivery-and-Acceptance.md#track-a) 的第一步。产品依据为 [05a §15](05a-Segment-Tracks-TRACK.md#track-final) 及对应原答。

## 范围与设计记录

- 输入：实际轨道混排顺序与稳定身份、监听快照、当前段和目标轨的区间元数据、下方及 Arrangement 编辑线、当前视图配置。输出：两个入口共用轨头及会话选轨、Segment 页激活与局部定位、原洋葱皮手选配置。无音乐命令、编译、播放跳转、音乐 Undo 或 Modified。
- §17.3／§18.2.2 原有 Tab、Arrangement 打开与诊断入口不变。Tracks 是新增显式导航入口：先换算下方裁剪后的全曲位置，再回退 Arrangement、源起点；半开命中才居中，选邻段时恢复原视野，等距取前。空轨、过期身份不跳页。导航在当前线程完成，定位不投递延时坐标。区域焦点按 §20 与 C3g 校验当前页及输入。
- §24.5～9 的轨头规则复用；单选与所属轨、洋葱皮手选、实际显示、音符选择独立。§18.11 手选与快捷模式不混写。侧栏只读轻量行，不持有音符、预览或另一个编辑器。命令未接通时禁用，不委托下方选区执行。
- B1 按实际 Track 共享显隐及宽度，临时展开、窄窗限制不写回。§16.33、INV-123／124：本步仍读 presentation 1～4、写 4，外层 Format 4；仅既有白名单（含洋葱皮）照常保存。段条及其按 Segment 的状态留给 c～g，不提前升级格式。无 SRS 修订。
- 静默基线：原 Arrangement、TimelineNavigation、ExtremeTick 与范围查询等选集 58 项通过；桌面导航、洋葱皮、轨头路由等选集 25 项通过。新增路径另验，不以旧测试替代。

## 实施对应

- T-TRACK-01a～d：[行数据](../../../src/midora-desktop/Midora.Desktop/PresentationModels.cs)从音乐内容构造中拆出，Arrangement 和 [Tracks](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/SegmentTrackHeaders.cs) 共用 [绘制、分组边界与命中](../../../src/midora-desktop/Midora.Desktop.Presentation/Controls/TrackHeaderPainter.cs)。每项目一个轻量轨头状态；不为每行建控件，不持有轨道对象。列宽默认 232 DIP，拖动范围 164～600；窄窗先压缩 Tracks，再限 List 实际宽度。收起不占用空间。没有新增主 Tab 或在原 Arrangement 轨头加双击导航。
- T-TRACK-02a～b：[定位](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.SegmentTracks.cs)在双击时只遍历目标轨的区间；不要求存储顺序，不计算绝对差。先恢复编辑器，再同步定位；复查活动页、文档身份、修订和目标。侧栏跳入原来收起的目标时临时展开并露出所属行，离开即失效；手动开关和宽度走 [B1 绑定](../../../src/midora-desktop/Midora.Desktop/EditorWorkspaceStateBinding.cs)。空段仍能打开，无段不跳。只恢复焦点的请求沿用 C3g 输入版本检查。
- T-TRACK-01h：[手选来源](../../../src/midora-desktop/Midora.Desktop/DesktopSessionController.Onion.cs)沿用目标轨 preset。蓝色三角表示所属轨，原红色选轨态表示操作目标，勾表示手选名单，绿点表示当前有效来源（不是播放声音或音符可见性的断言）。总关保留手选标记。行开关不兼作选轨或导航。
- [命令区域](../../../src/midora-desktop/Midora.Desktop/MainWindow.CommandRegions.cs)区分侧栏和下方。未接通的 M/S 以弱化状态显示，组括号、摘要不触发行双击；右键只辨认目标，菜单、整轨命令、重排、监听在 b 接通。未把原 Arrangement 的菜单套到下方选区。

## 静默验证方法

仓库根，Release、win-x64、SDK 10.0.404；本机测试宿主报告 .NET 10.0.16。重跑时每条命令分别执行，不开启实窗或音频。

```powershell
dotnet test src/midora-desktop/midora-desktop.slnx -c Release --no-restore -m:1 -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ProjectSegmentIndexTests|FullyQualifiedName~ProjectTrackColorPolicyTests|FullyQualifiedName~ProjectFlatArrangementEditCommandsTests)"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&FullyQualifiedName~SegmentTrackNavigationTests" --logger "console;verbosity=detailed"
dotnet test src/midora-desktop/Midora.Desktop.Presentation.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&FullyQualifiedName~SegmentTracksHave" --logger "console;verbosity=detailed"
```

### 复核与观测

- [桌面导航测试](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTrackNavigationTests.cs)：逆序 10,002 段与独立有序参照，左裁、共边、等距、0 和接近 Int64 上限，空轨、已有／新建／冷恢复懒页、Back／Forward、同轨双页、切回不重定位。手选与邻轨、保留透明度、空名单、同名改名、共享组增删和 Undo。100 轮开关、跳转、重开和关闭，每轮核对订阅、快照、页数与修订，换新项目不沿用选轨。后一次独立运行中，100 轮共 34.54 ms（小项目，控制器路径，不含画面）。
- [离屏 WPF](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentTracksWpfTests.cs) 纳入 `ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry`。实际主窗口 BAML、两类 Segment 的 Tracks／List／Lanes 八组合、收起列、宽度拖动事件、行单击／右键目标／空白、内容选择、区域保护和双击音乐轨／Conductor。窄窗测试曾检出卷帘可用宽度不足，增加预留量后复测通过：宿主宽 1060，List 700、Tracks 345 的偏好临时压缩，卷帘实际宽度 ≥300；恢复 1600 后两列回到原值。
- [绘制测试](../../../src/midora-desktop/Midora.Desktop.Presentation.Tests/SegmentTrackHeaderTests.cs) 使用 215×174 DIP 的侧栏、离屏位图，验证所属标记、手选、实际来源、可见组中间段、精细滚轮、拖动不跳转、命中互斥及末行空白。首次读 Page 的测试早于 WPF 尺寸通知，改为走完 UpdateLayout 后原断言通过。独立跑时，50／200／400 轨分别搭配 100%／125%／150% DPI，**不能** 据此单独推断轨数或 DPI 的影响。每组 3 轮，每轮 64 次滚动＋布局＋软件位图与 2,000 次连续命中。

| 轨道／DPI | 合成控件首次布局（ms，单样本） | 滚动轮均范围（ms／帧） | 最慢单帧（ms） | 命中轮均范围（µs／次） |
|---|---:|---:|---:|---:|
| 50／100% | 136.33 | 3.76～3.95 | 6.58 | 1.12～1.98 |
| 200／125% | 158.94 | 5.04～6.20 | 17.17 | 1.22～14.70 |
| 400／150% | 496.34 | 5.96～6.75 | 9.54 | 1.10～1.23 |

这些不是主程序整帧速度。每组用独立 STA，400 轨那组最先启动，包含首次使用 WPF 和字体的成本。只保留最近命中行摘要矩形前后，同一测试连续命中线程分配由约 240 降到约 4 B／次（整数均数）；离屏重绘约 70 KB／帧，包括位图调用。没有提高旧性能断言阈值。

### 分页与目标定位

合成 50／200／400 条同名混排轨（含未绑定逻辑轨和分散的固定路由成员），末轨 10,000 段，首段放 50,000 个不可变分页音符。每组 3 轮，每轮构造 20 次轨头、定位 100 次。断言这些操作前后分页命中、未命中、解码缓存字节三项计数均不变。最后独立测一次显式选择该轨后的洋葱皮来源捕获。

| 轨数 | 首次构造（ms） | 构造轮均（ms／次） | 构造线程分配（B／次） | 定位轮均（ms／次） | 洋葱皮捕获（ms，单样本） |
|---:|---:|---:|---:|---:|---:|
| 50 | 0.224 | 0.151～0.197 | 30,480 | 0.197～0.415 | 135.25 |
| 200 | 0.652 | 0.470～0.857 | 120,328～120,346 | 0.151～0.188 | 47.88 |
| 400 | 28.365 | 0.754～1.484 | 231,240～231,258 | 0.253～0.348 | 90.72 |

400 轨组先运行。定位为遍历目标轨区间的成本，当前线程每次均摊分配为 0 B（整数均数），不含打开页面与绘制。显式开启洋葱皮仍要准备所选轨的只读来源；这里是 10,000 段的 `CaptureTracks`，不是侧栏浏览耗时，也不是首次可见时间。上述数据用于复测对照，不推导冷启动上限。

## 结论与交接

- 最终 Release 静默回归：Presentation 596 通过、6 跳过；Desktop 683 通过、4 跳过；Application 专项 24 通过。合计 1,303 通过、0 失败、10 个实窗交互用例未执行。基线及专题重跑不重复计入。
- 未用真实窗口、系统输入、音频或用户工程测试；未测实际桌面呈现、整进程内存及跨进程恢复。离屏结果不代替手感验收。
- TRACK-a 已完成工程检查。接下来是 [TRACK-b](05b-TRACK-Delivery-and-Acceptance.md#track-b)，完成后一起做[第一轮 8 项](05b-TRACK-Delivery-and-Acceptance.md#uat-1)；本步不勾选人工验收。
