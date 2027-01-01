# 在线歌单歌曲排序

每个实现 [`IEditablePlaylistProvider`](../src/LemonNeo.Abstractions/Providers/PlaylistEditingContracts.cs) 的插件都必须实现 `ReorderTracksAsync`，接口没有默认实现。主程序按现有的歌单编辑权限调用该方法。插件负责判断远端权限，返回统一结果。无需能力标志、额外注册或预先查询支持情况。

只有「自定义顺序」允许手动移动歌曲。按添加时间、歌曲名称、艺术家、专辑或时长排序只影响应用内显示，既不修改自定义顺序，也不覆盖已有的手动排序草稿。

在线歌单首次拖动会进入管理模式。拖动和移动到指定位置只更新页面草稿。点击「完成」时，桌面端通过[编辑服务](../src/LemonNeo.Application/Library/PlaylistEditingService.cs)提交一次最终[排序请求](../src/LemonNeo.Abstractions/Providers/PlaylistOrderingContracts.cs)。恢复到初始顺序、按 Esc 取消或关闭页面时不提交。提交期间暂停排序，允许继续浏览。成功后保留现有歌曲行，无需刷新全库。管理模式中的本地歌单同样在「完成」时保存。增删歌曲仍单独保存，删除的条目会从草稿中移除。侧栏歌单次序和播放队列各自独立。

## 为什么提交完整目标顺序

拖动一首、多选移动和移到指定位置都能在主程序中生成一次完整排列。插件根据平台协议转换为原生请求。这样可以在发送前发现分页截断、筛选漏项、重复提交同一条目等问题，也避免了逐首移动时下标变化和部分成功。

