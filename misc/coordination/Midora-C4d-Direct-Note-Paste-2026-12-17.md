# C4d 补充｜Direct MIDI 音符追加 P1＋P2

2026-12-17 · 基线 `1d67fc7` · [原始 C4d 记录](Midora-C4d-Clipboard-Verification-2026-12-17.md) · [开放条件](../Midora-Next-Development-Requirements-2026-09-11/execution/06h-Multi-Instance-Stability-and-Rollout-C4.md#c4e)

## 1. 需求与边界

本轮只优化目标为 Direct MIDI 音符的有界纯追加。依据 SRS §3.12、§16.34、§20.6、§23.6、INV-077、095～096、127。输入是已经过原命令校验、顺序分配身份并完成精确碰撞处理的追加补丁。输出仍为同一原子编辑的根、选区和精确变更范围；仅在当前修订使用序号，不写入项目、剪贴板或持久缓存。

- P1：顺序读取最终追加补丁，只发布未被丢弃的新 ID，保持候选顺序和原选区，不能将旧占位者加入选区。
- P2：原根没有被修改或删除的记录。新音符在可见序列中连续追加，起点是旧根实际音符数而非含删除标记的物理长度。按键与半开 Tick 合并一次，新范围与失效范围共用同一个只读结果。不伪造页号。
- 只有创建纯追加计划的入口可选择此路径。Split 也可能扩展物理长度，但会同时修改旧音符，必须保留通用比对。全碰撞或空结果仍检查修订，不产生历史；取消、超额、过期或违反追加前提不发布。保留既有资源预算、读者寿命、选区冻结与 Undo/Redo 身份规则。
- 不改碰撞、时间转换、索引、协议、编译、音频、文件格式、普通入口或切换条件。不覆盖历史测量，不以性能复验证明尚缺的平台门。

## 2. 实施与正确性

[追加与选区](../../src/midora-core/Midora.Application/BoundedDirectMidiNoteEdits.cs) 仍先按同一规则生成候选，精确匹配目标占位、处理候选间碰撞并产生最终补丁，再建立可查询的新根。变更在以下两处：

1. 旧选区构造每添加一条候选，都用 ID 回查新根是否可见；现在沿最终补丁有序流读取，跳过删除标记。原有 ID 空洞不被压缩；选区在补丁释放前冻结。Ctrl 拖动的原选区只用于回退，不混入结果。
2. [变更范围](../../src/midora-core/Midora.Application/ProjectTimelineOwnerChangeSetBuilder.cs) 原先分别在新、旧根定位候选并比较，再求两个方向及并集。纯追加不必反查任何候选：核对物理序号从旧根末端连续增长、无原值，存活数恰为公开计数增量；增量序号以旧可见数为起点。新音符按原规则在有界排序器合并精确范围，只生成一次。未对稀疏音符做包围框近似，也未增加随选区大小增长的常驻字典。

适用于原入口和候选音乐槽的音符粘贴到 MIDI Segment，以及走同一追加入口的创建、复制拖动和批量创建。删除（包括 Cut）、修改、Split/Join、整轨、逻辑目标和事件不切换算法。不能仅凭新根变大就当作追加。

- [10 项专测](../../src/midora-core/Midora.Application.Tests/BoundedDirectMidiAppendTests.cs)：以原通用算法为独立对照核验每个范围、序号和修订；含页边界、导入重复、旧删除标记、跨页精确冲突、全丢弃、越界复制、相邻与断开区间、极端 Tick、预算拒绝、准备取消、放弃、过期、错误补丁、Undo/Redo 和重新编辑。
- [跨 TPQN](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.Timing.cs)：960→480 的 4,098 个候选，目标已有占位，实际选中恰为新增的 2,049 个 ID，按原顺序，无旧占位。已有事件后者优先断言保留。
- [跨历史读者](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.ResultParity.cs)：密、疏各 4,097 条，在 Undo、再编辑淘汰 Redo、清槽、维护后，保留的结果读者、选区和内容范围仍可读。稀疏范围跨页。关项目后 working、resident、spill、borrowed 四项均归零。
- [规模探针](../../eng/CoordinationProbe/MusicLoadProbe.cs) 除了提交、撤销、重做计数，还在计时外逐项复核 ID、起点、长度、键号、双力度、双顺序、结果选区、新序号段及各键半开变化范围，不以数量正确代替内容正确。

## 3. 可复跑的百万独立音符对照

Windows x64、Release、固定合成 .mpk，TPQN 480、Gate 1、按 i % 128 轮换 Key；密集为每 Tick 128 键、稀疏为相邻音符间隔 4 Tick。空目标、无碰撞。两批新进程各先预热 4,097 条，然后百万先密后疏、再换进程先疏后密。计时从发起粘贴（同项目先完成复制再重置计时）到提交返回；不含源构造、复制、校验结果回读、撤销、界面、后续编译或声音。下表均为 ms，前值为专项分析保留的原算法实测，不是用优化后结果推算。各格顺序为密→疏 / 疏→密。

| 路径 | 改前 | P1＋P2 | 均值变化 |
|---|---|---|---|
| 原入口同文档 local | 16228.0、14881.2 / 16805.8、14000.4 | 8029.9、6492.6 / 7835.9、6319.3 | 15478.9 → 7169.4（−53.7%） |
| 候选同文档 same | 17016.6、14607.4 / 16521.8、13786.1 | 8281.5、6556.2 / 8180.3、6514.6 | 15483.0 → 7383.2（−52.3%） |
| 候选同进程换文档 reopen | 未测 / 17273.8、14176.1 | 7884.8、6971.4 / 7955.3、6353.8 | 同序后两笔 15725.0 → 7154.6（−54.5%） |
| 候选跨进程 cross | 17179.3、15436.8 / 17550.3、14175.3 | 8542.0、6450.1 / 8069.7、6686.1 | 16085.4 → 7437.0（−53.8%） |

reopen 在同一进程中新建另一文档会话接收，不计从磁盘打开工程；改后四笔均值 7291.3 ms。跨进程四次读完累计 449.1、330.4、440.8、319.8 ms。新进程内首个百万样本普遍较慢；不能将密疏差异、两种剪贴板的均值差直接解释为额外协议耗时。每组样本数有限，不计算尾部分位数。

## 4. C4d Direct 同口径分档

`--music-sizes load` 按 [C4d §3](Midora-C4d-Clipboard-Verification-2026-12-17.md#3-规模交错与预算) 的 0、1、4,095、4,096、4,097、40 万、百万串行运行。每轮空选拒绝，12 个非空场景，24 次常规粘贴、24 次取消及 4 次额外持代。大档有 4 个参与进程，正常 A 发 B 收，疏密互换方向；先取消再成功粘贴，区别于 §3 首次百万直接粘贴。每格依次为密集 Copy 后／Cut 后、稀疏 Copy 后／Cut 后，计时只含 Paste 到提交（ms）。另用与两轮新版相同的探针和依赖，只将 Midora.Application.dll 换为 C4d 旧版，排除新增逐条验证对口径的干扰。探针 SHA-256 前 12 位 `0852BDFA8268`，旧／新 Application 分别为 `CF2ABE2003D9`、`6A57711D4DE3`。历史数和本次对照分列。

| 目标规模 | 历史 C4d | 本次旧算法复核 | P1＋P2 第 1 轮 | P1＋P2 第 2 轮 |
|---|---|---|---|---|
| 1 | — | 30.4 / 30.1 / 33.8 / 32.1 | 31.7 / 27.5 / 32.8 / 29.3 | 40.0 / 32.7 / 40.1 / 33.2 |
| 4095 | — | 246.3 / 398.1 / 239.1 / 327.2 | 99.4 / 163.1 / 95.8 / 165.4 | 133.8 / 180.6 / 113.0 / 186.3 |
| 4096 | — | 194.7 / 309.0 / 271.6 / 301.3 | 99.8 / 155.8 / 99.9 / 151.6 | 105.8 / 170.0 / 112.2 / 164.1 |
| 4097 | — | 180.1 / 344.6 / 320.9 / 172.5 | 101.9 / 158.3 / 151.8 / 92.9 | 117.7 / 176.5 / 202.4 / 111.5 |
| 40 万 | 8538.5 / 6396.0 / 7987.0 / 6703.9 | 5930.4 / 5791.1 / 6090.8 / 5958.5 | 3238.0 / 2692.2 / 2590.7 / 2565.9 | 3275.2 / 2711.7 / 2718.5 / 2649.9 |
| 百万 | 14542.2 / 15905.2 / 16412.2 / 16011.2 | 14871.1 / 15387.3 / 15652.2 / 14539.0 | 6641.9 / 6425.2 / 6633.7 / 6968.0 | 6988.3 / 6707.9 / 6593.8 / 6572.5 |

**以同一探针复测为主：** 40 万由 5942.7 降至 2805.3 ms（−52.8%），百万由 15112.4 降至 6691.4 ms（−55.7%）。单条旧版均值 31.6 ms，新版两轮分别为 30.3 / 36.5 ms，小样本没有显示一致提速。

与历史数据比，40 万由 7406.4 降至 2805.3 ms（−62.1%），百万由 15717.7 降至 6691.4 ms（−57.4%），改前各 4 次，改后各 8 次。百万结果按两轮分别如下；至读完与准备为累计，提交、Undo+Redo 为差值，0.0 受显示精度影响：

| 百万 ms | Copy 密 / 疏 | Cut 密 / 疏 | 至读完 | 至准备 | 提交 | Undo+Redo |
|---|---|---|---|---|---|---|
| 第 1 轮 | 2525.5 / 2270.5 | 11759.9 / 10664.7 | 386.8 / 283.5 / 273.7 / 306.7 | 6637.1 / 6425.1 / 6632.8 / 6967.8 | 4.8 / 0.1 / 0.9 / 0.2 | 1.2 / 0.0 / 0.3 / 0.0 |
| 第 2 轮 | 2581.9 / 2375.6 | 11902.0 / 10507.7 | 407.4 / 287.0 / 254.0 / 292.0 | 6983.9 / 6707.8 / 6593.1 / 6572.4 | 4.4 / 0.1 / 0.7 / 0.1 | 1.6 / 0.1 / 0.2 / 0.1 |

百万读完到准备好仍约 6.14～6.66 s，包括碰撞、根与索引构建、范围合并、冻结等，未另计各子阶段。不把加速归功于传输。Cut 仍需 10.51～11.90 s，约 9.91～11.17 s 已在发布预留前消耗；其删除源内容的通用路径未改。

## 5. 资源与取消

- 每次百万常规粘贴累计托管分配由原算法复测及历史的 1,113～1,119 降至两轮均 266 MiB（约 −76%，命令开始至 Undo/Redo，按 MiB 取整），**不是进程峰值** 。编辑 working / spill 峰值约 6 / 767 MiB；整族含 Cut 是 11 / 767 MiB，未放宽预算。
- 两轮百万 Paste 分别在 Redo 后、再次 Undo 后、另一次编辑淘汰 Redo 后采样。密集保留 336,000,000 B 不变；稀疏由 384,000,000 减至 360,000,000 B。差值正好是一百万条 24 B 范围。历史淘汰不是最后读者释放；关闭文档和项目后四类计账归零，每轮全部 77 个负载命令回报时 CompilerRuns 文件字节为 0。测试用 .mpk 合计 125,609,730 B，保留到夹具结束，未把它算作遗留。
- 四进程读者固定暂停、换代及维护：百万持代时旧、新共 48,021,776 B，无准备项；旧读者复核结果、撤销和重做后剩新代 1,152 B，再用新代并清空至零。故意暂停的百万密／疏粘贴两轮为 8249.9 / 7099.6、8205.7 / 7092.1 ms，含等待 1603.7 / 573.3、1614.3 / 571.5 ms，不计入 §4。两轮全退出各留 197,840 B，独立重开可用，清理后为零。
- `--music-guard` 在测试子进程上触发预设 STOP 并通过，正常大档未触发 6 GiB、可用 <2 GiB 或持续增长停止线。峰值为整族测试树同次采样求和，可能重复计入共享页，不是单次粘贴的内存占用。

| 整族 | 工作集 / 私有 MiB | 句柄 / 线程 | 系统可用最低 GiB |
|---|---|---|---|
| 历史 C4d | 1108.8 / 953.6 | 1422 / 74 | — |
| P1＋P2 第 1 轮 | 1141.8 / 1006.1 | 1416 / 79 | 17.07 |
| P1＋P2 第 2 轮 | 1163.4 / 1021.1 | 1420 / 75 | 16.57 |
| 本次旧算法复核 | 1170.5 / 1053.1 | 1425 / 76 | 16.60 |

新版工作集、私有峰值比历史值高，但本次同探针旧算法也高于历史值。三轮均未触发保护，不能从一次旧版、两次新版的峰值宣称内存峰值显著降低或上升。无音频 Worker。

以下为**从取消信号发出至停止 / 确认回收 / 重新编辑成功** 的累计毫秒。各档检查无新增历史、未写入目标、槽未改变、四类计账归零，再正式重命名验证可编辑。

| 测点 | 40 万密集 | 40 万稀疏 | 百万密集 | 百万稀疏 |
|---|---|---|---|---|
| 本次旧算法复核 首次读页 | 7.603 / 9.399 / 22.359 | 1.818 / 2.827 / 5.341 | 7.928 / 10.271 / 26.015 | 2.043 / 3.208 / 5.812 |
| 本次旧算法复核 选区就绪 | 32.356 / 33.747 / 33.980 | 38.039 / 39.433 / 39.551 | 63.773 / 64.836 / 65.007 | 80.255 / 81.266 / 81.382 |
| P1＋P2 第 1 轮 首次读页 | 7.631 / 9.386 / 21.922 | 1.972 / 3.168 / 5.669 | 7.419 / 9.410 / 21.651 | 1.842 / 2.840 / 5.237 |
| P1＋P2 第 1 轮 选区就绪 | 31.274 / 32.338 / 32.518 | 35.909 / 37.245 / 37.401 | 68.641 / 69.703 / 69.891 | 81.419 / 82.868 / 83.025 |
| P1＋P2 第 2 轮 首次读页 | 7.552 / 9.398 / 21.775 | 2.217 / 3.314 / 5.779 | 7.444 / 9.181 / 24.457 | 2.233 / 3.288 / 5.803 |
| P1＋P2 第 2 轮 选区就绪 | 32.283 / 33.623 / 33.815 | 36.847 / 38.330 / 38.456 | 61.680 / 62.738 / 62.929 | 76.062 / 77.421 / 77.564 |

百万选区就绪才取消时，历史至再次编辑为 55.0 / 61.2 ms，本次旧版为 65.0 / 81.4 ms，新版为 62.9～69.9 / 77.6～83.0 ms。此阶段已建立新根，停止计时包含放弃准备结果、释放暂存页；未见相对同口径旧版的稳定退化。这里没有测量 UI 点击至收到取消信号的延迟。

## 6. 工程复验与范围

- Release 构建 CoordinationProbe、C2Candidate 均零警告、零错误。Application 1,612（含 §2 的 13 项，不重复累计）＋Desktop 定向 180，合计 1,792 通过，0 失败、0 跳过；排除 Interactive，未通过环境变量开启可选大型样本。Desktop 覆盖剪贴板与选区命令路由、Stage 4 变更回执、分页刷新、同帧变更合并、批量创建、Segment 转换和 WPF 静默断言。
- `--music-matrix`：23 类，26 个同文档变体、81 轮交错、保存并发换代通过。Paste 整条请求 p50 / p95 / 最大为 55.04 / 332.22 / 989.44 ms。`--music-smoke`：种子 12401～12403 各 100 轮，四进程，Paste 29.60 / 113.18 / 793.40 ms，最后维护 1.66 / 2.47 / 41.55 ms。此处含建文档、校验、历史和通信，不是 §3、§4 的命令内计时。两者全退出各留 197,840 B，重开后均可用并可清零。
- `--music`、`--timeline`、`--transactions`、`--music-baseline`、`--music-released`、`--music-faults` 分别 16、5、44、5、7、27 条通过，含源退出、读者、阶段强退、恢复、资源占用和旧代回收。
- 复测本次受影响的 Direct 规模、交错及资源项。原 30 分钟混合长测定期插入的是大逻辑共享整轨，并非 Direct 独立音符；本次复跑相同的前 300 轮及 Direct 专项，未重跑完整 30 分钟、其他六族大档、实窗、系统剪贴板、实时音频、跨账户或系统重启。不由此宣称长会话无泄漏。C4e 未切换。

### 复跑

仓库根，依赖已还原，测试自建隔离目录；[保护要求](../../eng/Testing/README.md) 与原 C4d 相同。每个参数组单独运行，不并行启动多棵负载树。

```powershell
dotnet build eng/CoordinationProbe -c Release --no-restore -m:1 -nr:false -v minimal
dotnet build eng/C2Candidate -c Release --no-restore -m:1 -nr:false -v minimal
dotnet test src/midora-core/Midora.Application.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "Category!=Interactive"
dotnet test src/midora-desktop/Midora.Desktop.Tests -c Release --no-restore -m:1 -nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "(FullyQualifiedName~ClipboardSelectionRoutingTests|FullyQualifiedName~SelectionReadOptimizationTests|FullyQualifiedName~PagedTimelineCacheOnlyTests|FullyQualifiedName~Stage4DesktopSelectionIntegrationTests|FullyQualifiedName~TimelineCommandTargetTests|FullyQualifiedName~TimelineGenerationIntegrationTests|FullyQualifiedName~TimelineObjectSelectionTests|FullyQualifiedName~TimelineTypedSelectionSourceMappingTests|FullyQualifiedName~WpfInteractionRegressionTests|FullyQualifiedName~MultipleContentChangesInOneDispatcherFrameMergeWithoutLosingAffectedWorkspaces|FullyQualifiedName~SegmentConversionRoutingTests|FullyQualifiedName~MusicCandidateSampleTests|FullyQualifiedName~InstrumentChangeListTests|FullyQualifiedName~InstrumentChangeSelectionState|FullyQualifiedName~SharedSettings)&Category!=Interactive"
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music-guard
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music-sizes load
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music-paste local
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music-paste same
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music-paste reopen
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --music-paste cross
```

其余 CLI 使用上面同一个 DLL，参数替换为本节列出的各组。
