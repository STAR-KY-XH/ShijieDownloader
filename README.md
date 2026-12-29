# 视界下载器 (Shijie Downloader)

一款 Windows 桌面视频下载器.

## 功能

- 粘贴链接后选择画质和保存目录, 一键开始下载.
- 支持视频和音频分离下载, 再通过 ffmpeg 合并为 MP4.
- 支持 Bilibili 多 P 视频的播放列表选择.
- 支持浏览器登录 Cookie 文件 (cookies.txt), 用于下载需要登录态的视频.
- 支持自定义窗口背景, 并会记住上次设置.

## 使用前准备

1. 确保系统已安装 .NET Framework 4.x 和 WebView2 Runtime.

## 构建

```powershell
powershell -ExecutionPolicy Bypass -File DafeiyuTube/build.ps1
```

## 许可证

MIT License. 详见仓库根目录的 `LICENSE` 文件.