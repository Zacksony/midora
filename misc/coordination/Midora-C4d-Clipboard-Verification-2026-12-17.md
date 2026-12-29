# C4d｜共享音乐剪贴板综合验证与切换前判定

2026-12-17 · `de22b99` + 本工作区 C4a～d · Windows x64，本机 NTFS，同账户、同登录会话，.NET 10 Release。依据 [T-MI-12d](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4d)、[D-MI12.a～d](../Midora-Next-Development-Requirements-2026-09-11/04-Decisions-and-Preparation.md#c4-questions)、[ADR-MI-001 §21](Midora-C1-Coordination-ADR-2026-12-14.md)。本轮为静默工程验证，不启动真实窗口、音频设备，不改写系统剪贴板。

> 2026-12-18 追补：[VM 结果与增量判定](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4-vm)。12 修复后用户复测通过；07 同账户并行双会话缺环境，按用户确认非阻塞、仍需补测。[C4e 切后对照](Midora-C4e-Desktop-Rollout-2026-12-18.md) 单列。下文保留原始工程判定。

## 1. 交接摘要

> 以下保留 C4d 当时的原始数据。后续 P1＋P2 的 Direct 音符粘贴、正确性及回收复验见[专项补测](Midora-C4d-Direct-Note-Paste-2026-12-17.md)，不改变下文平台缺口和切换条件。

**保留隔离候选，暂不切换普通入口。** 本轮只要求 C4d。已有证据支持本机同用户的正式事务、资源保护和关闭后重开；仍有真实系统边界未验，不能签成全通过。C4e 未执行，UAT-C4-01 未开始，无需逐项重验 C3。

| 问题 | 结论 |
|---|---|
| 能否在同项目、换项目、另一进程、关闭来源后粘贴？ | §2：23 类样例通过；26 个同文档变体、81 轮跨文档矩阵、原 44 条事务场景。无新增产品能力。 |
| 期间被另一窗口替换会不会错粘或提前删除？ | §3：正式 Direct 40 万／百万逐条比对、四进程持旧代、换新代、维护通过。读者释放后只保留新代，最终回收；取消未部分提交，可再次编辑。 |
| 大项目能否持续工作？ | §3～4：七族分档，长测预热 300 轮后继续 30 分钟、711 轮＋6 次大载荷。没有触发长测停止线；早期另一棵可变对象负载提前中止，未把该轮记为通过。百万独立音符 Paste 仍需约 15～16 秒，主要在目标准备，不是从槽读取。 |
| 产品要不要改？ | 未在本次执行的样本中发现需要更改音乐协议、播放、编译、项目格式或普通入口的错误。修正了测试夹具、监控退出分类和 WPF 刷新统计；不把编译通知当成第二次编辑。 |
| 还缺什么？ | §5：同根跨账户和登录会话、注销与真实重启、不同多实例桌面包同根换版、真实受限权限等。需在专用环境补验；普通入口接入后才有的对照单列 E16 后置。未测 16/32 GiB 实盘上限，未复跑真实音频。 |

前序证据：[C4a 冻结字节与首次观察](Midora-C4a-Baseline-Verification-2026-12-17.md) · [C4b 发布与恢复](Midora-C4b-Slot-Verification-2026-12-17.md) · [C4c 项目、实窗和 Worker](Midora-C4c-Coordination-Verification-2026-12-17.md)。各表的“通过”限所列组合，平台例外见 §5。

## 2. 23 类正式事务矩阵

[原能力表](../Midora-Next-Development-Requirements-2026-09-11/execution/06e-Complex-Clipboard-and-TPQN-C3.md#matrix-c3) 的 23 个 Kind 不变，TPQN 以 [C3h](../Midora-Next-Development-Requirements-2026-09-11/execution/06g-Logical-Clipboard-Time-Conversion-C3h.md) 取代旧的“同 TPQN”禁入。下表“通过”仅指可用样例经 Copy／Cut／Paste 事务和历史复验，不表示每个宿主都提供三条菜单。每行的入口为**有效命令目标** ，不是新增菜单。

- [同文档](../../eng/CoordinationProbe/MusicInPlace.cs)：26 个变体，含三宿主、独立和复合事件；允许播放期间只读 Copy、拒绝空选择和播放期间 Cut／Paste；取消无历史，成功只增加一条历史、结果根不重复；旧目标失效；清槽后仍能 Undo／Redo。
- [进程矩阵](../../eng/CoordinationProbe/MusicSessionProbe.cs)：额外 Marker 单例构成 27 个变体，分别 1 个参与者换文档、同实际根 2 和 4 个参与者，27 × 3 = 81 轮。包括 Cut 发布、源历史和目标独立提交、清槽与维护；同文档不假设数字 ID 相同的另一文档是本地。关闭全部参与者后保留 Direct 一代，另起新进程读取。进程终止／重开另由 `--transactions` 等覆盖，不把每个变体都表述为真实 GUI 重启。
- 拒绝条件见 [Application 用例](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.cs)及对应分文件、[桌面路由](../../src/midora-desktop/Midora.Desktop.Tests/MusicCandidateIntegrationTests.cs)。局部选择、空目标、锁定、代过期等仍按原命令政策；下表列典型边界，不是 23 × 全输入笛卡尔积。

| # | 类型 | 入口、允许范围／拒绝与保留 | Copy / Cut / Paste |
|---|---|---|---|
| 01 | `LogicalNotes` | 逻辑卷帘 → 逻辑或 Direct；只带共同字段，转 Direct 的释放力度为 0 | 通过 |
| 02 | `DirectMidiNotes` | MIDI 卷帘 → Direct 或逻辑；原类保留 NoteOff 力度，跨类型损失须确认 | 通过 |
| 03 | `DirectMidiEvents` | MIDI 事件 Lane → MIDI；按目标和顺序处理，raw 开关不变成 Gate | 通过 |
| 04 | `SubVoiceTimelineEvents` | SubVoice 卷帘／事件 → 合法 SubVoice；不转为 Segment 音符，复合字段保持完整 | 通过 |
| 05 | `OpaqueMidiEvents` | 导入事件列表 → MIDI；Meta、SysEx 载荷不作为数值 Lane | 通过 |
| 06 | `ConductorEvents` | Conductor 列表／时间轴 → Conductor；起点必需状态不可剪，Project End 不复制 | 通过 |
| 07 | `LogicalParameterLaneContent` | 参数点 → 已有 Lane；明确配对和值域检查，不能按名称猜目标 | 通过 |
| 08 | `LogicalParameterLane` | 参数 Lane → 已绑定 Segment；允许空 Lane，不覆盖已有相同目标 | 通过 |
| 09 | `InstrumentChanges` | Inst. → MIDI 或 SubVoice；显式完整组，剪部分 raw 与剪整组分开 | 通过 |
| 10 | `Segments` | 旧逻辑片段入口 → 统一放置；隐藏值、失配引用和转换损失须审查 | 通过 |
| 11 | `MidiSegments` | 旧 MIDI 片段入口 → 统一放置；保留双 order、尾空白与 opaque | 通过 |
| 12 | `ArrangementSegments` | Arrangement 混选 → 保轨距、早锚和主轨，目标不足或冲突整批拒绝 | 通过 |
| 13 | `LogicalTrack` | 逻辑轨头 → 插入新轨；共享子集、空壳、颜色与依赖；Cut 需确认 | 通过 |
| 14 | `PureMidiTrack` | 纯 MIDI 轨头 → 插入新轨；Root 子集及 Fixed 转 Auto，禁止错误合并 | 通过 |
| 15 | `EventInstrument` | 乐器栏 → 独立 Definition；不带入源 Usage，引用保护 | 通过 |
| 16 | `SubVoice` | 声部列表 → 目标乐器；带必需资源，不带外部入站路由 | 通过 |
| 17 | `LogicalParameterDefinition` | 逻辑参数列表 → 新定义；类型、范围及枚举检查，保留引用保护 | 通过 |
| 18 | `LogicalParameterMapping` | 映射列表 → 选定路由；只替换配置与步骤，不新建路由 | 通过 |
| 19 | `MappingChain` | 映射链 → 目标链；不剪强制 owner，不换目标身份 | 通过 |
| 20 | `MappingStep` | 步骤 → 指定链和位置；插入单步而非替换整链 | 通过 |
| 21 | `MappingFunction` | 函数列表 → 独立函数；重查 ABI v3 及依赖，拒绝非法表达式 | 通过 |
| 22 | `ValueCurveContent` | 曲线编辑 → 相同目标；保留插值，拒绝冲突或无关目标 | 通过 |
| 23 | `EnvelopePreset` | 包络列表 → 目标乐器新增；检查实例隔离及各阶段时长 | 通过 |

`--transactions` 的 44 条 PASS 另含上述 26 个时间线、结构及 Arrangement 变体在发送进程退出后接收的证据，及 Marker、终止点等，不是 44 个对象类型。`--music-matrix` 还在四方阶段让 A 的正式项目保存停于 BeforeAtomicReplace，B 钉住 Direct，C 发布 Logical，D 以过期凭据清空被拒，维护后两代共 198,992 B。D 分别争原名、原对象及待发对象失败；替换后仍无写权，B 仍读到旧代，A 保存后不再 dirty。D 读取新代，原持有者关闭后 B 能重开项目，最终 0/0。用的是无音符的 Format 4 测试项目和各自独立的音乐文档，并非在同一文档保存中插入编辑。

## 3. 规模、交错与预算

### 3.1 方法和停止线

- [控制器](../../eng/CoordinationProbe/MusicSessionProbe.cs) 独立启动同根参与者，校验根和实例标识。每次测试自建目录，成功时仅清理自己的夹具；失败保留标识。同步利用命名屏障，不用延时猜先后。普通响应上限 12 s，大批次放行后上限 150 s，参与者等待按请求续期而非旧的进程一生两分钟。长测的 2 s 间隔仅控制负载节奏。
- [保护线程](../../eng/CoordinationProbe/MusicTreeGuard.cs) 约每 40 ms 采样控制器与本轮登记的子进程，**同一采样求和** ，不是各进程历史峰值相加。合计工作集或私有字节 ≥6 GiB、系统可用物理内存 <2 GiB、私有字节连续 12 个 5 s 采样各增至少 32 MiB 或采样失败则停。监控只针对本棵音乐测试树，不涵盖系统其他软件；本探针不启动音频 Worker。工作集可能重复计共享页；采样不保证捕获间隔内所有尖峰。
- 分档 0、1、4,095、4,096、4,097、400,000、1,000,000。0 查空和适用的拒绝；其余每档密／疏分别跑 Copy → Paste → Cut → Paste，换生产者和接收者，适用操作均验证 Undo/Redo。每族 1 个空档＋12 个非空档；2 个参与者，4,097 档加到 4 个，Direct 大档再加 4 进程持代复验。逻辑整轨另走等时基、升倍、取消、降倍及 Cut 后降倍。不是四份百万源同时建模。Direct、MIDI 整轨用正式不可变 .mpk 作合成源，余下按各自原生内容构造；参数 paged 不代表所有源均为 .mpk。
- 逻辑整轨用 16 条共享同一 Usage 的轨道，其中一条承载合计 N 个音符和每 128 个一个参数点，每段最多 65,536 个音符；密集每 Tick 128 个键，稀疏间隔 480。核对降倍时同键碰撞、点数、声部时间和单一依赖。Direct 大档逐项校验 Start、Gate、Key、双力度、双 order。
- 仍按同一 [C3 预算](../Midora-Next-Development-Requirements-2026-09-11/execution/06e-Complex-Clipboard-and-TPQN-C3.md#budget-c3)：协议页 ≤1 MiB、≤524,288 页；快照 16 GiB、共享 32 GiB、余量 64 MiB；编辑页 4,096、每 256 条检查取消，working／resident 各 64 MiB、owned spill 16 GiB、候选／结果各一亿。极限档用缩额、边界、故障和正式页联合验证；**没有** 制造磁盘满或实际传输 16 GiB、占满 32 GiB、跑一亿对象。协议、编辑和音频缓存的账独立，不把预算上限当实占。

### 3.2 分档结果

下表以毫秒列出四次常规 Paste 到提交的时间：密集首／次、稀疏首／次。第二次来自 Cut 重新发布，并非原代缓存命中。每档新开进程，稀疏与密集交换方向，非严格同进程冷热 A/B。逻辑轨此表只列降倍。峰值覆盖各自**整族** ；槽用字节为检查点最大计费（含被读者钉住的旧代），非瞬时物理峰值。最后一列为命令自报的编辑资源计账峰值，MiB 取整，不是进程内存。

| 族 | 40 万 ms | 百万 ms | 树工作集 / 私有 MiB | 句柄 / 线程 | 槽 B | spill / working MiB |
|---|---|---|---|---|---|---|
| Direct 音符 | 8538.5 / 6396.0 / 7987.0 / 6703.9 | 14542.2 / 15905.2 / 16412.2 / 16011.2 | 1108.8 / 953.6 | 1422 / 74 | 48021776 | 767 / 11 |
| Marker | 3420.3 / 1456.5 / 2095.3 / 1399.9 | 6137.5 / 3827.1 / 4653.5 / 4710.2 | 811.1 / 744.7 | 1333 / 68 | 32020736 | 278 / 7 |
| 逻辑参数点 | 5441.1 / 2561.9 / 3743.1 / 2671.4 | 10855.2 / 5935.2 / 7934.7 / 7024.3 | 1196.0 / 1121.4 | 1312 / 67 | 32020800 | 386 / 8 |
| SubVoice | 2559.0 / 1143.7 / 1680.9 / 1043.5 | 4425.8 / 2202.5 / 3209.6 / 2163.0 | 559.1 / 472.9 | 1326 / 68 | 32021024 | 134 / 5 |
| 纯 MIDI 整轨 | 3736.0 / 1917.7 / 3099.3 / 1940.9 | 7625.4 / 6655.7 / 7923.8 / 5832.2 | 1067.7 / 975.3 | 1326 / 75 | 35022736 | 615 / 6 |
| 整轨 480→240 | 3504.7 / 1355.4 / 3869.6 / 2088.7 | 6194.9 / 3404.9 / 7299.3 / 5416.3 | 1105.6 / 1011.2 | 1331 / 75 | 35022736 | 668 / 6 |
| 逻辑共享轨 480→240 | 674.6 / 747.6 / 713.9 / 791.1 | 1526.7 / 1458.9 / 1776.3 / 1722.0 | 2470.7 / 2422.3 | 1286 / 67 | 18139328 | 92 / 3 |

百万档的阶段明细（ms）：Copy／Cut 各为密、疏一次，其他列同上四次顺序。读完和准备为命令起算的累计值；提交、Undo+Redo 为增量，0.0 表示低于显示精度。逻辑整轨的读取和重投影合并在 prepare 中，不虚构拆分。确认均为夹具明确选择，无人工思考、真实菜单、窗口绘制、后续编译或音频耗时。

| 族 | Copy | Cut | 至读完 | 至准备好 | 单独提交 | Undo+Redo |
|---|---|---|---|---|---|---|
| Direct 音符 | 2564.3 / 2742.5 | 12275.5 / 10234.2 | 359.1 / 317.1 / 285.7 / 249.3 | 14538.8 / 15904.9 / 16411.0 / 16011.1 | 3.4 / 0.3 / 1.2 / 0.1 | 1.2 / 0.0 / 0.2 / 0.0 |
| Marker | 1482.0 / 910.2 | 7688.3 / 11677.0 | 721.0 / 252.2 / 240.8 / 305.4 | 6131.3 / 3827.0 / 4652.8 / 4710.0 | 6.2 / 0.1 / 0.7 / 0.2 | 1.2 / 0.1 / 0.1 / 0.0 |
| 逻辑参数点 | 1740.9 / 1336.0 | 16009.7 / 15786.6 | 693.7 / 212.3 / 318.3 / 234.0 | 10845.0 / 5935.1 / 7934.0 / 7024.2 | 10.2 / 0.1 / 0.7 / 0.1 | 2.0 / 0.1 / 0.0 / 0.1 |
| SubVoice | 1830.7 / 1126.8 | 1045.2 / 1157.2 | 997.6 / 485.7 / 428.1 / 459.1 | 4416.9 / 2202.4 / 3207.5 / 2162.9 | 8.9 / 0.1 / 2.1 / 0.1 | 1.2 / 0.1 / 0.5 / 0.1 |
| 纯 MIDI 整轨 | 2299.8 / 2976.7 | 2059.4 / 2244.7 | 858.5 / 408.2 / 510.4 / 798.8 | 7615.9 / 6655.5 / 7923.0 / 5832.0 | 9.5 / 0.2 / 0.8 / 0.2 | 1.5 / 0.1 / 0.1 / 0.0 |
| 整轨 480→240 | 2357.9 / 1910.8 | 1801.5 / 1588.2 | 894.0 / 466.3 / 399.0 / 418.5 | 6186.7 / 3404.8 / 7298.6 / 5416.1 | 8.2 / 0.1 / 0.7 / 0.2 | 1.7 / 0.1 / 0.0 / 0.1 |
| 逻辑共享轨 480→240 | 1536.7 / 867.6 | 1003.8 / 790.7 | — / — / — / — | 1526.6 / 1458.8 / 1776.2 / 1721.9 | 0.1 / 0.1 / 0.1 / 0.1 | 0.0 / 0.1 / 0.0 / 0.0 |

逻辑整轨百万音符等 TPQN 准备 3,275.4／1,935.4 ms，升至 960 准备 2,159.8／1,918.2 ms，降至 240 见表。根准备时发出取消，到操作停止 208.39／220.89 ms；无历史和残留暂存，随后重新从当前代接收。该组未独立测“再次编辑”时延；下方 Direct 的三个时间点不能套用过来。

例如百万密集 Direct 首次 Copy 在 1,832.9 ms 到预留，2,274.3 ms 冲刷，2,522.9 ms 验证，2,543.9 ms 切换，2,564.3 ms 完成；对应 Cut 到预留已 11,611.3 ms，主要差异在发布前的源删除准备。Paste 四次读完至准备就绪还需 14.18～16.13 s，追加 UI 时间未知。控制端 ARMED 与任务命令内 ready 分开，Direct 百万首轮 Copy 的屏障往返 17.6 ms、含建源、核对和回收墙钟 4,170.3 ms。命令内累计托管分配 Paste 1,113～1,119 MiB，不等于在用堆。**不应把同一整轨的速度外推到百万独立音符。**

与[旧负载](../Midora-Next-Development-Requirements-2026-09-11/execution/06e-Complex-Clipboard-and-TPQN-C3.md#budget-c3)相比，Marker、参数、结构和整轨出现慢首轮。例如参数点密集首贴准备 10,845 ms，比旧四次最大 8,313 ms 高 2,532 ms（30%）；同组次贴 5,935.1 ms。整轨同 TPQN 最慢准备 7,923.0 ms 比 6,671.6 ms 高 1,251.4 ms（19%），480→240 最慢 7,298.6 ms 比 6,366.2 ms 高 932.4 ms（15%）。C3 百万主要是单参与者，本轮换进程且部分与长测并行，不认定为稳定产品回退或加速。相同命令、进程数与种子的对照见 §4；独立复测百万四次准备值（同序，ms）：参数 10,603.1／5,743.1／8,757.3／6,395.0；MIDI 整轨 7,901.8／5,352.1／6,809.1／5,310.9；整轨降倍 6,201.3／3,015.8／7,246.5／5,458.9。独立接收进程首用的开销仍可复现，不能全归咎于其他长测。若优化，应先分解目标准备过程，不降低逐项验证和时限。

追加同机同命令核对：单参与者原版 `--parameter-load`，按下表顺序串行，基线和本工作区各两遍。各次均跑到百万档，原脚本每种形状各做两次 Copy→Paste，最后一次 Cut。下列值为百万逻辑参数 Paste 至读完／至准备好的累计毫秒，不含构造源数据和选择。

| 运行顺序 | 密集首贴 | 密集次贴 | 稀疏首贴 | 稀疏次贴 |
|---|---|---|---|---|
| ① de22b99 | 243.1 / 8474.0 | 350.9 / 5578.3 | 165.7 / 5901.7 | 185.4 / 5554.6 |
| ② 工作区 | 307.3 / 9965.7 | 291.0 / 6849.7 | 178.0 / 5412.9 | 181.1 / 5244.4 |
| ③ 工作区 | 265.3 / 8186.2 | 285.4 / 5349.7 | 179.0 / 5492.4 | 194.3 / 5579.8 |
| ④ de22b99 | 263.4 / 8566.2 | 281.8 / 5368.9 | 182.1 / 5597.0 | 198.0 / 5444.8 |

按列计算两遍准备时间的均值，工作区相对基线依次为 +555.9 ms（+6.5%）、+626.1 ms（+11.4%）、-296.7 ms（-5.2%）、-87.6 ms（-1.6%）。密集首贴第一个对照为工作区慢 1,491.7 ms，反序后快 380.0 ms；次贴由慢 1,271.4 ms 变为快 19.2 ms。稀疏首贴两次均较快。密集首轮的长尾仍是风险，但未复现稳定的版本差异。每版两次，不能用均值证明等效。此处分界只能定位到读取后、提交前，不能由墙钟数值断定具体 CPU 热点。

### 3.3 取消和生命期

- Direct 的两个取消点独立：首个 PageRead 或已得到待选结果；后者不能替代前者。下表每格是**发出信号至停止／资源释放／随后成功编辑** 的累计毫秒。检查文档、历史、槽均未改变，working、resident、spill、borrowed 为零；下一次编辑通过正式重命名命令确认。

| 取消处 | 40 万密 | 40 万疏 | 百万密 | 百万疏 |
|---|---|---|---|---|
| 首次读取 | 7.905 / 10.346 / 24.055 | 2.910 / 4.409 / 7.902 | 7.408 / 9.451 / 24.123 | 2.629 / 4.075 / 7.505 |
| 选区准备 | 31.863 / 32.901 / 33.077 | 45.108 / 46.468 / 46.593 | 53.765 / 54.787 / 54.962 | 60.105 / 61.117 / 61.229 |

- A 发布，B 获得旧代读权，在 Reading 暂停；C 换成逻辑音符，D 强制维护。40 万和百万两种形状均为 2 代／0 准备；百万时合计 48,021,776 B。B 恢复后仍逐条读到原来的 Direct 音符，独立 Undo／Redo。释放后 1 代 1,152 B，D 读新代并清空后 0／0。额外两次百万粘贴需 17,668.7／16,665.7 ms，含控制屏障人为等待 1,683.7／593.5 ms，未混入普通四次。
- 百万 Direct 粘贴、撤销后保持 Redo、再编辑淘汰 Redo 时 spill 仍为密集 336,000,000／稀疏 384,000,000 B。发布页还可被查询、编译快照持有，不是共享槽未清空。[4,097 项读者回归](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.ResultParity.cs) 在淘汰历史和清槽后校验首尾仍可读；项目关闭验证四类计账清零。未承诺历史一丢弃就强制 GC，也未测更长会话最后一个弱引用释放所需时间。正式测量的 .mpk 输入文件由夹具保留至结束，Direct 组共 125,609,730 B，独立于槽；操作回报时 CompilerRuns 为 0，非操作途中峰值。

## 4. 长会话、故障与历史波动

### 固定屏障与计时

毫秒，首个／p50／p95／p99／最大，分位取向上取整的样本秩。普通请求从发出到回包，**包括** 命令内建文档、校验、历史及 IPC；读者已钉住时 Paste 列计新代普通接收，旧代的人为等待不计入。首轮含进程内首次执行开销。不同族的混合分布只能用于识别长尾。 同文档 26 个变体按整条命令计时：1,487.03 / 66.53 / 354.57 / 1,487.03 / 1,487.03 ms。

| 场景 | Cut | Paste | 末次维护检查 |
|---|---|---|---|
| 变体矩阵（12400，81 轮） | 403.12 / 60.09 / 389.74 / 1380.33 / 1380.33 | 219.30 / 50.46 / 342.31 / 1060.85 / 1060.85 | 1.95 / 1.89 / 3.47 / 6.93 / 6.93 |
| 短测 300（12401～12403，每组 100） | 134.95 / 18.75 / 243.66 / 493.37 / 634.09 | 231.52 / 32.03 / 113.68 / 261.50 / 803.01 | 31.16 / 1.81 / 2.54 / 3.29 / 31.16 |
| 长测共 1,011（重做上述预热，再以 12404 继续） | 142.00 / 16.75 / 182.34 / 446.42 / 770.40 | 321.52 / 30.83 / 99.64 / 253.42 / 871.32 | 38.45 / 1.95 / 2.58 / 3.59 / 38.45 |

- 预热之外实跑 1,801.9 s，四参与者轮换；约每五分钟插入一次大逻辑共享组 Copy、取消、降倍重试、换代、拒绝陈旧清空和回收，15 分钟附近及收尾关闭全部参与者、留 197,840 B 一代，另起新进程 Redo 后确认零代。40 万密集三次 Copy 514.8／397.4／370.9 ms，Paste 准备 879.9／828.8／728.4 ms；百万稀疏三次 Copy 984.3／1,826.0／1,083.8 ms，准备 2,173.4／2,121.6／2,012.8 ms。最后一次 Copy 含构造源对象等的墙钟 60,814.4 ms，不能当剪贴板写入时间。
- 30,609 次采样，工作集／私有峰值 2,240,458,752／2,513,248,256 B，系统可用最低 16,870,666,240 B，句柄／线程峰值 1,643／72；音频 Worker 0。槽检查点 ≤18,139,328 B，预约屏障 197,840 B。首半段 660.7→842.3 s 私有 2,363,080,704→411,295,744 B，后半段 1,320.3→1,441.5 s 为 2,198,376,448→435,499,008 B。末次大负载后结束仍为 2,127,806,464 B，句柄 1,404；**没有触发持续增长保护，不等于证明没有泄漏** 。此处为每轮新文档、进程复用且中点重开的协议测试，不是连续保持同一工程、无限历史或 WPF 长时间实际编曲。

### 回归对照与保留的失败

1. C4a 相同 `--music`、seed=17501、四参与者 100 轮：本轮 IPC＋竞争 p50/p95/p99/max 为 8.98/11.22/12.21/12.28 ms。p95 比 a 的 10.38 / 12.10 ms 分别 +0.84 ms（+8.1%）/ −0.88 ms（−7.3%）；满依赖表 830.84 ms 对 818.57 / 1,019.29 ms，长字段取消至释放 1.49 ms 对 1.80 / 1.56 ms，工作集峰值和上界 225,337,344 B。相同种子 126 的资源竞争 p95 14.33 对 16.21 ms。不见两组均持续变慢的证据。不是大选区的保证值。
2. 首次短测错误地用 fixture 控制命令读取正式代，按设计被拒。改为正式控制命令，保留两类互斥和独立拒绝测试。另一次把丢弃 Redo 误当作关闭项目，单条仍计 336 B；用持读者与关项目分段复验见 §3。主动测试 1 B 限额时曾正确杀掉自建子进程却在清理阶段将退出码 −1 报为非预期，改为共用明确终止路径。只在精确的预算异常、已证实进程退出时验证成功，正式异常仍失败并留夹具标识。
3. 早期可变对象 Direct 版在 40 万密／疏通过，升百万造样时与长测并存，实测两树合计接近 5.17 GiB，主动提前停止该轮。该树已采样工作集／私有峰值 3,143,860,224／3,133,739,008 B；未完成百万部分。不能将直接逐个创建百万对象和已有不可变页的项目混为一谈。随后在隔离输出逐族运行，部分与长测重叠，分别检查树及总量；最终复测串行，建议复验一律串行。旧 `--music-load` 可变源全套未签收，未把它作为新程序默认入口。
4. 本轮复现 C2a 的 `MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces`，首个桌面筛选 163/164，原总次数期望 2、实为 3。原统计把排到 Render 的所有后台编译回调也计作编辑。[控制器](../../src/midora-desktop/Midora.Desktop/DesktopSessionController.cs) 新增内部计数，仅当整轮只有 Compilation、且没有历史选区捕获才记一次；不更改调度。对[回归](../../src/midora-desktop/Midora.Desktop.Tests/WpfInteractionRegressionTests.cs)主动排入确定的独立编译通知，要求该通知出现；总次数减纯编译增量仍**严格等于原值＋1** 。保留编辑前不刷、三次工作区重建、两音符 0→24/48 和相邻 Undo／树回归。原失败没有逐回调跟踪，不能声称已还原当时线程顺序。更新后 165/165，原时序／插入通知再独立连跑三组均通过。C1 百万逻辑音符稀疏和远区 6 万选择在 Application 筛选中通过，历史波动仍保留，不放宽预算。
5. C4a 的 1/1、2/0 中间目录观察沿用 b 的解释与分段断言。d 重跑 baseline 5 组、已释放后 7 组和 faults 27 组；仍持有旧正文时正式维护能留 2/0，释放后的首轮与最终状态另验，不用单纯“最后能读”代替。

## 5. 原门逐项交接

原编号来自 [C1 §10](../Midora-Next-Development-Requirements-2026-09-11/execution/06c-Multi-Instance-Foundation-C1.md) 和 [C3 E01～16](../Midora-Next-Development-Requirements-2026-09-11/execution/06e-Complex-Clipboard-and-TPQN-C3.md#gates-c3)。下表 a/b/c 分别指 §1 的旧报告，d 指本报告；本轮静默，不复用历史实窗授权。除明确列为部分或未跑者，均仅指所列工程样本通过。

| 门 | 判定和可回查证据 |
|---|---|
| EG-C1-01 | 本机会话通过。c §1、d 无参及 project-owners：两根真文件、同名／别名、四方抢占 100 次，busy、挂起、拒绝不接管；窗口成功和系统拒绝见 c，跨会话未测。 |
| EG-C1-02 | 通过。c §1、d project-owners：P/Q 互开、取消、切换中退出、失败候选；Desktop 验证预热失败，不等同于实机故障。 |
| EG-C1-03 | 通过。首存、Save Copy、替换时名称与前后 ID、同长度时间外改；见 c §2、d 项目探针和 ProjectFileCoordinationTests。 |
| EG-C1-04 | 通过。Format 1～4、备份覆盖、外改、取消、迁移、拒绝、重开；Persistence 和桌面迁移用例，磁盘满仅故障注入。 |
| EG-C1-05 | 通过。c §1、d resources 与桌面共享设置：过期草稿、自动目录、Catalog 扫描期间源删除、同名预设和 Recent 清空；不用新提交覆盖他人修改。 |
| EG-C1-06 | 通过。c §4、d resources：同根四进程、异根、链接、未知项、死亡、四处活读者及释放后再收。 |
| EG-C1-07 | 本机既有组合通过。c §3 真实双窗与双 Worker，d 仅复核设置／进程账／缓存。未重跑设备、长期实时或听感。 |
| EG-C1-08 | 通过。c §4、d resources：600+300+300 争 1,000、100 轮、取消、持有者退出、降至 500 再设 0；没有把不同会话 PCM 当成同一份。 |
| EG-C1-09 | 通过。b、d MusicCodec/Slot/Timeline：版本、作用域、超限、摘要、截断、未知字段、重签恶意内容、重置权限和硬链接。 |
| EG-C1-10 | 通过。b、d faults/transactions：确认前后终止、另一个写者、删除失败；不提前删除，不回滚已发布新代。 |
| EG-C1-11 | 通过。d §3、faults、baseline：旧读者、清空、页取消、外部占用和读者退出；释放前保护，维护收敛。 |
| EG-C1-12 | **部分，阻塞** 。b 的 C2/C3a/当前 CLI 原地换版 14 步、异根、重建物理根、坏索引；d 关源和全退出重开。缺下面列出的真实系统与完整桌面包证据。 |
| EG-C1-13 | d §3～4 本机预算组合通过，另见 b 缩额与合成边界。早期可变源百万试跑中止，正式分页组完成；真实上限体量和超长桌面会话未测。 |
| EG-C1-14 | **部分** 。d 原路径启动／转发、B3、冻结哈希、目标对照与原编辑回归；实际系统文本隔离、入口对照见 E13/E16。 |
| E01 | 通过。§2、既有枚举能力检查和菜单查询，覆盖 23 种、陈旧目标、同号 ID、空选、切项目和关源。 |
| E02 | 通过。b 历史 CLI 向量＋d 正式／试验分离、独立版本、非法计数／页／目录／重签。完整包另列 EG-C1-12。 |
| E03 | 本机通过。Marker 同刻与九个终止点、两写一读、过期清空、预算拒绝和重置；物理权限边界另列。 |
| E04 | 通过。Conductor 四类、必需起点与 End、孤立开关、压力和 Pitch Bend、跨页 opaque、取消和原重复。 |
| E05 | 通过。两／三成员包装跨宿主、部分 raw、精确替换、幸存项、重开及撤销。 |
| E06 | 通过。整 Lane、点、空与断裂、显式配对、值域拒绝、不自动猜测同名。 |
| E07 | 通过。结构闭包去重、重复粘贴独立、禁止剪切强制链、目标确认、旧 ABI／非法函数。 |
| E08 | 通过。单声部与整乐器闭包不同、无入站路由、包装、隔离、初态、模板扩长、时间读取确认和未用项。 |
| E09 | 通过。混合负轨距、最早锚、隐藏、目标不足、跨类型损失合并确认及撤销；含 SegmentConversion 相关测试。 |
| E10 | 通过。Usage／Root 子集、空壳、末成员、Fixed 非连续、颜色及全局顺序、重做与重启后不同源。 |
| E11 | 通过。C3h 时间整数对照、非整比、上限、Loop 坍缩、Pre-Roll、保 Tick 仍走合法性和损失复核；480→240／480／960。 |
| E12 | 通过。原重复和换算碰撞、跨页、同刻次序、最小 Gate、结果集与历史。 |
| E13 | **部分** 。C3g/H 原 UAT＋d 离屏快捷键、浏览器空白、菜单代、Lane、编辑锁、确认和重试；本轮不核真实系统文本。 |
| E14 | 样本通过。§3～4、b 故障与配额。进程树、磁盘、历史、取消及重开分别记账。不是 16 GiB 真传输或 GUI 时延验收。 |
| E15 | 样本通过。[新增对照](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.ResultParity.cs)＋原轨道与声部对照：相同初始目标构造手写结果；含同刻 CC、opaque、Direct、Conductor、SubVoice、Logical。核对手工语义及 SMF 字节，实际目标对比全量与会话编译的来源、事件、诊断及导出顺序，清槽、全撤全重做、存 Format 4 后重开再对照。没有把不同项目的数字 ID 强行等同。 |
| E16 前 | **差异已登记，未放行** 。原入口、隔离候选、本地路径和资源处理见下。 |
| E16 后 | **未实施／未跑** 。须切换后在同一提交两个干净副本分别复跑，并执行一次 UAT-C4-01；不是 C4d 的前置循环依赖。 |

### 入口差异与补验人

| 关注点 | 普通源码路径 | 隔离候选与剩余验证 |
|---|---|---|
| 启动 | [App.xaml.cs](../../src/midora-desktop/Midora.Desktop/App.xaml.cs) 保留单例 StartOrForwardAsync；本次只测当前构建的原行为 | 当时的 `C2Candidate`（`eed522d`） 注入 DesktopWindowLaunch.Current，独立窗口、New Window、同文件唯一写者与已有窗口定位；不需要旧单例版混跑。 |
| 音乐 | [MainWindow](../../src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs) 仍有 `_projectClipboard`／`_clipboardDocument`、文档切换清理及 PlainTextSummary 写系统剪贴板 | [候选路由](../../src/midora-desktop/Midora.Desktop/MainWindow.MusicClipboard.cs) 通过 IsMusicCandidate 使用共享槽、菜单代、清空与受保护重置。C4e 要同时接通 Edit、快捷键、局部与浮动菜单，移除旧音乐写文本／回退；保留正常文字、复制诊断、Duplicate 和拖动。 |
| 作用域 | 建共享目录不代表已经接通多实例音乐命令 | 同实际根同用户共享当前代，项目写权跨根；设置、缓存额度按根，文档历史／PCM／播放按实例。切后用同一提交各自独立根做 A/B，不使两个根互传。 |

1. **有授权环境的操作人** ：同可写安装根在另一 Windows 账户和另一登录会话测试。切换身份时检查不能读／清别人的槽；同用户同根按作用域保留；看不到已有窗口仍不能双写；不同根对照。真实拒绝读写／ACL 时不得擅自重置。再在原账户分别正常注销、重启重开，验证当前代内容、失活租约及设置。不是要求现在重启日常电脑。
2. **工程方＋可运行桌面的操作人** ：同根两份支持协调的不同版本完整桌面构建，关净所有实例再换包，核对支持／拒绝、拒绝前后内容、换回可读；不是 C2/C3a CLI 的替代描述。用独立测试文本核对候选音乐操作不动 Windows 剪贴板，不在默认回归改写系统文本。回填版本、账户关系、步骤、实际观察、失败与复测。
3. **产品方** ：前置门补齐后单独要求 C4e，按 [06h §7～9](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4e) 一次切换、复跑切后对照再验 UAT-C4-01。当前不是要求人工重做 23 类或直接宣布发布。

## 6. 可复跑入口

静默 xUnit 最终有效结果按项目合计 **1,883** ，选中集合 0 失败、0 跳过，不重复计子集。Common 81、Persistence 285、Compiler 576、Midi 54、MidiExport 88、AudioRender 37、Application 定向 578＋新增读者回归 1、Desktop 定向 165、Bass 非设备定向 18。Interactive 在发现筛选中已排除，不属于“跳过 0”覆盖范围。冻结 Schema 五种上下文各 39 项、15 个唯一原始摘要通过。协调宿主与 C2Candidate Release 构建均零错误零警告，未打开应用。以下可在同一工作区、已还原依赖后逐条执行：

```powershell
dotnet build eng/CoordinationProbe -c Release --no-restore -m:1 -nr:false -v minimal
dotnet build eng/C2Candidate -c Release --no-restore -m:1 -nr:false -v minimal
dotnet test src/midora-common/Midora.Common.Tests/Midora.Common.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive"
dotnet test src/midora-core/Midora.Persistence.Tests/Midora.Persistence.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive"
dotnet test src/midora-core/Midora.Compiler.Tests/Midora.Compiler.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive"
dotnet test src/midora-midi/Midora.Midi.Tests/Midora.Midi.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive"
dotnet test src/midora-core/Midora.MidiExport.Tests/Midora.MidiExport.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive"
dotnet test src/midora-core/Midora.AudioRender.Tests/Midora.AudioRender.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive"
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "(FullyQualifiedName~Music|FullyQualifiedName~Clipboard|FullyQualifiedName~Coordination|FullyQualifiedName~ProjectFileSession|FullyQualifiedName~SingleApplicationInstance|FullyQualifiedName~ProjectOpenCoordinatorTests|FullyQualifiedName~SharedResourceTests|FullyQualifiedName~InstrumentChangeTests|FullyQualifiedName~SegmentConversionService|FullyQualifiedName~SegmentConversionPlacementAndHistory|FullyQualifiedName~MappingFunction|FullyQualifiedName~ConductorPagedContent|FullyQualifiedName~RecentProjectsServiceTests|FullyQualifiedName~ApplicationPreferencesStoreTests|FullyQualifiedName~InstrumentCatalogStore|FullyQualifiedName~MillionLogicalNotesKeepSparseAndFarRegionSnapshotsBounded)&Category!=Interactive"
dotnet test src/midora-desktop/Midora.Desktop.Tests/Midora.Desktop.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "(FullyQualifiedName~DesktopWindowLaunchTests|FullyQualifiedName~FormatMigrationDesktopTests|FullyQualifiedName~PresetStoreTests|FullyQualifiedName~DesktopSessionControllerTests.SharedSettings|FullyQualifiedName~DesktopSessionControllerTests.AudioWorkerRebuild|FullyQualifiedName~ClipboardSelectionRoutingTests|FullyQualifiedName~ProjectFileSessionTests|FullyQualifiedName~WorkspaceNavigationRecoveryTests|FullyQualifiedName~SharedSettings|FullyQualifiedName~Startup|FullyQualifiedName~WpfInteractionRegressionTests|FullyQualifiedName~MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces|FullyQualifiedName~SegmentConversionRoutingTests|FullyQualifiedName~MusicCandidateSampleTests|FullyQualifiedName~InstrumentChangeListTests|FullyQualifiedName~InstrumentChangeSelectionState)&Category!=Interactive"
dotnet test src/midora-audio/Midora.Audio.Bass.Tests/Midora.Audio.Bass.Tests.csproj -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "(FullyQualifiedName~AudioWorkerProcessGroupTests|FullyQualifiedName~AudioUnitCacheStagingTests|FullyQualifiedName~PlaybackSpanCacheStagingTests|FullyQualifiedName~UnitPcmCacheIoBridgeTests)&Category!=Interactive"
pwsh -NoProfile -File eng/Testing/Test-FrozenJsonSchemas.ps1
```

Application 最后一条读者用例实际单独执行，以上筛选在最终源码会包含它。Desktop 的候选集成断言由 WPF 主题测试调用，不是额外 xUnit 项目。仓库另有非本次筛选、实窗和设备专项；不宣称全仓库测试全过。

协调 CLI：构建后在仓库根使用 `dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll`，每次追加以下**一个** 参数组。负载建议逐组串行，不要多开。首次部分测试使用构建选项 `-o .tmp/c4d-size` 后从该目录启动同名 DLL，和运行中的长测隔离。

| 参数 | 覆盖及结果 |
|---|---|
| 不带参数、`--project-owners`、`--resources` | 23／20／7 条 PASS；无参含当前单例自身，专项不混入过渡测例。seed=125/126 各 100 次。 |
| `--project-io` | 退出 0。百万三次读 1,228.12／1,064.27／1,121.37 ms，存 2,036.46／1,992.30／1,747.92 ms；非剪贴板计时。 |
| `--music`、`--music-baseline`、`--music-released`、`--music-faults` | 16／5／7／27 条 PASS；受控中断和自然退出分开。 |
| `--timeline`、`--transactions` | 5／44 条 PASS，含原事务和源退出。 |
| `--music-guard`、`--music-matrix`、`--music-smoke` | 预期 STOP 后 PASS；seed 12400，26 同文档＋81 循环＋并发项目发布；12401～12403 共 300 轮。最终构建复跑均通过。 |
| `--music-sizes` 后追加家族 | `load`、`marker-load`、`parameter-load`、`structure-load`、`arrangement-load`、`timing-load`、`logical-load`，七次分别 12 轮＋空档。 |
| `--music-soak` | 预热加至少 30 分钟，退出 0。长测用本轮早期构建，后续新增的并发保存、计时字段、停止退出分类和大档 Direct 专项另跑；不称为所有后续探针改动后再跑了 30 分钟。 |
| `--parameter-load` | 原规模及参与者数的独立对照，见 §3。旧提交用 `git archive` 提取 [换版脚本](../../eng/Testing/Test-MusicSlotVersions.ps1) Build-History 相同路径集，以 de22b99 为版本，锁定还原后构建；不检出到工作树、不运行旧单例窗口。 |
