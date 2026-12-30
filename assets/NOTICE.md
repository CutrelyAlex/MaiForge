# 网络素材说明

本目录中的两套皮肤（默认、经典）、正解音和音符音效为网络素材本地副本。原作者、最初发布地址和具体授权条款尚未核实。部分音频已统一为 48 kHz 双声道 PCM。

这些素材不在 MaiForge 原创代码的 GPL-3.0-only 授权范围内。项目不主张对素材的所有权，也不代表权利人授予再分发许可。使用、改编或再分发时，请自行确认适用的权利和条件。若能提供署名、出处、授权信息或需要移除素材，请通过项目仓库联系维护者。

## 圆框主题

`Outlines/` 中的 17 张 PNG 原图由第三方合作方提供，随 MaiForge 开发包和发行包分发，不适用项目代码的 GPL-3.0-only 许可。详见[素材说明](Outlines/说明.txt)。

## 节拍检测

[Beat This!](https://github.com/CPJKU/beat_this/tree/b95c8ab0c58c2d9fcfd40508ae8dffbc05ac4f5c) 的代码和公开权重采用 [MIT 许可](BeatThis/LICENSE.txt)，版权归 JKU Linz 的 Institute of Computational Perception 所有。MaiForge 参考其频谱预处理和节拍推理方法。发行包包含 [vttts 转换的 small0](https://huggingface.co/vttts/beat-this-onnx/tree/81269b44e88973fed0a1a03df4e742a6b84edbca)，可选的 [shiwano 转换的 final0](https://github.com/shiwano/beat-this-onnx/releases/tag/final0) 单独下载。推理使用 [ONNX Runtime](https://github.com/microsoft/onnxruntime)，其许可和第三方声明随应用放在 `Assets/BeatThis/`。

## 封面难度卡

`Cover/trackstart` 的底板、肩标与模式图标和 `Cover/lv_atlas` 的等级图集来自 [Team-MiaCode/MiaCode 的封面素材](https://github.com/Team-MiaCode/MiaCode/tree/5af1192c49b4db2b51239516a131e06e45023850/src/intro/assets)。静态排版参考同版本的 `maimai_banner.json` 与 `MaimaiBannerCard.qml`。其中 EASY 和 UTAGE 包含社区配色。

[上游第三方声明](https://github.com/Team-MiaCode/MiaCode/blob/5af1192c49b4db2b51239516a131e06e45023850/THIRD_PARTY_NOTICES.md) 记录了这些素材随其非商业项目分发的情况。图片权利归各自权利人所有，未核实独立再分发许可，亦不包含在本项目代码的 GPL 授权中。

## 开场数拍

`Audio/clock.wav` 使用 [Team-MiaCode/MiaCode 的数拍音效](https://github.com/Team-MiaCode/MiaCode/blob/5af1192c49b4db2b51239516a131e06e45023850/assets/SFX/clock.wav)，保留源文件。[上游声明](https://github.com/Team-MiaCode/MiaCode/blob/5af1192c49b4db2b51239516a131e06e45023850/THIRD_PARTY_NOTICES.md) 说明该音效随其非商业项目分发，未注明独立再分发许可。原权利人保留权利，不属于本项目代码的 GPL 授权范围。

## 经典片头音效

`Audio/track_start.wav` 来自 [Team-MiaCode/MiaCode 的 track_start.wav](https://github.com/Team-MiaCode/MiaCode/blob/5af1192c49b4db2b51239516a131e06e45023850/src/intro/audio/track_start.wav)，仅转换为 48 kHz 双声道 16 位 PCM，保留原速与尾音。[上游第三方声明](https://github.com/Team-MiaCode/MiaCode/blob/5af1192c49b4db2b51239516a131e06e45023850/THIRD_PARTY_NOTICES.md) 将音效列为随非商业项目分发的素材，未注明独立再分发许可。权利归原权利人所有，不包含在本项目代码的 GPL 授权中。

## MaiForge CiRCLE 与 MaiForge MAGiCAL 转场

动画分层、时间参数和缓动参考 [gfdfdxc/maimai-transition](https://github.com/gfdfdxc/maimai-transition/tree/1d77eef5c003dc6f02d3dbb48f2d46c52a9653b5)，Copyright (c) 2022–2026 gfdfdxc。该项目基于世界三傻的转场视频测量，说明仅供学习交流，转场设计版权归 SEGA。MaiForge CiRCLE 与 MaiForge MAGiCAL 这两款转场使用自绘的星星、长条、像素边饰和应用的铁砧矢量图标。

## Circle 与 MAGiCAL 分层预设

`Transitions/Circle.zip` 和 `Transitions/MAGiCAL.zip` 使用 [gfdfdxc/maimai-transition](https://github.com/gfdfdxc/maimai-transition/tree/1d77eef5c003dc6f02d3dbb48f2d46c52a9653b5) 的图形与动作。Circle 沿用 FESTiVAL 配色，MAGiCAL 采用 MaiForge MAGiCAL 配色。两者均将画面分层并对动作采样，保留中心图案。详见[上游说明](Transitions/UPSTREAM.md)。

上游说明仅供学习交流使用，转场设计版权归 SEGA 所有。Copyright (c) 2022-2026 gfdfdxc. 这些素材不适用 MaiForge 代码的 GPL-3.0-only 许可。上游未另列素材再分发许可。
