# ScopeFind

<p align="center">
  <img src="docs/icons/scope-find-256.png" width="112" alt="ScopeFind 图标" />
</p>

<p align="center">
  <strong>只查你选的目录。</strong><br />
  面向 Windows x64 的 Everything 风格文件名搜索工具，基于 C#、WPF 与 SQLite。
</p>

<p align="center">
  <a href="../../releases/latest"><img alt="Release" src="https://img.shields.io/badge/release-0.2.1-blue" /></a>
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%20x64-0078D4?logo=windows&logoColor=white" />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" />
  <img alt="License" src="https://img.shields.io/badge/license-MIT-green" />
</p>

---

ScopeFind 是一个原生 Windows 桌面搜索工具。它只索引你明确添加的目录，复用本地 SQLite 持久化索引，提供 Everything 风格的查询语法和交互，但**不需要管理员权限、不需要后台服务，也不扫描整块磁盘**。

> 和 Everything 的区别：ScopeFind 是独立实现，不读取 Everything 数据库，不部署卷级 USN 服务，也不提供 HTTP / ETP 查询接口。它只解决「在我选的目录里快速找文件」。

## 目录

- [为什么选择 ScopeFind](#为什么选择-scopefind)
- [功能特性](#功能特性)
- [快速开始](#快速开始)
- [搜索语法](#搜索语法)
- [命令行](#命令行)
- [桌面集成](#桌面集成)
- [数据与隐私](#数据与隐私)
- [从源码构建](#从源码构建)
- [项目结构](#项目结构)
- [兼容性与限制](#兼容性与限制)
- [常见问题](#常见问题)
- [参与贡献](#参与贡献)
- [许可证](#许可证)

## 为什么选择 ScopeFind

| 场景 | ScopeFind 的做法 |
|---|---|
| 只关心几个项目目录 | 搜索根由你添加，支持深度、包含 / 排除、通配符与 `regex:` 规则 |
| 不想装服务或提权 | 普通用户权限运行，无系统服务、无驱动、无卷级索引 |
| 希望搜索即输即得 | 后台分批扫描并增量维护，输入防抖、查询可取消、结果分页 |
| 需要 Everything 的操作习惯 | 支持常用运算符、类型 / 路径 / 时间 / 大小过滤、书签、过滤器与宏 |
| 数据要留在本机 | 索引与配置放在 `%LOCALAPPDATA%\ScopeFind`，不联网、不上传 |

## 功能特性

- **范围可控**：全局与各根的包含 / 排除、绝对 / 相对目录规则、通配符、`regex:`、隐藏 / 系统项、递归深度、目录监听与按分钟校准；不跟随重解析点。
- **实时索引**：复用持久化索引，后台分批扫描与增量维护；输入防抖、可取消查询、稳定排序、虚拟表格、分页与按需统计总数。
- **Everything 风格工作流**：路径 / 类型 / 时间 / 大小 / 属性过滤，同名 / 同大小查找，书签、过滤器和宏；搜索历史可选且默认关闭。
- **迁移与离线**：只读预览导入 Everything INI、过滤器 CSV、书签 CSV；导出全部查询或选中项为 EFU / CSV；EFU 可单独打开并搜索，不会合入实时索引。
- **桌面体验**：结果列表使用系统文件类型图标，支持浅色 / 深色 / 高对比度主题、托盘驻留、全局唤起键和紧凑主菜单。
- **单实例**：同一用户 / 配置复用已有窗口，命令行参数与重复启动会转发给现有实例。

## 快速开始

1. 从 [Releases](../../releases/latest) 下载 Windows x64 发布包：
   - `ScopeFind_<版本>_win-x64-setup.exe`：安装版，per-user 安装到 `%LOCALAPPDATA%\Programs\ScopeFind`，无需管理员权限，提供开始菜单 / 可选桌面快捷方式与卸载入口。
   - `ScopeFind_<版本>_win-x64-unpack.zip`：免安装版，**完整解压**后双击 `ScopeFind.exe`；Release 包已包含 .NET Desktop Runtime。不要只单独移动 EXE。
2. 打开设置（标题栏应用图标菜单 → 设置，或按 `Ctrl+P`）→「索引目录」→「浏览」，添加一个常用目录。深度 `1` 只索引直接子项，`0` 表示不限；默认不扫描任何目录。
3. 在搜索框输入查询，例如：

   ```text
   合同 ext:pdf;docx
   *.xlsx dm:last7days
   under:"C:\Docs" size:>10mb
   ```

4. 需要长期保留的查询可用 `Ctrl+D` 保存为书签。

详细操作见 [使用说明](docs/02-使用说明.md)。

## 搜索语法

| 类别 | 语法 | 示例 |
|---|---|---|
| 基本 | 空格为 AND，`\|` 为 OR，`!` 为排除，`<...>` 分组 | `合同 项目`、`"合同 A"`、`<预算\|财务> !*.tmp` |
| 通配符 | `*`、`?` 默认匹配全名；`nowildcards:` 关闭通配符 | `report-*.pdf`、`?.txt` |
| 类型与扩展 | `file:`、`folder:`、`ext:`、类型宏 | `ext:pdf;docx`、`ext:`、`audio:`、`zip:`、`doc:`、`exe:`、`pic:`、`video:` |
| 路径 | `parent:` 直接子项、`under:` 所有后代、`path:` 完整路径 | `parent:"C:\Docs"`、`under:"C:\Docs"` |
| 匹配修饰 | `case:`、`nocase:`、`ww:`、`wfn:`、`startwith:`、`endwith:`、`regex:` | `regex:"^report.*\.pdf$"` |
| 数值 | 大小、名称长度、深度 | `size:>10mb`、`size:1kb..2mb`、`len:>=10`、`depth:2` |
| 日期 | 修改 / 创建时间、区间、相对日期、未知值 | `dm:today`、`dm:last7days`、`dm:2025-01..2025-03`、`dc:>=2024`、`dm:unknown` |
| 属性与重复 | Windows 属性、同名、同大小 | `attrib:h`、`attrib:r`、`attrib:d`、`dupe:`、`sizedupe:` |
| 结果限制 | 匹配、计数与导出的总上限 | `count:100` |

- 默认与 Everything 1.4 一致：`|` 比隐含 AND 优先；复杂表达式建议始终加角括号。
- 日期按本地时区解释，`thisweek` 从周一开始，`7days` 含今天。
- 全局正则开关会把整个搜索框视为 .NET 正则；需要混用普通查询时，关掉开关并对单项写 `regex:`。
- 正则索引过滤使用 .NET 非回溯语法，不支持环视与反向引用；普通规则继续使用轻量 Glob。

## 命令行

```powershell
.\ScopeFind.exe -search '合同 ext:pdf' -filter Document
.\ScopeFind.exe -path 'C:\Docs' -search 'dm:last7days'
.\ScopeFind.exe -parent 'C:\Docs' -filename 'Budget 2025.xlsx'
.\ScopeFind.exe -filelist 'C:\Archive\Backup.efu' -s 'ext:pdf'
```

- `-s` / `-search`，以及 `-case`、`-matchpath`、`-wholeword`、`-regex` 和对应否定开关可用于一次启动；`-help` 查看全部选项。
- 重复启动会复用同配置的现有窗口，参数转发给该实例。
- `-path`、`-parent` 只限制本次查询，不修改索引配置；`-filelist` 不修改实时索引。
- 该接口用于驱动 GUI，不是 Everything SDK / ES 的无头查询协议。

## 桌面集成

- **托盘驻留**：在设置 →「界面」（标题栏应用图标菜单 → 设置，或 `Ctrl+P`）勾选「关闭主窗口后在后台运行」并应用（默认关闭）。关闭窗口后索引继续更新，可从托盘恢复或退出。
- **唤起方式**：双击托盘图标、重新启动同一配置的 ScopeFind，或按已设置的全局唤起键。
- **快捷键**：`Ctrl+F` 回到搜索框，`Ctrl+Enter` 打开所在目录，`Ctrl+C` 复制路径，`Ctrl+Shift+C` 复制文件名，`Ctrl+D` 保存书签，`Ctrl+H` 查找历史，`Ctrl+PageUp` / `Ctrl+PageDown` 翻页。
- **真正退出**：使用「文件 → 退出」或托盘右键菜单中的「退出 ScopeFind」。

## 数据与隐私

程序数据默认位于 `%LOCALAPPDATA%\ScopeFind`：

```text
ScopeFind.ini          目录规则与界面配置
Index.sqlite3          实时索引
SearchPresets.json     书签、过滤器与宏
SearchHistory.json     可选搜索历史（默认关闭）
```

- 只读取文件名、路径与文件系统元数据，不读取文件正文。
- 不联网、不上传、不包含遥测；不导入 Everything 数据库，只在用户确认后只读预览其 INI / CSV。
- 移动或卸载程序不会自动删除本地数据；需要时可手动备份或删除该目录。
- 索引可重建，预设与配置可独立备份。

## 从源码构建

### 环境要求

- Windows 10 / 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- PowerShell 5.1 或 PowerShell 7
- Git Bash（用于执行 `manager.sh`）

```bash
git clone <repository-url>
cd scope-find

sh manager.sh doctor   # 检查 SDK / PowerShell / 目标框架
sh manager.sh dev      # 构建 Debug 并启动窗口
sh manager.sh verify   # test + 严格编译 + 文档体检
sh manager.sh package  # 生成调试包与免安装发布包
```

构建产物位于 `dist/dev`（Debug 调试包）与 `dist/release`（`unpack/`、免安装 ZIP、per-user `setup.exe`、`SHA256SUMS.txt`）。Release 为 Windows x64 自包含包，Debug 包依赖 .NET 10 Desktop Runtime。

## manager.sh 命令一览

所有命令都通过 `sh manager.sh <命令>` 执行（Windows 用 Git Bash），与 `sh manager.sh help` 一致。开关写成 `--kebab-case`（会转成 PowerShell 的 `-PascalCase`）：

| 命令 | 说明 |
|---|---|
| `build` | 构建解决方案（Debug；`--configuration Release` 出 Release） |
| `dev` | 构建 Debug 并启动窗口（本仓库实例先请求正常退出） |
| `run` | 启动已构建的应用（没有构建产物时先构建） |
| `start` | 同 `run`（后台启动并记录 `.runtime/app.json`） |
| `stop` | 请求前台或托盘中的受管应用正常退出，默认最多等 30 秒（绝不强杀） |
| `restart` | `stop` 后再 `start` |
| `status` | 查看是否在运行（pid、exe、启动时间） |
| `test` | `dotnet test` |
| `verify` | 交付前总检：test + 严格编译（warnaserror）+ check-docs |
| `package` | 出包到 `dist/dev`（Debug 调试包）与 `dist/release`（`unpack/` + 免安装 zip + per-user setup + SHA256SUMS；本仓库实例先请求正常退出） |
| `clean` | 清理 bin/obj、`dist/`、`.runtime/staging` |
| `doctor` | 检查 .NET SDK / PowerShell / 目标框架 |
| `check-docs` | 文档体系机械体检（同 `sh check-docs.sh`） |
| `help` | 显示本帮助 |

`package` 也接受 `pack` 别名。脚本绝不会强杀应用进程：`stop` 只发送正常关闭请求，超时后报告给用户；`dev` 与 `package` 在构建前也只会请求本仓库内的运行实例正常退出，仍不会强杀。

## 双击脚本（Windows）

| 脚本 | 作用 |
|---|---|
| `dev.bat` | 请求本仓库内运行的实例正常退出，构建 Debug 并运行 |
| `run.bat [dev\|release]` | 启动本仓库的构建产物，默认 Debug |
| `stop.bat` | 请求本仓库的受管实例正常退出（不强杀） |
| `build.bat` | 构建解决方案 |
| `test.bat` | 运行 Core 与 WPF 集成测试 |
| `verify.bat` | 运行测试、严格编译、检查文档 |
| `ci.bat` | clean → verify → package |
| `package.bat` | 生成 Debug 与独立 Release 包；本仓库实例会先收到正常退出请求 |
| `clean.bat` | 清理本仓库的构建产物 |

`SCOPE_FIND_NO_PAUSE=1` 可关掉批处理失败时的暂停。

## 测试与基准

```bash
sh manager.sh test
sh manager.sh verify
```

- 测试覆盖真实目录、索引、迁移、查询、文件格式，以及 WPF STA 集成用例。
- 使用 `SCOPE_FIND_PROFILE` 可隔离临时 GUI 测试配置。
- 规模基准示例：

  ```bash
  SCOPE_FIND_BENCHMARK_FILES=100000 \
    dotnet test tests/ScopeFind.Tests -c Release \
    --filter ReportStartupAndQueryLatency \
    --logger "console;verbosity=detailed"
  ```

## 项目结构

```text
src/ScopeFind.Core/         目录规则、索引、查询、配置与 EFU
src/ScopeFind.App/          WPF 应用、桌面集成与单实例转发
tests/ScopeFind.Tests/      Core 回归与可复测基准
tests/ScopeFind.App.Tests/  WPF STA 集成测试
scripts/                    构建 / 启停 / 验证 / 打包
docs/                       使用说明与图标资源
```

版本号与目标框架的唯一出处是 [`Directory.Build.props`](Directory.Build.props)。

## 兼容性与限制

- **平台**：仅支持 Windows x64（WPF）。
- **索引范围**：支持本地磁盘与普通 UNC 路径；跳过 Windows 重解析点。
- **不提供**：文件正文搜索、Everything 数据库导入、卷级 MFT / USN 快路径、原生 SDK、HTTP / ETP 服务。
- **性能边界**：大规模无选择性字符串、复杂正则、深分页和全量导出可能变慢。建议先用目录、前缀、扩展名缩小范围。
- **实时性**：权限不足、目录长期离线或监听异常时，可以查询上次快照，但不保证实时；可按 `F5` 手动校准。
- **兼容性**：作为独立实现，不使用 Everything 的 DLL 或二进制文件。

## 常见问题

<details>
<summary><strong>需要安装 Everything 吗？</strong></summary>

不需要。ScopeFind 使用自己的 SQLite 索引，不会读取或修改 Everything 数据库；只提供 INI / CSV 的只读预览导入。
</details>

<details>
<summary><strong>需要管理员权限吗？</strong></summary>

不需要。应用以普通用户权限运行，不安装服务或驱动。
</details>

<details>
<summary><strong>会读取文件内容吗？</strong></summary>

不会。只处理文件名、路径与文件系统元数据。EFU 清单中的文件也不会被打开或读取。
</details>

<details>
<summary><strong>配置和索引存在哪里？</strong></summary>

默认在 `%LOCALAPPDATA%\ScopeFind`。移动或卸载程序不会删除这些数据。
</details>

<details>
<summary><strong>为什么刚修改的文件没有立刻出现？</strong></summary>

先等待目录监听或定时校准；也可以按 `F5` 手动校准。目录离线或权限不足时，界面会保留上次快照并显示状态。
</details>

<details>
<summary><strong>和 Everything 有什么区别？</strong></summary>

ScopeFind 只索引你选择的目录，不需要管理员权限或卷级服务，也不提供正文搜索、HTTP / ETP 和 Everything SDK 兼容。它复用 Everything 的常用查询语法与操作习惯。
</details>

## 参与贡献

欢迎提交 Issue 和 Pull Request。

1. 先阅读 [`AGENTS.md`](AGENTS.md) 的工作规则与 [`ARCHITECTURE.md`](ARCHITECTURE.md) 的代码导航。
2. 提交前运行 `sh manager.sh verify`，确保测试、严格编译和文档体检全部通过。
3. 遵循仓库的提交信息约定：`新增：` / `修复：` / `变更：` 等。
4. 不要提交个人路径、凭据、日志、用户配置或真实业务数据。
5. 面向使用者的改动请同步更新 [`CHANGELOG.md`](CHANGELOG.md)。

## 许可证

本项目采用 [MIT 许可证](LICENSE)。Copyright © 2026 ScopeFind。

## 参考

- Everything 搜索语法：<https://www.voidtools.com/support/everything/searching/>
- Everything INI 配置：<https://www.voidtools.com/support/everything/ini/>
- Everything 文件列表：<https://www.voidtools.com/support/everything/file_lists/>
- Everything 命令行选项：<https://www.voidtools.com/support/everything/command_line_options/>
