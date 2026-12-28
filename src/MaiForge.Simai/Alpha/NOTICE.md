# MajdataAlpha 源码说明

本目录部分代码移植自 [Jian04/MajdataViewAlpha v0.6.2](https://github.com/Jian04/MajdataViewAlpha/tree/37192f955b72088a30726504624fd25be5360d08)，沿用 [GPL-3.0](../../../LICENSE)。上游由 Jian04 在 [bbben 和 MajdataView 贡献者的工作](https://github.com/LingFeng-bbben/MajdataView)基础上开发。

- `AlphaCommandBoundary`、`AlphaCommandGrammar`、`AlphaExtraFilters`、`AlphaVisualTiming`、`EffectEnvelope`、`JudgeLineStyles` 和 `NoteValueTransition` 来自上游 `Assets/MajdataCore`。MaiForge 调整了命名空间、可空类型和诊断语言接口。
- `AlphaTimeline` 系列以 `SimaiProcess`、`JsonDataLoader`、`SvController`、`NoteDrop`、`NotePropertyAnimation`、`ScreenEffectController` 和 `DisplayTimelineController` 的规则为依据，改为对每份谱面独立采样，支持跳转、预览和并行导出。

MaiForge 在编辑时使用内置的 Simai 解析和 SkiaSharp 绘制。Windows 版可连接用户选择的本地 MajdataViewAlpha，由上游的 MajdataEdit 解析谱面，MajdataView 播放并录制演出。MaiForge 使用原版输出的 Majson 时间表混音并合成主题片头。上游发行包不随本项目分发。
