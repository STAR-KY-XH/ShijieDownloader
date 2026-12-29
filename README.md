# 视界下载器 (Shijie Downloader)

一款 Windows 桌面视频下载器, 使用 C# WinForms 构建图形界面, 底层通过 yt-dlp 下载 YouTube 和 Bilibili 视频.

## 功能

- 粘贴链接后选择画质和保存目录, 一键开始下载.
- 支持视频和音频分离下载, 再通过 ffmpeg 合并为 MP4.
- 支持 Bilibili 多 P 视频的播放列表选择.
- 支持浏览器登录 Cookie 文件 (cookies.txt), 用于下载需要登录态的视频.
- 支持自定义窗口背景, 并会记住上次设置.

## 使用前准备

1. 确保系统已安装 .NET Framework 4.x 和 WebView2 Runtime.
2. 在 `DafeiyuTube/tools/` 中放置 `yt-dlp.exe` 和 `ffmpeg.exe`.
3. 首次启动运行 `DafeiyuTube/Shijie.exe`; 如果使用了发布包, 也可以直接运行根目录的启动器.

如需下载需要登录的内容, 请自行将浏览器导出的 Netscape 格式 Cookie 文件命名为 `cookies.txt`, 放在程序目录中. 本仓库不包含任何 Cookie 或账号信息.

## 源码结构

- `DafeiyuTube/Program.cs` - 主界面和下载逻辑.
- `DafeiyuTube/Launcher.cs` - 启动器.
- `DafeiyuTube/build.ps1` - 使用系统自带 csc.exe 的编译脚本.
- `scripts/` - 开发与调试脚本.

## 构建

```powershell
powershell -ExecutionPolicy Bypass -File DafeiyuTube/build.ps1
```

编译需要 Windows 自带的 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`.

## 隐私说明

本仓库不包含 `cookies.txt`、日志、下载历史、`ui.cfg` 或其他本地用户配置.

## 许可证

MIT License. 详见仓库根目录的 `LICENSE` 文件.