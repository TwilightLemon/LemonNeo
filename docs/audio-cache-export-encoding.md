# 播放缓存与歌曲导出的流式保真方案

播放缓存和歌曲导出共用流式 WAV 编码器。缓存容量、清理与历史文件迁移不在本次范围内。

**导出直接从选中的源读取，边读边生成目标文件。** 本地文件、已完成的缓存和 HTTP 响应都可以作为输入。符合条件的 PCM WAV 编码为 FLAC，其余已支持格式直接复制。成功路径只创建一份音频临时文件，无需先把 WAV 写入缓存，也无需比较文件大小。

## 处理范围

| 输入 | 处理 |
|---|---|
| 16 或 24 位、单声道或双声道的整数 PCM WAV | 使用 FLAC 级别 5，保留采样率、有效位深、声道顺序和全部样本 |
| 浮点、32 位、压缩编码或布局不明确的 WAV | 保留 WAV，避免精度损失 |
| FLAC、MP3、Ogg 等其他格式 | 沿用现有复制流程，不重新编码 |

按文件内容识别 WAV，兼容无扩展名的回环 URL 和 `.audio` 缓存。解析 RIFF/WAVE 的 `fmt ` 和 `data` 块，核对 PCM 类型、有效位数、帧对齐和长度。扩展格式仅在能确认上述条件时转换。截断或下载不完整的文件不得发布。

保真以收到的 PCM 样本为准。转成 FLAC 无法恢复上游已丢失的信息，也不会自动保留 WAV 专用附加块。遇到需要保留但无法映射的附加信息时沿用原件。

## 单首导出

```text
选源 → 打开只读输入 → 探测文件头
                       ↓
              分块编码或原编码复制
                       ↓
               关闭音频 .part
                       ↓
           按选项写标签、封面和独立 LRC
                       ↓
              最终校验 → 改名发布
```

### 1. 选源和读取

沿用 [TrackExportService.ExportAsync](../src/LemonNeo.Application/Library/TrackExportService.cs) 单首入口和[现有导出设置](../src/LemonNeo.Desktop/Config/TrackExportPreferences.cs)。由 `OpenAsync` 获取输入流，`TransferAsync` 分块处理数据，单首任务负责关闭流和清理临时文件。

| 已选来源 | 读取方式 | 具体例子 |
|---|---|---|
| 本地文件 | 只读打开原文件，直接生成导出副本 | 本地 24 位 PCM WAV → 导出 FLAC，原 WAV 保留 |
| 已发布的缓存 | 通过现有缓存完整性检查后只读打开 | 已有 FLAC → 复制并写标签，旧 PCM WAV → 直接转 FLAC |
| 直连 HTTP，含回环 URL | 沿用请求头、超时和 `ResponseHeadersRead`，顺序读取响应体 | PCM WAV → 边收边编码，MP3 → 边收边复制 |

- 首版保持 [现有选源优先级](../src/LemonNeo.Application/Playback/PlaybackSourceDiscoveryService.cs)。绑定本地文件优先，导出当前启用 `PreferCachedResources`，低档缓存可能优先于在线高档源。保真针对选中的输入，不保证取得最高音质。严格音质要求应另行定义。
- 仅读已完成的缓存，不读播放中的 `.part`。未命中时导出自行打开源，不强制创建播放缓存。若恰好正在播放同一首，可能出现第二次请求。首版不共享未完成的下载，避免切歌或取消一方影响另一方。
- 本地源和缓存均不做硬链接，不原地写标签。输出目录与原文件目录相同时也必须避让重名。

### 2. 一次读取生成音频

在目标目录创建唯一的 `.part`。导出任务主动读取一块、处理一块，再读下一块。编码或磁盘较慢时可以等，无需播放回调所需的队列，也不应因处理慢而丢弃音频。每首歌独立持有编码器和缓冲区，内存占用不随曲长增加。

1. **探测**。保留有上限的文件头前缀。复用 `DetectExtension` 识别已有格式，对 WAV 继续解析到数据块。只有能确认数据边界和总帧数时才进入编码。合法但不适合转换的 WAV 连同已读前缀完整复制。无法识别的文件仍报错。
2. **编码或复制**。编码时仅传入 PCM 数据，拼齐跨块的声道帧，增量计算原始整数样本摘要。复制时先写前缀，再写后续输入，保证每个字节只写一次。已压缩格式不需要启动音频引擎。
3. **结束读取**。拒绝 HTTP 206 或带 `Content-Range` 的部分响应。若有预期长度，用实收的输入字节数核对，不能用 FLAC 文件大小核对。HTTP 未提供长度时要求正常 EOF，转码还须与 WAV 声明的数据长度和总帧数一致。检查编码器正常结束，关闭文件句柄后再写标签。

### 3. 元数据、校验与发布

- **标签和封面**。按实际格式调用现有 TagLibSharp 写入逻辑，沿用歌曲标题、艺人、专辑及封面。临时路径以 `.part` 结尾，显式传入 `taglib/flac` 等格式。关闭标签选项时不修改复制来的原标签。保留独立 LRC 选项和用户选择的歌词来源。文件名编号仅表示导出顺序。
- **最终校验**。新编码的 FLAC 在写完标签后回读一次，核对采样率、位深、声道、总帧数和还原后的 PCM 摘要，避免标签前后各做一次全曲回读。直接复制的文件在写标签前核对复制长度，写标签后检查可重新打开。关闭标签的直接复制保持字节一致。
- **发布**。最后一次检查取消，再沿用 `Publish` 的重名避让、音频与 LRC 同名和失败回滚。两个文件分步改名，发布过程中不插入取消点。只有发布成功才报告完成。清理仅限本次任务的临时文件，已导出的歌曲保持不变。

