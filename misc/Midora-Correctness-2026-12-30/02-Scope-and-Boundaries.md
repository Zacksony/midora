# GP2｜先确定谁参与，再决定恢复和清理

[总表](README.md#order) · [工程验证](09-Verification.md) · [人工 02](10-Acceptance.md#uat-gp-02) · [下一阶段](03-Channel-State.md)

**状态：未实施。** 可独立做。输入为工程索引、参与轨集合、消费范围和生命周期，输出为可信的可编译上下文、准确诊断、资源峰值和边界。**打开时检查关系是否可信，编译时检查选中内容是否有效，回查历史不等于参与本次发声。**

[原反例 01～04](../maintenance/srs-consistency.md#gap-srs01usage-引用与工程包读写不一致) · [空轨与范围](../maintenance/srs-consistency.md#无通道空轨与资源边界复核) · [终点 25](../maintenance/srs-consistency.md#gap-srs25同一-root-结束时的-cc120-随请求终点变化) · [§12.3～6、12.10、12.19 编译范围和诊断](../Midora-SRS-Initial-Release-v0.1/12-Compilation-and-Canonical-Compiled-Result.md) · [§23.7～8 Root 生命周期与分配](../Midora-SRS-Initial-Release-v0.1/23-Pure-MIDI-Tracks-and-SMF-Import.md) · [INV-004、051～053、062、073](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md)。

<a id="gp2a"></a>

## GP2a · GAP-SRS01｜工程包、编译、保存共用引用约束

- 按 [§7.12 Definition / Usage 损坏](../Midora-SRS-Initial-Release-v0.1/07-Event-Instrument-Library-and-Definition.md)、[§16.9.3、16.17～19 索引和占位](../Midora-SRS-Initial-Release-v0.1/16-Midora-File-Format-and-Persistence.md)复核 [project.json 索引](../../src/midora-core/Midora.Persistence/PackageStructureCodecsV1.cs)、[OpenAsync / ValidateArrangementGraph](../../src/midora-core/Midora.Persistence/MidoraProjectPackageV1.cs)、[编译校验](../../src/midora-core/Midora.Compiler/SemanticValidator.cs)。Usage 指向的目标必须存在于 Definition 索引且种类正确，不靠名称、正整数或两个错误字段互相印证。
- 沿用 [ReplaceEntryAndUpdateManifest](../../src/midora-core/Midora.Persistence.Tests/ProjectObjectProtobufV1Tests.cs) 造三个 Format 4 副本：合法、索引和对象均指向不存在项、两者均指向 Track。后两份校验和正确也必须拒绝采用；原会话、文件占用、Undo、源包不变。绕过打开直接编译非法参与轨应报结构 Error，无可消费结果；校正[旧的非阻塞断言](../../src/midora-core/Midora.Compiler.Tests/DamagedPlaceholderCompilationTests.cs)时保留其余正反例。
- 区分合法未绑定空壳、未引用定义、索引可信的局部文件损坏占位、失联参数 Lane。占位不按名称补绑，不放宽保存门。用合法包做打开、另存、再开及旧格式只读回归，不借机升级格式。

<a id="gp2b"></a>

## GP2b · GAP-SRS02｜显式选轨先于区间合并

[BuildLogicalUsageIntervals](../../src/midora-core/Midora.Compiler/MidoraCompiler.cs) 只用本次纳入的成员建立共享 Usage 的连通区间；同法检查 Root。保留预卷导致的实际提前和同一生命周期的历史。非隔离 `A=[0,40)`，B 起于 39、40、41 各长 40：只选 A 的清理都在 40；选两轨时分别连到 79、80、或分成两个区间。只选 A 请求 `[45,55)` 不因未选的 B 产生恢复或清理。改轨序、只移动 B、切换选轨集合、新增/删除连接段后增量都与全量一致。**Mute 不等同于显式排除。**

<a id="gp2c"></a>

## GP2c · GAP-SRS03｜把诊断集合与历史集合分开

检查 `CompileCore`、`IsHistoricalSharedUsageStateSource`、空声部和 Overlap。段 `[0,480)`，实例 `[0,10)`，另加 `[2,10)` 做重叠组；`[10,30)`、`[120,240)` 不因已结束实例报 MIDORA1225/2201，`[9,11)` 是阳性对照。分别验隔离开关、Reject、Warn、Warning-as-error、只预览选中声部。另造历史控制仍有效的非空声部，证明没有通过删历史、提早释放共享 Unit 消除误报。有效定义校验、越界源点和断裂 Lane 沿用 [Q-SRS03～06 对照](../maintenance/srs-consistency.md#首轮静默复核)。

<a id="gp2d"></a>

## GP2d · GAP-SRS04｜空请求不是极短片段

- 正长度交集才参与：`max(start,a) < min(end,b)`。实例内部 `[5,5)`、已结束但能查历史、`[0,0)`、Auto 成员段 `[0,100)` 的 0/22/99/100/101 各取空请求。无实例音乐、空声部/重叠、虚假活动关音或峰值；Auto 不分配，已入选 Fixed 仍预留。非空白和空白的**正长段**同判。负数或逆序范围仍非法。
- 保留定义校验、合法状态查询与 [§14.4.4 零长度 MIDI 结构](../Midora-SRS-Initial-Release-v0.1/14-MIDI-Export.md)，不强制所有返回集合为空。区分 [VI-b2](../Midora-Editing-and-Playback-2026-12-21/19-Batch-VI-Verification.md#zero-cases) 正 Tick 却不足一帧。未分配的文件表达交 GP8，不能把错误分配掩在写出层。

<a id="gp2e"></a>

## GP2e · GAP-SRS25｜只按真实 Root 硬边界清理

[AppendLifecycleRange / AppendDefaults](../../src/midora-core/Midora.Compiler/PureMidiRangeBoundaries.cs)：同一真实 `[0,10)` 区间，分别取自然终点、请求到 10、到 11；空白段、只有 Text、只有 CC11、有已结束音符、用户先写 CC120 均按 Root 规则在 10 **生成一次** CC120，再按实际闭包 Reset。区分消息角色和来源；显式用户 CC120 不折叠，不在同段的 Reset 闭包再补一条。另验只结束子段、紧接新段、消费者提前截断、End Marker、空请求、共享末尾归属、分页分片末端。不能把规则套给普通 Logical Gate。

**交付条件：** [Logical 窗口](../../src/midora-core/Midora.Compiler.Tests/LogicalRangeWindowTests.cs)、[Pure MIDI 边界](../../src/midora-core/Midora.Compiler.Tests/PureMidiBoundaryProjectionTests.cs)及 [两种布局](../../src/midora-core/Midora.Compiler.Tests/PureMidiRangeLayoutEquivalenceTests.cs) 加上述反例，同时看角色、时间、诊断、资源和实际 EOT。缺陷 01 的异常包由开发侧准备。GP3 在此基础上做状态，GP7/8 用这些结果验证文件。与 GP3 合交人工 02。
