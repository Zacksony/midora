# GP3｜中途起播与 Seek：按顺序恢复通道状态

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 02](10-Acceptance.md#uat-gp-02) · [下一阶段](04-Mapping-and-Parameters.md)

**状态：未实施。** 接 GP2。主修 [PM-01](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-01) 的参数、普通控制、模式和压力。已采用音色与待用 Bank 接到 GP5，逻辑映射本来就算错的值交 GP4。先在全开监听下核对，静音轨参与规则另见 GP6。

[§12.4.3～5 恢复、12.10.4 Reset、12.25.3 有界历史](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) · [§13.7～8 跳转与起播](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) · [§23.6～7、23.13.2 原序与模式](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [Q-SRS15～17](../maintenance/srs-consistency.md#已确认的参数与通道决策) · [Q-SRS24](../maintenance/srs-consistency.md#q-srs24) · [独立 CC 的复核](../maintenance/srs-consistency.md#pure-midi) · [INV-049～051、071、073](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。

## 先做独立参考，再接分页

**判断标准不是 Start 与 Seek 相等**：原实验两者在 11 个点逐条相同，却都可能错。为小型合成输入写独立顺序参考，不调生产恢复函数。按正式轨序、同轨显式顺序和生命周期从头应用至 `T` 前；先比这份状态，再比执行 `T` 自身原消息一次后的状态，最后追加能暴露错误的下一笔写入。另查生成消息的角色、来源、顺序、命令次数与诊断。比较控制状态和条件相同的新音，不要求重触先前的音或复刻其样本相位。

- **状态归属**：先按 GP2 定成员、有效连通区间和重用边界。Pure MIDI 按 Root 合并；逻辑按 Usage、声部与实际实例隔离关系处理，不按物理 Channel 数字或 Definition 名称合并。断开、跨工程和已释放 Unit 绝不互相继承。区间刚开始走初始化，不从未来预读状态；左裁中途不能假作新激活。
- **生产路径**：检查 [ApplyRange / SemanticTargetForMessage](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs)、[GetStateAt 及状态索引](../../src/midora-core/Midora.Compiler/PureMidiPagedCanonicalSource.cs)、[AppendRootRangeState](../../src/midora-core/Midora.Compiler/PureMidiRangeBoundaries.cs)。推荐有序合并后的稀疏检查点或能证明等价的摘要。记录选择上下文、确定和未知部分、重置分界、来源、组序与**准确续读位置**；保留 GP5 音色状态接口。不能各轨只存 CC 末值再拼接。
- **有界性**：检查点间最多 16,384 条 Channel Event。按可续读的顺序键或等效位置跨越同 Tick，不按 Tick 回扫整个相同时间戳。首建、旧索引不可用、顺序或来源改变后的失效、局部重建至收敛必须分别计量。不在每页复制全参数表，不为每次 Seek 重放完整前缀，不向工程保存运行索引。明确新旧派生索引、编译及 PCM 缓存的版本或失效依据；旧工程仍可读。
- **共享消费者**：Playback、试听适用入口、MIDI Export、Audio Render 消费相同正式结果。按 [§13.19.13](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md) 检查实际帧窗，非零位置首帧、多 Tick 同帧、查询窗尾、真正终点分开；不让 UI 指针反算替代调度下界。常驻与分页、热与冷、增量和独立全量均复核。

<a id="gp3a"></a>

## GP3a · GAP-SRS19｜区分“使用过”和“要发一个零”

Pure MIDI 和 SubVoice 各造一组：Tick 10 写 CC6=9，80 才写 101/100 或 99/98，再单测 CC38。激活、7/22 截入、重启及最终清理不因未来用过就补 6、38、98～101 各自的 0；另查 96/97、120～127 的命令例外。用户显式 0、指定的高级默认、必要的 RPN Null、CC121 重置和真实硬边界须保留。断言角色和组，不是搜索零值。回跑 GP2e。

<a id="gp3b"></a>

## GP3b · GAP-SRS11｜先选择，后写入，还要能续写

- A 在 0 给 RPN 0 写 (12,35)，2 时 RPN Null；B 在 10 给 NRPN 130 写 (5,6)，12 时也用 RPN Null。截在 1/3/11/13/22，核实每个已确定的参数和值、最后的选择上下文。再把最后一对改为 CC99/98=127/127，此时选中 NRPN 16383，不是解除。向切点两侧放 CC6、38，涵盖只给高位、后续续写、重新选择和真正解除后无效的数据。不能凭空加低位或给每个 raw CC 补 Null。
- 选择器、数据、解除分别放在不同轨或同 Tick 跨页，换轨序和重复改写。另测逻辑模板独立 CC101/100、6/38 与专用弯音范围相继生效，按真实先后取状态，不让早先默认的 2 覆盖后写的 12。不能自动把手写 CC 改为高级事件。GP4 完成后再验高级组收尾。

<a id="gp3c"></a>

## GP3c · GAP-SRS14｜区分命令、重置和未知影响

- 未知基值的三次 CC96/97：不猜增减步幅或目标，历史相对命令不补发、不压成一次；其他能确定的值照常恢复。仍影响 T 才按每个 Root 一条 Info，含首处源位置与范围；有后续完整绝对覆盖、解除后无效增减、从头播放等反例不报。严格 Warning 策略不升级 Info。显式原命令在范围内保序保次。
- 先写 PB=12288，再 CC121，未再写时对照回 8192；重置后写 CC11=58、CC1=44、CC64=127、PB=10240，不可再次复位。分别检查 CC7/10、音色、参数和模式，不把 CC121 当作全清。多次重置跨轨、已知模式延续与断开均验。过去的 CC120/123 不补发，恰在 T 的原命令执行一次，未来使用不能让 T 提前清音。

<a id="gp3d"></a>

## GP3d · GAP-SRS15｜通道压力不漏，历史逐键压力不补

1、15 写通道压力 61、71；3、24 写 Key 62 的压力 80、46。22 截入恢复 71，不恢复 80，24 的 46 照常。再改为 T 当刻有新压力，查前后值、来源、共享和独立 Root。只处理 Pure MIDI 已支持的目标，不新增逻辑压力编辑入口。

<a id="gp3e"></a>

## GP3e · PM-01｜成组复测

1. [跨检查点反例](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-01)：使用该页 16,417 条 CC1 的同 Tick 组，恢复结果对照 **(12,8192,32,41,73)**，分别对应范围、PB、调制、表情、压力。检查点落在选择/数据、重复增减或重置两边，实测解码条数和页数；跨 16,384 前后及更长同 Tick，不能重计。
2. 分别用 Fixed、Auto、独立 Root、共享 Usage 与隔离实例。把 B 的开始从 A 结束前 1 Tick、相接改为晚 1 Tick；仅前两者继承。加入内容左裁、Pre-Roll、同一地址换 owner、历史轨删改、全量/增量、Seek 往返和旧缓存对照。未改时也要有阴性样本。
3. [实曲 11 个点与 19 个读数](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#method)按当次授权选择；加各点前后 1 Tick。先在合成输入复现 eek 的 12→2、Cyber Night 的 768 正常 / 769 从 48→2，修后与连续基准相同。不能只验证 PB 字节，也不能将过往 77/141 的读数差异当全曲覆盖率。原探针不是仓库现成命令，关键因果要落入可重复静默测试。

**交付条件：** 记录逐层差异、检查点预算和[回归基线](09-Verification.md#cost)，交人工 02。若纯 MIDI 控制已修而逻辑映射、音色、预载仍未复核，明确 PM-01 为部分完成；GP5e 再合验。PM-03 的新监听模式不得在本步提前生效。
