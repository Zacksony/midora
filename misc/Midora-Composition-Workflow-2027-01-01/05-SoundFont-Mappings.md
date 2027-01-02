# CW8 · 一份 SoundFont，多条映射（已取消）

[专题总表](README.md) · [已关闭的原题](06b-Decision-Record.md#q-cw28) · [验收取消记录](07-Verification.md#uat-cw-08)

### CW-15

**[用户已决定不做](06b-Decision-Record.md#cw-cancelled)。** 保留现有程序级音色库和单条目目标规则。以下仅为原分析存档，不安排可行性实验、设置变更或验收。

**第 25 行 · 一份音色库同时分配多个 Mapping，支持范围、指定和组合。** 这是程序设置中的 SF2/SFZ 音色路由，不是 Event Instrument 的参数映射，也不是为每个工程、轨道或通道单独选库。这里只分析本仓库接口，未验证新的原生行为或性能上限。

## 现状：从设置一直到声音

| 层 | 已存在的约束 | 为什么只改设置窗口会出错 |
|---|---|---|
| [设置窗口](../../src/midora-desktop/Midora.Desktop/ApplicationPreferencesDialog.xaml.cs)、[偏好存储](../../src/midora-core/Midora.Application/ApplicationPreferencesStore.cs) | 一行一个条目身份、路径、启用与顺序，目标为可选的 MSB/LSB/Program 三元组 | 一条规则变多，旧设置回读、冲突合并、缓存比较与保存失败都要适配；不能按相同路径合并不同条目 |
| [SoundFontConfiguration / SoundFontSetFile](../../src/midora-audio/Midora.Audio/SoundFontSetDefinition.cs) | 目前单 Target；启用集合最多 256 个文件；内部文件版本 2 只写一个可空目标 | 只传文件路径会丢映射。规则、顺序和优先级须参与冻结与缓存身份，不能重用旧 PCM |
| [原生映射构造](../../src/midora-audio/Midora.Audio.Bass/Internals/BassMidiSoundFontMapping.cs) | 每条目构造一个 FONTEX2，传入的数量本地也限制 1～256 | **文件数不是展开规则数**。本地检查不证明原生支持更多或只能支持 256 |
| [持久加载](../../src/midora-audio/Midora.Audio.Bass/Internals/PersistentBassMidiSoundFont.cs)、[端口](../../src/midora-audio/Midora.Audio.Bass/Internals/BassMidiPort.cs) | 两处按条目数在栈上分配映射表，预载逻辑区分整库、单目标与 SFZ | 数千规则不能同比放大栈缓冲；复用文件句柄并按不同来源预载，避免每条规则重复加载整份库 |
| [Catalog 解析](../../src/midora-core/Midora.Application/InstrumentCatalogResolver.cs) | 现有导入名称按启用条目的身份和顺序查找 | “目标位置叫什么”和“实际用了哪个音色”可能不同。名称不参与发声或音频缓存 |

[§6.2～6.4](../Midora-SRS-Initial-Release-v0.1/06-SoundFont-and-Sound-Resources.md) 的现行规则是：无映射 SF2 暴露整库原 Bank/Program、目标 LSB 0；有目标的 SF2 以目标 MSB 和 Program 作为来源 Bank 和 preset，找不到精确来源走既有首预设回退；SFZ 来源固定 0/0，禁用时也要求完整目标。各目标字段 0～127，靠前的库优先。**草稿没说要改来源、缺项回退或 Catalog，不能由“多条”自动推导。**

## 原三步设想（存档，不执行）

### CW8a · 规则样例和原生可行性

1. 由 [Q-CW28](06b-Decision-Record.md#q-cw28)、[Q-CW29](06b-Decision-Record.md#q-cw29) 明确来源、目标和组合，[Q-CW30](06b-Decision-Record.md#q-cw30) 定顺序及整库保留，[Q-CW31](06b-Decision-Record.md#q-cw31) 定缺项，[Q-CW32](06b-Decision-Record.md#q-cw32) 定容量策略，[Q-CW33](06b-Decision-Record.md#q-cw33) 定名称。先列每个请求三元组应选哪一库、哪一源、显示什么，写成独立预期表。无目标 SF2、旧单目标 SF2/SFZ 作为固定对照。
2. 用可分辨来源的自包含样本，验证同句柄多目标、整库与显式规则前后顺序、空缺、鼓组和 LSB、重复覆盖、SFZ 复用、可接受映射数、释放和失败路径。比较同一请求的端口设置、预载和实际输出。按仓库固定原生基线实测，不从 API 名称推断；不为此自己解析 SFZ 或完整扫描 SF2。若某选项需要改变 §6.3 或 §6.7（当前不按库验证项目音色地址） 的校验边界或做不到，带最小反例回来，不以近似结果上线。
3. 展开前以受检计数预估：三个字段若都选 0～127，一个组合理论上是 2,097,152 个目标；不能先分配再检查，更不能按上限截断。验证单行、单库、总表、配置字节、初始化峰值和每个 Unit 成本。将确定支持的规模和替代方案列明后再定发布门。

### CW8b · 一份可追踪的配置贯穿所有消费者

- 配置草稿分“库”和“有序规则”，单点、闭区间、离散项的边界、去重、重叠次序及目标预览可解释。错误定位到库和规则；无效、超限均阻止提交。旧无映射与单目标按原有可听行为迁移，不把原单行偷换成新的缺项策略。
- 对齐旧偏好读取、版本化写入、多窗口协调、内部请求传输与 [Worker 各入口](../../src/midora-audio/Midora.Audio.Bass.Worker/Program.cs)。旧读者不能误解新包，失败需明确提示。冻结时记录有效顺序及规范化内容，修改有效规则立即失效相应加载代次、PCM 和缓存；无关 Catalog 改名不失效。不改变项目文件或 canonical MIDI。
- 设置合法后仍走原保存→重建顺序。原生加载失败明确说明“设置已保存但加载失败”，不回放旧声音冒充新配置。禁止活动任务中热换音色；让 BASS 原地读取，不复制、不做依赖快照。持久 Worker、独立准备、试听和音频文件渲染使用同一套规则，不改变 MIDI 导出的 Bank/Program 事件。

### CW8c · 可用性与验收门

在同一列表条目内编辑、增加、删除、排序规则，预览目标数和遮盖关系，保留原列表启用、顺序、路径、Catalog 关联。映射关闭、取消、载入旧偏好、设置重开、冷播/热播、Pitch Audition、Select Instrument、事件乐器预览、文件渲染分别检查。先用离线结果和资源数据判断可行性；需实窗或实时设备时另按当次授权。**不凭成功保存推断声音正确。**

原方案涉及声音、持久化和进程通信，关联 [§6.2～6.10](../Midora-SRS-Initial-Release-v0.1/06-SoundFont-and-Sound-Resources.md)、[§13.12、§13.19、§13.30～31](../Midora-SRS-Initial-Release-v0.1/13-Playback-and-Preview.md)、[第 15 章](../Midora-SRS-Initial-Release-v0.1/15-Audio-File-Rendering.md)、[§17.2.2](../Midora-SRS-Initial-Release-v0.1/17-UI-Framework-Navigation-and-Global-Surfaces.md)、[§20.14.2 偏好内容](../Midora-SRS-Initial-Release-v0.1/20-Common-Interaction-Validation-and-UI-Acceptance.md)、[INV-101](../Midora-SRS-Initial-Release-v0.1/22-Requirement-Locator-and-Cross-System-Invariants.md) 及[音频规则](../rules/audio.md)。与 [Catalog 原决定](../composition/Midora-Instrument-Catalog-Quick-Mapping-and-Track-Color-Architecture-Decisions.md) 只在名称层相交，不让名称反向决定路由。
