# ScopeFind 图标

定位：**只在选定目录内查找**。青蓝文件夹代表搜索范围，白色放大镜代表检索，镜心的薄荷色焦点表示命中。深蓝圆角底和高对比轮廓适合浅色、深色桌面，也便于在 16 px 下分辨主体。

## 文件

- `scope-find.svg`：唯一可编辑图形源。512 × 512 viewBox、圆角外透明，无字体、脚本或外部资源。
- `scope-find-1024.png`：大尺寸预览与复用图。
- `scope-find-{512,256,128,64,48,32,16}.png`：常用尺寸，保留透明通道。
- `scope-find.ico`：Windows 图标，含 **16、24、32、48、64、128、256 px** 七个 32 位 RGBA PNG 帧；24 px 仅内嵌于 ICO。
- `_build.py`：从 SVG 重新生成 PNG 和 ICO。ScopeFind 仅支持 Windows，不生成 macOS ICNS。

## 配色

| 元素 | 颜色 |
|---|---|
| 圆角底 | `#254a72` → `#152e52` → `#0b1832` 深蓝渐变 |
| 文件夹正面 | `#abf3ff` → `#37badf` 青蓝渐变 |
| 放大镜 | `#ffffff` → `#c3f0ff`；深蓝镜面与外轮廓 |
| 镜心 | `#67efc3` 薄荷绿 |

## 编辑和导出

修改 SVG 后，在仓库根目录执行：

```powershell
python docs/icons/_build.py
```

需要 Python 3、Pillow 与 Microsoft Edge。脚本以隔离的无头浏览器配置将本地 SVG 渲染为 2048 × 2048 的透明位图，再从该位图直接缩放至各目标尺寸，不逐级缩图。若自动检测不到 Edge，可设置 `SCOPE_FIND_EDGE` 指向 `msedge.exe`。

WPF 项目直接引用本目录的 ICO 来生成 EXE 图标和窗口图标，不维护第二份副本，也不在编译时运行导出脚本。重新生成后正常构建即可使用新图标。
