<div align=center>
<img src="https://github.com/TwilightLemon/LemonNeo/blob/main/src/LemonNeo.Desktop/Resources/Icons/App.ico?raw=true" width="128" height="128"/>

# Lemon Neo (预览版)
一款跨平台音乐播放器，把你喜欢的音乐汇聚在一起。  
✨ *保持简单与精致* ✨

[<img src="https://img.shields.io/badge/license-GPL%203.0-yellow"/>](LICENSE)
![C#](https://img.shields.io/badge/lang-C%23-orange)
![Avalonia UI](https://img.shields.io/badge/UI-Avalonia%20UI-b33bb3)
![GitHub Repo stars](https://img.shields.io/github/stars/TwilightLemon/LemonNeo)

[English](README.md) | 简体中文

</div>

![overview](https://github.com/TwilightLemon/Data/blob/master/lemonneo/overview.webp?raw=true)
![playback](https://github.com/TwilightLemon/Data/blob/master/lemonneo/playback.webp?raw=true)
![lightmode](https://github.com/TwilightLemon/Data/blob/master/lemonneo/lightmode.webp?raw=true)
---

## 简介

Lemon Neo 把你的音乐汇集到一个音乐库中。你可以导入本地文件、登录已经在用的在线服务，并让歌单、播放队列、歌词和封面都保存在自己的电脑上——不会被任何一个服务商锁定。

Lemon Neo 内置 BASS 音频引擎，可直接播放本地音乐。音源、歌词、元数据、账号登录和系统集成由插件提供。

Lemon Neo 是遵循 GPL-3.0 的自由软件，目前处于预览阶段——难免有粗糙之处，行为也可能发生变化。

## 环境要求

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) 或更高版本。
- Windows 10 或更高版本、macOS 13 或更高版本。

注：由于 Avalonia UI 在 Linux 上缺乏音频输出和窗口行为支持，目前尚不支持 Linux。

## 构建与运行

```sh
git clone --recursive https://github.com/TwilightLemon/LemonNeo.git
cd LemonNeo

dotnet build LemonNeo.slnx

# 桌面版
dotnet run --project src/LemonNeo.Desktop
```

插件会自动部署到主程序的 `plugins/` 目录；如需构建不带插件的主程序，请传入 `-p:SkipHostPlugins=true`。

## 应用更新

桌面端启动完成后会在后台检查本仓库最新的 GitHub 正式 Release，发现新版本时显示可关闭的提示，点击即可前往发布页下载，然后手动安装 ZIP 或 DMG 包。在「设置 → 通用 → 应用更新」中可以查看当前版本、手动检查更新或关闭启动检查。检查沿用应用的网络和代理设置，网络异常不会中断启动或播放。不推送预发布版本；预发布构建可以升级到相同版本号的正式版。

发布包的程序版本由现有打包工作流根据 `v*` 标签写入；本地构建时请同步维护 `LemonNeo.Desktop.csproj` 中的 `<Version>`。

## 功能特性

### 跨平台

在 Windows 和 macOS 上拥有相同的应用、音乐库和功能：

- **该原生处即原生**——窗口边框、快捷键和侧边栏样式遵循各平台习惯；关闭窗口后，音乐仍会通过托盘图标（Windows）或 Dock 菜单（macOS）继续播放。
- **系统媒体集成**——两个平台都支持硬件媒体键、系统媒体控制和系统"正在播放"面板（Windows 使用 SMTC，macOS 使用 Now Playing）。
- **行为原生的桌面歌词**——浮动歌词窗口在 Windows 上不会抢占焦点，在 macOS 上会跟随每个 Space（包括全屏应用）一起切换。
- **其余部分完全一致**——主题、取自封面的配色、动态网格背景、音频可视化以及全屏歌词页在两个平台上表现相同。

### 可插拔的服务

无需安装插件即可导入文件夹并播放本地音乐。将插件文件夹放入 `plugins/` 即可接入在线服务或系统媒体控制，移除相应文件夹即可卸载。应用会跳过不兼容或启动失败的插件并报告原因。

→ 能力说明与开发指南：[docs/plugins.md](docs/plugins.md)

### 音乐推荐

在「账号」登录后，进入「音乐库」，在「为你推荐」旁选择音乐平台。Lemon Neo 会记住你的选择，切换平台不会打断当前播放。

点击「每日推荐」查看完整列表，也可直接点击播放按钮。「私人 FM」会在切歌或播完时自动补充歌曲，点击播放栏的「FM」可恢复原有播放模式。

播放栏右侧的「收藏到歌单」列出本地歌单和已关联的在线歌单。✓ 表示已包含这首歌，点击可移出。点击未勾选的歌单可加入。打开「更多歌单…」可勾选多个目标，再点「加入」。首次选择已登录账号的自建歌单或「我喜欢」时，会自动关联到音乐库。

在选择器中点击歌单右侧的 ♥ 可设置快捷收藏目标。播放栏红心只修改该目标。可以选择酷狗、网易云或 QQ 音乐的「我喜欢」，也可以选择 Apple Music 的「喜爱歌曲」。平台端的改动通过普通歌单同步拉回，不影响独立的本地歌单。

已关联的自建在线歌单支持改名、修改简介、加歌、移歌和删除。「我喜欢」仅支持加歌和移歌。在线歌单只能在末尾追加，已有歌曲会跳过。跨平台加入时，Lemon Neo 先查找该平台的录音 ID，缺少 ID 时尝试高置信度匹配。某个平台匹配失败不影响其他目标。

「账号」中的「上报听歌记录」默认关闭，可按账号开启。只有实际提供音频的平台会收到开启后开始的收听记录。本地文件、缓存和预加载不会上报。酷狗记录播放时间和次数，网易云和 QQ 音乐接收实际收听时长。

酷狗和网易云私人 FM 的「不喜欢」会向电台反馈并切歌。QQ 音乐暂不支持该反馈，按钮置灰。普通切歌和取消红心都不会发送这条反馈。在线搜索仍可通过顶部搜索框使用。

### 歌手页面

从搜索结果或歌曲署名进入歌手页，查看推荐歌曲和推荐专辑。平台提供简介时，可在页面底部展开「歌手简介」。
歌曲和专辑可分别切换「最热」「最新」，选择「查看全部」继续浏览。如果平台没有专辑热度榜，插件可以按各张专辑收录的热门歌曲数量排序。

歌手的完整列表、在线搜索结果和发现详情在滚动到底部时自动加载下一页。不同平台独立翻页。固定推荐列表由插件决定是否分批展示。
筛选只查找已加载的歌曲，播放和导入为歌单使用当前显示的歌曲。

如果当前平台缺少某首歌，点击右上角的平台名称，根据歌手名称、头像和平台选择对应歌手。返回后可继续浏览原列表。
平台收录数包含不同版本，也可能包含当前账号无法播放的歌曲。播放时仍按多音源设置查找同一录音。

### 多音源播放

一首曲目并不绑定于某一个服务：它带有自身标识，以及已匹配到的外部 ID（ISRC，或按服务区分的 ID，例如 `netease`、`qqmusic`、`spotify`）。按下播放时：

1. 若存在**本地文件**，则优先使用。
2. 播放器按音质偏好检查缓存和匹配的音源。开启「优先使用已缓存资源」后，会先检查所有可用音质的缓存。
3. 播放器实际打开音频流，跳过失效链接。如果平台返回较低音质，播放器会暂存结果，轮到对应音质时再尝试。
4. 已知标识都找不到可用音源时，播放器可通过元数据匹配扩展标识后重试。

各平台插件自行处理授权。某个平台无法提供音频时，播放器仍会尝试同一录音的其他音源。

播放详情面板会显示实际使用的音源、解码器、音质和缓存状态。

**无缝播放**默认开启。Lemon Neo 会预加载下一首，在线歌曲可能提前使用流量。可在「工具与信息 → 音频与输出」中关闭。

### 跨命名空间的元数据匹配

元数据不绑定于曲目来自哪个服务：

- 整张歌单和选中曲目都可批量匹配。跳过已关联的平台，默认用所选平台中置信度最高的候选预览元数据。
- 各平台的外部 ID 独立选择。仅当最佳候选置信度高于 80% 时才预选，保存前可以改选其他结果或不采用。
- 歌名和歌手齐全时只补缺，否则建议用最佳候选的非空字段替换原信息。本地文件保留原始时长。

### 高度可定制

- **外观**——浅色、深色或跟随系统；使用强调色板或从曲目封面提取的配色；网格背景和可视化可用预设调节或直接关闭；提供减少动效选项。
- **本地音乐**——从音频标签读取歌名、歌手和专辑。缺少歌名时显示完整文件名（不含扩展名），缺少歌手时留空。在线匹配可用文件名验证歌名和歌手，支持两种排列顺序。
- **歌词匹配**——优先使用歌曲 ID 或音频哈希。没有可用歌词时，播放器按歌名、歌手、曲长、专辑和版本筛选候选，自动采用高置信度结果。
- **手选歌词**——在「正在播放」页点击右上角的放大镜，先从「已匹配来源」中预览歌词。点击「使用此来源」后，本歌单中原始歌曲 ID 相同的条目共用这一选择。点击「搜索更多」可按歌名或歌手搜索。点击「自动匹配」可重新匹配。选择歌词不会改变播放音源。
- **记住来源**——自动匹配和手动选择的结果均按歌单保存。临时播放仅对当前队列项生效。清除歌词缓存不会清除来源。
- **歌词显示**——字号、加粗、对齐方式、翻译与罗马音开关、单行或双行显示，以及可放置在任意位置的浮动桌面歌词窗口。从主歌词页可打开独立的歌词动效窗口，单独设置歌词样式、控制播放，并用 F11 切换全屏。窗口支持 9 种 Folia 风格动画（流光、心象、云阶、倾诉、回环、绘光、调谐、时计、静止），见 [Folia 歌词动画](docs/folia-lyrics.md)。
- **播放**——首选音质、播放模式，以及当多个插件都能播放同一曲目时的音源选择。
- **音乐库**——拖放歌单、导入文件夹时自动识别内嵌封面与标签、远程歌单导入与导出，以及无需重启即可把音乐库或缓存迁移到任意位置。导入时可开启[歌单同步](docs/playlist-sync.md)，支持手动同步和暂停自动同步，可对单个歌单或全部歌单操作。文件夹和只读在线歌单跟随来源；自己创建并关联的在线歌单支持双向编辑。同步歌单仍可匹配元数据和修改外部 ID，修改只读歌曲列表时可创建可编辑副本或转为本地歌单。

---

## 内置插件

| 插件 | 作用 | 平台 |
| --- | --- | --- |
| `LemonNeo.Plugin.WindowsSmtc` | 系统媒体传输控制 | Windows |
| `LemonNeo.Plugin.MacNowPlaying` | macOS Now Playing | macOS |
| `LemonNeo.Plugin.Netease` | 网易云音乐用户音乐库、推荐与账号授权播放 | 全部 |
| `LemonNeo.Plugin.QqMusic` | QQ 音乐用户音乐库与推荐 | 全部 |
| `LemonNeo.Plugin.Kugou` | 酷狗音乐用户歌单、曲库搜索、推荐与授权播放 | 全部 |
| `LemonNeo.Plugin.AppleMusic` | Apple Music 曲库搜索、原生/网页登录、Hi-Res 播放、歌单双向编辑与快捷收藏 | Windows、macOS |
| `LemonNeo.Plugin.GdStudioNetease` | 备用的网易云音乐播放音源 | 全部 |
| `LemonNeo.Plugin.Lyricify` | 歌词 | 全部 |

无需登录即可搜索 Apple Music 歌曲、专辑、歌手和公开歌单。进入「账号 → Apple Music」，「网页登录」使用 Apple Music 网页版连接账号，「密码登录」由随附的原生伴生进程直接验证 Apple 账号（支持双重认证）。密码登录提供的会话才能用于 Apple Music 播放。再到「歌单导入 → Apple Music」导入资料库歌单，勾选「自动跟随来源更新」后可编辑有权限的自建歌单。之前已关联的歌单手动同步一次即可刷新权限。公开歌单和收藏的他人歌单只读。

在「加入歌单」中点击 Apple Music「喜爱歌曲」右侧的 ♥，可将它设为播放栏的快捷收藏目标。原生伴生进程把解码后的 PCM 以回环 WAV 交给内置 BASS 引擎。播放沿用现有音频缓存，解码后的 WAV 会进入播放缓存以便后续复用。

原生播放依赖独立项目 [lemonneo-apple-music-bridge](https://github.com/TwilightLemon/lemonneo-apple-music-bridge) 发布的预编译 helper。普通 `dotnet build` 或 `dotnet publish` 构建时会按目标平台 RID 下载 helper，用 [build/AppleMusicBridge.targets](build/AppleMusicBridge.targets) 中固定的 SHA-256 校验，并放进 Apple Music 插件的 `native/<rid>/` 目录。整个过程使用 MSBuild 自带的下载和哈希任务，不需要 PowerShell，也不需要 Rust 工具链。如需在不带 helper 的情况下构建，可传入 `-p:AppleMusicBridgeSkipDownload=true`；网页登录和曲库功能仍可用。

在「账号 → Kugou Music → 扫码登录」中使用酷狗概念版扫码，在手机上确认授权。
登录后进入「歌单导入」，可以查看喜欢的音乐、自建和收藏的歌单、收藏及购买的专辑。选中后点击播放图标即可播放，也可以一次性导入或跟随来源更新。
在搜索页选择「歌单」，可用关键词或完整的酷狗公开歌单 ID（`collection_…`）查找歌单，打开后可浏览曲目或导入。未登录也可以搜索和浏览公开曲库。酷狗音源可播放的歌曲和音质取决于当前账号的权限。
点击播放栏歌名旁的音质标签，可临时更改当前歌曲的音质偏好。LemonNeo 会重新检索各平台的可用音源，
按原有规则回退并显示实际音质。全局偏好保持不变。QQ 和微信网页登录仍在验证，默认关闭。
主程序通过元数据搜索匹配酷狗歌曲，Lyricify 插件按音频哈希获取歌词，按酷狗推荐顺序尝试下载。其他登录方式见[酷狗插件说明](docs/plugins.md#kugou-music)。

## 配置与存储

Lemon Neo 遵循各平台的目录约定；以下是桌面版的默认值，**设置 → 存储**中会显示当前实际使用的路径。迁移音乐库或缓存会立即生效，无需重启。

| 内容 | Windows | macOS | Linux |
| --- | --- | --- | --- |
| 配置 | `%APPDATA%\LemonNeo` | `~/Library/Application Support/LemonNeo` | `$XDG_CONFIG_HOME/LemonNeo` (`~/.config/LemonNeo`) |
| 音乐库 | `%LOCALAPPDATA%\LemonNeo\Library` | `~/Library/Application Support/LemonNeo/Library` | `$XDG_DATA_HOME/LemonNeo/Library` (`~/.local/share/LemonNeo/Library`) |
| 缓存 | `%LOCALAPPDATA%\LemonNeo\Cache` | `~/Library/Caches/LemonNeo/Cache` | `$XDG_CACHE_HOME/LemonNeo/Cache` (`~/.cache/LemonNeo/Cache`) |
| 数据与凭据 | `%LOCALAPPDATA%\LemonNeo` | `~/Library/Application Support/LemonNeo` | `$XDG_DATA_HOME/LemonNeo` (`~/.local/share/LemonNeo`) |
| 插件 | `<app>\plugins` | `<app>/plugins` | `<app>/plugins` |

环境变量会覆盖解析后的目录；每个变量都按原值直接使用，不会追加子目录：

| 变量 | 覆盖对象 |
| --- | --- |
| `LEMONNEO_CONFIG_HOME` | 配置目录 |
| `LEMONNEO_LIBRARY_HOME` | 音乐库目录 |
| `LEMONNEO_CACHE_HOME` | 缓存目录 |
| `LEMONNEO_DATA_HOME` | 数据目录（凭据与数据保护密钥） |

各目录存放的内容：

- **音乐库**——`library.json`（歌单索引）和 `playlists/<id>.json`。如果配置的音乐库无法打开，应用会报告原因并回退到默认位置。
- **配置**——每个设置实体一个 JSON 文件，按包分组：桌面版偏好设置（包括存储路径覆盖）位于 `LemonNeo.Desktop/`——如 `AppearancePreferences.json`、`LyricsPreferences.json` 等——另外每个插件各有一个文件夹。
- **缓存**——`Artwork/`、`Images/`、`Lyrics/`、`Music/`（缓存的音频），以及各插件的私有文件夹。
- **数据**——按插件保存的登录凭据，以及用于加密它们的密钥。

音乐库和缓存必须可写，并且彼此分离，也要与配置、插件和凭据分开；若某个文件夹中存放了无关文件，会被拒绝使用而不是直接采用。

## 文档

- [插件](docs/plugins.md)——能力说明、清单字段、校验规则与开发指南
- [包命名](docs/package-naming.md)——插件 ID 与配置实体命名
- [桌面版本地化](docs/localization.md)——添加界面语言的约定
- [BASS 格式支持](docs/bass-format-support-todo.md)——解码器覆盖情况说明

## 许可证

基于 [GNU 通用公共许可证 v3.0](LICENSE) 授权。

随附的及第三方组件的许可证各自独立。每个插件都会在 `plugin.json` 中声明其依赖，并随包附带所需的许可声明。
