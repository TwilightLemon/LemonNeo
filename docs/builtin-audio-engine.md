# LemonNeo 内置音频引擎

Desktop 使用 `LemonNeo.Audio`。BASS 随宿主构建、初始化和释放，空插件目录也可导入和播放本地音乐。音源插件通过 `IPlaybackProvider` 返回文件或直连 HTTP 资源，系统媒体插件通过 `IPlaybackInteraction` 控制会话。插件不注册播放器，也不管理设备或原生句柄。

## 依赖与职责

| 项目 | 职责 |
| --- | --- |
| Core | 音源、音质、音频信息、播放配置与混音算法 |
| Abstractions | 音源提供、音质探测、系统媒体交互等插件契约 |
| Audio | 引用 Core、日志抽象和 Bass.Net。管理原生库、流、解码、效果、FFT 和设备 |
| Application | 直接使用 Audio。管理队列、音源发现、缓存、配置优先级、请求仲裁和快照 |
| Hosting | 将引擎注册为单例，提供日志、动态代理，负责宿主关闭与异步释放 |
| Desktop | 通过播放会话操作音频，显示引擎、可扫描格式和设备信息 |

`AudioEngine` 与嵌套的 `PlaybackStream` 是随宿主同步编译的具体类型。只有下载字节回调 `IPlaybackDownloadSink` 需要由上层实现，以便缓存路径、索引和发布策略留在 Application。引擎不引用插件、配置存储或 UI。

缓存和导出使用独立编码流处理符合条件的 PCM WAV，不经过播放效果。详见[流式保真方案](audio-cache-export-encoding.md)。

## 生命周期

1. `PlaybackSessionService.InitializeAsync` 从 `LemonNeo.Application/AudioOutput` 读取输出设置并初始化引擎。各平台都先初始化无声解码设备，激活时才打开真实输出。Windows 可选默认 BASS、WASAPI 或 ASIO，macOS 和 Linux 使用默认 BASS。原生初始化失败会记录错误，曲库与其他服务仍能启动。
2. `PlaybackResolver` 负责选源和缓存。每次 `PrepareAsync` 都在活动流锁外打开独立的源流和 tempo 流。HTTP 只转发本次播放下载的原始字节。缓存等待完整长度和音质测量结果，测量为空时可沿用音源报告的音质。已校验的缓存文件可使用 `.audio` 扩展名，文件夹扫描使用独立的保守列表 `AudioFormats.Extensions`。
3. 会话确认请求仍有效后应用混音配置并激活。恢复时先暂停激活，在锁外定位，再次检查请求所有权后恢复输出。流负责校验控制操作的目标，避免旧请求影响新曲目。详见[播放会话](playback.md)。
4. 设备切换成功后会话保存设置并按 `{Backend}/{DeviceId}` 刷新耳机校正。切换失败时引擎尝试恢复旧输出。音量由会话保存，淡化不会改变已保存音量。
5. 关闭时会话取消请求、等待清理并释放活动流。每次准备先释放原生流和下载回调，再释放缓存写入器。DI 最后异步释放引擎和原生设备。

## 无缝播放

在「工具与信息 → 音频与输出」切换「无缝播放」，对应 `PlaybackPreferences.GaplessPlayback`，默认开启。关闭后撤销预加载，歌曲结束时按常规流程切换。「快速淡入淡出」独立控制手动操作。自动衔接不叠加两首歌，也不会裁剪录音中的静音或修复编码器填充。

- 会话按倍速换算剩余播放时间。剩余 30 秒时冻结本次自动切歌的候选顺序，开始查找本地文件和符合音质、音源偏好的缓存。剩余 15 秒时允许请求音源和元数据，可能提前消耗网络流量。剩余 5 秒内为下一首应用其播放配置并加入原生队列。短曲直接进入适用阶段。无效音源按原顺序跳过，预加载期间不移动当前队列游标。
- `BassOutput` 在连续播放期间复用设备与 [BASSmix 队列](https://www.un4seen.com/doc/bassmix/BASS_Mixer_StreamCreate.html)。各曲目保留独立的解码、倍速和效果链，混音器把不同采样率的输入转换到同一输出格式。默认输出使用 BASS 播放缓冲，WASAPI 和 ASIO 在入队前为后继流单独预填 PCM。输入关闭起始渐变，并允许一次取样跨越曲目边界。
- 原生队列负责采样衔接。控制层观察扣除输出延迟后的下一首播放位置，抵达边界后才提交新的请求、曲目信息和时间轴，保持播放状态。歌词和系统媒体控件复用现有通知。没有可靠时长、准备太晚或无法入队时，由原有结束检测接管。
- 拖动进度条时，若队列、选源条件和候选仍有效，会话会复用进行中的请求、已准备的解码流或正在排队的音频。尚未开始混音的下一首保留原有 PCM 缓冲。若混音器已经读过下一首的开头，引擎会清空旧输出，尝试将下一首定位到开头并重新入队。音源已过期或无法回到开头时才重新准备。
- 停止、关闭无缝播放、切换输出或修改队列会撤销旧候选。手动切到同一候选时可复用正在准备或可回到开头的流。

## 扩展与验证

添加混音效果时，扩展 `DecodeProfile` 及其校验，在 `PlaybackStream.ApplyProfile` 的效果应用路径中实现，再添加 UI 和测试。无需修改插件契约。增加格式前，按[格式支持清单](bass-format-support-todo.md)验证实际解码能力。

`Directory.Build.targets` 按宿主 RID 复制原生库，未指定 RID 时包含所有随附平台。音频项目提供 `Bass.Net.dll` 和 `THIRD-PARTY.BASS.md`。`BassRuntime` 为托管绑定和直接 P/Invoke 安装解析器，从 `runtimes/<rid>/native/` 加载原生库。

- 运行 `dotnet test LemonNeo.slnx -c Release`。随附 BASSmix 的平台用无声设备验证逐采样衔接、延迟补偿、撤销、变采样率、拖动定位、淡化、独立流、FLAC 及本地 HTTP 下载转发。
- 使用 `dotnet publish src/LemonNeo.Desktop -c Release -r win-x64 --self-contained false -p:SkipHostPlugins=true` 发布到全新目录。启动桌面端，导入本地文件夹并播放曲目。
- 插件 API 已移除播放器注册和选择。旧解码器插件、旧插件包下的输出配置和旧设备校正键均不迁移。
