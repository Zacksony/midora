# 第 23 章 Pure MIDI Track 与 Standard MIDI File 导入

> 文档：**Midora Software Requirements Specification — Initial Release Scope**  
> 规格版本：**v0.1**  
> 适用产品范围：**Midora 初版**

本章定义 MIDI Channel Root、Pure MIDI Track、Midi Segment、直接 MIDI 事件、SMF Format 0 / 1 导入、SMF Track 结构保留、Root 级编译/音频/缓存语义，以及它们与现有 Logical Track 主线的边界。本章是 Pure MIDI 数据的专项规范；与旧章节的宽泛 Logical-only 描述冲突时，以本章及第 22 章修订后的不变量为准。

## 23.1 功能范围与主线

Midora 初版正式支持两条并列编曲主线：

```text
Logical Track
→ Logical Segment
→ Logical Note / Logical Parameter
→ Event Instrument expansion
→ canonical MIDI

Pure MIDI Track
→ Midi Segment
→ direct MIDI Note / Channel Event
→ canonical MIDI
```

两条主线必须共同遵守：

```text
Project Source Data
→ Semantic Validation
→ Compilation
→ Canonical Compiled Result
→ Playback / Preview / MIDI Export / Audio Rendering
```

Pure MIDI Track 不绕过 semantic validation 或 canonical；消费者不得直接读取 Midi Segment 重新解释事件、路由、Reset、顺序或 Track 拓扑。

## 23.2 Project 对象关系

Project 的 Pure MIDI Track 位于第 24 章 global mixed Arrangement track list 中：

```text
Project
├─ MIDI Channel Roots (internal, non-empty shared execution identities)
└─ Arrangement Tracks (mixed Logical / Pure MIDI order)
   └─ Pure MIDI Track → Root ID
      └─ Midi Segments
         ├─ Direct MIDI Notes
         ├─ Direct MIDI Channel Events
         └─ Opaque Imported Events
```

`MIDI Channel Root`、`Pure MIDI Track` 和 `Midi Segment` 都必须拥有 Project 内全局唯一的稳定 ID。名称、显示顺序、Port、Channel、tick 和源 MTrk index 都不得替代身份。

## 23.3 MIDI Channel Root

### 23.3.1 定义

MIDI Channel Root 是一组 Pure MIDI Track 的必选内部共享执行身份。它不占 Arrangement 行，也不保存 Note、普通 Channel Event 或 Segment；它定义这些成员 Track 共享的：

```text
Channel Unit identity
Channel-wide state
Root lifecycle
routing policy
Melodic / Percussion mode
audio synthesis stream
Root-level cache and reset boundary
```

一个 Root 在一次 CompileContext 中最多对应一个 Channel Unit；一个 Channel Unit 也不得同时属于两个 Root。

### 23.3.2 Root 字段

Root 至少保存：

```text
Stable ID
Display Name
Routing Mode: Auto | Fixed
Fixed Port / Channel when Routing Mode = Fixed
Channel Mode: Melodic | Percussion
不保存 child order；成员由 Track 的 Root ID 反向索引
```

Root 名称允许重复，不参与路由或身份判断。Root 必须至少有一个成员 Track；最后一个成员移出或删除时必须与 Root 原子删除。Root 的确定顺序取其成员在 global Arrangement order 中的最早位置，再以 stable ID 作最终兜底；不得保存第二套 child/global order。

### 23.3.3 路由模式

`Fixed` Root 必须保存合法的一基用户 Port `1..16` 与 Channel `1..16`；内部 wire 编码仍为 0-based。两个 Fixed Root 指向同一 Port.Channel 时 semantic validation 失败。

`Auto` Root 不保存历史分配结果。编译器根据当前 Project、CompileContext、Root 顺序和低号优先规则确定 Unit；重新打开、Full Compile 与等价 Incremental Compile 必须得到相同结果。

### 23.3.4 Channel Mode

`Melodic` 与 `Percussion` 是 Root 的正式源语义：

```text
Melodic   -> audio stream 显式关闭默认 drum part；导出到 Channel 10 时写规定的 Normal Part 初始化
Percussion -> audio stream 建立 percussion/drum part；导出到 Channel 10 时不得写 Normal Part 初始化
```

Logical/Event Instrument 分配路径继续把所有获配 Channel 10 Unit 显式初始化为 melodic。只有 Pure MIDI Root 可以选择 Percussion；从 SMF 导入的 Channel 10 Root 默认是 Percussion，其他 Channel 默认是 Melodic。

## 23.4 Pure MIDI Track

### 23.4.1 定义与内容

Pure MIDI Track 是用户可见、可命名、可排序并可独立导出为 SMF MTrk 的直接 MIDI 编曲轨道。它必须属于一个 Root，并保存：

```text
Stable ID
Display Name
Track color (see §23.20 for assignment and legacy fallback)
Parent MIDI Channel Root ID
Midi Segment collection
```

Pure MIDI Track 不绑定 Event Instrument，不保存 Logical Parameter Lane，且不生成 Event Instrument Instance。

### 23.4.2 顺序语义

Root 内顺序由全局 Arrangement Track Order 筛选得到，不是第二份子轨道顺序。该顺序是正式音乐语义的一部分。同一 Root 的事件合并顺序固定为：

```text
absolute tick
→ global Arrangement Track Order filtered to this Root
→ event explicit order within that Track
```

因此重排 Pure MIDI Track 必须标记 Project Modified、进入 Undo/Redo、使相关 canonical/cache 失效，并可能改变同 tick 冲突的可听结果。稳定 ID 只能作完全不可区分输入的确定性兜底，不能替代显式顺序。

### 23.4.3 Mute / Solo

Pure MIDI Track 的 Mute / Solo 与 Logical Track 相同，属于运行期监听状态：

```text
not in music source; only in presentation.monitoring on explicit save (§16.7.5)
not undoable
does not mark Modified
does not change canonical source semantics
does not affect MIDI Export or Audio Render
```

Root 源数据不保存 Mute/Solo。Arrangement 中可见的 shared Root block 可按第 24.9 节拥有独立 group Mute/Solo 运行时状态，且不得改写成员 Track 开关。Root 级 Channel 状态仍由全部正式成员共同决定，静音或 Solo 过滤不排除控制来源（§13.10.4）；播放层必须按 canonical 来源追踪执行受控过滤和恢复，不得修改 Project 或重新分配 Root Unit。多成员 Fixed 即使分散也按同一组计。

## 23.5 Midi Segment

### 23.5.1 与 Logical Segment 共用的容器规则

Midi Segment 与 Logical Segment 共用以下正式语义：

```text
stable identity
[startTick, endTick) range
local tick coordinate
active crop/content window
hidden content retention
move / copy / resize / split / join / delete
same-Track non-overlap
Project End / consumer range clipping
single Project Undo per atomic gesture
```

同一 Pure MIDI Track 内的 Midi Segment 不得重叠；不同 Pure MIDI Track 的 Segment 可以重叠，包括同一 Root 内的 Track。相邻 Segment 合法，不自动连接。

Midi Segment 可在 Pure MIDI Track 之间移动或复制；目标 Track 不得产生 Segment 重叠。同类型跨 Root 移动保留全部直接 MIDI 内容。Logical Segment 与 Midi Segment 之间的移动、复制和粘贴只通过第 20.6.14 节的正式转换与损失确认，不允许隐式丢弃数据或把转换当作编译展开。

### 23.5.2 Segment 内容

Midi Segment 保存：

```text
Direct MIDI Notes
Direct MIDI Channel Events
Opaque imported SysEx / Meta events that belong to this source Track
hidden content outside the active crop window
explicit same-tick order
```

Velocity Lane 直接编辑 NoteOn velocity。底部 Event Lane 直接编辑 MIDI Channel Event，而不是 Logical Parameter。Piano Roll Note 与正式 NoteOn/NoteOff 对一对应，不触发 Event Instrument Mapping。

### 23.5.3 创建与 Track End

用户创建 Midi Segment 时使用 Arrangement 的共享 Segment 创建规则。以下只适用于 **SMF 导入新工程**。令 `E` 为源 MTrk 的 End Of Track（EOT）Tick。根据 §23.11.3 的拆分和单一归属、§23.12.8 的消息识别及 §23.6 的 Note 配对结果，**逐条派生 Track** 确定初始 Segment：

| 该派生 Track 的内容 | 导入结果 |
|---|---|
| 在 `E` 有至少一条须保留的普通点事件 | 用受检加法计算 `E + 1`，建立 `[0, E + 1)`，即使 `E = 0` 也建长 1 Tick 的段。所有点仍在原 Tick，保留原顺序，只延长一次。 |
| 有内容，但没有上述轨尾点 | 建立 `[0, E)`，保留尾部空白。正长度 Note 恰在 `E` 结束不触发延长，关音按 §23.6.1 处理。 |
| 无可归属内容 | 按 §23.11.3 保留应有的轨；普通空轨保留源轨尾部空白，不为结构消息延长，`E = 0` 不创建零长度段。§23.12.3 已确认未分配的 Auto 成员只建轨，不从标记或别轨长度推算段长。 |

