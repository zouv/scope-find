# ScopeFind

**只查你选的目录**。这是一个参考 Everything 交互的 Windows x64 文件名搜索工具，使用 C#、WPF 和 SQLite，不需要 Everything、服务或管理员权限。

## 快速开始

1. 完整解压 Release ZIP，双击 `ScopeFind.exe`。Release 已包含 .NET Desktop Runtime，可免安装运行。
2. 打开「选项 → 索引目录」，添加一个常用目录。深度为 `1` 时只索引直接子项，为 `0` 时不限。默认不扫描任何目录。
3. 输入 `合同 ext:pdf;docx`、`*.xlsx dm:last7days`，或打开「搜索 → 高级搜索」。按 `Ctrl+D` 保存常用搜索。

## 功能与取舍

- **范围控制**：全局与各根的包含/排除、绝对/相对目录规则、通配符、`regex:`、隐藏/系统项、递归深度、监听与按分钟校准；不跟随重解析点。
- **实时搜索**：复用持久化索引，后台分批扫描与增量维护；输入防抖、可取消查询、索引排序、虚拟表格、分页、按需统计总数。
- **Everything 风格工作流**：常用运算符、路径/类型/时间/大小/属性、同名/同大小、书签、过滤器及宏；可选本地搜索历史。
- **迁移和离线**：只读预览导入 Everything INI / 过滤器 CSV / 书签 CSV；导出全部查询或选中项为 EFU / CSV；EFU 可单独打开并搜索，不会合入实时索引。
- **命令行**：`ScopeFind.exe -search "合同 ext:pdf"` 复用同配置窗口；`-path` 和 `-parent` 只限制查询，不添加索引目录。

参见 [使用与兼容性说明](docs/02-使用说明.md)。ScopeFind 不读取文件正文，不导入 Everything 数据库，不部署卷级 USN 服务，不提供 HTTP / ETP 等对外查询接口。

## 开发

Windows x64，.NET 10 SDK，PowerShell 5.1 / 7；命令行脚本使用 Git Bash。

```bash
sh manager.sh doctor
sh manager.sh dev
sh manager.sh verify
sh manager.sh package
```

## manager.sh 命令一览

所有命令都通过 `sh manager.sh <命令>` 执行（Windows 用 Git Bash），与 `sh manager.sh help` 一致。开关写成 `--kebab-case`（会转成 PowerShell 的 `-PascalCase`）：

| 命令 | 说明 |
|---|---|
| `build` | 构建解决方案（Debug；`--configuration Release` 出 Release） |
| `dev` | 构建 Debug 并启动窗口 |
| `run` | 启动已构建的应用（没有构建产物时先构建） |
| `start` | 同 `run`（后台启动并记录 `.runtime/app.json`） |
| `stop` | 请求前台或托盘中的受管应用正常退出，默认最多等 30 秒（绝不强杀） |
| `restart` | `stop` 后再 `start` |
| `status` | 查看是否在运行（pid、exe、启动时间） |
| `test` | `dotnet test` |
| `verify` | 交付前总检：test + 严格编译（warnaserror）+ check-docs |
| `package` | 出包到 `dist/dev`（Debug 调试包）与 `dist/release`（`unpack/` + 免安装 zip + SHA256SUMS） |
| `clean` | 清理 bin/obj、`dist/`、`.runtime/staging` |
| `doctor` | 检查 .NET SDK / PowerShell / 目标框架 |
| `check-docs` | 文档体系机械体检（同 `sh check-docs.sh`） |
| `help` | 显示本帮助 |

## 双击脚本（Windows）

| 脚本 | 作用 |
|---|---|
| `dev.bat` | 正常关闭本仓库脚本启动的实例，构建 Debug 并运行 |
| `run.bat [dev\|release]` | 启动本仓库的构建产物，默认 Debug |
| `stop.bat` | 请求本仓库的受管实例正常退出（不强杀） |
| `build.bat` | 构建解决方案 |
| `test.bat` | 运行 Core 与 WPF 集成测试 |
| `verify.bat` | 运行测试、严格编译、检查文档 |
| `ci.bat` | clean → verify → package |
| `package.bat` | 生成 Debug 与独立 Release 包；若本仓库程序运行中则提示先关闭 |
| `clean.bat` | 清理本仓库的构建产物 |

`SCOPE_FIND_NO_PAUSE=1` 可关掉批处理失败时的暂停。程序数据独立放在 `%LOCALAPPDATA%\ScopeFind`。

## 项目布局

```text
src/ScopeFind.Core/        目录规则、索引、查询与配置
src/ScopeFind.App/         WPF 应用与单实例转发
tests/ScopeFind.Tests/    Core 回归与可复测基准
tests/ScopeFind.App.Tests/ WPF STA 集成测试
scripts/                   构建 / 启停 / 验证 / 打包
```

> AI 协作入口：[AGENTS.md](AGENTS.md)；代码链路：[ARCHITECTURE.md](ARCHITECTURE.md)。
