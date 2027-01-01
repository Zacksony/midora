# GP｜编译、播放与 MIDI 文件正确性

[当前交接](../STATUS.md) · [25 组差异原件](../maintenance/srs-consistency.md#实现差异) · [播放调查原件](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md) · [逐项去向](#coverage) · [工程验证](09-Verification.md) · [人工验收](10-Acceptance.md)

2027-01-01 · 初始调查基线 `435fbfe`，当时的产品变更 `a68110a`。**GP1a/b、GP2a～e、GP3a～e、GP4a～d、GP5a～e、GP6a～d、GP7a～d、GP8a～d 已完成工程复验（33/33 步）。** [人工 01.a～b](10-Acceptance.md#uat-gp-01-result)、[人工 02.a～c 及两首实曲补听](10-Acceptance.md#uat-gp-02-result)、[人工 03.a～c](10-Acceptance.md#uat-gp-03-result)、[人工 04.a～c](10-Acceptance.md#uat-gp-04-result)、[人工 05.a～d](10-Acceptance.md#uat-gp-05-result) 均已通过。

**最近验收：[GP7 双入口导入](07-Routing-and-Import.md#gp7-evidence) → [GP8 文件规划、风险检查及回读](08-File-Fidelity-and-Review.md#gp8-evidence)，[05.a～d 全部通过](10-Acceptance.md#uat-gp-05-result)。** 复验样本在本机 `outputs/GP78-20270101/`。两阶段依现行规格修复，SRS 无需更新。

**此前验收：[GP6 静音控制与长音连续性通过](10-Acceptance.md#uat-gp-04-result)、[GP4、GP5 联合验收](10-Acceptance.md#uat-gp-03-result)、[GP2 范围与硬边界](02-Scope-and-Boundaries.md#gp2-evidence) + [GP3 通道恢复](03-Channel-State.md#gp3-evidence)**。11 个实曲切点及相邻位置的 19 项通道读数已离线核对，eek 和 Cyber Night 补听均通过；PM-01 工程合验见 GP5。[GP4](04-Mapping-and-Parameters.md#gp4-evidence) 已校正映射和高级参数。[GP5](05-Program-and-Projection.md#gp5-evidence) 已处理音色、承载与预载（含同 Tick 多组被拒），与 GP4 合验。[Q-GP05](05-Program-and-Projection.md#q-gp05) 已撤销 MIDI / WAV 按逻辑轨拆文件。解除静音报错见 [GP1](01-Monitoring-Commands.md#gp1-evidence)；静音时仍传控制和误停其他轨的声音见 [GP6 交接与复验](06-Live-Monitoring.md#gp6-evidence)。

<a id="order"></a>

## 怎么做、什么时候交给用户

| 顺序 | 实施范围与交付结果 | 直接依赖和风险 | 人工验收 |
|---|---|---|---|
| [GP1](01-Monitoring-Commands.md) | 解除 Mute/Solo 不再误拒绝合法 MIDI，真正无效的批次仍原子拒绝 | 独立；另验队列边界和代次隔离 | [01 已通过](10-Acceptance.md#uat-gp-01-result) |
| [GP2](02-Scope-and-Boundaries.md#gp2-evidence) | 工程引用、显式选轨、空范围、诊断、Root 终点 | 已完成工程复验；GP3 的参与范围基线 | [02 已通过](10-Acceptance.md#uat-gp-02-result) |
| [GP3](03-Channel-State.md#gp3-evidence) | 普通控制、参数、重置、压力的恢复；从头 / 起播 / 跳转对照 | 已完成工程复验；PM-01 已与 GP5e 工程合验 | [02 已通过](10-Acceptance.md#uat-gp-02-result) |
| [GP4](04-Mapping-and-Parameters.md) | 逻辑映射、弯音范围、高级参数合法性及存量数据修正 | GP2；用 GP3 复核手写控制 | [工程复验完成](04-Mapping-and-Parameters.md#gp4-evidence)，[03 已通过](10-Acceptance.md#uat-gp-03-result) |
| [GP5](05-Program-and-Projection.md) | 音色组、采用与待用状态、恢复承载轨和预载 | GP3、GP4；PM-01 工程合验完成 | [工程复验完成](05-Program-and-Projection.md#gp5-evidence)，[03 已通过](10-Acceptance.md#uat-gp-03-result) |
| [GP6](06-Live-Monitoring.md) | 静音轨仍传控制；切换不误停其他来源 | GP1～5；先过规格、方案两道检查，风险最高 | [工程复验完成](06-Live-Monitoring.md#gp6-evidence)，[04 已通过](10-Acceptance.md#uat-gp-04-result) |
| [GP7](07-Routing-and-Import.md) | 两个导入入口的目标、分组、固定开头、尾点及报告一致 | 可独立开始；往返复核用 GP2 的终点 | [工程记录](07-Routing-and-Import.md#gp7-evidence)，[05 已通过](10-Acceptance.md#uat-gp-05-result) |
| [GP8](08-File-Fidelity-and-Review.md) | 无通道 Auto 归档和回读、分文件、风险预检与最终联测 | GP2、GP5、GP7；不依赖 GP6 的实时切换 | [工程记录](08-File-Fidelity-and-Review.md#gp8-evidence)，[05 已通过](10-Acceptance.md#uat-gp-05-result) |

每个小步保留修前失败和修后回归，按表中分组验收。GP7、GP8 合并交付文件链；文件链的通过不能代替之前的播放、监听人工确认。

**交付节奏。** GP1 单独交付，让用户先确认阻塞错误消失。GP2/3 共用范围样本，GP4/5 共用事件乐器与音色样本，GP7/8 共用一次导入→导出→回读。GP6 与前面两批的听测隔开：先保证所有轨打开时的控制状态正确，再单独判断静音是否改变它。这样不必让用户对同一组文件反复做底层验证。

<a id="coverage"></a>

## 问题到任务的一对一主责表

左列回到原复现；中列进入实施和自动断言。每个来源编号只在这里指定一个主责，有关联不重复报修。**25 组差异 + 4 条播放记录，不是 29 个独立根因。** Q-SRS 是决定，GAP-SRS 是软件差异，PM 是调查，GP 是实施编号。没有单独的“第 26 组”。 末列的“人工”指该项所属验收批次，未把所有边界断言都列为人工操作。

| 证据 | 主责 | 何时算解决 | 工程 / 人工 |
|---|---|---|---|
| [GAP-SRS01](../maintenance/srs-consistency.md#gap-srs01usage-引用与工程包读写不一致) | [GP2a](02-Scope-and-Boundaries.md#gp2a) | 错误 Usage 引用不能以“成功但无声”打开或编译 | 已复验 / 02 通过 |
| [GAP-SRS02](../maintenance/srs-consistency.md#gap-srs02显式选轨后仍受未选段影响) | [GP2b](02-Scope-and-Boundaries.md#gp2b) | 只选 A，不让未选 B 延长共享生命周期 | 已复验 / 02 通过 |
| [GAP-SRS03](../maintenance/srs-consistency.md#gap-srs03恢复历史状态时带入范围外诊断) | [GP2c](02-Scope-and-Boundaries.md#gp2c) | 历史状态可回查，过期实例不参与当前诊断 | 已复验 / 02 通过 |
| [GAP-SRS04](../maintenance/srs-consistency.md#gap-srs04非零起点的空范围被当作相交) | [GP2d](02-Scope-and-Boundaries.md#gp2d) | 非零位置的空请求不产音乐、不占 Auto 或逻辑峰值 | 已复验 / 02 通过 |
| [GAP-SRS05](../maintenance/srs-consistency.md#gap-srs05映射值保持不变时模板事件仍可改写目标) | [GP4b](04-Mapping-and-Parameters.md#gp4b) | 映射未变时也不能漏出模板值或错误的 PC | 已复验 / 03 通过 |
| [GAP-SRS06](../maintenance/srs-consistency.md#gap-srs06同一目标的逻辑参数映射提前检查越界) | [GP4a](04-Mapping-and-Parameters.md#gp4a) | 同目标逻辑映射组只在最后做目标越界与取整 | 已复验 / 03 通过 |
| [GAP-SRS07](../maintenance/srs-consistency.md#gap-srs07同一-tick-的状态优先级被当成发送顺序) | [GP5b](05-Program-and-Projection.md#gp5b) | 分字段取胜，再按组内依赖发送；保留真正倒序检查 | 已复验 / 03 通过 |
| [GAP-SRS08](../maintenance/srs-consistency.md#gap-srs08弯音范围的分量映射未取到完整事件中的原值) | [GP4d](04-Mapping-and-Parameters.md#gp4d) | 弯音范围整值与分量共享有效状态 | 已复验 / 03 通过 |
| [GAP-SRS09](../maintenance/srs-consistency.md#gap-srs09中途恢复把待用-bank-错当成当前-pc-采用的-bank) | [GP5c](05-Program-and-Projection.md#gp5c) | 恢复已采用音色，再放回待用 Bank | 已复验 / 03 通过 |
| [GAP-SRS10](../maintenance/srs-consistency.md#gap-srs10共享-root-的通道恢复消息被拆到不同-mtrk) | [GP5d](05-Program-and-Projection.md#gp5d) | 派生通道恢复集中承载，执行来源不变 | 已复验 / 03 通过 |
| [GAP-SRS11](../maintenance/srs-consistency.md#gap-srs11纯-midi-的完整-rpn--nrpn-写入被当作独立-cc-恢复) | [GP3b](03-Channel-State.md#gp3b) | 跨页跨轨恢复各参数及续写目标 | 已复验 / 02 通过 |
| [GAP-SRS12](../maintenance/srs-consistency.md#gap-srs12预载清单可能漏掉当前真正采用的音色) | [GP5e](05-Program-and-Projection.md#gp5e) | 合成计划按实际生效音色预载 | 已复验 / 03 通过 |
| [GAP-SRS13](../maintenance/srs-consistency.md#gap-srs13跨轨兼容检查漏报误报且汇总缺少计数) | [GP8c](08-File-Fidelity-and-Review.md#gp8c) | 按最终文件逐 Root 汇总真实跨轨风险 | 已复验 / 05 通过 |
| [GAP-SRS14](../maintenance/srs-consistency.md#gap-srs14参数增减命令与重置分界恢复有误) | [GP3c](03-Channel-State.md#gp3c) | 增减、命令、重置与持有值分开 | 已复验 / 02 通过 |
| [GAP-SRS15](../maintenance/srs-consistency.md#gap-srs15纯-midi-中途恢复遗漏通道压力) | [GP3d](03-Channel-State.md#gp3d) | 恢复通道压力，不补历史逐键压力 | 已复验 / 02 通过 |
| [GAP-SRS16](../maintenance/srs-consistency.md#gap-srs16高级-rpn-仍允许编号-16383nrpn-仍用自身选择器收尾) | [GP4c](04-Mapping-and-Parameters.md#gp4c) | 高级参数号、数据域与 RPN Null 分离 | 已复验 / 03 通过 |
| [GAP-SRS17](../maintenance/srs-consistency.md#gap-srs17通用-rpn-0-绕过弯音范围的合法性检查) | [GP4c](04-Mapping-and-Parameters.md#gp4c) | 通用 RPN 0 低位也只允许 0～99 | 已复验 / 03 通过 |
| [GAP-SRS18](../maintenance/srs-consistency.md#gap-srs18bank-两个入口未统一取值同层竞争也未报错) | [GP5a](05-Program-and-Projection.md#gp5a) | Bank 同层双入口争用报错，跨层按分量覆盖 | 已复验 / 03 通过 |
| [GAP-SRS19](../maintenance/srs-consistency.md#gap-srs19独立的参数选择与数据字节被逐号补零) | [GP3a](03-Channel-State.md#gp3a) | 独立选择和数据字节不能按用过的编号补零 | 已复验 / 02 通过 |
| [GAP-SRS20](../maintenance/srs-consistency.md#gap-srs20没有分配-unit-的-auto-root-误用停用的-fixed-地址) | [GP8a](08-File-Fidelity-and-Review.md#gp8a) | 未分配 Auto 不借地址，归档、轨尾和回读一致 | 已复验 / 05 通过 |
| [GAP-SRS21](../maintenance/srs-consistency.md#gap-srs21文件打散-auto-成员后导入失败) | [GP7b](07-Routing-and-Import.md#gp7b) | 打散的 Auto 组保原序并按规则回退 | 已复验 / 05 通过 |
| [GAP-SRS22](../maintenance/srs-consistency.md#gap-srs22轨尾真实事件被丢弃或藏在段外) | [GP7d](07-Routing-and-Import.md#gp7d) | 按派生轨容纳 EOT 点，报告按正确对象汇总 | 已复验 / 05 通过 |
| [GAP-SRS23](../maintenance/srs-consistency.md#gap-srs23自动初始化与用户同值消息混淆) | [GP7c](07-Routing-and-Import.md#gp7c) | 只消费一次可核实固定开头，保留用户同值消息 | 已复验 / 05 通过 |
| [GAP-SRS24](../maintenance/srs-consistency.md#gap-srs24文本先于模式消息时两种导入的归属不同) | [GP7a](07-Routing-and-Import.md#gp7a) | 先查全实际地址，再归属无定向文本 | 已复验 / 05 通过 |
| [GAP-SRS25](../maintenance/srs-consistency.md#gap-srs25同一-root-结束时的-cc120-随请求终点变化) | [GP2e](02-Scope-and-Boundaries.md#gp2e) | 真实 Root 硬终点只做一次规定清理 | 已复验 / 02 通过 |
| [PM-01](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-01) | [GP3e](03-Channel-State.md#gp3e) | 全开播放控制状态的等价性；[GP4、GP5 合回归](05-Program-and-Projection.md#gp5-evidence)完成，[人工 03 已通过](10-Acceptance.md#uat-gp-03-result) | 已复验 / 02、03 通过 |
| [PM-02](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-02) | [GP1a](01-Monitoring-Commands.md#gp1a) | 常规与监听恢复共用 NOFX 音频准入，GP1b 验提交 | 已复验 / 01 通过 |
| [PM-03](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-03) | [GP6b](06-Live-Monitoring.md#gp6b) | 所有参与来源的可播放非音符照传；动态切换也成立 | 已复验 / 04 通过 |
| [PM-04](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#pm-04) | [GP6c](06-Live-Monitoring.md#gp6c) | 切换按真实边界交接，未操作来源不因全局重置断音或丢状态 | 已复验 / 04 通过 |

[PM 报告的 P1～P4](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#plan) 分别落在 GP1、GP2～5、GP6a/b、GP6c/d。PM-T01/02 在 GP3、GP5，T03 在 GP1，T04/05 在 GP6。保留原失败和反例；过一个最小例不能关闭整组。每次实施在对应阶段页追加修前、修后和未跑项，见[证据格式](09-Verification.md#record)。

## 决定和范围

- [Q-SRS01～28 原答](../maintenance/srs-consistency.md#决策进度)及 [SRS 正文和 INV](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 已确定。按各题**确认状态**执行，尤其 14 B、20 补充答复、23 B、26 A、27 A、28 B。旧对照中已正常的行为是保护项，不把 28 题全部重做。
- [Q-PM01 不适用，Q-PM02 A](../audio/Midora-Playback-Range-and-Monitoring-2026-12-30.md#questions)。监听不改音符事件过滤、配对与关音规则。GP2 的既有硬边界和 GP7 的文件保真仍要验，但不借此重设 Note 语义。**PM-03 是唯一明确要变更旧监听要求的项目**；[GP6a 已同步](../alignment.md#已衔接)，以 §13.10 为准。其余按既定要求纠错。
- 不改 `.midora` 格式，不恢复 [VI-f～i](../Midora-Editing-and-Playback-2026-12-21/17-Batch-VI-Implementation-Plan.md#deferred) 的加速、无缝循环或交接计划，不重开既有 UAT、逻辑参数点模型、阶段 D 等。音频正确性仍须保护已交付的冷/热播放、停止、缓存和资源上限。
- **分文件决定已确认：[Q-GP05](05-Program-and-Projection.md#q-gp05)，不需要重答旧题。** 新证据若迫使改变听感、兼容或工作流，在对应任务页新增稳定编号、实例、选项、建议和代价、用户原答及状态，未确认前停止该分支。技术细节（如无通道标记二进制布局）由实施前的设计记录和测试约束，不在此预批协议。
