# 代码链路图谱 · ScopeFind

## 0. 一句话架构

原生 WPF 负责交互；Core 实现目录优先索引、查询、配置与 EFU。实时索引是本地 SQLite WAL；离线清单使用独立的 SQLite 临时库。

## 0.5 任务作用域路由

| 任务 | 先读 | 可忽略 | 入口 |
|---|---|---|---|
| 范围、裁剪、监听、收敛 | Core 的 Configuration 与 Indexing | XAML、EFU | §2–3 |
| 查询、排序、性能 | Core 的 Search 与 IndexDatabase | 设置窗、打包 | §2–4 |
| 预设、历史、配置迁移 | Core 的 Configuration、App 的 OptionsWindow／PresetsWindow | Scanner | §2–4 |
| 窗口、命令行、文件列表 | App 的 MainWindow.*、App、InstanceChannel，Core 的 LaunchSearch／ResultFiles | 索引写入 | §2–4 |
| 标题栏、菜单、搜索帮助 | MainWindow.xaml（应用图标菜单／主菜单／WindowChrome）、MainWindow.Presets、SyntaxHelpView、MainMenuStyles、Appearance | 索引格式、预设迁移 | §2–4、§7 |
| 桌面生命周期、样式 | App 的 DesktopIntegration、Appearance、MainMenuStyles、AboutWindow；Core 的 DesktopSettings；scripts/desktop.ps1 | 索引格式、预设迁移 | §2–4、§7 |
| 应用图标 | docs/icons、ScopeFind.App.csproj、App.xaml | Core、搜索流程 | §2 |
| 验证、发布 | tests、scripts、Directory.Build.props | 实现细节 | §6 |

## 1. 文件职责

| 文件或模块 | 职责 |
|---|---|
| Core/Configuration | ScopeSettings/SettingsStore 管目录级 INI；SearchPreferences(Store) 管过滤器、书签、历史；EverythingPresets 和 BoundedCsv 管兼容导入 |
| Core/Indexing | ScopePlan/IndexPattern/PathRules 管裁剪和归属；DirectoryScanner 枚举与应用事件；IndexEngine 单写入任务；IndexDatabase 管 SQLite 读写和迁移 |
| Core/Search | QueryParser/DateRange 生成参数化谓词；AdvancedQuery/LaunchSearch 构造查询；FileListSnapshot/ResultFiles 管离线库和流式导出 |
| App | App/InstanceChannel 管同用户/profile 单实例与受管退出；MainWindow 连接查询、状态与翻页；Files/Presets 处理离线清单与预设 |
| App 桌面层 | DesktopIntegration 管托盘和热键；Appearance 管深浅及高对比度资源、对话框标题栏与最小化按钮；MainMenuStyles 管主菜单；AboutWindow 是拥有者模态对话框 |
| App 标题栏与帮助 | MainWindow.xaml 用 WindowChrome 自绘 40px 标题栏并容纳应用图标菜单、主菜单和窗口命令；SyntaxHelpView 是搜索语法浮层的无逻辑视图；RecentChoice 是最近搜索浮层的行模型 |
| App 结果图标 | ResultIcon 按可视行调度；ShellIcons 按类型与尺寸复用 Windows Shell 图标，不访问结果路径 |
| tests | ScopeFind.Tests 跑真实目录、索引、迁移、查询与文件格式；ScopeFind.App.Tests 跑 WPF STA 集成用例 |
| scripts、manager.sh、*.bat | 生命周期、构建、验证与包事务，不修改用户数据或第三方设置 |
| docs/icons | 图标 SVG 与导出脚本、PNG 预览、多尺寸 Windows ICO |
| docs、根 Markdown | 使用说明、AI 协作导航；版本唯一处是 Directory.Build.props 的 Version |

## 2. 常见任务 → 入口

