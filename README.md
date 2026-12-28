# Lumina Emby (WinUI 3 风格 · Windows 独立客户端)

一款基于 **Windows 11 WinUI 3 (Fluent Design 2)** 设计语言的极简全能 Emby 桌面播放器，支持深/浅 Mica 双主题与旗舰级双语字幕引擎，**零外部环境依赖**。

## GitHub Actions 自动云编译

本项目已内置 `.github/workflows/build-windows.yml` 云端构建流水线。将本仓库代码上传到你的 GitHub 仓库后，GitHub 会在约 1 分钟内自动完成云编译并产出：

1. **标准安装程序**：`Lumina-Emby-WinUI3-Setup-1.0.0-x64.exe`（图形化安装向导，支持自定义安装路径、桌面快捷方式、开始菜单及 Windows 设置卸载）
2. **绿色便携版**：`Lumina-Emby-WinUI3-Portable-1.0.0-x64.zip`（解压后双击 `LuminaEmby.exe` 即用，配置与登录态独立保存在 `./data` 文件夹内）

### 获取编译成品
- **方式一（推荐）**：进入仓库右侧 **Releases** 页面直接下载 `.exe` 与 `.zip`。
- **方式二**：进入仓库顶部 **Actions** 页面 → 点击最新一次绿勾构建记录 → 在页面底部 **Artifacts** 区域下载。