| 平台 | 参考实现的写入方式 | Lemon Neo 插件接入要点 |
| --- | --- | --- |
| Apple Music | [apple-music-rust](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/playlist_edit.rs#L109-L133) 先在内存移动，再[整体写入 tracks](https://github.com/cheditx/apple-music-rust/blob/5528b8746350bed31843595d70d91765cb5eb1b0/crates/am-applemusic/src/playlist_edit.rs#L179-L201)，每项保留原始 `type` 和 `id`。 | 在 [AppleMusicClient](../plugins/LemonNeo.Plugin.AppleMusic/Api/AppleMusicClient.cs) 读取所有分页时保留资源类型及 ID。通过 [EditAsync](../plugins/LemonNeo.Plugin.AppleMusic/Library/AppleMusicPlaylistEditing.cs) 复核账号与协作权限。排序跳过优先选曲库 ID 的 `Song.From`，保留资料库上传歌曲和 MV 的原有引用。 |
| 网易云 | [NeteaseCloudMusicApi 4.34.1](https://www.npmjs.com/package/NeteaseCloudMusicApi/v/4.34.1) 的 `module/song_order_update.js` 传入 `pid`、有序 `trackIds` 和 `op=update`。 | [NeteasePlaylists](../plugins/LemonNeo.Plugin.Netease/Library/NeteasePlaylists.cs) 以完整 `trackIds` 为准。歌曲详情可能截断，不能从详情字典枚举顺序生成请求。注意区分歌单本身的排序接口。 |
| QQ 音乐 | [QQMusicApi 的 SeqSonglist](https://github.com/L-1124/QQMusicApi/blob/06692aa1e68e0b5c3fadab75b04fab2b42a84314/qqmusic_api/modules/songlist.py#L194-L231) 使用 `dirId`、`tid` 和有序的 `v_songPair`。作者记录了提交部分歌曲也可能返回成功并打乱其余歌曲的情况。 | 复用 [QqMusicPlaylistEditing](../plugins/LemonNeo.Plugin.QqMusic/Library/QqMusicPlaylistEditing.cs) 的所有权及目录映射，从原始行取数字歌曲 ID 和类型，按写接口转换类型。不能只发移动的行、使用 songmid 代替数字 ID 或将类型统一写成 0。 |
| 酷狗 | [KuGouMusicApi 的 playlist_tracks_sort](https://github.com/MakcRe/KuGouMusicApi/blob/795b67b58a050c4411bc12dd746118f5031ebf4c/module/playlist_tracks_sort.js) 提交 `listid`、`type`、`list_ver` 和多组 `fileid, sort`。 | [KugouPlaylists](../plugins/LemonNeo.Plugin.Kugou/Library/KugouPlaylists.cs) 已检查跨页版本和重复 fileid。将每行的 `fileid` 保留为条目键，`list_ver` 保留为版本。插件负责换算 sort，不能用音频哈希或侧栏排序值代替。 |

酷狗参考 [myMusic 的 KugouProvider](https://github.com/mytv-android/myMusic/blob/main/app/src/main/java/com/github/mytv/music/data/native/KugouProvider.kt) 使用从 0 开始的目标位置。四个平台均有模拟请求测试，真实账号下的接口限制和版本冲突语义仍需验证。无法保证完整写入时应明确失败，禁止先清空再加回、分批覆盖整表或删除后重建歌单。

## 调用约定

```csharp
// remote 是用户开始操作时看到的完整数据，目标键由本地 PlaylistItem.Id 映射得到。
var expected = PlaylistOrderSnapshot.FromPlaylist(remote);
var change = new PlaylistOrderChange(expected, orderedEntryKeys);
if (change.IsNoOp) return;
var result = await provider.ReorderTracksAsync(userId, remote.Id, change, ct);
```

- `RemotePlaylist.EntryKeys[i]` 对应 `Tracks[i]`。键在同一插件、账号、歌单内唯一，移动后保持稳定。主程序按序区分大小写比较，原样交回插件。键缺省时使用 `Track.Id.RemoteId`。有类型歧义时插件可用原生类型和 ID 组成键。键和版本不携带账号凭据。
- 例如歌单为 A、B、A，条目键为 `[41, 52, 63]`。交换两份 A 后提交 `[63, 52, 41]`。只看歌曲 ID 会误判成没有变化。若没有可区分两个 A 的稳定键，拒绝本次排序，仍允许正常读取。不能把当前位置当成稳定身份。
- 快照要求读取完整、键数量匹配且无空白或重复。目标必须是原键的完整排列。平台没有版本时，仍需逐项核对原顺序。平台有版本时，`OrderRevision` 也要相同。本地 `ContentFingerprint` 包含展示信息，不能当成平台版本。
- 主程序在同步锁内调用插件。插件检查登录、所有权和可编辑状态。酷狗有匹配版本时可直接复用条目键，缺少版本时只读取云歌单索引。网易云只取 ID 序列和一首歌的详情，Apple Music 省去曲库关联查询，QQ 音乐用原始歌曲行构造请求。单靠写前读取仍有其他设备在读写之间修改歌单的风险。

| 插件结果 | 主程序处理 |
| --- | --- |
| `Accepted` | 平台已确认，直接保存顺序和条目键，使旧的版本与指纹失效。下次普通同步再核对平台状态。 |
| `ReadOnly` | 当前账号无权排序。提示远端不可编辑，恢复保存前的顺序，不重试或重新拉取。 |
| `Conflict` | 原顺序、成员或版本已变，或服务端拒绝过期版本。同步最新歌单，请用户重新操作。 |
| `Indeterminate` | 已发出请求但超时、取消或响应不明。仅重新读取，禁止重放写入。若刷新失败，下次排序先同步再核对基线。 |
| `ProviderException` | 无法执行或平台明确拒绝，保留原顺序并显示原因。发送前取消沿用 `OperationCanceledException`。 |

## 主程序接入顺序

1. 在 [PlaylistSyncService](../src/LemonNeo.Application/Library/PlaylistSyncService.cs) 将条目键与本地 `PlaylistItem.Id` 绑定，随镜像保存版本。旧镜像在首次完整同步后建立映射。对有稳定键的条目优先按键合并，保留本地 ID、添加时间、别名、元数据覆盖和解码设置。现有按 `Track.Id` 排队的方法可用于旧数据迁移。歌曲指纹相同时也要检测键序变化，单独更新版本。保存失败时连同原映射一起回滚。
2. 应用层编辑服务接收操作开始时的基线和目标条目 ID。取得[同步锁并校验账号](../src/LemonNeo.Application/Library/PlaylistSyncService.Editing.cs)后核对本地基线。新添加的条目缺少平台键时先补读一次，允许平台把这些新增项放在开头。其他成员的相对顺序或成员集合发生变化时停止写入。
3. [桌面端](../src/LemonNeo.Desktop/ViewModels/Library/LibraryViewModel.cs) 将手动移动转为目标 ID 序列。按 [PlaylistService](../src/LemonNeo.Application/Library/PlaylistServices.cs) 的 SortKey 数值与条目 ID 还原原顺序，多选保留相对次序。筛选视图和临时排序不能覆盖整表。保留本地歌单现有写入路径及镜像的直接写保护。
4. 联调时验证跨页多选、重复条目交换、其他设备仅调序、账号切换、写入后超时、平台应答成功但回读不符、保存失败回滚及重启后的条目映射。冲突和结果不明的用例均应断言写请求没有被重试。
