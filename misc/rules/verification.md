# 验证门｜任务规则

[根约束](../../AGENTS.md) · [按原条号查找](../maintenance/instructions.md) · [文档导航](../README.md)

按影响范围选取，不用一次小修的定向通过代替完整门。查[测试分组与复验](../../eng/Testing/README.md)及[可复用包](../verification.md)。根 §1 的静默、逐次授权、独立标记与交付要求适用于所有验证及子进程，包括探针、历史命令和示例。

每批另按[根 §5](../../AGENTS.md#srs-sync)核对 SRS 同步。修改测试期望时须能追溯到现行条款或用户明确确认的修订；测试通过不证明需求已获批准。把[同步结论](../maintenance/README.md#srs-sync)与工程结果、人工验收分开记。

## 6. 必须设置的验证门

<a id="r6-1"></a> **§6.1 编译器。** 编译器：golden tests、同输入重复编译、乱序集合输入、Full/Incremental 等价、范围起点状态恢复、同 tick 排序、资源峰值和来源追踪。

<a id="r6-2"></a> **§6.2 Mapping ABI。** Mapping Function Expression ABI：v3 语法/API/Context 白名单快照、8,192 scalar / 512 node / 64 depth 边界、依赖推导、旧 ABI 拒绝、ABI/源码缓存键、当前修订失效和 Project 关闭释放；攻击型测试必须覆盖语句、循环、赋值、lambda、对象创建、任意 API、名称/ID 与资源上限。

<a id="r6-3"></a> **§6.3 MIDI。** MIDI：0/127 边界、真实 NoteOff、Bank/Program、RPN/NRPN、Pitch Bend Range、同音高重叠、Segment/Root/End Marker 精确截断、Pure MIDI Track 拓扑与自身 EOT、Format 0/1 + TPQN 导入、Running Status、多 Channel MTrk 拆分和 opaque event round-trip。

<a id="r6-4"></a> **§6.4 输出命名。** 输出命名：MIDI/音频公共合法化 golden、非法字符、保留设备名、尾部空格/句点、控制与不可见字符、Unicode 规范化别名、长度预算、大小写冲突、同批唯一性、最终路径预览冻结和覆盖授权分离。

<a id="r6-5"></a> **§6.5 原生互操作。** Native interop：结构布局、calling convention、32/64 位宽度、错误返回、版本不匹配、重复 init/free、handle/delegate 泄漏。

<a id="r6-6"></a> **§6.6 实时音频。** 实时音频：不同 callback block size、短读、underrun/Buffering、设备移除/默认设备变化、连续 start/stop/reset、无回调线程异常。

<a id="r6-7"></a> **§6.7 音频语义。** 音频语义：多 Port 求和、Logical Channel 10 melodic、Pure Root Melodic/Percussion、SubVoice CC91/CC93 拒绝与 Pure MIDI 音频忽略、NOFX、SF2 更换、设备采样率变化、Master/Limiter 顺序、实时与离线共享语义。

<a id="r6-8"></a> **§6.8 实时性能。** 实时音频性能：三类 buffer 边界、活动音频线程零托管分配、callback deadline、underrun、约 200 ms 基准，以及可选 IPC 吞吐和延迟。

<a id="r6-9"></a> **§6.9 文件渲染。** 渲染：8,000/44,100/48,000/192,000 Hz 与自定义整数值、固定长度、非零起点、Tempo 变化、硬结束无 tail、NaN/Infinity 失败、RIFF/fmt/data size 与 frame 对齐、RIFF 上限拒绝、取消与原子发布。

<a id="r6-10"></a> **§6.10 持久化。** 持久化：Draft 2020-12 JSON schema/source-generated DTO、Edition 2024 protobuf descriptor/golden bytes、Root/Track 分文件、deterministic JSON/protobuf/ZIP、重复及未知字段拒绝、损坏隔离、开发期破坏格式拒绝、安全 Save/Save Copy、重开校验。
