# MajdataAlpha 源码说明

本目录部分代码移植自 [Jian04/MajdataViewAlpha v0.6.2](https://github.com/Jian04/MajdataViewAlpha/tree/37192f955b72088a30726504624fd25be5360d08)，沿用 [GPL-3.0](../../../LICENSE)。上游由 Jian04 在 [bbben 和 MajdataView 贡献者的工作](https://github.com/LingFeng-bbben/MajdataView)基础上开发。

- `AlphaCommandBoundary`、`AlphaCommandGrammar`、`AlphaExtraFilters`、`AlphaVisualTiming`、`EffectEnvelope`、`JudgeLineStyles` 和 `NoteValueTransition` 来自上游 `Assets/MajdataCore`。MaiForge 调整了命名空间、可空类型和诊断语言接口。
- `AlphaTimeline` 系列以 `SimaiProcess`、`JsonDataLoader`、`SvController`、`NoteDrop`、`NotePropertyAnimation`、`ScreenEffectController` 和 `DisplayTimelineController` 的规则为依据，改为对每份谱面独立采样，支持跳转、预览和并行导出。

MaiForge 使用内置的 Simai 解析和 SkiaSharp 绘制。以上文件不需要加载上游程序或 Unity。

以下源文件同样移植自上述提交的 `Assets/MajdataCore`，调整命名空间、可空类型及宿主接口。保留文件中的上游署名。

`NoteExpression`、`NoteModifiers`、`SlidePathParser`、`SlideShapeResolver`、`SlideSyntaxValidator`、`SlideCodeParser`、`SlideCodeJudgment`、`TouchSlideDirection`、`TouchSlideSensorRoute`、`ParserMessageLocale`、`NoiseZoneTimeline`、`NoiseZoneGeometry`、`MineJudgment`、`AlphaCommandExamples`、`ChartTokens`。

桌面端的 Alpha/SlideCodePathGeometry.cs 来自上述 MajdataViewAlpha 的 Assets/Scripts/Notes。AlphaPathGeometry、AlphaPathCurves、AlphaRouteSource 来自 [Jian04/MajdataPlayAlpha](https://github.com/Jian04/MajdataPlayAlpha/tree/0abc49c/Assets/Scripts/Alpha)，沿用 GPL-3.0，改用 System.Numerics 计算路径和坐标。

标准 Simai 与 MajdataAlpha 的常规键位星星共用 AlphaRouteSource 坐标。桌面端的 SlideAngles.cs 根据 [bbben 与 MajdataView 贡献者维护的预制体](https://github.com/LingFeng-bbben/MajdataView/tree/5786452b45647eb15229ad601dab959288c0d88a/Assets/SlidePrefab)中各箭头的旋转和水平缩放计算方向，按屏幕坐标保留到 0.01 度，沿用 GPL-3.0。Wi-Fi 单独使用扇形贴图。

桌面端的 Alpha/Screen.sksl、Alpha/ScreenFilters.cs、Alpha/AlphaGlass.cs、Playfield.Noise.cs 和本目录的 AlphaTimeline.* 参考或移植自上述 MajdataViewAlpha 的 AlphaScreenEffects.shader、AlphaExtraFilters.cginc、AlphaGlassMesh.cs、AlphaGlassMesh.shader、SimaiProcess、ScreenEffectController、DisplayTimelineController 及噪域相关实现。MaiForge 使用 Skia、分段索引和独立的谱面时钟，玻璃边缘和抖动采样采用近似实现。沿用 GPL-3.0。
