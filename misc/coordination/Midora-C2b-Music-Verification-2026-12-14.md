# C2b · 时间线音乐传输与工程验证

2026-12-14，Windows x64，.NET SDK 10.0.404，Release。[任务 §5／§8](../Midora-Next-Development-Requirements-2026-09-11/execution/06d-Multi-Instance-and-Basic-Clipboard-C2.md) · [设计记录 §9](Midora-C1-Coordination-ADR-2026-12-14.md) · [上一步 C2a](Midora-C2a-Window-Verification-2026-12-14.md)

## 1. 实际交付与边界

T-MI-08a～c 已接通应用层的独立音乐值收发，不是用户端 Copy/Cut/Paste 交付。普通入口、原本地剪贴板、系统文本、项目格式、编译和音频不变。普通运行无需迁移试验文件；试验代只在隔离测试根创建。基于 D-MI07.a 选 A，下一步 C2c 对接正式事务，C2d 后按 UAT-C2-01／02 联合验收。

- [能力表](../../src/midora-core/Midora.Application/MusicClipboard/MusicContract.cs) 穷举 23 类，只有 4 类具备独立值适配器，另外 19 类不开放共享，不移除日常版本地能力。[判定](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelinePolicy.cs) 分来源、当前代描述符、接收目标。快速判定不枚举选区或读取页；执行时源逐项核验、目标重取租约并校验整代。未给 Lane 表示保留源事件目标，不把它映射到可见 Lane。显式目标必须匹配，未打开的合法 Lane 无需 UI。播放期间可复制，拒绝剪切与粘贴。
- [冻结](../../src/midora-core/Midora.Application/MusicClipboard/FrozenMusic.cs) 使用正式选择解析、修订和有界排序。以 Tick 排序，同 Tick 内 Logical／Direct 沿用正式来源枚举顺序，模板沿用本地按稳定 ID 的排序规则；仅写同 Tick 内的相对次序，不写选择 ID。持有文件协调门时不等待文档锁。跨项目 SubVoice 只接到目标项目指定乐器及其 SubVoice，不能超出目标模板；同文档仍检查源乐器，保留原命令自动延长行为。跨 TPQN、音符和点混选、独立点夹杂已有 Inst. 包装成员等整次拒绝。旧本地接口的会话身份检查未放宽。
- [接收](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelineStaging.cs) 在接收端重建独立只读页，显式释放；损坏、过期或取消释放在途结果。Direct → Logical 只转共同字段，另统计非零 NoteOff 力度损失数，供适用的确认流程使用；Logical → Direct 的释放力度为零、次序由目标分配。Direct → Direct 保留原始两端次序、释放力度。用户命令和提示尚未接线。

## 2. 正式时间线 v2 固定布局

[编码与校验](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimelineCodec.cs) · [值域与目标](../../src/midora-core/Midora.Application/MusicClipboard/MusicTimeline.cs) · [公共分页](../../src/midora-core/Midora.Application/MusicClipboard/MusicCodec.cs)

以下偏移为十进制字节。整数小端，未用字节为 0；Guid 按 .NET TryWriteBytes 默认字节序，摘要均为 SHA-256。文件外层 192 B 索引、作用域、写者身份、私有权限与租约沿用 ADR §7.1。原索引版本仍为 1，**不代表音乐格式版本** 。C1 的 1/1/1 合成格式仅试验显式开启，互不解释，不尝试清理对方当前项。

| 位置 | 字段 |
|---|---|
| 固定头 0～95 | 0 MIDORAMS；8/12/16 协议、整数域、基础时间线能力各为 2；20 类型 0x2001/2/3/4 分别为 Direct Note、Logical Note、Direct 点、模板对象；24 作用域 32 B；56 代号、72 来源文档会话；88 TPQN、92 目标种类码 |
| 96～167 | 96 最早本地 Tick、104 总跨度、112 来源修订均 i64；120 页数、124 条数 i32；128 记录总字节 i64；136 节号 5、140 节版本 1、144 行宽 48、148 目标号 i32；152 来源乐器号、160 来源模板长度 i64，仅 SubVoice 非零 |
| 168～1023 | 264 文件总长度 i64；272 按顺序拼接所有页描述符的摘要；992 头部前 992 B 摘要。无名称、路径或代码段 |
| 每页前 80 B | 0 节号、4 页序号、8 首行序号、12 行数、16 无压缩标记 1、20/24 实际及声明字节数、28 载荷绝对偏移 i64、48 页体摘要 |
| 每行 48 B | 0 相对 Tick、8 Gate（点为 0）、16/24 Direct 顺序与 Off 顺序 i64；32 同 Tick 内从零连续序号 i32，跨页不断；36 种类码、38 Number 为 u16；40 Value i16；42 Secondary 和 43 Flags 各 u8；44～47 必须全零 |