### 4. 失败与重试

| 情况 | 行为 |
|---|---|
| 开始消耗 PCM 前发现编码器不可用 | 按完整 WAV 复制并提示已保留原格式 |
| 编码或样本校验失败，输入可回读 | 删除失败产物，将同一只读输入回到起点，复制一次完整 WAV，重新按 WAV 写标签并提示回退 |
| 编码或样本校验失败，HTTP 输入已消费且无法回读 | 本首失败，清理临时文件。重试时重新选源并从头开始，不自动重复下载或拼接残缺 WAV |
| 中途断流、长度不符、磁盘已满、标签保存异常 | 本首失败并报告具体阶段，不把损坏或未写完的副本发布为成品 |
| 歌词或封面缺失、格式不支持标签 | 沿用现有警告，保留可用音频 |
| 用户取消 | 停止读取和编码，清理本次临时文件，不触发重试或 WAV 回退 |

本地或缓存输入若需支持回退，应保持原文件句柄到校验结束，避免期间文件被替换。HTTP 流式导出放弃了失败后必然保留 WAV 的保证。正常路径只请求一次音频，也不会同时保存完整 WAV 和 FLAC。

### 5. 进度与取消

[MainWindow.ExportTracksAsync](../src/LemonNeo.Desktop/Views/Shell/MainWindow.axaml.cs) 按顺序导出。单首失败后继续，结束时汇总缺少的歌词、封面、不支持的标签、WAV 回退及失败信息。取消或关闭[进度窗口](../src/LemonNeo.Desktop/Views/Library/TrackExportProgressWindow.axaml)会取消当前任务和剩余歌曲，已成功发布的文件保留。进度窗口不阻塞播放器。

- `IProgress<TrackExportProgress>` 报告当前阶段和可选完成比例。复制和编码统计输入字节，校验统计还原的 PCM 字节。总量未知时显示不确定进度。下载和编码同步发生，只计算一次。
- 窗口每 80 ms 读取一次最新进度，展示标题、艺人、曲目序号、阶段和阶段百分比。`TrackExportResult` 返回正式输出路径、是否回退 WAV 和元数据警告。

## 与流式缓存共用的部分

[LemonNeo.Audio](../src/LemonNeo.Audio) 提供增量 WAV 探测、PCM 分块编码和回读校验。Application 分别处理缓存索引、网络读取、导出标签与发布。两边共用实现，每次操作使用独立状态。按现有 RID 规则补充 [BASSenc 和 BASSenc_FLAC](https://www.un4seen.com/bass.html)，在 [BassRuntime](../src/LemonNeo.Audio/Bass/BassRuntime.cs) 注册，复用已有 Bass.Net 和 BASSFLAC。

- 编码使用 [独立虚拟解码流](https://www.un4seen.com/doc/bass/BASS_StreamCreate.html) 和 [BASS_Encode_Write](https://www.un4seen.com/doc/bassenc/BASS_Encode_Write.html)。[FLAC 编码器](https://www.un4seen.com/doc/bassenc_flac/BASS_Encode_FLAC_StartFile.html) 使用 `-5 -V`，显式设置原位深，`--until` 传每声道总帧数。避开播放音量、EQ、倍速、抖动和重采样。
- 播放缓存遵守 `AllowCaching`。[回调](../src/LemonNeo.Audio/Bass/BassDownloadForwarder.cs) 的缓冲区会复用，待编码字节需复制到有上限的队列，后台按顺序处理。队列满或流式编码中途失败时放弃本次缓存，播放继续。其他格式沿用原有写入。
- [PlaybackAudioCache](../src/LemonNeo.Application/PlaybackAudioCache.cs) 仍需等待 EOF、正的预期长度、实收长度匹配、音质就绪和编码校验完成。长度与音质可能晚于 EOF。按最终文件更新扩展名、长度、SHA-256 和实际码率，沿用 v1 索引和原音质档位。旧缓存继续可读。

## 验证

- [音频测试](../tests/LemonNeo.Audio.Tests/WaveFileWriterTests.cs) 覆盖 24 位单声道、RIFF 填充字节、分块、扩展 WAV 格式和不可压缩输入。
- [应用层测试](../tests/LemonNeo.Application.Tests/PlaybackResolverTests.cs) 覆盖回环 WAV 缓存与回放、缓存优先导出、长度信息晚到、无 Content-Length 的响应、截断、取消和写入标签。[歌词导出测试](../tests/LemonNeo.Application.Tests/LyricsSearchTests.cs) 保留用户指定的歌词来源。
- [窗口测试](../tests/LemonNeo.Desktop.Tests/TrackExportProgressTests.cs) 覆盖阶段进度、长标题、切换歌曲和取消。

Windows x64 独立实验使用仓库中的 BASS、BASSFLAC 和 Bass.Net，配合 BASSenc 2.4.17.0、BASSenc_FLAC 2.4.5.0。三组 10 秒双声道合成信号（16 位 / 44.1 kHz、24 位 / 96 kHz、24 位 / 192 kHz）转换后均逐样本一致。macOS 和 Linux 仍需原生运行验证。
