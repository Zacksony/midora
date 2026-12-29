# R30 · TRACK-g｜视图兼容、冷恢复及第三轮联合验收

## 实施前追踪

[05b T-TRACK-02d～h](05b-TRACK-Delivery-and-Acceptance.md#track-g)；[最终决定](05a-Segment-Tracks-TRACK.md#track-final)；SRS §3.11、§16.7.5／33／35、§18.2.11、INV-091／124／131；[版本矩阵与分区 ADR](../../project/Midora-Project-Presentation-and-Format-3-Architecture-Decisions.md#adr-presentation-track-001)。

- 输入：当前会话实际轨和 Segment 偏好、显式 Save／Save Copy、旧工程及新版 entry。输出：外层 Format 4，独立视图 5。读 1～5；旧 4 保留导航，早期无导航不造新页；仅打开不重写。
- 限制和失败：轨与段分别记忆，冷热页同一纯值目录，失效 owner 清除。坏区、超预算、迁移、取消、临时包自检和独立告警按 ADR。旧读者可能丢整份视图，音乐不受影响。
- 非目标：不引入整轨内容编辑或跨段音符选区，不把可视状态和监听写入音乐、历史、编译、缓存或 MIDI。无旧项目原位破坏性试验。保留测试根内的旧 4 读取器与多页工程，交叉检查后再交付。

## 联合复测追加：多段项目冷开

- 4,095 个非邻接 MIDI Segment + Arrangement 实测：每轮重开 72.58～73.42 秒，累计分配 2.53 GB。对测试进程抓取托管调用栈，主耗时在 Open → ProjectCompilationSession → CompileFull → PureMidiPagedCanonicalSource.BuildAnalysis → EnumerateAnalysisSegments，发生在恢复视图之前。原算法对每个 Root 连通区间重排全轨候选，再为每个段线性检查所有区间。相邻段合并成一个区间时不会出现同等规模的放大。另有页签列表恢复和保存中的二次扫描、重复发布列表快照，分别测量。
- 修正限定于此次多段验收直接触发的路径。依据 SRS §12.3～4／10.7／11.7／21.2／22.2／24、§23.7。正式 RootPlan 已按时间排序、合并相接区间，并保留与请求相交的整段连通区。每轨按原顺序遍历一次、游标只前进，按唯一交集所属区间归并。保留播放起点前的有效上下文和原右界过滤；不使用 range-only 列表代替完整来源。临时归并与本次构造同寿命，按区间计，取消／失败不发布。不得改变验证、调度、状态语义、顺序、指纹、音频链或编译结果接口。
- 对照修改前的实际程序集及含空隙、首尾相接、同 Root 跨轨、乱序、裁切起止的样本，核对完整和局部范围、增量、canonical 页、SMF 和来源；编译、保存、冷恢复分开列证据。

## 审查和修复记录

基线 `2722ba0`，本轮工作区顺序为 [e](05g-TRACK-e-Implementation.md) → [f](05h-TRACK-f-Implementation.md) → g。Release win-x64，.NET SDK 10.0.404 / 运行时 10.0.16。只构建、测试，不提交或发布。候选程序、非破坏性底稿、时基和操作说明见 [第三轮 7 项](05b-TRACK-Delivery-and-Acceptance.md#uat-3)，用户于 2026-12-21 确认全部通过。

- 格式和预算：[schema 5](../../../src/midora-core/Midora.Persistence/Schemas/Json/project-presentation-v5.schema.json) 复用冻结的旧定义，原始 hash 单独登记。[codec](../../../src/midora-core/Midora.Persistence/ProjectPresentationCodecV4.cs) 用有界流测量实际 UTF-8 含末尾 LF，常规只编码一次，超限才按顺序逐整区重试，保留仍可容纳的后续小区。[TRACK 独立分区](../../../src/midora-core/Midora.Persistence/ProjectPresentationTrackV5.cs) 不改变 B3 的页键及旧 schema，复用一次建立的 owner 目录。加载先查 entry 长度和声明，再按版本与独立分区验证，不把 4 误当成无导航。视图 5 内的错误只丢相应分区；根错误和旧读者不识别版本的行为不同，会上报整份回退。工作区计费独立于 JSON 字节数，同一 owner 计一次，段条额外 64 B。缺少固定 Arrangement 的满 4096 页目录禁止编码成 4097 页；必要时明确报告省略整个导航。数组项数与单 owner 的两类 Lane target 总数在分配 DTO 前检查，不只在构建完后检查。
- [目录](../../../src/midora-desktop/Midora.Desktop/WorkspaceStateRegistry.cs) 捕获使用同一次冻结，按实际轨与 Segment ID 关联。恢复不创建音乐数据，不访问全体段的音符。转轨、普通／共享 Duplicate、删除清理和 Undo、跨类型转移分别复核，不以共享 Usage 或 Root 代替轨身份。上方蓝线是全曲 Tick，不要求在本段内；临时展开、下方蓝线、焦点、选择与浮动工具不保存。B3 页签顺序用列表，查重与查视图改用集合／索引，冷恢复批量只发布一次热编辑器数组。洋葱皮与选择清理读同一数组，通知发生重入时检查新数组，不在工作线程枚举 WPF 集合。
- [绑定恢复](../../../src/midora-desktop/Midora.Desktop/EditorWorkspaceStateBinding.cs) 实测修正三种覆盖。① B 激活把共享视野改为 723 后，冷 A 仍有旧记录 3072，不能把共享值改回去。② 只有侧栏没有基础 profile 时，直接套默认值会让 B3 的 1321 变成 6144。侧栏单独存在不冒充已保存的完整 profile，首次绑定保留导航回退。③ A 挂起时宽度迟到会让 B 已隐藏的左栏重新打开。分开更新显隐和宽度，挂起页不反写原列。三项均经历修前失败、修后通过；[相关回归](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripPersistenceTests.cs) 还核对不同段、显式 Save 和冷页 Save Copy、仅改视图不改发布修订／历史／脏标、编译实例复用、重开后的 Full 对照和逐字节 SMF。
- [多段编译目录](../../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs) 不以当前显示区过滤事件。复核 `BuildRootIntervals` 产生有序且互不相接的自然连通区间，游标按轨重置，不能只取编译范围内仍活跃的兄弟段。保留每轨起点、稳定 ID 的遍历次序和 target 排序。临时数组长度为单个 Root 的区间数，循环取消仍生效。此处只消除了重复归组，不宣称整个编译器已线性化。

## 验证窗口与边界

- 编辑正确性 [Full](../../../eng/Testing/EditCorrectness.md)：`.tmp/EditCorrectness/3f5c0cd3b5d5497ebd1eee8ab07b4d62/results.json` 1,162/1,162（113 呈现、322 桌面、721 应用、6 编译器）。Quick `.tmp/EditCorrectness/5ec8260a8e2c48ceb4a9a0e40e634bd3/results.json` 118/118。两组均为追加分割验证后的候选，核验 Complete、零跳过、无缺组及 6 个产品程序集哈希一致，含 EC-11 的全部 11 项。套件有重叠，不相加计数；只用合成样本，不含 EC-08/09。
- 持久化 328/328，包括分区损坏、未知字段、重复／失效 owner、数值溢出、精确字节预算和再小 1 B、目录计费、取消、原件不动、schema 1～4 迁移与导航、格式 golden 和保存事务。冻结校验源、两种 Release 输出、两种检出 5 处各 40 项，16 个唯一原始 SHA-256。桌面恢复定向 49/49。
- [多段对照](../../../src/midora-core/Midora.Compiler.Tests/PureMidiSegmentDirectoryTests.cs)：修改前生成的 6 组结果与修改后比较，编译指纹、事件计数及全部区间语义指纹逐项相等。各轮还在同输入对照分页与内存、全量与增量、事件、SMF 视图和来源；含跨轨 CC11=62 的中途恢复。编译器全套 582/582。编辑正确性包 Full 增加 EC-14，不降低原分组要求。
- [实窗入口](../../../eng/Testing/README.md) `--verify-track`：本次获授权。独立根创建 A 和 B，界面为两个真实进程窗口。源窗口上层选全部复制；另一窗口单轨整段粘贴，480→960 默认保拍与保留 Tick、上方蓝线 4301 及右击落点 5117；关闭源后重放历史。右击未选中的 A 段 Tick 511，按 1/16 吸附到 480 切开，蓝线 5607 不变，撤销只选 A；再右击空隙 5401，按蓝线 5607 精确切开非当前段 [5501,5981)，只选右段。撤销回干净、保存，第三个新进程重开，核对蓝线 5607、宽 313、高 152、左 120、跨度 8192，历史和选择清空。使用 WPF 路由事件，未注入键鼠输入，不使用系统剪贴板、不播放音频。

## 布局、命中与状态切换

按 [TRACK-d 同一条离屏命令](05f-TRACK-d-Implementation.md) 跑 Release，每版三次独立宿主，f 为每次 28 项，g 为 32 项，全部通过。3 个 DPI × 4 种面板组合 × 每次 3 轮 × 3 次，前后各 108 轮。40 万／110 万各自包含逻辑和 MIDI；切换面板、切点查找不碰底层音符页。宿主内存是测试中抽样而非峰值。不同宿主也运行其他案例，不能将抽样差额解释成产品节省量。时间不等于实窗帧率。下表为实测范围与中位数，不从三次推算 P99。

| 指标（最小／中位／最大；GC 除外） | 前一版 | 本阶段 |
|---|---:|---:|
| 离屏建页 ms | 156.418/240.187/459.868 | 177.831/245.02/448.57 |
| 含位图 ms／步 | 43.144/69.95/106.705 | 44.998/76.686/115.923 |
| 布局 ms／步 | 1.183/2.534/7.735 | 1.175/2.478/9.396 |
| 轮内最长 ms | 47.738/82.05/141.75 | 51.921/84.254/146.568 |
| 线程分配 B／步 | 241643/273479/310020 | 241643/273479/310017 |
| 测试宿主私有 MiB | 724/818/993 | 503/601.5/630 |
| 合计 GC 0／1／2 | 44/7/3 | 45/12/3 |
| 40 万和 110 万 100 轮面板 ms | 0.375/0.8/18.479 | 0.379/0.803/19.024 |
| 面板 B／100 轮 | 1126400/1140800/1155200 | 1126400/1140800/1155200 |
| 新增底层读取 | 0/0/0 | 0/0/0 |
| 万次单右界计划 ms | 0.324/1.313/26.329 | 0.342/0.649/24.904 |
| 单右界计划 B | 0/0/0 | 0/0/0 |
| 万段投影 ms | 0.023/0.035/1.73 | 0.018/0.034/1.773 |
| 可见段查询 µs | 1.583/1.969/3.121 | 1.59/1.96/3.241 |
| B／2,000 次 | 0/0/2216 | 0/0/3896 |
| 切点查询 µs | 0.215/0.244/0.357 | 0.218/0.249/0.311 |
| B／40,000 次 | 0/0/0 | 0/0/0 |
| 万段平移按下 ms | 2.056/2.567/10.026 | 1.756/2.744/6.825 |
| 平移更新 µs | 0.216/0.448/27.281 | 0.204/0.387/18.477 |
| B／128 次 | 0/0/0 | 0/0/0 |
| 隔段远移按下 ms | 1.171/1.362/2.184 | 0.919/1.423/1.47 |
| 远移更新 µs | 22.493/32.915/61.377 | 21.952/24.12/42.569 |
| B／128 次 | 0/0/0 | 0/0/0 |

| DPI／面板 | 前一版含位图 ms／步 | 本阶段含位图 ms／步 | 布局 ms／步 | 轮内最长 ms | 线程 B／步 |
|---|---:|---:|---:|---:|---:|
| 100% 全关 | 48.322/50.427/55.305 | 47.966/51.999/66.24 | 2.73/3.637/5.237 | 51.921/62.053/76.461 | 274657/274727/310017 |
| 100% Tracks | 43.144/44.99/49.872 | 44.998/49.622/60.207 | 3.239/3.755/4.574 | 59.14/64.989/73.335 | 245167/245255/261778 |
| 100% Segments | 48.012/51.886/69.969 | 46.907/63.904/66.666 | 3.939/4.668/5.511 | 55.938/73.039/77.626 | 291822/292098/302677 |
| 100% 两者 | 44.635/49.325/52.51 | 46.01/50.213/60.113 | 3.713/4.207/7.36 | 55.874/65.438/70.873 | 268783/269027/277215 |
| 125% 全关 | 71.019/74.343/78.316 | 77.567/85.932/101.106 | 2.471/3.423/9.396 | 88.212/106.76/119.002 | 274605/274753/288723 |
| 125% Tracks | 61.542/67.757/71.348 | 68.067/77.761/86.543 | 1.794/2.606/3.057 | 81.185/94.848/101.449 | 245219/245295/251755 |
| 125% Segments | 68.679/71.007/78.292 | 67.768/75.355/88.406 | 1.909/2.323/2.92 | 79.728/84.163/97.134 | 288562/291392/302637 |
| 125% 两者 | 59.465/66.048/69.521 | 60.561/65.453/76.742 | 1.939/2.143/2.484 | 72.222/85.142/91.979 | 265583/265623/273771 |
| 150% 全关 | 96.144/101.069/106.705 | 91.356/107.153/115.923 | 1.453/1.608/2.484 | 106.08/128.217/146.568 | 271377/271417/285387 |
| 150% Tracks | 78.501/86.873/89.946 | 78.797/82.056/90.455 | 1.175/1.424/2.099 | 81.749/91.569/120.335 | 241643/241923/248415 |
| 150% Segments | 86.44/88.362/95.28 | 86.978/90.856/98.814 | 1.595/1.904/2.771 | 89.591/100.049/125.989 | 287914/287994/298821 |
| 150% 两者 | 76.222/80.1/94.868 | 76.472/77.655/94.282 | 1.557/1.616/2.192 | 78.001/84.123/111.342 | 264967/265047/273227 |

### 是否有绘制退化

上表含位图中位数 69.950 → 76.686 ms（+9.6%），但布局 2.534 → 2.478 ms，每步分配中位数相同。为排除两次成批运行的时间、用例顺序和进程状态差异，另取 f 旧运行文件与 g 运行文件，用相同测试程序集只运行布局用例，按 f/g、g/f、f/g 顺序交错。下方每组各 9 次，合计仍各 108 轮。第一对照进程目录为 `.tmp/track-efg-20261220/reader4-layout`，不是旧读者兼容验证原件。不改验收阈值。

| 指标（最小／中位／最大；GC 除外） | 前一版 | 本阶段 |
|---|---:|---:|
| 离屏建页 ms | 152.285/239.871/468.061 | 161.497/228.591/555.34 |
| 含位图 ms／步 | 44.236/74.804/163.584 | 46.394/75.882/122.855 |
| 布局 ms／步 | 1.155/2.607/8.704 | 1.169/2.362/9.449 |
| 轮内最长 ms | 52.623/85.067/484.742 | 54.757/89.971/137.083 |
| 线程分配 B／步 | 241763/273295/310036 | 241523/273211/310036 |
| 测试宿主私有 MiB | 337/434/461 | 338/431/461 |
| 合计 GC 0／1／2 | 45/11/7 | 38/12/6 |

| DPI／面板 | 前一版含位图 ms／步 | 本阶段含位图 ms／步 | 布局 ms／步 | 轮内最长 ms | 线程 B／步 |
|---|---:|---:|---:|---:|---:|
| 100% 全关 | 49.744/52.353/54.976 | 51.629/57.169/69.13 | 3.447/4.219/5.223 | 57.537/76.515/81.107 | 274689/274727/310036 |
| 100% Tracks | 46.016/51.897/63.396 | 47.567/50.953/57.021 | 3.285/3.829/4.269 | 54.757/64.209/71.549 | 245346/245370/261928 |
| 100% Segments | 52.676/58.589/62.128 | 48.911/54.031/65.915 | 3.687/4.43/6.314 | 60.948/68.342/80.953 | 292005/292241/302820 |
| 100% 两者 | 44.236/48.494/57.789 | 46.394/52.577/66.213 | 3.65/4.097/8.316 | 55.474/64.275/89.579 | 269140/269470/277618 |
| 125% 全关 | 74.414/83.841/93.692 | 76.156/82.91/102.248 | 2.409/3.23/9.449 | 88.944/102.946/126.3 | 274553/274768/288834 |
| 125% Tracks | 67.272/71.248/83.655 | 65.642/71.899/79.112 | 1.705/1.996/2.981 | 77.468/85.151/100.849 | 243223/245123/251684 |
| 125% Segments | 68.894/76.636/79.793 | 73.449/77.804/89.936 | 1.905/2.383/3.726 | 92.974/100.526/110.98 | 288082/291930/302845 |
| 125% 两者 | 63.311/67.633/70.982 | 62.507/68.064/84.435 | 1.713/2.086/2.504 | 71.442/90.338/112.242 | 265135/265423/275063 |
| 150% 全关 | 97.033/104.71/124.081 | 102.508/106.593/122.855 | 1.298/1.519/1.826 | 115.238/134.523/136.439 | 270977/271217/285155 |
| 150% Tracks | 80.476/87.914/163.584 | 77.899/87.164/96.495 | 1.169/1.309/1.683 | 81.769/101.643/119.589 | 241523/241763/248247 |
| 150% Segments | 87.396/91.45/115.323 | 86.773/90.448/110.712 | 1.574/1.795/2.043 | 88.318/102.103/137.083 | 287754/287884/298661 |
| 150% 两者 | 76.908/79.532/108.505 | 77.095/82.641/94.879 | 1.554/1.969/2.237 | 81.395/94.579/132.519 | 264807/264927/273107 |

交错对照的含位图中位数为 74.804 → 75.882 ms（+1.4%），布局 2.607 → 2.362 ms，线程分配近似。按组合有正有负，100% 全关及双开仍有偏高样本；首轮的整体差幅未稳定复现，不能断言所有组合等速。最大步长也有个别长尾，不能当作实时输入延迟。没有据此修改渲染缓存、缩减绘制量或降低测试门。

## 4,095 段、4,096 页签的项目会话

[ColdTabDirectory](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripPersistenceTests.cs) 构造一轨 4,095 个 96 Tick 长的 MIDI 段，每段一页，加一个固定 Arrangement，活动页在末尾。特意不放音符以隔离目录和区间数，不代表数百万音符的编译时长。分离段起点间隔 192，连续段间隔 96。计时涵盖桌面会话打开或 Save Copy，含编译／序列化等，**不是** 单一函数或 WPF 显示耗时。每组同一进程独立开关四轮，未清操作系统文件缓存。每轮重开副本验证全部段条、完整有序导航和活动页、4,094 冷页、单订阅和激活后共享偏好。表中开、存分配是该窗口内进程托管累计分配，并非峰值或常驻。

| 组别 | 打开 ms | 另存 ms | 打开分配 MiB | 另存分配 MiB | 树私有峰值 MiB |
|---|---:|---:|---:|---:|---:|
| 分离／g 初稿 | 72583.34/73125.7/73411.86 | 496.57/740.48/1102 | 2409.01/2416.32/2416.9 | 159.33/159.63/167.33 | 未记 |
| 连续／先改导航 | 886.37/1185.18/1668.63 | 427.45/720.06/922.28 | 207.46/211.46/216.02 | 159.73/160.13/160.56 | 未记 |
| 分离／再改编译目录 | 1359.41/1956.03/2969.22 | 358.17/632.9/825.61 | 225.72/227.72/235.7 | 159.71/163.72/168.13 | 未记 |
| 分离／联合候选 | 1496.68/1881.77/3114.13 | 419.38/648.12/838.43 | 227.71/227.82/235.65 | 160.17/160.18/167.9 | 438.73 |
| 连续／联合候选 | 948.66/1225.67/1759.74 | 366.38/616.92/910.77 | 204.58/205.03/213.05 | 159.78/160.09/167.88 | 419.30 |

同构分离项目由 73.13 秒降到 1.88 秒（中位数约 39 倍），累计分配降约 91%。对照连续项目和原始调用栈确定主要改进来自区间目录，不把它说成每个工程都能得到的加速。除目录计时外，旧／新编译器的独立六组语义对照均通过。候选大样本用 6 GiB 私有提交硬上限、系统保留 3 GiB 的进程树守卫，100 ms 抽样；未触发中止。

## 40 万音符整段复制粘贴与批量回归

与 [TRACK-f](05h-TRACK-f-Implementation.md) 同一进程内共享槽传输方法。四次独立启动，正常与反序各两轮；每格 4 个观察值，预检每次取十次均值。源和结果音符计数、仅选新根、撤销恢复源段和下方 400,000 个已选对象均校验；两类源均编译零诊断。累计分配含同进程后台工作。表中“预检”是专门重复运行的源轨数量查询，两个入口用相同查询以便对照；Arrangement 实际粘贴不额外调用这个预检。非跨窗时延数据。

| 数据／入口 | 复制 ms | 每次预检 ms | 粘贴 ms | Undo ms | 累计分配 MiB | GC2 次数 | 粘贴实读页 |
|---|---:|---:|---:|---:|---:|---:|---:|
| MIDI Arrangement | 710.01/970.22/1363.67 | 1.54/1.91/3.21 | 1845.47/2102.38/2359.6 | 0.64/4.63/7.75 | 328.63/351.65/374.66 | 0/2.5/5 | 108 |
| MIDI Strip | 676.38/947.47/1311.68 | 1.55/1.8/2.14 | 1848.11/2043.49/2265.81 | 1.02/3.01/6.11 | 347.43/361.1/374.76 | 0/3.5/5 | 109 |
| Logical Arrangement | 320.89/327.32/335.7 | 1.4/1.9/2.29 | 872.8/994.95/1285.53 | 0.33/0.38/0.43 | 174.5/424.81/689.31 | 0/0/1 | 56 |
| Logical Strip | 291.59/365.71/384.4 | 1.4/1.51/1.99 | 819.3/1057.03/1433.94 | 0.43/0.54/0.7 | 174.73/283.97/423.13 | 0/0.5/2 | 57 |

同轨上栏与 f 对照：MIDI 粘贴中位 2,193 → 2,043 ms；逻辑 1,131 → 1,057 ms；MIDI 的 Arrangement 对照 1,944 → 2,102 ms。上栏多读 1 页预检，未整包预扫。四次树峰值的最小／中位／最大为私有 859.74/964.51/1072.38 MiB、工作集 1037.62/1134.81/1227.16 MiB；进程树硬限与目录测试相同。f 私有峰值最大 935.77 MiB，本轮最大 1,072.38 MiB；不能将有并发编译和不同 GC 时点的波动认定为常驻内存变化，或以少量样本承诺每个入口都变快。

BulkEdit Quick 同机 8,192 × 3，对照 P3～P5 基线：全部结果指纹一致，0 性能标记。树 peakPrivate 167,370,752 B，peakWorking 287,383,552 B。见 `.tmp/BulkEditPerformance/20261220-204019-463-ad07b42d/results.json`。

**收尾复跑（下文大选区修正后）。** 另起四个进程，入口先后顺序交替；每轮两种数据各校验 40 万个 Note On、无诊断，撤销恢复下方选区。此处粘贴目标在另一个新段，原段内容根不变。上栏 MIDI／Logical 粘贴中位 2,108.99／1,085.32 ms，Undo 2.92／0.51 ms，菜单预检均 1.73 ms；Arrangement 粘贴 2,022.58／1,125.70 ms。总读页数仍为上栏 109／57、Arrangement 108／56，上栏仅多一页。整树私有抽样峰值最高 1,066.26 MiB。比上表上栏粘贴中位高约 3.2%／2.7%，仍在前后轮次波动区间内，未见预检扩大或撤销重复扫描的迹象。日志在本机 `.tmp/track-efg-20261220/gLatestX1` ～ `gLatestX4`。

## 文件互读

实际读者 4 是升级前保留的应用程序集，未通过新读者伪造版本。旧视图工程由旧程序集写出，两个源样本均为外层 Format 4。用 [OptInReadTrackCrossVersionSample](../../../src/midora-desktop/Midora.Desktop.Tests/TrackAcceptanceSampleTests.cs) 各自独立启动。回退情况是**整份视图**回退，旧软件再保存可能丢弃新版视图数据，不代表会保留原 Tabs。新读旧不改盘，显式保存副本再重开验证。

| 读取器 | 视图文件 | 恢复警告 | 页数 | 编译后 NoteOn | 编译诊断 |
|---|---|---|---:|---:|---:|
| 4 | 4 | 无 | 4 | 38 | 0 |
| 5 | 4 | 无 | 4 | 38 | 0 |
| 4 | 5 | MIDORA-PERSIST-PRESENTATION-RECOVERED | 1 | 38 | 0 |
| 5 | 5 | 无 | 4 | 38 | 0 |

## 联合检查和复测入口

Release 桌面解决方案构建 0 警告、0 错误。桌面非交互组（排除 OptIn）Presentation 657/657、Desktop 766/766。收尾再次用同一套构建运行交互组与双窗验证，主程序、桌面测试、WindowProbe 三处 Midora、Application、Compiler、Domain、Desktop.Presentation、Playback、Persistence 共 7 组程序集哈希逐份相符。应用层另测 307/307（项目文件、持久化协调、视图、槽和历史剪贴、混排变换、分页并发与段索引）。这些计数与 Full 有交集，不累计。

已授权、实时音频关闭的交互组：第一次 Presentation 18/18、Desktop 4/5。原[生命周期用例](../../../src/midora-desktop/Midora.Desktop.Tests/HostedWorkspaceLifecycleTests.cs)把模板挂在独立 HwndSource 上，主窗口未激活且仅记录弱引用；该前提下当前焦点保护本就不准向它转移焦点。保留对模板、弱引用和旧目标失效的检查，补上非活动主窗不获焦断言；另让真实 MainWindow 保持激活，实际打开并关闭 Properties、Batch Edit、上方选两段的 Properties，清掉系统自动恢复的焦点，验证延迟回焦后的键盘、逻辑焦点和命令区域全部指向原控件，取消不改两区选择和历史。未调整生产焦点保护或放松原验证。专项复测通过，交互组最终 18/18 + 5/5，0 跳过。双窗口、单窗弹窗和数据传输性能是三种不同验证。

### 重跑

从仓库根，使用相同 SDK，先恢复并构建对应 Release 项目，以下各组分开执行。Full 自身会构建各项目；版本互读需要另保留升级前程序集，不能通过篡改新读者的版本号模拟。重跑实际交互组、双进程 `--verify-track` 须取得当次单独授权，按[实窗说明](../../../eng/Testing/README.md)运行，勿写入全局环境。

```powershell
pwsh -NoProfile -NonInteractive -File eng/Testing/Test-EditCorrectness.ps1 -Suite Full
dotnet test src/midora-desktop/midora-desktop.slnx -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --no-build -m:1 --filter "Category!=Interactive&FullyQualifiedName!~.OptIn"
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ProjectFileSessionTests|FullyQualifiedName~ProjectPersistenceCoordinatorTests|FullyQualifiedName~ProjectPresentation|FullyQualifiedName~MusicSlot|FullyQualifiedName~MusicTimeline|FullyQualifiedName~MusicArrangement|FullyQualifiedName~MusicClipboard|FullyQualifiedName~ProjectMixedArrangementSegmentEditCommandsTests|FullyQualifiedName~PagedTimelineCacheConcurrencyTests|FullyQualifiedName~ProjectSegmentIndexTests)" -m:3 --no-build
dotnet test src/midora-core/Midora.Persistence.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet test src/midora-core/Midora.Compiler.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
pwsh -NoProfile -NonInteractive -File eng/Testing/Test-FrozenJsonSchemas.ps1
pwsh -NoProfile -NonInteractive -File eng/Testing/Test-BulkEditPerformance.ps1 -Repeat 3 -Baseline eng/Testing/Baselines/BulkEdit-Quick-P3-P5.json
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ComboAndScrollBarThemesProvideDedicatedTemplatesAndChevronGeometry|FullyQualifiedName~SegmentStripTests|FullyQualifiedName~HeaderProjectionAndRangeLookupNeverReadPagedNotes|FullyQualifiedName~RebuildingTrackShellDoesNotResolveOrDiscardAnUnchangedNoteSelection|FullyQualifiedName~RepeatedNavigationDoesNotAccumulate)" --no-build -e MIDORA_TEST_TRACK_LAYOUT_PERF=1 --logger "console;verbosity=detailed"
```

下列两类大样本使用 [Job 守卫](../../../eng/LogicalCompiledMemoryProbe)。示例中的输出路径每次须换为新的目录，机器余量不足时停止。目录对照换 `MIDORA_TEST_TRACK_NAVIGATION=adjacent`；传输次序对照去掉 `-e MIDORA_TEST_TRACK_ORDER=reverse`，其它不变。

```powershell
dotnet build eng/LogicalCompiledMemoryProbe -c Release -p:MemoryProbeReferenceDirectory="$PWD/src/midora-core/Midora.Application.Tests/bin/Release/net10.0" -o .tmp/track-bench/guard
dotnet .tmp/track-bench/guard/LogicalCompiledMemoryProbe.dll guard .tmp/track-bench/open1 6144 3072 "C:\Program Files\dotnet\dotnet.exe" test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~ColdTabDirectory)" --no-build -m:4 -e MIDORA_TEST_TRACK_NAVIGATION=1 --logger "console;verbosity=detailed"
dotnet .tmp/track-bench/guard/LogicalCompiledMemoryProbe.dll guard .tmp/track-bench/paste1 6144 3072 "C:\Program Files\dotnet\dotnet.exe" test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~StripClipboardLarge)" --no-build -e MIDORA_TEST_TRACK_TRANSFER=1 -e MIDORA_TEST_TRACK_ORDER=reverse --logger "console;verbosity=detailed" -e MIDORA_TEST_TRACK_IDLE=1
```

[造样测试](../../../src/midora-desktop/Midora.Desktop.Tests/TrackAcceptanceSampleTests.cs) `FirstTrackAcceptanceSampleRoundTripsAndActivatesCroppedLogicalSegment`：按需给单次 dotnet test 传 `-e MIDORA_TRACK_FINAL_UAT_DIRECTORY=<新绝对目录>`、`-e MIDORA_TRACK_RICH_UAT_DIRECTORY=<另一新绝对目录>`，分别生成练习工程及跨 TPQN 源、四页签视图工程。互读测试单独运行 `OptInReadTrackCrossVersionSample`，传 `-e MIDORA_TRACK_VERSION_PROBE=<含四页签的工程绝对路径>`。本次三份练习工程分别和对应干净底稿校验哈希一致。

**范围。** 本轮未读仓库外的私人 MIDI，未跑依赖 9KX2 的 EC-08／09 和 PostEdit；未验物理键鼠、真实音频或发布包。用户另行确认 [UAT-TRACK-04.a～e、02.d、04.f](05b-TRACK-Delivery-and-Acceptance.md#uat-3) 全部通过。

## 统一验收追加：大选区分割、取消与历史恢复

输入为上方段条分割与 Undo 后仍属原逻辑 Segment 的下层选区。要求按当前音符、逻辑参数 Lane 与其点的稳定 ID 精确校验，删除已移走的项，保留未改动项及有效主选项；分割第二遍取消必须不发布部分结果。不得只信历史选区，不得在少量选择时整段解页，不建立逐音符对象表，不改音乐语义、历史格式或持久化。验证使用常规与百万级生成样本，并独立观测外部源 ID 查找及顺序读取。

[分割命令与选区测试](../../../src/midora-desktop/Midora.Desktop.Tests/SegmentStripCommandTests.cs) 以相同生成参数跑 Logical 和 MIDI：每 Tick 128 个不同 Key，共 1,048,576 个，全部选中，在 4,096 切开。先等原编译可消费；第二遍读取后段，在已处理工作量至少达两遍总音符的 7/8 时由进度回调取消（进度会节流），核对发布修订、下一 ID、历史、原编译对象及上下选区均未改变。原目标直接重试，原页选区精确为左侧 524,288 个，段条只选新右段。撤销恢复完整选区，再等编译结果并核对精确 Note On 计数。日常 [EC-11](../../../eng/Testing/EditCorrectness.md) 用 8,192 个音符复现提交边界，不默认开启百万负载。

**原因和修复。** 此轮额外的大样本发现 Logical 恢复 ID 时在外部存储反复逐个查找。临时隔离探针（非表内轮次）对同一份 ID 验得 1,048,576 次单查耗时 1,826.42 ms，对照一次顺序读并核对 111.28 ms。现[按密度校验](../../../src/midora-desktop/Midora.Desktop/PagedLogicalPresentationSources.cs)：只对发生内容变化的外部分页源、选择超过 4,096、段内总项不超过选区两倍且压缩选区至多 16,384 页时启用。只收录原选区中的有效 ID，位图有效载荷最多 8 MiB（不含容器与最终选择），不按整段再造对象。低密度、小选区或超过页数上限的选区保留按 ID 路径；同根未变仍免读；MIDI 继续按丢弃记录更新。测试中的 13,110 项在修前触发 13,110 次按 ID 检索，修后满足一遍读取及最多 4 次查找，核对保留的音符、Lane 和点、移出段的 ID、主项以及仅选两项时不整段读取。

**本项前后各 3 轮**，前为已完成 g 的第一次联合版本，后只更改上述选择核对路径，不是和 TRACK-d 比。日志在本机 `.tmp/track-efg-20261220/gCancel1` ～ `gCancel3`、`gCancelNew1` ～ `gCancelNew3`。每次独立宿主串行跑 MIDI 再 Logical。记录同步会话调用毫秒（最小／中位／最大）；“取消”自开始准备计至取消返回，进度落点不同，**不是**发出取消信号至响应的延迟。重试和撤销含同步会话及选择恢复，不含等待后台编译、Dispatcher 或首帧显示。

| 类型／操作 | 修前 ms | 修后 ms |
|---|---:|---:|
| Logical 取消 | 582.03 / 661.03 / 754.63 | 638.18 / 668.87 / 676.06 |
| Logical 重试 | 2259.24 / 2330.57 / 2647.70 | 719.58 / 871.21 / 901.54 |
| Logical 撤销 | 2607.27 / 2740.95 / 2796.27 | 530.18 / 543.82 / 670.99 |
| MIDI 取消 | 3758.09 / 4130.76 / 4150.66 | 3787.48 / 3951.06 / 3951.61 |
| MIDI 重试 | 5842.70 / 5971.85 / 6135.88 | 5886.84 / 5950.34 / 5993.06 |
| MIDI 撤销 | 4.54 / 4.60 / 6.86 | 4.55 / 4.58 / 4.77 |

测试整树峰值私有提交抽样最大 3,445 → 3,147 MiB，未触发 6 GiB 限制或 3 GiB 剩余内存中止；包含编译、双类型工程、验证和 xUnit，不能归为某项操作的净内存。Logical 重试和撤销的中位耗时减少约 63%、80%，MIDI 仍需约 6 秒完成两侧内容重建。按上面的守卫构建方式，重跑需使用新输出目录，每轮运行一次：

```powershell
dotnet .tmp/track-bench/guard/LogicalCompiledMemoryProbe.dll guard .tmp/track-bench/split1 6144 3072 "C:\Program Files\dotnet\dotnet.exe" test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive&(FullyQualifiedName~SplitCancellationInSecondPass)" --no-build -m:2 -e MIDORA_TEST_TRACK_SPLIT=1 --logger "console;verbosity=detailed"
```
