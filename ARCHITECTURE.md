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
| 验证、发布 | tests、scripts、Directory.Build.props | 实现细节 | §6 |

## 1. 文件职责

| 文件或模块 | 职责 |
|---|---|
| Core/Configuration | ScopeSettings/SettingsStore 管目录级 INI；SearchPreferences(Store) 管过滤器、书签、历史；EverythingPresets 和 BoundedCsv 管兼容导入 |
| Core/Indexing | ScopePlan/IndexPattern/PathRules 管裁剪和归属；DirectoryScanner 枚举与应用事件；IndexEngine 单写入任务；IndexDatabase 管 SQLite 读写和迁移 |
| Core/Search | QueryParser/DateRange 生成参数化谓词；AdvancedQuery/LaunchSearch 构造查询；FileListSnapshot/ResultFiles 管离线库和流式导出 |
| App | App/InstanceChannel 管同用户/profile 单实例；MainWindow 连接查询、状态与翻页，其 Files/Presets 分部接文件与预设；对话框用原生 WPF |
| tests | ScopeFind.Tests 跑真实目录、索引、迁移、查询与文件格式；ScopeFind.App.Tests 跑 WPF STA 集成用例 |
| scripts、manager.sh、*.bat | 生命周期、构建、验证与包事务，不修改用户数据或第三方设置 |
| docs、根 Markdown | 使用说明、AI 协作导航；版本唯一处是 Directory.Build.props 的 Version |

## 2. 常见任务 → 入口

- 索引范围：ScopeSettings.Normalize → ScopePlan 构造 → ScopeRule.Accept / MayReach。
- 增量或漏更新：IndexEngine.EnsureWatcher / Mark / ScanRoot → DirectoryScanner.ApplyChanges / Scan。
- 新查询或新字段：QueryParser.Term / TextSql / Date → IndexDatabase.WriteBatch / ReadRows；同一谓词用于分页、计数和导出。
- CLI：LaunchSearch.Parse / Compose → App.OnStartup → InstanceChannel.SendAsync / ListenAsync → MainWindow.Receive。
- 预设与历史：MainWindow.RebuildChoices / CommitSearch → PresetsWindow / SearchPreferencesStore；兼容导入 EverythingPresets.Import。
- EFU：MainWindow.OpenSnapshotAsync → FileListSnapshot.OpenAsync → ResultFiles.ParseEfu；导出 ResultFiles.WriteQuery。

## 3. 关键链路

1. ApplyAsync 规范化设置。SyncScopes 事务清除变更或移除范围的条目，已匹配的持久化索引可先查询。先挂监听，再逐根校准；批量写入，完整扫描才删未观察行。离线/权限不足保留旧记录并显示状态。
2. WPF 对逐键请求防抖、取消旧请求。IndexEngine 用单查询读门，SQLite progress handler 取消扫描。排序使用二级索引加 rowid，同条件下结果顺序稳定；LIMIT + OFFSET 只取一页加一行，不逐键 COUNT。按需统计和导出走单独读门。
3. EFU 流解析写入临时库；打开、查询、退出与实时库分离，不访问记录目标。导出采用同一 SQLite 读取快照和同目录临时文件，校验后原子替换目标，取消不发布。
4. 以用户/会话/profile 哈希命名 Mutex 和管道；管道仅当前用户，帧有大小与超时边界。第二实例只传结构化打开请求，绝不代替用户配置索引范围。

## 4. 契约与边界

- ScopeSettings 的每根规则与全局规则叠加，排除优先；显式嵌套根有独立规则，但全局排除仍生效；程序 profile 整棵子树排除。
- SearchRequest：Limit 是每页上限，Offset 从 0 起，count: 是全查询上限。重名/同大小对比当前数据源，不查文件内容。时间按本地日期解释，存 UTC ticks，未知时间与属性不强造值。
- SearchFilter 额外 AND 搜索式；打开 SearchBookmark 恢复搜索式、匹配选项、排序及过滤器，不切换数据源或写 INI。宏独立解析、有环检测和展开预算。历史默认不记录。
- 正则索引过滤使用 .NET 非回溯子集；普通规则继续用轻量 Glob。查询正则有每次匹配超时；所有用户值参数化，SQL 列名由枚举/固定语法选择。
- SQLite v3：v1 移入创建时间/属性/路径深度列；v1/v2 改用隐含 rowid 排序键以缩短二级索引。原路径 key 仍唯一；新列由后续校准填充。

## 6. 验证 / 运维

使用 manager.sh：test / verify / package。Release 为 win-x64 独立包；Debug 为依赖桌面运行时的调试包。已启用逐个文件清单和 ZIP 校验。可用 SCOPE_FIND_PROFILE 隔离临时 GUI 测试，用 SCOPE_FIND_BENCHMARK_FILES 启用真实建库基准。

## 7. 设计取舍

- 不要求管理员权限，优先按目录裁剪和兼容普通目录/UNC，不在默认发布里实现 NTFS/USN 卷快路径或全文。保存的是索引数据，不是 Everything DB 格式。
- 普通任意位置子串匹配仍可能扫候选；starts-with/精确父目录/扩展名和 under: 可借 B-tree。深页 OFFSET 比浅页昂贵；可先缩小条件。避免为短名称/高更新目录默认写入三元组倒排索引。
- 读取旧快照后按目录校准；活跃目录变化时页边界可能位移，导出单次读取快照比跨页拼接可靠。
- App 正常关窗先取消查询和文件操作，再等待索引关闭；脚本不强杀运行进程。保留配置或历史的删除是显式操作。