这里的轨尾点指需要在段中容纳的独立事件，包括普通通道事件、未配对的 raw Note 消息、应保留的 SysEx / opaque Meta，以及无法判定是否为自动消息而须保留的记录。结构事件、已提取的 Conductor 内容、按 §23.12.8 确认并消费的固定初始化不计。若既有关音端点又有轨尾点，照常保留关音一次，不增加 Gate。

例如同一源 MTrk 的 Channel 1 在 Tick 10 写两条 CC11，Channel 2 的唯一 Note 在 10 关音，随后 EOT 10。前者段长 11，后者仍为 10。其他派生轨及同 Root 的其他段均不跟随延长。新段参与正常的 Root 生命周期与自然结束计算，最终清理或全曲终点因此可能推后；不挪动已有结束标记，不放宽显式播放、导出或渲染范围的右界，也不重算既有 `.midora` 的段长。

## 23.6 Direct MIDI Note 与事件

### 23.6.1 Direct MIDI Note

Direct MIDI Note 至少保存：

```text
Stable ID
local start tick
positive gate length
key 0..127
NoteOn velocity 1..127
NoteOff velocity 0..127
explicit ordering identity for both endpoints
```

同 Root、同 Track 或跨 Track 的同 key Note 重叠均允许。Canonical 和音频后端继续按同 Port.Channel.key 的 FIFO 规则逐个配对 NoteOff。单条 raw 关音消息的源段裁剪、最终消费终点与 FIFO 处理见 §12.4.4。

导入时 `Note On velocity = 0` 按 MIDI 1.0 语义规范化为 NoteOff velocity 0；Midora 不承诺保留其原始 wire 表达。

Direct MIDI Note 在 Pure MIDI 数据链的移动、Resize、复制、canonical SMF projection 和导出中必须保留 NoteOff velocity，即使当前 BASS 后端不使用它。与 Logical Note 跨类型剪贴板时只转换 relative tick、gate、key 与 NoteOn/instance velocity：Logical→Direct 将 NoteOff velocity 设为 0；Direct→Logical 丢弃 NoteOff velocity。单独音符见 §20.6.5、§24.10，整段转换另见 §20.6.14。

Direct Note 的关音端点若因所属 Segment 右界而前移，仍携带原 NoteOff velocity。若该端点位于本次非空消费范围内或恰在其终点，按正式顺序只输出一次。若消费范围更早截止，原端点未到，按 §12.4.4、§14.12.1 对尚需关闭的音符生成必要清理；这不是改写源 NoteOff velocity。

### 23.6.2 Channel Voice Event 范围

Pure MIDI Track Event Lane 与编译器必须支持完整 MIDI 1.0 Channel Voice 面：

```text
Note Off / Note On
Polyphonic Key Pressure
Control Change 0..127, including Channel Mode
Program Change
Channel Pressure
Pitch Bend
```

Note 编辑优先使用 Direct MIDI Note 对象；无法成对表达的原始 Note message 以 raw direct event 保留。

CC91 / CC93、CC120..127、Polyphonic Key Pressure 与 Channel Pressure 在 Pure MIDI Track 中均可创建、编辑、编译和导出，不产生“不受支持”诊断。Event Instrument SubVoice 的创建、Mapping、Initial/Reset target 面仍按第 8～10 章的受限集合执行，不因 Pure MIDI 支持而自动扩大。

### 23.6.3 原始顺序与重复事件

Pure MIDI 数据不得采用 Logical/Event Instrument 的同目标最终值折叠。以下内容均允许并必须保留：

```text
same tick + same kind duplicates
same tick + same controller duplicates
same key overlapping Notes
cross-Track conflicting state writes
raw RPN / NRPN CC sequences
Channel Mode commands
```

同一 Track 内按显式事件顺序输出；跨 Track 按 23.4.2 合并。后写入事件的运行结果由 MIDI Channel 状态自然决定，编译器不得静默删除、覆盖或重新排序。
不因 §8.56～57 的高级目标限制而拒绝、改写、补齐或自动解除原始选择；原始 CC6/38 也不套用高级 RPN 0 的音分范围。中途恢复属于派生消息，按 §12.4.3 单独处理。

### 23.6.4 未配对 Note message

SMF 导入按源 MTrk、effective Port、Channel、key 使用 FIFO 尝试配对 NoteOn/NoteOff。只能配成正长度 Note。同 Tick 的一对若不能形成正 Gate，则两条都按原顺序保留为 raw 消息。它们与无法配对的 NoteOff、到 EOT 仍未关闭的 NoteOn 一并按以下规则处理：

```text
must be preserved as raw direct Note message
must not be dropped
must not receive an invented gate
must produce one aggregated import Warning per affected source Track
```

同一源 MTrk 即使拆成多轨也只汇总一条未配对 Warning。消息恰在 EOT 时另按 §23.5.3 确定各自的段长；延长段不等于补写音符关音。

Piano Roll 只把成功配对的 Note 显示为长度矩形；raw Note message 在 Event List 中显示并可删除或移动，精确只读信息通过固定 `Properties...` 对话框查看。该只读包装不显示内部稳定 ID，也不提供无约束 wire payload 编辑。

### 23.6.5 Opaque imported events

以下内容允许从 SMF 导入并按原始 payload 与 Track/tick/order 保存：

```text
F0 / F7 SysEx events
unmapped text/meta events
lyrics / cue / device / program name metadata
sequencer-specific metadata（不含 §23.12.3 已识别并采纳的 Midora 结构信息）
unknown but structurally valid SMF meta event types
```

初版不提供自由 SysEx 或任意 Meta payload 创建/字节编辑。Opaque event 可以查看、选择、移动、删除、随 Segment 操作和重新导出；除第 23.13.2 节明确列出的 GS/XG Part Mode target Channel 归属与音频特权外，其 payload 不得被解释成 Event Instrument、Mapping 或 Channel 分配指令。

Tempo、Time Signature、Key Signature、Marker 等已由 Midora 正式建模的全局 Meta 必须导入 Conductor Track，不作为 opaque Track event 重复保存。Track Name、MIDI Port 与 End Of Track 是结构信息，分别进入 Track/Root/Segment 结构。识别 Midora 结构标记的条件与回退见 §23.11.3、§23.12.3，不能把任意 Sequencer-Specific Meta 当作路由指令。文件开头仅按 §23.12.8 识别可核实的固定初始化；其余 SysEx 仍须保留。识别出模式切换的目标通道不等于识别出消息来源。

### 23.6.6 编辑时的同刻安放