- 索引范围：ScopeSettings.Normalize → ScopePlan 构造 → ScopeRule.Accept / MayReach。
- 增量或漏更新：IndexEngine.EnsureWatcher / Mark / ScanRoot → DirectoryScanner.ApplyChanges / Scan。
- 新查询或新字段：QueryParser.Term / TextSql / Date → IndexDatabase.WriteBatch / ReadRows；同一谓词用于分页、计数和导出。
- CLI：LaunchSearch.Parse / Compose → App.OnStartup → InstanceChannel.SendAsync / ListenAsync → MainWindow.Receive。
- 关窗驻留：MainWindow.OnClosing → UpdateTrayIcon → 隐藏；托盘、全局键和重复启动共用 ActivateForSearch；明确退出走 RequestExit。
- 标题栏与菜单：MainWindow.xaml 的 WindowChrome → AppMenuClick／MinimizeClick／MaximizeClick／CloseClick；最大化边界由 WindowProc(WM_GETMINMAXINFO) 限制在工作区；AppMenuButton.ContextMenu 提供设置／关于／退出。
- 搜索帮助与最近搜索：SyntaxClick → SyntaxPopup（SyntaxHelpView）；QuickHistoryClick → BuildRecentChoices（合并持久历史与 sessionRecent）→ RecentPopup；HistoryClick 关闭 RecentPopup 后经 Dispatcher 延迟打开 HistoryWindow（FindBox 关键词筛选）。
- 样式：Appearance.Apply 切换 Fluent 调色资源和 SfOptionCheck；主菜单静态弹出模板见 MainMenuStyles；Appearance.BindCaption／PrepareDialog 在 SourceInitialized 设置深色标题栏并移除对话框最小化；MainWindow.AboutClick 打开 AboutWindow。
- 快捷键捕捉：OptionsWindow.ShortcutBoxPreviewKeyDown → ShortcutGesture.TryCapture／Parse；聚焦时经 DesktopIntegration.SuspendHotkey 暂停全局热键，Esc 清空、Tab 切换。
- 预设与历史：MainWindow.RebuildChoices / CommitSearch → PresetsWindow / SearchPreferencesStore；兼容导入 EverythingPresets.Import。
- EFU：MainWindow.OpenSnapshotAsync → FileListSnapshot.OpenAsync → ResultFiles.ParseEfu；导出 ResultFiles.WriteQuery。
- 应用图标：docs/icons/scope-find.svg → _build.py → scope-find.ico；ScopeFind.App.csproj 将同一 ICO 用于 EXE 和 WPF Resource，App.xaml 的 DesktopWindow 样式引用它。

## 3. 关键链路

1. ApplyAsync 规范化设置。SyncScopes 事务清除变更或移除范围的条目，已匹配的持久化索引可先查询。先挂监听，再逐根校准；批量写入，完整扫描才删未观察行。离线/权限不足保留旧记录并显示状态。
2. WPF 对逐键请求防抖、取消旧请求。IndexEngine 用单查询读门，SQLite progress handler 取消扫描。排序使用二级索引加 rowid，同条件下结果顺序稳定；LIMIT + OFFSET 只取一页加一行，不逐键 COUNT。按需统计和导出走单独读门。
3. EFU 流解析写入临时库；打开、查询、退出与实时库分离，不访问记录目标。导出采用同一 SQLite 读取快照和同目录临时文件，校验后原子替换目标，取消不发布。
4. 以用户/会话/profile 哈希命名 Mutex 和激活管道。第二实例只传结构化打开请求，不修改索引范围。另有仅同用户的退出管道，以受管 PID + 进程启动时间命名；脚本核对路径和启动时间，窗口隐藏时也不发普通关窗消息。
5. 托盘驻留不销毁主窗口、查询或 EFU。隐藏时取消结果查询和防抖，保持索引监听；恢复后补查。真正退出清退 Shell 资源、取消文件操作、处置 SQLite；Windows 结束会话不触发驻留。

## 4. 契约与边界

- `[Desktop] close_to_tray` 默认关闭；`show_tray_icon` 控制前台是否也显示托盘图标，后台自动显示。缺少通知区域时不隐藏。
- ScopeSettings 的每根规则与全局规则叠加，排除优先；显式嵌套根有独立规则，但全局排除仍生效；程序 profile 整棵子树排除。
- SearchRequest：Limit 是每页上限，Offset 从 0 起，count: 是全查询上限。重名/同大小对比当前数据源，不查文件内容。时间按本地日期解释，存 UTC ticks，未知时间与属性不强造值。
- SearchFilter 额外 AND 搜索式；打开 SearchBookmark 恢复搜索式、匹配选项、排序及过滤器，不切换数据源或写 INI。宏独立解析、有环检测和展开预算。历史默认不记录，只有在结果列表中选择结果时才写入；输入或按 Enter 不触发。
- 正则索引过滤使用 .NET 非回溯子集；普通规则继续用轻量 Glob。查询正则有每次匹配超时；所有用户值参数化，SQL 列名由枚举/固定语法选择。
- SQLite v3：v1 移入创建时间/属性/路径深度列；v1/v2 改用隐含 rowid 排序键以缩短二级索引。原路径 key 仍唯一；新列由后续校准填充。

## 6. 验证 / 运维

