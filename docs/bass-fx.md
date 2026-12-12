# Lemon Neo 混音器的 BASS FX 扩展建议

当前播放器已接入独立倍速和 15 段峰值 EQ。下列扩展只做了可行性调查，尚未作为用户选项启用。建议先做 **EQ 自动留余量、独立升降调、夜间动态压缩**。三项都可以使用现有依赖，各自解决一个明确的听音问题。

## 在项目自带的库上验证了什么

使用 Windows x64 下的 BASS 2.4.16.7、BASS FX 2.4.12.6 和项目内的 Bass.Net.dll。通过无声输出设备离线运行，在 44.1、48 和 96 kHz 下分别创建双声道浮点解码流，经 `BASS_FX_TempoCreate` 后逐个挂载效果。输入为 1 秒的 80 Hz 和 550 Hz 叠加正弦波，振幅分别为 0.35 和 0.4，之后补静音。每次读取 1.5 秒，与同采样率下未开效果的输出逐采样对比。

以下七项均成功设置参数，输出长度正确，样本均为有限值，且与对照组存在差异。参数仅用于验证调用链。实验没有覆盖真实音乐听感、设备延迟、其他操作系统或多效果同时开启。

| 功能 | 接口与测试参数 | 面板建议 |
| --- | --- | --- |
| 前级增益 | [BFX_VOLUME](https://documentation.help/BASS_FX/BASS_BFX_VOLUME.htm) 线性增益 0.5 | 提供“自动留余量”和手动 dB 微调，独立于主音量 |
| 独立升降调 | [TEMPO_PITCH](https://documentation.help/BASS_FX/BASS_ATTRIB_TEMPO_PITCH.htm) 上调 2 个半音 | 跟唱、乐器练习。按半音步进，可一键归零，保留原倍速 |
| 动态压缩 | [COMPRESSOR2](https://documentation.help/BASS_FX/BASS_BFX_COMPRESSOR2.htm) 阈值 −15 dB、比例 3∶1、启动 10 ms、释放 150 ms | 夜间听歌或对白。先提供轻、中两档，默认关闭 |
| 高低音调节 | [BQF](https://documentation.help/BASS_FX/BASS_BFX_BQF.htm) 低架 160 Hz、+4 dB、斜率 1 | 独立低架和高架可整体调整两端音色。需计入曲线和余量计算 |
| 房间混响 | [FREEVERB](https://documentation.help/BASS_FX/BASS_BFX_FREEVERB.htm) 原声 1、混响 0.1、房间大小 0.45 | 小房间或现场感。只暴露混合量和空间大小，避免掩盖人声 |
| 延时回声 | [ECHO4](https://documentation.help/BASS_FX/BASS_BFX_ECHO4.htm) 延时 180 ms、反馈 0.3 | 创意效果。可配合 [BPM 检测](https://documentation.help/BASS_FX/BASS_FX_BPM_DecodeGet.htm) 设置节拍同步延时 |
| 合唱 | [CHORUS](https://documentation.help/BASS_FX/BASS_BFX_CHORUS.htm) 扫描范围 3–12 ms、湿声 0.2 | 适合特殊音色，建议作为可选效果，避免默认改变声像 |

**绑定细节**。项目中的 `BASS_BFX_BQF` 默认 `fBandwidth = 1`。设置上述低架时保留默认带宽会返回 `BASS_ERROR_ILLPARAM`。显式设置 `fBandwidth = 0`、`fQ = 0`、`fS = 1` 后三种采样率均通过。移调可以直接设置现有 tempo 流的属性，无需再创建一层变调流。

## 为什么先做自动留余量

在 48 kHz 下，内置“低音增强”的单段最高增益为 +4 dB，但用 `EqualizerResponse.GainAt` 在 20 Hz 至 20 kHz 对数扫描后，叠加峰值约为 +5.27 dB。“电子”的叠加峰值约为 +3.72 dB。接近满幅的录音经过提升后，在后续输出阶段有削波风险。[BASS 的浮点样本](https://www.un4seen.com/doc/bass/DSPPROC.html)可以超出 ±1，因此应关注整条输出链。

建议在采样率或曲线改变时，扫描有效频率和各频段中心，使用 `-max(0, 最大叠加增益 dB)` 作为前级补偿起点，再通过 `10^(dB/20)` 转成线性增益。平直或纯衰减曲线保持 0 dB。调整时短暂平滑增益变化，避免跳变。静态补偿只能降低过载概率，无法保证瞬态或真峰值不超限。压缩器有启动时间，也不能保证峰值上限。

## 哪些技术需要额外开发

- **曲目或专辑响度统一**。先读取已有增益元数据，缺失时可按 [ITU-R BS.1770](https://www.itu.int/rec/R-REC-BS.1770-5-202311-I/en) 扫描响度和真峰值并缓存。专辑模式保留曲目间原有的音量关系。[BFX_DAMP](https://documentation.help/BASS_FX/BASS_BFX_DAMP.htm) 会动态改变增益，不能代替整曲响度分析。
- **耳机交叉馈送与声场宽度**。可用 [BASS_ChannelSetDSP](https://www.un4seen.com/doc/bass/BASS_ChannelSetDSP.html) 自行实现频率相关的左右声道混合，或对中置与侧向信号分别调节。需要检查单声道兼容性。Freeverb 的宽度只适用于混响部分。
- **耳机校正、卷积和真峰值限制**。耳机校正可先支持带中心频率、Q、增益的参数 EQ。任意脉冲响应卷积和带前瞻的真峰值限制需要额外 DSP，需测量 CPU、延迟以及歌词同步偏移。实时回调中避免分配内存、阻塞或访问 UI。

## 接入现有播放器

1. 在 `BassPlayerPlugin.cs` 的 `PreparedStream.SetEffects` 中管理各自独立的效果句柄。建议按前级、EQ 和架式滤波、动态压缩、空间效果、最终峰值保护的顺序处理。[BASS_ChannelSetFX](https://www.un4seen.com/doc/bass/BASS_ChannelSetFX.html) 优先级高的效果先执行，应显式设置不同优先级。
2. 将新增参数放进 `DecodeProfile`，默认值保持旁路。同步更新 `PlaybackResolver.cs` 的 `PreparedPlayback.ApplyResolvedProfile`，当前仅比较倍速和 EQ 增益，遗漏这一步会让单独调整新效果无法实时生效。
3. 保留全局、歌单、单曲继承及试听草稿。EQ 预设继续只保存曲线，避免切换音色时重置移调或动态压缩。取消试听、切歌和异常回滚都应验证效果句柄与参数恢复。
4. 主面板保留现有基本控件，新增功能可放入折叠的“高级音效”，提供整组旁路。对比音色时先匹配响度，再判断低频、齿音、声像和动态的变化。
