# 语义与编译｜任务规则

[根约束](../../AGENTS.md) · [按原条号查找](../maintenance/instructions.md) · [文档导航](../README.md)

处理领域、编译、映射、轨道所有权、时间或编辑冲突时生效。先按 [SRS 22](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 回到对应正文：资源 §5，乐器与生命周期 §§7～10，Segment §11，编译 §12，Pure MIDI／层级 §§23～24。架构演进见[编译索引](../compiler/README.md)；大编辑还须核对 INV-095～100。

## 7. 已确认规则（原编号）

<a id="r7-1"></a> **§7.1 资源 Info。** `Channel Unit >= 248` 是 `Info`，不是 Warning，不受“Warning 视为 Error”策略影响。

<a id="r7-2"></a> **§7.2 分割起点。** Segment Split 必须为右侧 Segment 保留或生成分割 tick 的必要参数起点状态，使参数状态及相关曲线的听感不因分割而变化；一般 Segment 边界仍不做隐式跨 Segment 状态继承，跨分割点 Logical Note 仍按提前结束规则处理。

<a id="r7-9"></a> **§7.9 Mapping ABI。** Mapping Function 当前固定为受限表达式 ABI v3：只允许版本化白名单内的单行数值/枚举表达式，Context 依赖自动推导并在正式编译时复核；固定 8,192 scalar、512 syntax node、64 depth 上限。正式路径只建立 `System.Linq.Expressions` 委托，不 Emit 或加载 Project 源码程序集。自由 C# ABI v1/v2 属于已取代的开发期格式，只可识别并明确拒绝，绝不保留执行器；编译产物不持久化。Batch Edit 表达式不是 Project 内容，不受该 ABI 变更影响。

<a id="r7-17"></a> **§7.17 映射和释放。** Note Number/Velocity Mapping 是强制共享目标；非 Note Event Mapping 与 Logical Parameter Mapping 是可删除 owner，缺少时原始值直通且普通事件编辑不得静默重建。状态型非 Note 原始值按最近事件或 Initial State/default 持有，Envelope 从该状态连续求值。普通 Gate/Release/Tail 结束只执行精确 NoteOff，不做通用目标 Reset，也不得发送 CC120；目标闭包的 Reset Defaults 在 lane 首次启用或非重叠复用时、Initial State/用户事件/NoteOn 之前建立，共享 lane 内仍重叠的后续 Gate 不重复重置。CC120 和最终目标 Reset 只允许用于 Segment/消费者范围硬边界。发声 Segment 的 Unit lane/audio fragment 必须持续到 Segment End，使普通 NoteOff 后的 SoundFont 原生 release 进入实时、离线和缓存 PCM；不得以 instance end 停止解码作为隐式硬裁剪。

<a id="r7-19"></a> **§7.19 Root 拓扑。** Pure MIDI 正式模型固定为 `MIDI Channel Root → Pure MIDI Track → Midi Segment → Direct MIDI Note/Event`。Root 是持久 Unit 身份且结构上必须非空；子 Segment End 只关闭本 Segment Note，Root 活动连通区间结束才做 CC120/最终 Reset。分配顺序为上下文内 Fixed Roots→含参与 Segment 内容的 Auto Roots→剩余 Logical Usage groups，combined peak 不得超过 256。

<a id="r7-23"></a> **§7.23 空壳与删除。** Logical Track 可以是未绑定且无内容的空壳，也可引用独立或共享 Event Instrument Usage；Usage 引用一个 Definition。Pure MIDI Track 必须引用非空 Root，最后一条成员移走或删除时必须原子删除 Root，Undo 同时恢复。Definition 可有零个 Usage，仍被引用时禁止删除。

<a id="r7-28"></a> **§7.28 Step 点。** Logical Parameter Lane 只允许离散 Step point；不得恢复 Linear/自动曲线插值方式。Value Curve 与 Envelope 的插值语义不受此规则影响。

<a id="r7-29"></a> **§7.29 碰撞。** Direct MIDI 编辑的精确碰撞规则固定：Note 在同 start tick + key 时保留原占位者并丢弃后来编辑者；Channel Event 在同 tick + 同正式 lane target 时后来编辑者覆盖原值。导入产生的既有重复记录在未被相关编辑命中时必须保留；碰撞检查必须限定到实际编辑键，不得扫描无关的大型 MIDI Track/Segment。
