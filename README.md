# Lumina Emby v2.0 — 原生 Windows 11 Fluent 客户端 (.NET 9 + libmpv)

完全原生编译的 Windows Emby 桌面客户端（参考 Mambo 架构与交互逻辑），内置 `libmpv-2.dll` 硬件解码核心，零浏览器封装、零额外运行环境依赖。

## 核心能力
- **100% 原生桌面应用**：.NET 9 官方 Windows 11 Fluent 主题 + DWM Mica 材质，深色/浅色双主题无缝切换，无任何浏览器弹窗。
- **全格式硬解与全音轨支持**：内置 `libmpv-2.dll`，原生解码 H.265 10bit / AV1 / AC3 / E-AC3 / DTS / TrueHD，彻底解决浏览器封装无声音问题，支持播放中实时切换音轨。
- **画质与码率实时切换**：支持原画直连（Direct Play）、4K 40Mbps、1080p 20/10/6Mbps、720p 4Mbps、480p 1.5Mbps，切换时自动保留当前播放进度。
- **原生全能双语字幕**：支持 MKV 内封 ASS 特效 / SRT / 蓝光 PGS 与 Emby 外挂字幕，原生主/副双语双轨（`sid` + `secondary-sid`）、一键互换、±0.1s 时间轴微调、字号/位置/颜色/描边实时调节、编码防乱码、台词全文检索、单句循环、带字幕截图及 Emby 在线字幕下载。