使用 manager.sh：test / verify / package。Release 为 win-x64 独立包；Debug 为依赖桌面运行时的调试包。已启用逐个文件清单和 ZIP 校验。可用 SCOPE_FIND_PROFILE 隔离临时 GUI 测试，用 SCOPE_FIND_BENCHMARK_FILES 启用真实建库基准。`dev` / `package` 在构建前经 `ScopeFind.Exit.<pid>.<startTicks>` 管道请求本仓库实例正常退出，最多等 30 秒；超时只报错，绝不强杀。

## 7. 设计取舍

- 标题栏采用 `WindowStyle=None` + `WindowChrome`（CaptionHeight=40）：空白区负责拖动／双击，菜单与窗口命令显式设 `WindowChrome.IsHitTestVisibleInChrome`。按产品要求，产品名和版本号移到“关于”，业务菜单紧接应用图标；这是对 04 规范“中央不放业务命令”的显式覆盖，窗口命令顺序不变。
- `dev` / `package` 参考项目“构建前清理运行实例”的入口体验，但按本项目约束改为：只针对 exe 位于本仓库的进程，走应用退出管道请求正常退出并等待；管道拒绝、无响应或超时都转为可读错误，不调用 `Kill` / `taskkill /F`。
- `WindowStyle=None` 后最大化不再自动避开任务栏，主窗口用 `WM_GETMINMAXINFO` 按当前显示器工作区限制 `ptMaxSize`／`ptMaxPosition`。不要改用固定屏幕尺寸或按主显示器计算。
- 最近搜索分两层：`sessionRecent` 在本次会话内始终记录已确认搜索；`SearchHistory.json` 仍由 `record_history` 显式开启。浮层合并两者并按文本去重，历史关闭时给出开启入口。
- `ShowInTaskbar=False` 的对话框带 `WS_EX_TOOLWINDOW`，Windows 会把最小化后的窗口画成屏幕底部的悬浮小标题栏。`Appearance.PrepareDialog` 在 `SourceInitialized` 移除 `WS_MINIMIZEBOX` 和系统菜单的最小化项，保留缩放与最大化。
- DWM 深色标题栏必须在 `SourceInitialized`（首帧前）设置；从 `Loaded` 设置可能在 Windows 10 留下图标／标题区域的浅色块。设置后补一次 `SWP_FRAMECHANGED` 让非客户区重绘。
- 语法帮助是锚定在搜索栏 “?” 按钮的无边框 `Popup`，内容用 `Run` 分色而非富文本控件；浮层用 `StaysOpen=True`，由主窗口 `PreviewMouseDown`、`Deactivated` 和 Esc 统一关闭，避免与 `StaysOpen=False` 的按钮切换冲突。
- WPF Fluent 顶层菜单有额外垂直留白，子菜单还带独立界面动画。仅主菜单替换为静态、非透明 Popup 模板，保留 MenuItem 的按键、访问键和展开放置行为；不要通过重建菜单或计时器隐藏闪动。
- 选项复选框的显式样式必须基于当前主题的隐式样式并使用动态资源；否则可能回落到系统默认黑字模板。
- Fluent TextBox 模板内置约 30px 的清空 X 按钮，会从宽度中扣除；窄输入框不能只按文字宽度设定，OptionsWindow 的数字与快捷键输入框已加宽并压缩左右内边距。
- 从 Popup 内按钮打开模态窗口要经 Dispatcher 延迟到当前输入事件结束后（如最近搜索的“查找全部搜索历史”），否则关闭 Popup 时同步 ShowDialog 可能吞掉点击。
- Popup 内容在逻辑树上挂在主窗口下，鼠标预览事件会先经过主窗口的 WindowPreviewMouseDown；关闭浮层的“外部点击”判断必须排除 Popup.Child 及其后代，否则点击浮层内按钮会被当成外部点击直接关掉浮层。
- 快捷键输入框只读并由 PreviewKeyDown 直接捕捉组合键，聚焦期间暂停全局热键以免按到当前热键时触发主窗口；旧版本历史条数 1–9 载入时提升为 10。
- 设置窗口不重复显示标题栏已有的大标题与“本机配置”标记，内容区直接从分类页标题开始。

- 不要求管理员权限，优先按目录裁剪和兼容普通目录/UNC，不在默认发布里实现 NTFS/USN 卷快路径或全文。保存的是索引数据，不是 Everything DB 格式。
- 普通任意位置子串匹配仍可能扫候选；starts-with/精确父目录/扩展名和 under: 可借 B-tree。深页 OFFSET 比浅页昂贵；可先缩小条件。避免为短名称/高更新目录默认写入三元组倒排索引。
- 读取旧快照后按目录校准；活跃目录变化时页边界可能位移，导出单次读取快照比跨页拼接可靠。
- App 正常关窗先取消查询和文件操作，再等待索引关闭；脚本不强杀运行进程。保留配置或历史的删除是显式操作。