此规则由[ORD 01～17](../Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#start)确定。它只在编辑事务内生成源顺序，不是编译、导出、显示或加载时的重排规则。§23.4.2 的跨轨优先级、§23.7 生命周期及 §12.4.3 恢复不变。旧消息之间的实际先后保留；已有显式序号并列时按原执行比较（通道内关音含零速 NoteOn 优先，再依原身份；同号 Opaque 后于通道消息，按原身份）。不能依赖新 ID、容器或分页次序制造新平局。

1. 以单一 Midi Segment 的内容 Tick 为单位，先按本笔命令开始时冻结的输入完成换算、碰撞及关联判定，仅给幸存的新落点安排顺序。起音、关音分别判断：只改力度、Key、原位的值或仅改变另一端，不挪动本端；量化/吸附后实际未动也不挪。仅删除不整理旧位置。独立新建、拖入、复制、粘贴、实际换 Tick、同 Tick 换事件目标均视为新落点，不因内部复用旧 ID 或值相同改变判断。整段、整轨另按下文处理。
2. 普通新消息依次为：普通关音 → CC0 → CC32 → Program Change → 普通 CC（含踏板）/ Pitch Bend / Channel Pressure → 普通起音。同类先原有再新增，不按编号、音高重排。新控制服务第一颗普通起音；新 Bank 在第一处相关 PC 和普通起音之前。新 PC 采用其前实际可用的 Bank，不借用第一颗音之后的 Bank，不自动补消息。若既有普通控制交错，允许放宽与它们的相对位置，例如 Mod → CC0 → 音 加 PC 得 Mod → CC0 → PC → 音，不因此报告降级。
3. 同一原 Tick 一起搬来的消息保留其内部原序；不同原 Tick 的独立普通消息汇合按上述类别安放，同类按原时间及原序。若两种先后要求成环，仅相互依赖的冲突部分按原时间及原序整体放置，不把无关消息一并退回时间排序。不得拆开受保护序列。新建、复制及整体换 Tick 的完整 MIDI Instrument Change 按 §8.55.4 连续安放 CC0 → CC32 → PC，必须在本轨普通起音前，移动保留已有身份。
4. 原始未配对开关音、CC6/38、96～101、120～127、逐键压力、模式和 Opaque 等特殊消息不当作普通控制。新到按来源先后追加，原位改值不搬；不拆开已有原始命令序列，不跨 Tick 补写或推断高级目标。确无安全空隙时，普通新组整体追加，集中提示受影响的位置、总量及可能赶不上本次起音。普通关音不能安全排在应接续的同键起音前，或完整包装不能安全成组排在普通起音前，必须明确拒绝整笔。仅无空号不属于无安全空隙。
5. 优先用现有空号。必要时只在受影响 Tick 保序腾位，包括未选择的端点或消息；不需要打散的旧并列保持原比较结果。腾位及其失效范围、选择、显式关联、Undo/Redo 与原命令同一事务；未选择对象不会因腾位变成结果选择。不能改变本笔赢家、随机输入或表达式遍历。下一笔以已提交的正式序号为准（§20.4.14、17～18）。不得引入另一个持久排名或改变 Tick 来表达先后。
6. 完整结构保留表演。整段、整轨等跨精度换算后同刻的幸存端点、通道和 Opaque 按换算前时间、原执行序合并，不能用散点规则。重分身份时也须保序。快照能恢复先后则不得仅因同号拒绝；已知旧快照确实无法恢复先后时，原子拒绝并提示重新复制，不清槽（§20.6）。沿用既有工程和剪贴板格式。

## 23.7 Root 活动连通区间与 Reset

### 23.7.1 活动连通区间

对一个 Root，把所有子 Track 当前参与编译的 Segment `[startTick, endTick)` 求并集。没有正 tick 间隙的连续并集区间称为 Root 活动连通区间；一个 Segment 在 tick `T` 结束而另一个在同一 tick `T` 开始时，Root 不经过空闲状态，二者属于同一连通区间。

Root 活动连通区间是一个真正的 MIDI Channel 生命周期。

### 23.7.2 区间开始

Root 从空闲进入活动时，编译器必须在任何用户 Direct Event/NoteOn 之前建立该 Root 的确定初始状态。初始化来源包括 Project Reset Defaults 和 Root Channel Mode；不得在 Root 已活动时因另一个子 Segment 开始而重复执行 Channel-wide 初始化。若从已经活动的连通区间中途截入，应恢复此前的有效状态（§12.4.3），不是再从初始状态开始。
必要初始化和安全清理与“把已用过的编号逐个补零”不同。不得仅因使用独立 CC6、38、98～101 就补选参数或补写数据，也不得从未来的 CC96/97、CC120～127 推导起点默认命令。用户明写的字节、已知目标的默认值、选择上下文与必要解除分别按 §12.4.3、§12.10.4 处理。

例如两轨同属一个 Root，均从 Tick 0 开始，只有第一轨在 0 写 CC7=120。需要建立音量基线时，按本 Root 的 Reset 默认值（未改时为 100）建立一次，再执行 120；第二轨不会因为也有 Segment 而再补 100。这与导出器给每条单 Channel 事件 MTrk 写 CC91/93=0 是两件事。

Root Channel Mode 指初始模式，不冻结整个区间的模式。之后的有效切换及范围起点恢复见 §23.13.2。

### 23.7.3 子 Segment 结束

子 Segment 到达 End 时：

```text
close every still-active Note owned by that Segment exactly
do not send CC120 solely because this child Segment ended
do not reset shared CC/Bank/Program/Pitch/RPN/NRPN state
do not kill Notes owned by sibling Tracks
```

该 Segment 内已经发生的 Channel 状态继续作为 Root 共享状态，直到后续事件覆盖或 Root 生命周期结束。

### 23.7.4 Root 区间结束

当同一 tick 聚合全部 Segment End/Start 后确认 Root 不再有活动 Segment 时，执行：

```text
precise NoteOff for every remaining active Root Note
CC120 All Sound Off at the hard boundary
final Reset for state targets used/polluted by this Root interval
release the audio/cache lifecycle for that interval
```

Project End Marker、显式消费者 range end 和 Stop/Reset Playback Engine 仍是更高层硬边界。区间结束时释放该区间的音频与缓存生命周期，不把 §23.8 预留的 Root Unit 借给本次编译中的 Logical 实例。

### 23.7.5 SMF 生命周期事件归属

Root 级生成事件必须具有确定的 SMF 输出 Track 归属，不得额外创建用户未请求的 Root Control MTrk：

```text
interval-start generated events
→ lowest-order child Track whose Segment starts the interval

interval-end generated events
→ lowest-order child Track whose Segment ends the interval

project/range final Root cleanup
→ lowest-order participating child Track at that boundary
```

**从连通区间中途开始的通道恢复。** 对同一 Root 在范围起点 `T` 新生成并需写入 SMF 的**全部通道恢复消息**，按 §12.4.3 冻结的顺序集中放入按全局 Arrangement 顺序最靠前、在本次选择内且有活动 Segment（`start ≤ T < end`）的子轨。先筛选再取首条，不按消息来源、Track ID 或首次写入时间选择。正好从 `T` 开始的段可参与，在 `T` 结束的段不参与。Root 恰在 `T` 从空闲开始时仍用区间开始规则。

即使来源轨在 `T` 已无活动段，只要状态仍在该 Root 的同一连通区间有效，也要逐条保留其真实来源；新生成消息按上述规则指定 `ExportTrackId`。例如第 2 轨写 Bank、第 1 轨写 PC，截入时两轨均活动且第 1 轨在前，恢复组写入第 1 轨；不能把原来的 Bank 事件搬轨。

这一组包括已采用音色、待用 Bank、普通 CC、弯音、参数事务及选择上下文、必要的重置和模式恢复、通道压力等。例如第 1 轨曾选择参数，第 2 轨写入数据和 CC11；若两轨在起点均参与且活动，生成的参数恢复和 CC11 都写到第 1 轨。各消息仍可追溯到实际参与的来源。

只改变这些派生消息的 SMF 归属。原始事件（含起点事件）、区间初始化、起止清理、EOT 仍按各自规则；不合并 MTrk、不新增控制轨，不纳入仅供音频的特权消息。执行投影仍按 Root 的正式顺序及真实来源消费，监听不按承载轨过滤。

## 23.8 Channel Unit 分配

### 23.8.1 分配顺序

每次编译必须按以下固定阶段分配：

```text
1. validate all Fixed Roots and reserve their exact Units
2. allocate every Auto Root with participating Segment content in earliest-member global Track order to the lowest unreserved Unit
3. allocate Logical/Event Instrument Channel Groups from the remaining Units
4. fail atomically if any Root or Logical allocation cannot be satisfied
```

结构上不允许空 Root。纳入本次 CompileContext 的 Fixed Root 即使成员 Track 没有可编译内容也保留其精确 Unit，因为固定路由表达明确占用意图；没有任何参与 Segment 内容的 Auto Root 不分配 Unit。Auto Root 一旦分配，在本次 CompileContext 的整个范围内保持同一 Unit；不得与 Logical instance 做时间复用。判定以本次参与的 Segment 为准，不以某一条子轨有没有音符为准；未获配的 Auto Root 不得借用 Fixed 字段充当分配结果。

先按请求选轨。判断 Auto 组是否需要分配时，请求范围 `[a,b)` 与入选成员的合法段 `[s,e)` 必须有正长度交集，即 `max(a,s) < min(b,e)`。仅端点相接、零长度请求和未选成员的段不算；符合该条件的空白段也算。组内任一入选成员有这样的段，全组入选成员共用分配；没有入选成员则不输出该组。需要 Unit 却无法分配属于失败，不能降级为无通道结构轨。

例：A、B 共享 Auto。A 的段为 `[0,10)`，在 9 写 CC11=73；B 的段为 `[10,100)`。从 22 导出至 96，两轨都选时，B 使该组获得 Unit。A 的段虽已结束，仍因同一连通区间向 B 提供 73 的恢复依据，恢复消息写到 B（§23.7.5），不把 A 的原事件移入范围。只选 A 时该组未分配；只选 B，或两段中间留有空隙时，不从 A 恢复 73。

### 23.8.2 容量与统计

资源硬上限仍为 256 Units。有效需求是：

```text
globally reserved/allocated Root Units
+ peak simultaneously occupied Logical/Event Instrument Units
```

超过 256、Fixed 冲突或 Auto 分配失败均为 Error。资源统计必须分别报告 Root reserved/allocated count、Logical peak 和 combined peak；combined peak `>= 248` 仍只产生既有 Info。没有分配 Unit 的 Auto Root 不计入该上限。工程 Root 数、实际 Unit 占用和每个文件的 MTrk 数是三个不同的量。

### 23.8.3 Compact / Preserve Routing

Fixed Root 在任何导出 Routing 模式下都不得改址。Auto Root 与 Logical allocation 可以按 CompileContext 重新确定性紧凑分配，但必须绕开 Fixed Root，并保持同一已分配 Root 只对应一个 Unit，不给未分配组补地址。`Preserve Routing` 保持本次正式编译的结果；任何无法保持语义等价的 Compact 请求整体失败。

## 23.9 编译与 Canonical Compiled Result

### 23.9.1 Pure MIDI 编译

Pure MIDI Track 编译不执行：

```text
Event Instrument expansion
Logical Parameter Mapping
Mapping Function
Template lifecycle
Per-Note Instance Isolation
SubVoice allocation
```

它只执行 Segment crop/边界、Direct Note materialization、raw event validation、Root merge、范围状态恢复、Root lifecycle、Unit allocation、source tracing 和 canonical freeze。

### 23.9.2 两个正式投影

Canonical Compiled Result 必须从同一事件集提供两个一致的正式投影：

```text
Execution Projection
  group by Channel Unit / Root
  total order by tick and canonical order
  consumed by playback and audio render

SMF Track Projection
  group by ExportTrackId
  preserve Pure MIDI Track topology
  consumed by MIDI Export
```

每个 canonical event 至少能追踪：

```text
Port / Channel Unit
absolute tick
execution order
ExportTrackId
source Root / MidiTrack / MidiSegment / direct object
compiler-generated reason when applicable
```

导出器不得读取 Project 重新推断 Track Name、Root membership、EOT 或事件归属；这些必须由 canonical 的冻结 SMF Track descriptor 提供。`ExportTrackId` 表示输出承载轨；范围恢复仍须保留各分量的来源及生成原因（§23.7.5）。

每个入选 Pure MIDI Track 都有独立 descriptor，即使没有任何事件。按本次请求冻结 Root 身份、名称、路由方式、Channel Mode、成员身份、全局顺序，以及“有 Unit（含实际 Port.Channel）”或“Auto 未分配”两种互斥状态。后者没有物理地址，不生成执行事件、生命周期或音频资源。不得用默认地址、停用字段、上次分配或某个文件的归档位置代替。

### 23.9.3 排序边界

Logical/Event Instrument 事件继续遵守第 8、11、12 章的状态准备和生命周期排序。Pure MIDI 原始事件保留 23.4.2、23.6.3 的显式顺序；不得用 Logical 状态优先级重排它们。

编译器生成的范围恢复、Root 初始化和硬边界清理事件按明确 canonical role 插入，并不得改变同 Track 其余原始事件的相对顺序。通道恢复组内及组间按 §12.4.3 保持顺序，不能把不同子轨的 Bank 与 PC 末值直接组合，也不能对各个 CC 独立取末值来还原参数、命令与模式。

### 23.9.4 Full / Incremental 等价

Pure MIDI Track 顺序、Root 路由/模式、Segment 内容和 opaque payload 都必须进入 canonical fingerprint。Full 与 Incremental 对同一输入必须生成相同：

```text
Unit assignment
Root lifecycle intervals
event bytes and order
ExportTrack descriptors, including selected members with no assigned Unit
diagnostics
resource statistics
```

## 23.10 编译与音频缓存

### 23.10.1 不允许按子 Track 独立合成

同 Root 子 Track 共享一个 MIDI Channel 的 Program/CC/Pitch/voice 状态。不得把各子 Track 分别送入独立 synth stream 后混音；该做法会改变共享 Channel 语义。

### 23.10.2 缓存层次

Pure MIDI 路径使用：

```text
MidiSegment normalized event fragment cache
Root merged event/checkpoint cache
pre-Master/pre-Limiter Root raw PCM tile/cache pack
post-sum playback span cache
Render-Ahead ring
```

Root PCM key 至少包括 Root composite fingerprint、start-state fingerprint、Channel Mode、程序级 Enabled SF2/SFZ 有序配置（含 target）及主文件元数据缓存身份、Tempo projection、sample rate/format、native baseline、voice policy 和 renderer version。Root composite fingerprint 对可听内容的投影必须覆盖实际 Direct Note / Channel Event 字段、分页 source opaque 内容 fingerprint 与 copy-on-write delta；renderer 新增或改变 privileged SysEx 等可听解释时必须提升 renderer cache generation，不能假设未改变的 source fingerprint 会自然淘汰旧 PCM。集合 `Generation`、编辑次数或仅 stable ID 不构成内容 identity。

### 23.10.3 失效与收敛

编辑 MidiSegment 只使其 normalized fragment 和对应 Root 从最早受影响 tick 起 dirty。Root merge、canonical、PCM 与 playback span 向后重新计算；当新旧 Root checkpoint 的完整 Channel state、active Note multiset、event suffix dependency 和 allocation state hash 相等且后续 source 未变时，可以复用旧后缀。完整状态包括已采用音色及待用 Bank；两份缓存的 PC 与当前 Bank 字段相同，不能证明上次 PC 采用的 Bank 也相同。
§12.4.3 要求的参数值、选择上下文、未定影响及定位、重置依赖、模式和通道压力也参与等价判断。不复用缺少所需语义的旧检查点，不得逐次回扫全部历史（§12.25.3）。

其他 Root 和未受影响 Logical Unit 的完整缓存不得仅因一个 MidiSegment 编辑而失效。最坏情况下允许重算该 Root 到 CompileContext 结束，但不得通过保留历史错误状态换取命中。

## 23.11 SMF 导入

### 23.11.1 支持范围

初版只接受：

```text
Standard MIDI File Format 0 or Format 1
MIDI 1.0 events
positive TPQN division 1..32767
```

明确拒绝：

```text
Format 2
SMPTE division
MIDI 2.0 UMP / MIDI Clip
malformed or truncated chunks/events
unsafe sizes or counts beyond implementation's documented bounded admission limits
```

### 23.11.2 Running Status

读取器必须支持合法 Running Status。状态只在当前 MTrk 内有效；首个依赖 status 的 data byte、错误 data-byte 数量、非法 status 延续或跨 MTrk 继承均导致导入失败。Meta/SysEx 对 Running Status 的清除行为必须符合 SMF 1.0 解析规则。

导入后不保存“本事件原来是否省略 status”这一 wire 表达；Project 保存的是语义事件。Midora 的 SMF 导出继续为每个 Channel Event 显式写 status byte。

### 23.11.3 多 Channel MTrk 拆分

导入器不得因一个源 MTrk 含多个 Channel 而拒绝文件。它必须维护每个源 MTrk 的当前有效 MIDI Port，并按：

```text
(effective Port, Channel)
```

把 Channel Event 拆到对应 Root / Pure MIDI Track。源 Track 内 Port 变化后的事件使用变化后的 effective Port。缺少 Port Meta 时使用内部 Port 0（UI Port 1）。

Format 0 的单 MTrk 可由此产生多个 Pure MIDI Track；Format 1 的多 Channel MTrk 同样拆分。拆分后的 Track 顺序按源 MTrk 顺序，再按该 MTrk 中 `(Port, Channel)` 首次出现顺序；名称使用源 Track Name，并追加确定的 Port/Channel 区分后缀。

无 Channel 的 opaque SysEx/Meta 不得因拆分而复制。先确定该源 MTrk 在各有效 Port 上全部可识别的目标及其首次出现顺序，再分配非定向内容；不能只看读到该内容之前已经出现的通道。除 §23.12.8 已确认的固定初始化外，第 23.13.2 节可识别的 GS/XG Part Mode SysEx 由 payload target Channel 建立或选择对应 bucket；其他 opaque event 对每个 `(source MTrk, effective Port)` 按原顺序归属到该源 MTrk 在同 Port 首次出现的派生 Pure MIDI Track。若该源 MTrk 在该 Port 没有 Channel bucket，但仍有必须保留的普通 opaque 内容，则创建一个 structure-only Pure MIDI Track。Structure-only Track 挂到该 Port 已存在的最低 Channel Root；若该 Port 尚无 Root，则建立 `Fixed(Port, Channel 1) / Melodic` Root。它自身不产生 Channel Event，但仍服从 Fixed Root 预留规则。

例如同一 MTrk、同 Port 依次为普通 Text、指向 Channel 10 的 XG 模式消息、Channel 9 的 CC7。首个地址是 Channel 10，Text 也归该轨。不额外建 Channel 1，不因先收集 Channel Voice 而把 Text 放入 Channel 9。

Format 1 的 MTrk 0 若在提取 Conductor 与结构 Meta 后没有剩余 Channel/opaque 内容，只由 Conductor Track 表达，不额外创建空 Pure MIDI Track。对其他需保留的空 MTrk，先核对 §23.12.3 的结构标记：

- **显式未分配。** 与 §23.12.3 合法标记一致的结构轨，按该标记恢复 Auto 分组，不进入默认 Port 或 Channel bucket，不与其他组按“无地址”合并。
- **已有路由。** 可核实的有路由标记按其实际路由恢复，即使该成员自身没有音符。不能把旧版本缺少某字段当作未分配的声明。
- **普通空轨。** 没有可采信的恢复信息时，按前述 structure-only 规则使用有效 Port（没有 Port Meta 则用内部 Port 0）。不能仅因没有通道消息就推断为未分配的 Auto，不能丢轨、复制到所有拆分 Track 或虚构 Channel Event。

### 23.11.4 Root 创建与 Port 映射

对有实际地址的导入内容，同一有效 `(Port, Channel)` 的导入 Track 进入同一个 Root。源 Port `0..15` 可直接建立 Fixed Root；Channel 10 Root 默认 Percussion。合法 Midora 结构标记的恢复及例外见 §23.12.3。

如果源 Port 超出 Midora 范围、Port 标识无法一一映射或所需映射超过 16 个 Port / 256 个不同的 Port.Channel，必须在提交新 Project 前显示显式 Port Mapping/冲突 Review。用户可以建立一对一合法映射或取消；不得 modulo、clamp、静默合并两个源 Port 或部分导入。合法的无通道 Auto 结构轨不要求映射，也不因 Root 总数超过 256 而触发 Review。若标记失效，按回退后实际需要的映射判断。

### 23.11.5 Conductor 与 Track Meta

以下事件正式映射到 Conductor Track：

```text
Tempo
Time Signature
Key Signature
Marker
```

Track Name 用作 Pure MIDI Track 名称。MIDI Port 与 EOT 用于 Root/Segment 结构。§23.12.3 采纳的 Midora 标记仅用于重建结构；已核实的文件初始化按 §23.12.8 处理；其他结构合法 Meta/SysEx 按 23.6.5 与 23.11.3 的 single-owner 规则保存为 opaque event。

为了在不放松 Midora Project 内部契约的前提下接受常见外部 SMF，导入器必须在 detached candidate 进入 semantic validation 前执行以下确定性兼容归一化：

```text
没有 tick 0 Tempo
  -> 显式添加 120 BPM

没有 tick 0 Time Signature
  -> 显式添加 4/4

同 tick 存在多个 Tempo
  -> 按 source MTrk index，再按该 MTrk 内原事件顺序排序，只保留最后一个

同 tick 存在多个 Time Signature 或多个 Key Signature
  -> 各类型分别按 source MTrk index，再按该 MTrk 内原事件顺序排序，只保留最后一个

Track Name 缺失、trim 后为空或所有 Track Name 都无法按严格 UTF-8 / Windows-31J 解码
  -> 使用 `MIDI Track N`，N 为一基 source MTrk index
  -> 同一 source MTrk 拆分为多个派生 Track 时追加确定的 Port/Channel 后缀
```

Tempo、Time Signature 与 Key Signature 的“后来者”只由源 MTrk 与原事件顺序决定，不得依赖集合枚举、稳定 ID 分配或导入时并发。每种类型内，值完全相同的同 tick 重复项作为冗余项移除并记录一条汇总 `Info`；存在不同值时因正式 Conductor 状态被改变而记录一条汇总 `Warning`。该归一化只发生在外部 SMF 导入边界，不放松 Midora Project 内部“同 tick 单一正式状态”的 semantic validation。

导入器解释 Track Name 与 Marker 时必须先尝试严格 UTF-8；失败后再按固定 Windows-31J（Microsoft code page 932）严格解码，不读取系统区域设置，也不使用 Unicode 替换字符。Windows-31J 解码成功时把所得 Unicode 文本进入正式 Track Name / Marker 模型，并汇总记录 `Info`；后续 SMF 导出把该文本统一编码为严格 UTF-8，不承诺保留原字节编码。

若两种编码都失败，单个 Track Name Meta Event 只丢弃该名称事件，并在需要时使用上述确定性回退名称；单个 Marker Meta Event 也只丢弃该 Marker，并因丢失已建模内容汇总记录 `Warning`。上述情况都不得拒绝其余结构合法的 MIDI。其他未被 Midora 建模的文本 Meta 不在导入时解码，继续按 single-owner opaque 原始 payload 保存；SMF 导出仍只产生严格 UTF-8 的正式文本 Meta。

归一化后的正式名称、Conductor 数据、段和源事件属于新 Project 的初始内容。补全、去重、丢弃、回退命名及段长调整的**报告**只属于当次导入任务，不持久化，不进入 Undo/Redo 或 Compiler Diagnostics。成功提交后 UI 必须显示一份汇总且可复制的报告。

§23.5.3 的延长在一次导入中合并为一条 `Info`，说明受影响的派生轨总数及首处源 MTrk、原 Tick 和源位置。按源文件顺序确定首处，同一轨有多条轨尾点仍只计一轨。独立保留 §23.6.4 的未配对 Warning。

### 23.11.6 新 Project 事务

`Open MIDI as New Project`：

```text
run the common Project Switch Guard
pass 1: validate structure, collect conductor, addressed routes and file-order summaries
freeze group metadata, eligible fixed prefix and single-owner split in the detached plan
perform Port Mapping Review when required
build detached Conductor, Roots and Tracks using source TPQN and the source file stem as Project name
pass 2: stream records into transactional source page-pack builders
finish FIFO pairing, resolve retained tail events and finalize each derived Segment end
validate the detached paged candidate without materializing all records
atomically adopt it only after all mapping and validation succeeds
open the new Project as unsaved
leave the program-level SoundFont list unchanged
```

失败或取消时保留当前 Project，不暴露 partial candidate，不产生 Undo entry。初版不提供“Import MIDI into Current Project”。

导入不得调用 `File.ReadAllBytes`、不得保留完整 parsed-event graph，也不得同时保留全量 channel-event lists、paired-order hash set、Direct object graph 和其 compilation snapshot。两遍读取必须对同一冻结文件 identity/length 使用只读句柄或在遍间复核 identity/length/last-write；源文件中途改变时导入失败。Note pairing 按每个 source MTrk/Port/Channel/key 的有界 active FIFO 完成；已完成记录按固定 page 大小排序/写入，跨 page 总序由 page descriptor 与 k-way merge 保证。结构标记采纳、回退与分组结果必须在映射审查前确定；第二遍沿用同一计划。流式和内存导入对相同文件的轨序、分组、地址及内容必须一致。

第一遍按文件原序核对固定开头并冻结可消费的位置；标记回退时不得沿用被否决的过滤结果。不得因 `E = 0` 预先跳过该源轨。第二遍沿用冻结归属，包含 FIFO 收尾产生的 raw 消息；按派生轨汇总是否有轨尾点和首处位置，在验证前确定段长。不要求缓存整轨或第三次扫描。所需的 `E + 1` 无法合法表示时，报告带源位置的导入 Error，整个候选失败；禁止回绕、截断、丢点或只采用其余轨。两条导入路径的段长、有效消息和报告也必须一致。

## 23.12 SMF 导出

### 23.12.1 固定格式

Midora 仍只导出 SMF Type 1、Project TPQ、严格 UTF-8 文本 Meta，并为每个 Channel Event 显式写 status byte。Running Status 只属于导入兼容能力；导出不提供开关。

### 23.12.2 Track 拓扑

每个导出文件：

```text
MTrk 0 = Conductor / Meta Track
then one MTrk for each selected Pure MIDI Track placed in this file (single-channel or explicitly unassigned)
then Logical/Event Instrument output as one MTrk per actual Channel Unit
```

Pure MIDI MTrk 顺序固定为 global Arrangement order 筛出归入该文件的 Pure MIDI Track 的结果（含无通道结构轨，§14.3.3）。Logical Unit MTrk 继续按实际 Port→Channel 排序。一个 Pure MIDI MTrk 只承载归属该 `ExportTrackId` 的 canonical 事件，另加规定的文件结构与适用初始化；同 Root 的多个 MTrk 可以共享 Port.Channel。该规则保证 SMF 导入形成的 Track 顺序可在导出时保持。

该拓扑适用于 Whole Project 与 Per Port。只导出某条 Pure MIDI Track 时使用 Whole Project 并显式只选这一轨（§14.3.2）。

按最终归档结果逐文件计算 `1 个 Conductor + 本文件全部 Pure MIDI MTrk（含无通道结构轨）+ 实际 Logical Unit MTrk`，不得超过 `65535`。若超过 MThd 的 unsigned 16-bit `ntrks` 上限，在创建 staging 文件前整批失败，不得合并、丢弃、拆分或把结构轨转移到别的文件规避上限。

每个 MTrk 数据区固定受 `0xFFFFFFFF = 4,294,967,295` 字节上限约束，不包含 8 字节 chunk 头。不得为了容纳更多字节拆分 Pure MIDI Track、Logical Unit Track 或 Conductor；超限仅令本次导出原子失败，Compiler 不统计该编码大小或拒绝编译。这不是整个 SMF 文件大小上限，完整边界见 §14.12.8～9。

### 23.12.3 Track Name、Port 与 Root metadata

各 Pure MIDI MTrk 的标准 Track Name 均取冻结 descriptor 的用户 Track 名称（空白回退按 §14.8.2），不得改成 `Port P / Channel C`。按 §23.8.1 的**整组分配结果**区分：

- **已预留或已获配 Unit**：即使本轨没有段，也按 §14.3 的文件组织写 MIDI Port Meta，Channel status 使用该 Root 的 Channel，写入适用的文件初始化。允许附带下述结构标记。
- **Auto 未分配**：每个入选成员各保留一个无通道 MTrk。只依次写 Track Name、明确表示 `Auto / 未分配` 的 Midora 结构标记和本轨 EOT。不得写 MIDI Port、Channel 消息（含 CC91/93）、模式初始化、恢复或清理。按 Port 归档见 §14.3.3；不得把归档文件的 Port 当作该轨的路由。

Midora 结构标记是相对 tick 0 的版本化 Sequencer-Specific Meta。保存 Root/Track Stable ID、Root Name、Root membership、global Arrangement Track position、Routing Mode 和 Channel Mode。未分配状态必须能与旧版有路由记录明确区分，不使用哨兵 Port.Channel，不复制未选成员或范围外内容。该 Meta：

```text
must not affect playback
must be safely ignorable by other software
must use a versioned bounded binary payload
must not replace standard Track Name or, where routed, MIDI Port and Channel status
```

重新导入按文件实际 MTrk 顺序和标准轨名，核对标记的版本、长度、身份、组内一致性及实际事件结构。无通道标记只可用于没有路由和音乐内容的对应结构轨。按文件内同一 Root 身份恢复实际存在的成员、Auto 模式、Root 名称和 Channel Mode；不同组即使同名也不能合并，不补回未导出的轨或段。身份关联不得破坏新工程的 ID 唯一性。既有合法的有路由标记仍按原规则读取，不能仅凭缺少通道消息推断为未分配。

标记缺失、版本不受支持、身份冲突或与实际内容不符时，不采信相应的恢复信息。按 §23.11.3～4 处理实际内容与普通空轨，不保证原分组；不得据标记丢弃真实消息、覆盖文件顺序或拒绝本来合法的 SMF。未被采纳的合法 opaque 内容仍按 §23.6.5 保留。恢复 Auto 成员不连续时另见 §24.12。

SMF 没有可移植的 Root/folder 嵌套结构。Midora 只能保证其他软件看到独立、命名、有序的平级 MTrk；不得承诺第三方 UI 显示 Root 文件夹。

### 23.12.4 End Of Track

Pure MIDI MTrk 的 EOT 使用该 Track 在冻结导出范围内的自身结束位置，保留 Midi Segment 尾部空白；不再强制与所有其他 MTrk 对齐。Conductor 与 Logical Unit MTrk 继续使用导出任务统一 endTick。整个文件长度由所有 MTrk 的最大 EOT 决定。

非零范围导出时，所有输出 tick 相对 startTick 重基；Pure MIDI Track EOT 必须 clamp 到该 Track 与请求范围的交集并保持非负。结构有效的空 Track 可以在 tick 0 写 EOT。对 §23.12.3 的无通道结构轨，交集为空，轨名、标记和 EOT 均在相对 tick 0；不能用范围外未来段的终点把它延长到文件末尾。此规则不裁掉参与段内的尾部空白。§23.5.3 只在导入时决定新段长度，导出器不得为关音、清理或下次回读给 EOT 额外加 1。

### 23.12.5 Channel 10 初始化

以下事件 Track 在 Track Name、MIDI Port 和 Midora 结构标记（如有）后、canonical Channel Event 前写既有 GS→XG Normal Part 初始化：

```text
Logical Unit MTrk whose Unit channel is Channel 10
Pure MIDI MTrk whose Root is Melodic and routed to Channel 10
```

Percussion Root 的 Channel 10 MTrk 不得写 Normal Part 初始化。初始化不改写 canonical Bank/Program，也不发送 GM/GS/XG Reset。与其他轨道的次序敏感组合计入 §23.12.7。写入次数不决定重新导入时的删除资格；见 §23.12.8。

### 23.12.6 Direct events 与 opaque events

Pure MIDI MTrk 原样编码 canonical 中的完整 Channel Voice Event，包括 CC91、CC93、Channel Pressure、Poly Pressure 和 Channel Mode。合法 opaque SysEx/Meta 按冻结 payload、tick 和 Track 内顺序重新导出；导出器不得把 opaque payload 解释为 Midora 业务对象。

仅为编码超长 delta，允许按 §14.12.2 插入固定空 Text Meta；不得改变上述原事件或将占位回写源 Project/canonical。重新导入时按合法 opaque Meta 保留，不能仅凭 `FF 01 00` 就删除用户原有空文本，不保证字节级 round-trip。单条 payload 长度超限仍拒绝，不能使用 delta 填充规则拆开 payload。

### 23.12.7 跨 MTrk 同 tick 兼容 Warning

Midora 内部执行顺序是确定的，但 SMF 不提供跨 MTrk 的可移植总顺序。导出预检查必须检测同 Root 不同 MTrk 在同 tick 的顺序敏感组合，例如：

```text
same target conflicting state writes
Bank versus Program / parameter selector versus dependent data
Bank / Program / Reset versus NoteOn
same Port.Channel.key NoteOff versus NoteOn
Channel Mode command versus sibling events
```

按本次选轨、范围、实际路由、分文件结果及冻结的 SMF 归属，在**同一输出文件内**检查；判断的是跨轨先后能否改变结果，不是只要两轨在同一 Tick 有消息就报告。普通原始事件只计 `[startTick, endTick)` 内保留的部分，不把 `endTick` 上被排除的源写入当作实际清理消息。按 §14.14 实际保留的关音端点与必要清理仍参与检查。新生成的通道恢复组在同一 MTrk 内不因来源分散而构成跨轨风险；它与其他 MTrk 在起点的原始写入或 Note On 若先后敏感，仍须纳入检查。

导出预检须把 §14.12.7 的每个单 Channel 事件轨的 CC91/93=0 以及 §23.12.5 实际写入的模式初始化视为发生在工程 `startTick` 的文件内消息，与该文件同 Root 其他 MTrk 的有关写入、恢复或触发一起判断。判断时保持每条 MTrk 内部顺序。仅识别已有明确语义的消息（模式识别边界见 §23.13.2），不猜测其他 opaque SysEx，不另计仅供音频使用的投影。编码专属消息不回写本次导出的源 Project 或 canonical。无通道结构轨没有此类写入，不参与通道争用。

例如从工程 Tick 22 导出，A 的初始化后写 CC91=80，B 只有同一目标的初始化 0。不同的合法跨轨先后可使末值为 80 或 0，计 Tick 22 一处。若只有相同的零值且不存在其他次序影响，不计。B 未被选中、两轨分属不同文件或只在同一 MTrk 内明确有序，也不因此计数。

每个有风险的 Root 汇总一条 Warning，按**不同的工程绝对 Tick** 计数，给出最早风险位置。编译阶段可知的风险与预检补充的风险按位置取并集，不相加已去重的计数。一个 Root 同一 Tick 无论几条轨、几对消息、几类风险都只算一处，不枚举全部轨对或消息对。例如 Tick 22 三轨两类风险、40 一类，报告“2 处，首处 Tick 22”；另一 Root 单独统计。不使用文件归零后的 Tick、诊断条数或 README 展示条数作风险计数。

不得为规避风险而移动事件、插入 tick 偏移、合并 Track 或拒绝编译。该 Warning 默认不阻塞；仅在用户明确启用 Warning-as-error 时阻止导出。严格门适用于合并后的预检结果。

### 23.12.8 Round-trip 边界

导出不另增首尾消息的来源标记，不把来源位或记录计数塞进 §23.12.3 的结构标记。**是否恢复分组、是否识别初始化、是否在轨尾延长段是三次不同的判断。** 重新导入时：

1. 先核对源 MTrk 的结构、版本、有效 Port、Channel 和组内一致性。应计入可识别的 Part Mode 目标地址，不限于 Channel Voice status。按文件中实际事件顺序核对固定开头，不得按种类分流或去重后再拼凑前缀。
2. 只有已采信的版本格式能唯一确定、且由恢复后的结构等价建立的完整固定初始化组，才按其规定位置消费一次。对有此约定的旋律 Channel 10 Pure MIDI 轨（包括已核实的有路由 v2），核对相对 Tick 0 的标准轨名、Port、结构标记之后紧邻的完整 GS → XG Normal Part 固定字节对（§14.11）。缺条、倒序、夹入其他事件、地址或内容不符、移到后面均不匹配。不向后搜索；后续同值消息和重复组均保留。不能把 v2 的约定自动套用到其他版本。
3. 结构标记缺失、被否决或版本无法证明某组消息来源时，按文件原消息保留。现有带路由的 v2 结构标记不能证明紧随的 CC91/93 零值对由编码器生成，即使在规定位置也保留。没有可验证结构的 Logical Unit 输出轨同样按实际内容导入，不从消息猜回逻辑乐器。
4. 不据位置、数值或形似清理的序列删去 CC120、Reset 等末尾消息。真实关音照常配对，范围截入恢复、普通模式切换和 §23.12.6 的空 Text 均按各自规则保留。所有保留的普通点都参加 §23.5.3 的判断，包括收到但无法核实来源的初始化和清理。

**可见代价。** 有路由的空成员若实际写有无法核实的 CC 且 EOT 为 0，回读产生 1 Tick 的段；合法无通道成员仍只恢复空轨。若每次导出都在本轨新终点写出无法区分的清理，连续读写可能使本轨每轮再长 1 Tick，起点初始化也可能累积。不以吞掉原消息换取重复往返长度或消息数不变。

正式保证：

```text
single-channel Type 1 source MTrk -> preserve separate Track, name, order and Track End subject to §23.5.3
Midora-created Pure MIDI Track -> same rule; use the frozen in-range descriptor on export
multiple MTrks on one Root -> remain multiple MTrks
explicitly unassigned Auto members -> preserve separate empty Tracks and grouping with intact, consistent metadata
```

不保证：

```text
byte-identical output
original Running Status decisions
original chunk byte layout
Type 0 remains Type 0
multi-channel source MTrk remains one MTrk
third-party retention of Midora private metadata
identical cross-MTrk tie ordering in every player
unchanged message counts or Track End after repeated import of ambiguous initialization or cleanup
```

## 23.13 播放、预览与音频渲染

### 23.13.1 Root/Unit synth 语义

同一 Root 各参与子 Track 的执行事件必须合并进入一个抽象 1-channel synth stream；不得每 Track 独立合成后求和。Logical Unit 与 Root Unit 仍按稳定顺序求和，再应用 Playback Master Volume 与全局 Limiter。

Stream 创建、重建和复用前必须按 canonical Unit 的 Channel Mode 建立 Melodic 或 Percussion 状态；不能无条件执行 melodic `DEFDRUMS(0)`。

### 23.13.2 CC91 / CC93 与 Channel Mode SysEx 特权

正式 BASSMIDI Stream 继续启用 `BASS_MIDI_NOFX | BASS_MIDI_NOTEOFF1`。Pure MIDI canonical 中的 CC91 / CC93 在 MIDI 文件语义中保留，但 Midora 实时/离线音频投影确定性忽略其 Reverb/Chorus 效果，不产生诊断，也不改变缓存键以外的正式 MIDI 结果。

初版音频消费者原则上不解释或发送 opaque imported SysEx/Meta；它们继续存在于 Project/canonical SMF 投影并可重新导出。因此 Midora 音频试听不承诺复现依赖未知 SysEx 的外部设备行为。

唯一特权是可确定归属单个 MIDI Channel 的 GS/XG Part Mode SysEx：

- Roland GS DT1 `41 <device 10..1F> 42 12 40 <part 10..1F> 15 <mode 00..02> <valid checksum> F7`；
- Yamaha XG `43 <device 10..1F> 4C 08 <part 00..0F> 07 <mode 00..02> F7`。

导入拆分多 Channel MTrk 时，除按 §23.12.8 已核实并消费的一组固定初始化外，这两种消息必须归属其 payload 指定 Channel 的派生 Pure MIDI Track；不得沿用普通无 Channel opaque event 的 first-owner 规则。Compiler 在保留原 opaque source/SMF 投影的同时，额外产生明确类型的 canonical audio privileged event，保持 absolute tick、source Track、SMF Track order 与 event order。若播放/渲染从 Root 活动连通区间中途开始，必须在范围起点恢复该连通区间内最近一条先前 Part Mode；不得跨 Root 空闲边界继承。

音频消费者把 privileged event 的目标重定向到该 Root 的 1-channel Unit stream channel 0，并以规范化完整 SysEx 原始字节提交给 BASSMIDI，随后在同一顺序点显式建立等价的 Unit 模式（§13.12.2）。Root `Channel Mode` 仍只负责 Stream 初始 Melodic/Percussion 状态；后续 privileged event 可以改变活动期间模式。任意其他 GS/XG 参数、GM/GS/XG Reset、厂商 SysEx、F7 continuation 与 Meta 继续不发送。识别失败、校验和错误或不支持的 mode 不产生特权，也不产生诊断，仍按普通 opaque event 保留和导出。

### 23.13.3 Mute / Solo

播放中对 Pure MIDI Track 更改 Mute/Solo 时，按 §13.10.10 精确释放被过滤来源的活动 Note，保留仍可听的来源；不得为单轨静音向整个共享 Root 发送 CC120 或 Reset。已输出的声音不能追溯改变。静音成员的有效非 Note 控制仍与其他成员按原顺序生效，包括原 Tick 的显式 CC120/123（不作历史补发）；重新可听时也不补发此前的 Note On。监听不改写成品输出。

## 23.14 UI 与编辑器复用

### 23.14.1 Arrangement

Arrangement 固定显示 Conductor 第一行，随后按一个 global mixed order 平铺 Logical / Pure MIDI Track。Pure MIDI Track 名称左侧显示 MIDI 图标；Fixed Root 在 UI 中表现为 Track 的 Port.Channel / mode 属性，不显示 Root 行；共享 Auto Root 的连续成员以 brace block 表示并可整体移动、加入或拆出。完整规则见第 24 章。

Track Header 的 hover/pressed、重排、Rename、Copy/Cut/Paste/Duplicate、Delete、Mute/Solo 与 Segment 操作复用既有样式和交互。Root 不另占轨道行，不设置独立 Track Header；共享组监听入口按第 24 章处理。Event Instrument binding 命令不显示在 Pure MIDI Track 菜单。

Pure MIDI Segment 除 Direct Note preview 外，还在 Note 上层绘制统一颜色、50% 透明度的 non-Note event 线；两层独立缓存和局部失效。Conductor 第一行使用独立缓存的按类型着色圆点概览。完整视觉、LOD 与性能边界见第 24.11、24.14 节。

## 23.20 Pure MIDI Track 颜色分配

新建与 SMF 导入的 Pure MIDI Track 必须获得固定八色低饱和调色板中的 concrete color。调色板及顺序固定为：

```text
#6d7fa8  #9b6a6a  #6f936f  #9a815f
#806fa3  #60918c  #9a6f8a  #849064
```

选择颜色时，以 Track 最终插入的 global Arrangement 位置之前出现的 Pure MIDI Track 数量对 8 取模；不得按 Root、随机数、路径、名称或 hash 分配。中间插入、删除、重排或 Root 变化不得重染既有 Track。

Duplicate 与 Copy/Paste 继承源 Track 的 concrete color。旧数据缺少颜色时只使用固定 fallback，不按当前 Arrangement order 动态推导。Properties 可原子修改颜色；颜色进入 Project Undo/Redo 和 Modified，但不影响 compiler、canonical、MIDI Export、Audio Render 或音频缓存。

### 23.14.2 共享 Segment/Piano Roll

不得从头复制第三套 Timeline 编辑器。实现应抽取并复用：

```text
Arrangement Segment rendering and gestures
Piano Roll rendering / hit testing / selection / note gestures
Velocity Lane
point/event Lane
Grid / Snap / zoom / pan / scroll
tile cache and transient overlay
```

Logical Segment、SubVoice 与 Midi Segment 通过数据/命令 adapter 提供不同领域对象和提交规则。修复共享视觉或手势缺陷时不得要求在三套复制代码中分别修复。

### 23.14.3 Midi Segment Editor

Midi Segment Editor 的上部 Piano Roll 与 Velocity 交互和 Logical Segment Editor 一致；下部 Lane 直接选择 MIDI Channel Event 类型。完整 Channel Voice Event 可创建；opaque imported event 可在 `Imported Meta / SysEx` Lane 和事件列表中定位、选择，允许通过正式命令移动 Tick 或删除。`Properties...` 只读展示 payload 摘要，不提供自由字节编辑或数值变换（§18.2.7）。

用户编辑造成 exact collision 时，Direct Note 的同 start tick + key 后来对象静默丢弃；Direct Channel Event 的同 tick + 同正式事件类型由后来编辑对象覆盖原对象。该规则只在相关编辑命令提交时作用：SMF 导入所得、尚未被该 exact key 编辑触及的重复 Note/Event 必须保留，打开、浏览、编译和导出不得为了套用编辑器便利规则而静默清洗源数据。

[Q-ORD17](../Midora-Same-Tick-Order-2027-01-01/02-Decisions.md#q-ord17)：同一笔直接移动、Ctrl 复制及其他没有专门取舍规则的直接编辑中，竞争同一目标的多个新来者之间，按**操作前**源消息的实际执行先后（源 Tick、显式顺序及原执行解平局规则）取舍：音符按原起音留先，通道点留后。不能按选择顺序、新身份、容器或分页遍历顺序取舍。原占位与新来者之间的优先关系不变。画线、量化、独立粘贴、生成、结构变换等另有规定的取舍仍按其各自条款执行。

点名改值只改指定身份，不归并其他旧重复。按坐标画点、画线未指定身份而命中多条同目标旧消息时，即使写入值相同也只留一个覆盖结果，继承第一条的执行位置与身份；不能按读出顺序任取。独立替换、实际移入或完整包装安放按 §23.6.6。

仅 §16.7.5 列明的 Track profile、局部视图、Lane 记忆、监听、导航及侧栏等字段可随显式保存写入独立的 Project presentation（当前 schema 5）。这些字段不属于音乐数据。未获准的会话状态不写入 `.midora`。

## 23.15 持久化

`.midora` 必须分别保存 Root 与 Track：

```text
midi-channel-roots/mcr_<id>.pb
midi-tracks/mt_<id>.pb
midi-content/mt_<id>.mpk
```

每个 Root 的 `.pb` 保存身份、名称和路由，不保存有序 Track 引用。每个 Track 的 `.pb` 保存身份、parent Root ID、显示字段、Segment 元数据及 content-pack 路径。对应的唯一 `.mpk` 保存页目录、Direct Note/Event、未配对 raw Note、opaque 记录及其 payload 和顺序；无内容也写合法空包。`project.json` 保存全局 Arrangement Track 顺序及对象索引，成员关系只从 Track 的 Root ID 派生。manifest、索引、路径、对象自身及页包须交叉校验；结构损坏和单对象损坏按 §16.30 区分。

按 §16.24.2、§16.31～16.35 读取正式 Format 1～4；旧版先在独立候选中迁移，打开时不改源文件。当前只写 Format 4。覆盖旧版来源前须经用户确认并先创建或复用可见、逐字节一致的永久副本。不得重建已冻结的 descriptor 或 golden bytes 来绕过兼容性检查。显式 Instrument Change 关联由 `settings/instrument-changes.pb` 单独保存，不能从 raw 消息反推。

Root 或 Track 单对象损坏可形成 Damaged Placeholder；损坏 Root 下正常 Track 必须保留可定位索引但不参与编译，直到用户删除损坏 Root/相关对象。只要存在任何 Damaged Placeholder，继续遵守禁止 Save/Save Copy 的规则。

## 23.16 诊断与失败原子性

诊断必须能够定位：

```text
MIDI Channel Root
Pure MIDI Track
Midi Segment
Direct Note/Event
source MTrk index and byte offset during import
effective Port/Channel when applicable; explicit unassigned status otherwise
absolute and local tick
ExportTrackId
```

Root 固定路由冲突、资源超限、Track 内 Segment 重叠、事件值域/结构非法、SMF 解析失败和导出 MTrk 数超出 MThd `ntrks` 表示范围为 Error。跨 MTrk 同 tick 兼容风险只属于导出 Warning。合法 CC91/CC93、同 key Note overlap、同 tick direct duplicates 和多 Track 共享 Root 本身不产生编译诊断；实际跨轨组合有先后风险时仍按 §23.12.7 检查。仅因编码初始化新增的风险在导出预检汇入，不得改变普通编译、播放或音频渲染结果。
从活动区间中途开始时，尚有影响该起点的不可确定参数操作按 §12.4.3 每 Root 汇总一条 Info，列首个相关位置和涉及范围；不与导出专有的跨轨风险计数合并。

导入、编译、保存和导出都必须失败原子：失败不得提交 partial Project、partial canonical、partial package 或 partial `.mid`。

## 23.17 明确非目标

初版不支持：

```text
SMF Format 2
SMPTE time division
Import MIDI into Current Project
MIDI 2.0 / UMP / MIDI Clip
free-form SysEx or arbitrary Meta byte editing
portable folder hierarchy in third-party SMF editors
byte-identical SMF round-trip
conversion between Pure MIDI Track and Logical Track/Event Instrument
one SoundFont per Root/Track/Port
traditional realtime MIDI OUT
```

## 23.18 验证门

实现至少必须覆盖：

```text
Format 0/1 + TPQN import golden files
Running Status state-machine and malformed input corpus
multi-channel MTrk and mid-Track Port changes
opaque Meta/SysEx preservation
ordinary opaque content before a targeted Part Mode message, with and without later Channel Voice events
FIFO Note pairing and unmatched raw Note preservation
positive Note ending at EOT vs raw same-tick pair; aggregate unmatched Notes once per source MTrk
EOT 0 and positive EOT; extend once per affected split owner; checked overflow and atomic failure
in-memory vs two-pass import: same addresses, payloads, original order, Segment ends, counts and source locations
Root fixed/auto allocation and 256 Unit boundaries
Melodic/Percussion Channel 10 audio/export behavior
Root connected lifecycle and child Segment boundary isolation
same Root interval end at or before the requested end: compare generated CC120 count and roles, keeping explicit source commands
same-Root overlapping Tracks and deterministic order
Full/Incremental equivalence under unordered collection input
Root checkpoint convergence and localized PCM cache invalidation
Pure MIDI Track name/order/EOT SMF export
Midora private metadata present/stripped/invalid and legacy routed re-import
only one proven fixed prefix; incomplete, reordered, repeated, conflicting and unmarked GS/XG messages
v2 with and without encoded effects initialization; ambiguous CC91/93 and terminal CC120/Reset retained
repeated import/export with and without terminal cleanup; explicit endTick remains exclusive for ordinary events
unassigned Auto vs empty routed members; selection, zero-length range, full allocation and per-file limits
Per Port placement once in the lowest actual Port file or Unassigned.mid; no synthetic routing or controller writes
explicit-status export and semantic—not byte—round trip
cross-MTrk order-sensitive warning
strict persistence schema/descriptor/golden bytes and damaged placeholders
shared Timeline performance with dense Notes/events
```

## 23.19 极端规模 source pages 与范围消费

### 23.19.1 Source data 物理表示

`MIDI Channel Root → Pure MIDI Track → Midi Segment → Direct MIDI Note/Event` 的领域关系保持不变。Pure MIDI Track 的 record body 物理上使用第 16.30 节定义的 immutable page pack；对象 class/list 只允许用于小型新建内容、当前编辑 overlay 或兼容测试，不能作为导入大文件后的唯一正式存储。

每个 Midi Segment 必须提供不分配全量对象的 value cursor：

```text
EnumerateNotes / EnumerateChannelEvents / EnumerateOpaqueEvents
QueryNotesIntersecting(startTick, endTick, optional pitch range)
QueryEvents(startTick, endTick, optional event target)
TryGetByStableId
aggregate count / tick bounds / content fingerprint
```

查询合并 immutable base、replacement/new overlay 与 tombstone，返回正式逻辑顺序。ID lookup 使用 page ID bounds 和 overlay index，不允许建立与整个项目 record 数等长的 managed dictionary。

### 23.19.2 内存与临时存储边界

导入、打开、编译、播放准备、MIDI 导出、音频渲染和 UI 浏览的常驻 managed memory 必须由：

```text
number of Roots/Tracks/Segments
active Note FIFO
bounded source/canonical/IPC page caches
current edit overlay and selection
visible UI tiles/ranges
```

决定，而不是由 Project 总 Note/Event 数线性决定。允许 source backing 与 canonical/runtime packs 使用本地 SSD；文件数量按 Project/Track/generation 有界，禁止每 page/Note 一个文件。磁盘不足、page checksum 失败或无法建立 transaction backing 是显式、失败原子的导入/打开/编译错误。

### 23.19.3 范围编译与远处内容

Full Compile 可以顺序访问全部 source pages以冻结完整 canonical generation，但不得一次物化全部记录。Playback range cursor 只读取当前起点 checkpoint 和请求水位覆盖的 pages；远处 Pure MIDI Segment 的 record count 不得影响播放 Startup 准备。MIDI Export 与 Audio Render 顺序消费完整 pages，并用有界前瞻/回压控制内存。

### 23.19.4 性能与规模验证

除小型 semantic golden 外，自动/基准验证至少包含合成的 1M、10M、100M Direct Note 数据，验证：

```text
peak managed bytes remain within documented page-cache + overlay budget
no whole-file byte[] and no whole-project event/object array
range query cost follows intersecting pages, not total Project records
playback Startup event preparation is independent of far-future record count
page-boundary FIFO/order/range-restore equivalence
cancel/fault leaves no published partial pack/project/canonical generation
```

产品验收样本可使用更高规模文件，但测试名称必须报告输入 record 数、pack bytes、import/compile/startup elapsed、peak working set、peak managed heap、page hit/miss 与 IPC in-flight peak；未执行的规模不得宣称通过。
