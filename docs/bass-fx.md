# Lemon Neo 混音器与 BASS FX

## 使用混音器

顶部的“效果器”总开关默认开启，适用于所有歌曲。关闭后按 1× 播放，暂停应用 EQ、前级增益、声场宽度、交叉馈送、动态压缩和耳机校正，音量与频谱显示保持正常。再次开启会恢复当前歌曲和输出设备的配置。点击“完成”保存开关状态，取消或关闭窗口则还原。

倍速、EQ、增益与音效共用全局、歌单和单曲三种范围。更具体的设置优先。修改会立即试听，点击“完成”写入设置，取消或关闭窗口会撤回本次修改。预设只保存 EQ 曲线。

- **参数 EQ**。从 15 段 EQ 首次切换时复制非零频段，平直曲线从一个 1 kHz 控制点开始。支持 1–24 段峰值、低架或高架滤波，左右拖动改变频率，上下拖动改变增益。可独立输入频率、增益和 Q 值。切回 15 段时保留参数 EQ 的编辑结果。
- **自动补偿**。默认开启。根据当前采样率计算耳机校正与 EQ 的叠加响应，并为超过 100% 的声场宽度预留增益。导入文件建议的前级与计算值取更保守的一项，避免重复扣减。关闭自动补偿后，手动前级可调范围为 −30 至 +12 dB，会与文件前级叠加。自动补偿无法保证所有瞬态都不削波。
- **声场宽度与交叉馈送**。只作用于双声道。宽度 100% 为原始立体声，0% 为单声道，最高 150%。交叉馈送对左右声道的差分信号做低通处理，让另一侧耳机听到少量带相位延迟的低频。居中信号不受影响。
- **动态压缩**。默认关闭。轻度与夜间两档使用 BASS FX 的 COMPRESSOR2 降低响亮段落的电平，不附加补偿增益。与原始声音比较时可适当调整音量。
- **耳机校正**。在选定输出后导入 AutoEq 的 ParametricEQ 文本。校正按播放器、输出后端和所选设备 ID 保存，独立于曲目和歌单。“系统默认”共用一个配置，切换系统的默认硬件不会自动分配新的校正。要分别保存，请在播放器中选择具体设备。

### AutoEq 导入示例

支持 UTF 文本中的 PK、LSC、HSC 及带 Q 的 LS、HS，至多 24 个启用的滤波器。忽略关闭的滤波器、空行和以 # 开始的注释。遇到无法解析的指令时拒绝整个文件并保留原有配置。以下仅为格式示例。

```text
Preamp: -3.5 dB
Filter 1: ON LSC Fc 105 Hz Gain 3 dB Q 0.71
Filter 2: ON PK Fc 2300 Hz Gain -2 dB Q 1.4
Filter 3: ON HSC Fc 8500 Hz Gain 1 dB Q 0.71
```

校正强度按比例缩放每段增益和导入的前级。曲线上的实线表示用户 EQ，虚线表示叠加耳机校正后的响应，两条线都不包含整体前级、声场或动态处理。

## 播放链

BASS FX tempo 流提供浮点 PCM。[BASS_ChannelSetDSP](https://www.un4seen.com/doc/bass/BASS_ChannelSetDSP.html) 在优先级 10 执行前级、耳机校正、用户 EQ、声场宽度和交叉馈送。优先级 0 的压缩器随后处理信号。滤波与绘图采用同一组双精度系数，计算参考 [W3C Audio EQ Cookbook](https://www.w3.org/TR/audio-eq-cookbook/)。滤波器在音频回调之外创建，播放中换曲线时用 10 ms 交叉淡化过渡。

### Windows 输出与预缓冲

WASAPI 和 ASIO 使用独立线程读取经过倍速与混音处理的浮点 PCM，每次约 10 ms，预存约 150 ms 到 [BASS 推送流](https://www.un4seen.com/doc/bass/BASS_StreamPutData.html)。设备线程直接从原生队列取数。默认 BASS 输出沿用内置播放缓冲。混音参数修改会在已排队的音频播完后听到，音量和静音在队列出口处理。

播放进度按设备延迟校正后的消费位置换算到原曲时间。队列保留各块的原曲位置，因此改变倍速后，旧数据仍按原有速度计时。频谱从输出混音器读取，播放栏、混音器及动态背景在 12 ms 内共用一次 FFT。暂停保留队列，跳转清空队列及混音器历史，曲尾等待剩余数据播完。

日志中的 `PCM buffer below 30 ms` 会记录低余量和空队列次数、最长解码耗时及最长补充间隔。空队列代表断音风险，设备缓冲可能仍有存量。网络暂时无数据时会继续重试。原生回归测试使用 BASS 无声设备，运行 `dotnet test tests/LemonNeo.Plugin.Bass.Tests -c Release` 即可在 Windows x64 或 x86 验证。

## 早期 BASS FX 扩展实验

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

## 后续方向

可选的曲目或专辑响度统一需要额外分析。可以先读取已有增益元数据，缺失时按 [ITU-R BS.1770](https://www.itu.int/rec/R-REC-BS.1770-5-202311-I/en) 扫描响度与真峰值并缓存。真峰值限制器还需考虑过采样、前瞻延迟与歌词同步。
