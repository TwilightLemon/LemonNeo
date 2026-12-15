# Lemon Neo Desktop 样式与模板

`src/LemonNeo.Desktop/App.axaml` 按顺序加载共享资源、Fluent 主题和应用样式。下表中的文件都在 `Resources/Themes` 下。

| 文件 | 复用范围 |
| --- | --- |
| `ThemeResources.cs`、`Tokens.axaml`、`Icons.axaml` | 主题画刷、字体尺寸、圆角、间距、动画和图标。运行时会变化的值用 `DynamicResource`。 |
| `Controls.axaml` | 控件的可视结构。通用自定义控件按类型应用主题，分隔条、数字步进器和播放进度条等变体用具名主题。 |
| `Templates.axaml` | 跨页面的数据模板，包括歌曲行、服务提供方页签和带取消按钮的加载进度。 |
| `Styles.axaml` | 基础排版、卡片、表单、折叠面板、进度条和滚动行为。 |
| `Buttons.axaml` | 按钮、图标及其交互状态。两种歌词窗口共用 `choice` 和 `active`。 |
| `Lists.axaml` | 列表容器、歌曲行、播放队列、拖放和选中状态。行数据绑定只作用于对应列表的直接子项。 |
| `Pages.axaml` | 主页面滚动区、分区、折叠标题和操作分隔线。 |
| `Popups.axaml`、`WindowChrome.axaml` | 弹层、菜单、对话框和窗口装饰。 |

只服务于某个视图的布局和状态留在该视图内，例如主窗口的展开歌词布局、工具页的依赖标签。曲目编辑器通过本地资源字典引入 `Views/Metadata/TrackEditorTemplates.axaml`，其他页面无法解析这些模板。

## 默认外观与变体

同类控件的默认外观由类型选择器提供。视图负责内容、绑定和所在容器的布局。只有呈现方式确实不同，才使用状态选择器或专用类。

- `Expander` 在页面和弹窗中都横向铺满，共用圆角、边框和内容内边距。子内容无需再加顶部间距。
- `ComboBox` 默认横向铺满，设置页的 `settingOption` 保持紧凑宽度。`NumericUpDown` 根据 `ShowButtonSpinner` 自动选择是否显示加减按钮，数值范围和校验由各输入项决定。
- `SelectableTextBlock` 默认换行，和普通文本共用 `caption`、`muted`。
- `ProgressBar` 根据 `IsIndeterminate` 选择高度。需要取消操作的页面把页面模型传给 `PageActivityTemplate`，由外层控件绑定 `IsBusy` 控制占位。
- 页面、侧栏、队列和弹层共用 `ScrollViewer` 的悬停样式，保留 Fluent 默认的自动隐藏设置。鼠标移入滚动区域时显示滚动条，移出后滚动条透明且不接收点击。歌词正文始终隐藏滚动条，仍支持手动滚动和自动跟随。

## 底部播放栏

主窗口根据播放栏高度更新 `Space.PlaybackInset`。只有需要滚动到播放栏上方的内容才使用该间距。

- 表单页面在外层 `ScrollViewer` 加 `Classes="pageScroll"`，分区容器使用 `StackPanel.pageSections`。
- 列表页面在 `ListBox` 加 `pageScroll`，由其模板中的 `ItemsPresenter` 预留底部空间。歌曲列表再加 `trackList` 以应用歌曲行模板。
- 有固定操作栏时，操作栏使用 `Space.PlaybackFooterInset`，列表同时加 `hasFooter`。操作栏可隐藏时，将 `Classes.hasFooter` 与操作栏的可见性绑定到同一条件。
- 下拉框、自动补全、文本框、弹窗和队列抽屉内部的滚动区保持自身布局。避免通过页面祖先选择器批量修改后代滚动区，弹层内容也可能沿逻辑树匹配该选择器。

运行 `dotnet test tests/LemonNeo.Desktop.Tests --filter FullyQualifiedName~PageStyleTests` 可用实际主窗口和应用主题验证这些边界。