- 0x101/102 为 Logical/Direct 音符，行 Number 为 Key、Value 为 Velocity，Direct 的 Secondary 为释放力度。音符头不限定 Key。0x201～205 依次为 CC、Poly Pressure、Channel Pressure、Program、Pitch Bend。前两者 Number 为 Data1，Value 为 Data2；其余 Value 为 Data1，Secondary 为 Data2，单字节型 Data2 必为 0。禁止把 NoteOn/Off 作为点。
- 0x301～308 依次为模板音符、CC、Program、Pitch Bend、Bank、RPN、NRPN、Pitch Bend Range。模板 Flags 低三位依次为 MSB 存在、LSB 存在、FollowPitchDelta；Bank 两字节同时保留，范围为半音和 cents 两分量；模板弯音为有符号值。头的 Number 对应正式控制器、适用 Key、参数号或 Bank 公共分量掩码，其他为 0。0x401 仅为混合点集的头部摘要，不能作为记录类型。Lane 匹配不改写实际值。
- 单个时间线节每页最多 4096 条；1～100,000,000 条，文件精确长度为 `1024 + 80 × ceil(N/4096) + 48 × N`。首行相对 Tick 必为 0，点占一个 Tick，末端按全部行最大半开终点计算。每 256 行检查取消。沿用现有工作／驻留页／临时盘预算和快照配额，声明不是内存分配指令。菜单读取索引及 1024 B 头，不能证明页体无损；完整接收校验头、每页、顺序、实际总跨度与目标、尾部，才交出暂存。
- [固定向量](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.cs) `FormalBytesAreStableAndNotFixtureBytes`：作用域 00…1F，代 00112233-4455-6677-8899-aabbccddeeff，测试会话 00000001-0203-0405-0607-08090a0b0c0d，修订 0，TPQN 480，锚 41，Gate 21，Key 60，力度 89/97，次序 10/510。行 `000000000000000015000000000000000A00000000000000FE010000000000000000000002013C005900610000000000`。1152 B 文件 SHA-256 为 `324E754C2C237C79E69F4B103CEC3496F5F46E3FA1D0911580ED55A102D62ACA`。

## 3. 验证与复跑

```powershell
dotnet test src/midora-core/Midora.Application.Tests/Midora.Application.Tests.csproj -c Release --no-restore /m:1 /nr:false -v minimal -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0
dotnet build eng/CoordinationProbe/CoordinationProbe.csproj -c Release --no-restore /m:1 /nr:false -v minimal
dotnet eng/CoordinationProbe/bin/Release/net10.0-windows/Midora.CoordinationProbe.dll --timeline
```

- Application 全套：1371/1371，失败 0、跳过 0，约 4 分 1 秒。新增 [MusicTimelineTests](../../src/midora-core/Midora.Application.Tests/MusicTimelineTests.cs) 22 项；专项筛选 `FullyQualifiedName~MusicTimelineTests`。C1 原试验字节基线保持，旧协议另需显式试验入口。
- [独立进程](../../eng/CoordinationProbe/TimelineProbe.cs)：Release 构建 0 警告、0 错误；退出码 0。5 个样本分别创建发送及接收进程，10 个子进程均正常退出。进程间命令只传用例名，接收者在发送者退出后用新项目读取；核对反序选择的 4097 个同 Tick Direct 音符、Logical 音符、Direct 原始弯音、关闭 FollowPitchDelta 的模板音符和模板负弯音。没有经过系统剪贴板或显示任何窗口。

| 工程门 | 本步验证结果 |
|---|---|
| E05 | 23 个种类、未知值、空选择、失效/重复 ID、源和目标类型、播放限制、不同 TPQN、显式/未指定 Lane、同项目不同乐器和跨项目相同数字 ID。覆盖 Direct 五类点和 SubVoice 七类点，Bank 双分量、单分量、Bend Range cents、RPN/NRPN、CC 限制。源包装成员整批拒绝，未授权的跨类型拒绝。 |
| E06 | 固定样本与摘要；互不兼容的 C1/C2；改签头的版本、类型、作用域、声明尺寸、路径型额外字节等均拒绝。删页、截尾、加尾；最后一页修改时间、次序、值、标志后即使重算摘要仍拒绝。跨 ProgramRoot 复制文件不能读、覆盖或清除。取消、切换前源处于编辑中、持旧代再换代、目标读中改变均检查失败后态。 |
| E07 | 4095/4096/4097 同 Tick 与本地 payload 逐字段对照；通过已有目标命令验证原占位优先、未触及重复保留、跨页最后一个事件胜出、拆开目标原有包装与 Undo 恢复。覆盖头尾音高、力度、模板边界和长整型 Tick／ID／事件次序预算。65537 条强制零驻留页预算，跨排序批次归并；密集集合和反向列表生成相同摘要，释放后工作及溢写计数归零。 |

## 4. 后续边界

上述测试不代表跨窗口粘贴已可用。C2c 仍需在正式 Copy/Cut/Paste 事务中复核修订，按实际存活者创建选择与历史，落实取消和提交后态；C2d 再核窗口入口、文本隔离、E14 大规模并发、E15 空间与升级及 E16 综合回归。本轮不运行 WindowProbe、真实音频、账号切换、整机重启或真实磁盘耗尽；不替代 C1 未核销项。
