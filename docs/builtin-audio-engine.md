# LemonNeo 内置音频引擎

Desktop 和 Console 共享 `LemonNeo.Audio`。BASS 随宿主构建、初始化和释放，空插件目录也可导入和播放本地音乐。音源插件通过 `IPlaybackProvider` 返回文件或直连 HTTP 资源，系统媒体插件通过 `IPlaybackInteraction` 控制会话。插件不注册播放器，也不管理设备或原生句柄。

## 依赖与职责

| 项目 | 职责 |
| --- | --- |
| Core | 音源、音质、音频信息、播放配置与混音算法 |
| Abstractions | 音源提供、音质探测、系统媒体交互等插件契约 |
| Audio | 引用 Core、日志抽象和 Bass.Net。管理原生库、流、解码、效果、FFT 和设备 |
| Application | 直接使用 Audio。管理队列、音源发现、缓存、配置优先级、请求仲裁和快照 |
| Hosting | 将引擎注册为单例，提供日志、动态代理，负责宿主关闭与异步释放 |
| Desktop、Console | 通过播放会话操作音频，显示引擎、可扫描格式和设备信息 |

`AudioEngine` 与嵌套的 `PlaybackStream` 是随宿主同步编译的具体类型。只有下载字节回调 `IPlaybackDownloadSink` 需要由上层实现，以便缓存路径、索引和发布策略留在 Application。引擎不引用插件、配置存储或 UI。

## 生命周期

1. `PlaybackSessionService.InitializeAsync` 从 `LemonNeo.Application/AudioOutput` 读取输出设置并初始化引擎。Windows 使用无声解码设备，激活时打开真实输出。其他平台使用默认输出。原生初始化失败会记录错误，曲库与其他服务仍能启动。
2. `PlaybackResolver` 负责选源和缓存。每次 `PrepareAsync` 都在活动流锁外打开独立的源流和 tempo 流。HTTP 只转发本次播放下载的原始字节。缓存等待完整长度和音质测量结果，测量为空时可沿用音源报告的音质。已校验的缓存文件可使用 `.audio` 扩展名，文件夹扫描使用独立的保守列表 `AudioFormats.Extensions`。
3. 会话确认请求仍有效后应用混音配置并激活。恢复时先暂停激活，在锁外定位，再次检查请求所有权后恢复输出。流负责校验控制操作的目标，避免旧请求影响新曲目。详见[播放会话](playback.md)。
4. 设备切换成功后会话保存设置并按 `{Backend}/{DeviceId}` 刷新耳机校正。切换失败时引擎尝试恢复旧输出。音量由会话保存，淡化不会改变已保存音量。
5. 关闭时会话取消请求、等待清理并释放活动流。每次准备先释放原生流和下载回调，再释放缓存写入器。DI 最后异步释放引擎和原生设备。

## 扩展与验证

添加混音效果时，扩展 `DecodeProfile` 及其校验，在 `PlaybackStream.ApplyProfile` 的效果应用路径中实现，再添加 UI 和测试。无需修改插件契约。增加格式前，按[格式支持清单](bass-format-support-todo.md)验证实际解码能力。

`Directory.Build.targets` 按宿主 RID 复制原生库，未指定 RID 时包含所有随附平台。音频项目提供 `Bass.Net.dll` 和 `THIRD-PARTY.BASS.md`。`BassRuntime` 为托管绑定和直接 P/Invoke 安装解析器，从 `runtimes/<rid>/native/` 加载原生库。

- 运行 `dotnet test LemonNeo.slnx -c Release`。Windows x64 和 x86 下的原生测试使用无声设备，覆盖 PCM、淡化、独立流、FLAC 及本地 HTTP 下载转发。
- 使用 `dotnet publish src/LemonNeo.Console -c Release -r win-x64 --self-contained false -p:SkipHostPlugins=true` 发布到全新目录。运行 `players` 检查引擎状态，使用 `import-folder` 和 `play-playlist` 验证本地播放。
- 插件 API 已移除播放器注册和选择。旧解码器插件、旧插件包下的输出配置和旧设备校正键均不迁移。
