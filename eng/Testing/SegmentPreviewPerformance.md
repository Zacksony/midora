# SegmentPreview · Segment 预览性能与像素回归

从仓库根目录运行。要求 Windows x64、仓库固定 .NET SDK 和 PowerShell 7.2+，使用 Desktop Release 和 PostEditProbe；不需要 MIDI 文件、音色库、实窗、系统剪贴板、音频设备或发布到 dist。与 Full、PostEdit 分开跑，避免将 WPF 耗时混进批量编辑时间。

```powershell
# 生成当前报告；先做单轮冒烟，正式对比建议各 3 轮以上
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite SegmentPreview -Repeat 3

# 固定 JIT 的仓库基线（同样执行全部工作负载，不是跳过首帧）
pwsh -NoProfile -File eng/Testing/Test-BulkEditPerformance.ps1 -Suite SegmentPreview -StableJit -Repeat 3 -Baseline eng/Testing/Baselines/SegmentPreview-EP07.json -FailOnRegression

# 只比较已有结果，不重新构建或运行
pwsh -NoProfile -File eng/Testing/Compare-SegmentPreviewPerformance.ps1 -Candidate 'new/results.json' -Baseline 'previous/results.json' -FailOnRegression
```

每次运行写入新的 `.tmp/BulkEditPerformance/SegmentPreview-<guid>/`。保存 `results.json` 以及每轮的子进程标准输出、错误和 Job 守卫结果。执行失败保留不完整报告供排查，不得作基线。默认构建后逐一比对 Desktop 与探针所加载的产品 DLL 文件摘要；`-NoBuild` 只用于已确认产物最新时。不要与其他构建、压测并发。

## 如何复测历史版

- 仓库[固定参考](Baselines/SegmentPreview-EP07.json)取自[本次修复后的三次固定 JIT 测量](../../misc/Midora-Editing-and-Playback-2026-12-21/11-EP07-Preview-Performance.md)，去掉工作目录、变更清单和各行的次要 GC 信息，保留实测值、守卫、产品摘要与像素指纹。常规分层 JIT 以同设置生成的本地报告为基线，保留两版测量，不用固定模式掩盖普通模式告警。
- 需要从**已解决红线漏绘**的工作区留存完整 Desktop Release 输出，在不覆盖当前二进制的独立目录运行以下命令。它将当前同一探针单独编译到结果目录，引用所指定的、可信的兼容产品程序集。不能拿未修复漏线、业务语义不同的版本作像素基准。
- 如需排除分层 JIT 因旧版多绘数百次而提前优化的干扰，两边都加 `-StableJit`。只对测试进程关闭分层 JIT，不改变产品发布设置；此模式与默认报告禁止交叉比较。默认结果更贴近正常运行，两组数据都不是屏幕 FPS。
- 保留同一版本的探针、同一 DPI、同一机器和尽量相似的系统负载。报告记录 SDK、运行时、系统和产品摘要；提交号指运行仓库，不一定是外部引用件的版本。更改输入、场景、测量方法或像素规范时同步更新方案版本、校验器与基线，注明新旧不可比，不把不匹配改成静默忽略。

```powershell
pwsh -NoProfile -File eng/Testing/Test-SegmentPreviewPerformance.ps1 -ReferenceDirectory 'frozen-desktop-win-x64' -Repeat 3
```

## 负载与口径

每轮在独立 STA 进程中构造 SMF 1，走正式导入、工作区重建、Arrangement 或展开的顶部 Segments 快照、TimelineSurface 布局、异步缓存和 WPF 离屏输出。进程树提交上限 6 GiB，系统可用内存保留 3 GiB。固定 96 DPI，内容宽 1,536、头宽 192、轨高 56；计时不含生成、导入、工作区重建和事后的像素读取。

- TPQN 480、12 轨、每轨一个 61,440 tick Segment。每轨 128 个音符（仅事件组除外）。预热 64 个 CC11/轨，随后依次为仅音符、每轨一个 CC11、2,048 个等高 CC11、2,048 个变值 CC11、仅变值事件、每轨 8,192 个变值事件（分页）。全曲静止组关闭网格。
- 变值混合样本 110,762 字节，固定随机种子 338982，输入摘要 `35E28E281BDA032B58B21875A6E9BB56F37D0DA6A3C20C9E2A5467A10A6E20F7`。Arrangement 与顶部 Segments 分别开启正常网格，从默认八小节开始，平移到 30,720 tick、返回、缩放为 49,152 / 61,440 / 122,880 / 49,152 / 15,360 / 8,192 / 15,360 tick。回访要求内容像素完全一致、不增加缓存块，且非首次帧不得丢失已备好的粗图。
- 每组清空会话缓存。仅首帧显式安排布局，后续只排空 Dispatcher，不以连续强制无效化掩盖缺少重绘通知。读取 OnRender 计时计实际绘制次数。到空闲后读回 WPF 位图内容区，不含左侧标题。卸载后确认没有残留任务、订阅或会话缓存。
- `first/all`：首次至少一个 / 全部可见段有完整粗图；有粗图不等于细图完成。`idle`：包含可见补细和后台预热，连续三次空闲取第一次时间；等待超过 45 秒失败。`render/content`：累计绘制 / 内容阶段耗时。`allocated`：该阶段所有线程累计托管分配，不是内存峰值。`guard.private/working`：按进程树采样的私有内存和工作集峰值。
- `hot`：单独强制重录同一视口，预热组先执行 512 次，其余每组先执行 64 次，再取 31 次中位数。记录 UI 线程分配、总耗时和内容耗时，不含真实显示器刷新与 GPU 合成。各字段独立取中位数，不能直接用中位数相减求另一个中位数。

## 判定

- 输入、像素、场景顺序、回访、任务回收、守卫或进程失败是硬错误。无基线时也做同场景重复与回访校验；指定基线后逐一比较 9 个输入和 27 个稳定画面，不容许像素变化。跨系统、运行时或字体环境发生差异时应独立复核，不能仅因更快就覆盖旧基线。
- 同一指标跨进程取中位数。性能同时超过基线 30% **且**超过绝对噪声下限才标记 REGRESSION；`-FailOnRegression` 使之返回非零退出码。下限：首幅 / 粗图齐 30 ms，空闲 40 ms，累计绘制 20 ms、内容 10 ms，4 次绘制，累计分配 2 MiB，热帧 1 ms、热帧内容 0.4 ms、热帧分配 32 KiB，进程峰值 32 MiB。先看实际重绘次数和分配量，再核对机器负载、JIT、原始分轮数据。
- 像素基准不取代独立正确性断言。另运行下面的静默测试检查高 DPI、相邻列、同列最高、极窄缩放、独占合成、换修订、满队列、取消与跨消费者回收。

```powershell
dotnet test src/midora-desktop/Midora.Desktop.Presentation.Tests -c Release -e MIDORA_INTERACTIVE_TESTS=0 -e MIDORA_REALTIME_AUDIO_TESTS=0 --filter "FullyQualifiedName~SegmentPreviewPerformanceTests|FullyQualifiedName~TimelineBatchIITests|FullyQualifiedName~TimelineRasterSubscriptionTests"
```
