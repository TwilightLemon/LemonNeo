# Apple Music 原生登录与 Hi-Res 播放迁移设计

状态：已实现主要链路；真实 Apple 账号与 2FA 播放仍需手工冒烟  
参考仓库：[cheditx/apple-music-rust](https://github.com/cheditx/apple-music-rust)，提交 `5528b8746350bed31843595d70d91765cb5eb1b0`（0.2.5）  
目标工程：LemonNeo `feat/apple-music` 分支

## 结论

1. 上游的“原生登录”不是单个 SRP 请求。密码登录之前要先通过 ADI/SAP
   准备 Windows 与 Store 两套设备状态；密码校验通过后还要处理 2FA、取得
   PET，并通过 Windows 与 Android 渠道换取 Store 会话和
   `media-user-token`。这部分代码约 8.4k 行，其中 ADI/SAP 部分来自 AGPL
   项目 hiro，不宜直接逐行翻译进 LemonNeo 的 GPL 插件。
2. Hi-Res 不是直接拿到一个 ALAC URL。流程是 API 返回
   `extendedAssetUrls.enhancedHls`，从 master playlist 的
   `audio-alac-stereo-*-*` 组选择 rendition，下载 FairPlay 保护的 fMP4
   分片，用原生 FPS 取得内容密钥并按 `cbcs` 解密，最后才得到 ALAC fMP4。
3. LemonNeo 当前的 BASS 没有 ALAC 解码器，而且不能自行处理 FairPlay。
   因此不能只把加密 HLS URL 或解密后的 ALAC fMP4 交给 BASS。应由插件/
   伴生进程把 ALAC 解码成 PCM，再向 BASS 提供本地回环 HTTP WAV 流。
4. 推荐把上游的登录、密钥和播放栈作为独立 Rust 伴生进程复用；插件负责
   LemonNeo 接口、账号会话、启动和回收流程。不要复制上游 GUI，也不要
   把整个 Rust 工程迁成 C#。

## 一、上游原生登录的实际链路

### 1. 准备设备状态

入口是
[`provision::ensure_device_state`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-auth/src/provision.rs#L539-L562)。
它创建或读取：

- `auth_device.json`：GrandSlam / Windows 渠道的 ADI 设备状态；
- `store_device.json`：Store / Android 渠道的 ADI 设备状态。

准备过程包含 GSA lookup、设备 provisioning 会话、SAP 握手和证书签名。
这些不是 Apple 公开给第三方客户端的接口，源文件中也明确说明其
ADI/Anisette、SAP 和 provisioning tables 来自 hiro。

### 2. SRP 密码校验与 2FA

[`am-auth::SignIn`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-auth/src/lib.rs#L172-L560)
的行为是：

1. 用设备状态生成 `X-Apple-I-*` 验证头，向 GrandSlam 发送 SRP-6a
   `init` / `complete` plist 请求；密码本身不离开本机。
2. 如果得到 409 或双因素 `au`，返回 `PendingTwoFactor`，其中包含
   `identity_token`、验证 URL、是否已向可信设备推送以及 SMS 号码。
3. [`verify`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-auth/src/lib.rs#L523-L560)
   提交六位验证码，然后重新执行登录。
4. 成功后从 GSA 响应取得 DSID、PET 等字段，进入 `finish`。

LemonNeo 通过 `BeginPasswordSignInAsync` 提交邮箱和密码。如果伴生进程要求双重认证，
登录窗口会提示用户输入 6 位验证码，再通过 `ContinuePasswordSignInAsync` 完成登录。

### 3. 换取 Store 会话和 `media-user-token`

[`SignIn::finish`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-auth/src/lib.rs#L363-L520)
依次尝试：

- 用本次登录的 PET 建立 Windows Store 会话（MZFinance cookies）；
- 优先走 Android + PET 渠道取得 `media-user-token` 和 Android Store 会话；
- 失败时回退 Windows fast channel，再回退之前保存的 Store 会话。

换到的 Store 会话是后续 FPS 请求的凭证；没有它，账号能搜索和同步歌单，
但无法取得 Hi-Res 内容密钥。上游会话文件保存 `media-user-token`、Store 会话、
developer token 和设备标识，且**没有加密**。迁移到 LemonNeo 时，账号秘密应
进入 `ICredentialVault`，设备状态放在插件数据目录并限制访问。

另外，“原生登录”不等于完全不用网页代码：普通目录 API 和换取音乐 token 时
仍需要一个 developer token。上游通过读取 `music.apple.com` 当前前端 bundle
中的 JWT 获得它，见
[`auth.rs`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/auth.rs)。
LemonNeo 的 `WebPlayer` 已经做了相同的事，这一小段可以继续保留。

## 二、上游 Hi-Res 的获取、解密和解码

### 1. 选择 rendition

目录歌曲请求使用 `extend=extendedAssetUrls`，从
[`extendedAssetUrls.enhancedHls`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/client.rs#L377-L389)
取得 HLS master。master 中的组名就是质量依据
（[`manifest.rs`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/manifest.rs#L74-L128)）：

- 普通：`audio-stereo-256`
- Lossless：`audio-alac-stereo-44100-16` / `48000-24`
- Hi-Res：`audio-alac-stereo-96000-24` / `192000-24` 等
- 不支持所选质量时按可用质量降级，并报告实际值。

### 2. 解析媒体 playlist

选中的媒体 playlist 包含：

- `#EXT-X-MAP`：初始化分片，里面有 `enca` 样本描述、`tenc` 和 ALAC 参数；
- `#EXT-X-KEY`：`skd://...;c23` 一类的 FairPlay key URI；
- 若干 fMP4 媒体分片。

上游会解析 `moof/traf/trun/tfhd/senc/saiz` 等盒子，修正 init 的编码标识与总时长，
再把每个加密样本按 `cbcs` 解密并重写为明文分片，见
[`fetch.rs`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/fetch.rs#L68-L142)
和 [`decrypt_segment`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/fetch.rs#L264-L340)。

### 3. 取得 FairPlay 内容密钥

[`FpsKeySource::key`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/key_source.rs)
从会话读取 Store 会话与 Store 设备状态，再调用
[`am_auth::fps::fetch_content_key`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-auth/src/fps.rs#L125-L297)：

1. 根据 key URI 和设备证书构造 SPC；
2. 用 ADI/SAP 签名的 FPS 请求提交 `adamId`、`keyUri` 和 SPC；
3. 解析返回的 CKC，解开 AES 内容密钥和 IV。

密钥请求有离线/在线重试与节流处理。不能把账号 cookie 转发给媒体 CDN。

### 4. 送入解码器

[`open_stream`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/stream.rs#L694-L747)
把解密后的 fMP4 放进有界队列，由
[`AppleTrackSource`](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/track.rs#L39-L139)
交给 Symphonia。`FileTrackSource::read` 输出解码后的 PCM 字节，保留
16/24/32 位样本宽度和有关声道、采样率的信息。注意：`open_stream` 返回的是
**解密后的 fMP4**，PCM 在 `FileTrackSource` 被读取时才产生，不会由现有 API
直接以 HTTP 流暴露出来。

## 三、为什么不能直接交给现有 BASS

LemonNeo 当前随附并加载 BASS 与 BASSFLAC，见
[`AudioEngine`](../src/LemonNeo.Audio/AudioEngine.cs#L69-L79)
和 [`AudioFormats`](../src/LemonNeo.Audio/AudioFormats.cs)。
[已有记录](bass-format-support-todo.md#L17-L22)
也明确 Linux 没有 BASSALAC，仓库里没有 `bassalac.dll`。所以：

- 把原始 `enhancedHls` 给 BASS 不可行：既没有 ALAC，也没有 FairPlay；
- 只解密 fMP4 仍不可行：BASS 缺少可依赖的跨平台 ALAC/fMP4 解码路径；
- 不能为了这个来源改变 `AudioFormats`，那是本地文件扫描能力，不代表网络格式。

现有 [`HttpPlaybackSource`](../src/LemonNeo.Core/Playback/PlaybackModels.cs#L24-L33)
已经支持任意 HTTP(S) URL 和请求头，经 `BASS_StreamCreateURL` 打开，并启用
`BASS_SAMPLE_FLOAT | BASS_STREAM_DECODE`。当前链路还会应用 `BASS_FX` tempo，
所以“Hi-Res 可用”和“位完美输出”是两件事。首期可以保留现有播放管线，
保证 24 位/最高 192 kHz 的样本在交给 BASS 前不被重采样或降位；若要求位完美，
需要另立工作，绕过音量、均衡、tempo 和系统混音。

## 四、推荐接入方式

### 架构

```text
LemonNeo host
  └─ BASS_StreamCreateURL("http://127.0.0.1:<ephemeral>/...", WAV)
        │  仅回环 HTTP；带会话令牌
        ▼
AppleMusic 插件 ── stdio JSON-RPC ──► Rust 伴生进程
                                      ├─ ADI/SAP provisioning、SRP、2FA、Store 会话
                                      ├─ enhancedHls → FPS/CKC → 解密 → ALAC 解码为 PCM
                                      └─ 回环流服务：有界 PCM、WAV 头、Range/seek、回收
```

伴生进程是插件的实现细节，不启动上游的桌面窗口。它只通过插件与 LemonNeo 交互；
对宿主来说，Apple Music 插件仍是一个 `IPlaybackProvider`。把进程隔离出来同时
能隔离 AGPL 依赖，便于单独更新上游修复。实际实现中，回环 HTTP 服务就在伴生进程里，
插件负责启动、RPC、账号会话映射、流生命周期和向宿主登记播放源。

### 不直接把 fMP4 交给 BASS 时，网络流应使用 WAV/PCM

首选 WAV PCM，而不是在插件内再编码 FLAC：

- 不需要额外 FLAC 编码器，不会引入第二套位深转换或丢样本风险；
- 回环带宽足够（24-bit/192 kHz 立体声约 1.2 MB/s），FLAC 编码在这里没有收益；
- WAV 头可以声明真实采样率、声道、位深和总帧数，BASS 能报告并定位实际数据；
- 总时长可以从媒体 playlist 得到，`data` 大小可预先填写；若未知则不应承诺 seek。

桥接层应按 `FileTrackSource` 的原始样本格式输出；PCM 不经过插件自己的音量、
重采样或 DSP。BASS 收到 WAV 后仍按现有路径转成 float，这是当前引擎既有的
行为。实现时按 16/24/32 位输出实际格式即可，不应用浮点中间格式重编码后再声称
“原样”。

### 宿主的必要改动（已在本次接入中实现）

这三项已在本次接入中完成：

1. **可选的禁缓存标记。** [`PlaybackResolver`](../src/LemonNeo.Application/Playback/PlaybackResolver.cs#L97)
   只在 `AllowCaching` 为 true 时启动 `PlaybackAudioCache` 下载器。`HttpPlaybackSource.AllowCaching`
   默认 true，Apple Music 插件沿用该默认值，因此解码后的回环 WAV 也会进入宿主的播放缓存；
   播放器依旧把它当作直接音频源。
2. **回环地址绕过代理。**
   [`NetworkProxy.IsBypassed`](../src/LemonNeo.Infrastructure/Networking/NetworkProxy.cs#L47-L50)
   现在对 `Uri.IsLoopback` 直接返回 true，不受自定义代理的 `BypassProxyOnLocal`
   影响，保证 `127.0.0.1` / `[::1]` 不经过代理。
3. **可交互的密码登录契约。** 新增 `IPasswordAuthenticationProvider` 和账号页的
   `PasswordLoginWindow`，支持“邮箱+密码 → 待验证码 → 提交验证码”的两阶段状态机。
   密码、验证码只传给伴生进程，不写日志、不持久化。

不需要改 BASS 核心，也不需要新增 ALAC add-on。实现中回环 URL 的路径携带每个会话的
随机能力令牌，且只绑定回环地址；令牌不出现在查询串中，插件不记录完整 URL。

### 流服务的约束（由伴生进程实现）

- 只绑定 `127.0.0.1` 的临时端口，不监听 `0.0.0.0`；每个播放会话使用不可预测
  令牌或独立路径。
- 每个流有独立的关闭状态和活动计数。BASS 断开连接后读取线程退出，解码源和上游
  worker 随之释放；退出、切换账号和空闲回收会关闭入口并清理资源。
- 端到端使用有界队列；等待 socket 写入形成背压，最多预取少量分片，不把整首歌
  解码进内存。上游的 segment RAM cache 默认关闭或保持很小。
- 支持 `HEAD` 与单段 `Range`。seek 时把字节偏移换算成 PCM 帧，让伴生进程从对应
  HLS 分片重新打开并丢弃前置帧；不能简单把已有响应体跳到任意位置。
- 返回 `audio/wav`、正确的 `Content-Length`、`Accept-Ranges: bytes` 和
  `Cache-Control: no-store`。日志中只记录请求 ID、格式和字节数，不记录凭证。

## 五、替代方案与取舍

### A. Rust 伴生进程（推荐）

优点：复用上游已经过真实账号、Windows/Linux/macOS 和 Hi-Res 验证的逻辑；
登录、2FA、密钥、解密和 ALAC 解码无需重新验证；可以独立更新。
代价：新增 Rust 构建与按 RID 分发、进程间协议、错误映射和发布签名；需要履行
AGPL-3.0 的许可义务。上游的 `am-auth` 并非全部 MIT/Apache，直接复制或翻译同样
会触发这些义务。

### B. 把逻辑移植到 C#

实现量至少是 `am-auth`（约 8.4k 行）加相关 `am-fps`（约 1.9k 行）和
`am-applemusic` 中播放相关子集，还要处理 ADI 参数表、SRP/plist、2FA、SAP、
FairPlay SPC/CKC 和 fMP4 样本解密。协议随时间变化时需要持续追上游，回归成本高。
除非明确要求“运行时不能有第二个可执行文件”，不建议作为第一阶段方案。

### C. 只让原生登录用于取流，不迁移播放

仍然需要 ADI/SAP 和 FPS 才能取得解密内容；如果最终不进入 BASS 或在别处播放，
就绕开了目标。因此只有“确认 Bass 改成支持 ALAC 与 FairPlay”时才成立，而这不是
当前事实。

## 六、实施顺序与验收

### 阶段 1：宿主基础（已完成）

- 为 `HttpPlaybackSource` 增加禁缓存选项，并在 resolver/cache 路径贯通；
- 统一回环地址绕过代理；
- 设计并实现两阶段认证契约和账号页 UI。插件只保存非敏感状态，
  待验证码会话放伴生进程内存。

### 阶段 2：伴生进程（已完成，真实账号待验）

- 定义窄 RPC：`beginLogin`、`verifyLogin`、`signOut`、`sessionStatus`、
  `openStream`、`closeStream`。
- 复用 `am-auth` 的 provisioning、`SignIn`、`am-applemusic` 的会话/密钥/
  `AppleTrackSource`，输出明确的声道、采样率、位深、总帧数和 PCM 块。
- 不让伴生进程接触 LemonNeo 的 UI 或 BASS；日志脱敏；启动时复用已保存会话。
- 固定上游提交并记录在依赖清单中；为 helper 提供 AGPL 源码与构建说明。

### 阶段 3：插件播放源与回环服务（已完成）

- Apple Music 插件实现 `IPlaybackProvider`，只解析 Apple catalog song id，
  选择 Hi-Res/Lossless 的 ALAC rendition；没有 Hi-Res 时报告实际降级质量。
- 回环 WAV 服务在伴生进程中按第四节约束实现，并接上插件生命周期和账号切换。
- `ResolvePlaybackAsync` 只在流已准备好后返回 `HttpPlaybackSource`，不要返回
  需要 BASS 再次请求 Apple 的 URL。

### 阶段 4：测试（部分完成）

- 已完成：伴生进程的 WAV 头、位深/采样率、Range、质量映射、RPC 冒烟测试；
  真实通过 LemonNeo/BASS 打开 24-bit/192 kHz 回环 WAV 并验证 seek；
  `AllowCaching=false` 的瞬时流不落盘测试和回环绕过代理的宿主测试。
- 待完成：用 Apple 真实分段 fixture 验证解密和 ALAC 字节、背压/取消/空闲回收、
  切歌和代理开启时的完整 BASS 播放。
- 真账号手工冒烟：密码错误、可信设备 2FA、SMS 2FA、登录恢复、退出；
  普通/无损/Hi-Res 各一首，24/96 与 24/192 的实际参数，暂停/恢复、前后 seek、
  自动下一首、断网与重连。
- 检查进程退出后没有残留端口、子进程、临时音频和明文日志。

验收标准不是“能返回一个 m3u8 URL”，而是：在开启自定义代理的情况下，
LemonNeo 能用自己的原生登录会话打开 Apple Music 歌曲，BASS 显示实际
ALAC 对应的采样率/位深，播放、暂停、seek 和切歌可用，且整个过程中插件本身不会
额外把解密后的音频写入缓存或临时文件。由宿主负责持久缓存，具体规则见
[流式保真方案](audio-cache-export-encoding.md)。

## 七、当前实现与剩余验证

已确定采用 Rust 伴生进程，接受其 AGPL-3.0 许可要求；首期保留现有 float/tempo
播放管线，不宣称位完美。回环 PCM 通过 WAV 传输，宿主对符合条件的整数 PCM
采用流式 FLAC 缓存。

代码入口：

- 独立仓库 [lemonneo-apple-music-bridge](https://github.com/TwilightLemon/lemonneo-apple-music-bridge)：
  RPC、原生登录、会话、FPS/ALAC 复用和回环 WAV 服务；主仓库只保留
  `build/AppleMusicBridge.targets`，在 MSBuild 中按 RID 下载、校验并复制 helper；
- `plugins/LemonNeo.Plugin.AppleMusic/Protocol/NativeBridge.cs`：启动进程、RPC 和错误映射；
- `plugins/LemonNeo.Plugin.AppleMusic/Playback/AppleMusicPlaybackProvider.cs`：`IPlaybackProvider`，只接受
  `catalog-song-id`；
- `src/LemonNeo.Abstractions/Providers/PasswordAuthentication.cs` 和
  `PasswordLoginWindow.axaml`：两阶段密码登录；
- `docs/plugins.md`、`plugins/LemonNeo.Plugin.AppleMusic/THIRD-PARTY.md` 和
  helper 仓库的 README：使用说明、构建和许可证。

普通 `dotnet build` / `dotnet publish` 会由 `build/AppleMusicBridge.targets` 按目标 RID
下载并校验固定版本的 helper，不需要 pwsh 或 Rust；可用
`-p:AppleMusicBridgeSkipDownload=true` 跳过。没有 helper 时，密码登录按钮不出现，网页登录、
搜索和歌单同步仍可用。仍需真实 Apple 账号验证登录、2FA、Hi-Res 实际参数、播放/暂停/
seek/切歌和退出清理；在此之前不应把真实账号播放标为“已实测通过”。
