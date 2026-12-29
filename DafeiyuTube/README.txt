视界下载器（Shijie）
==================================

一个 C# / WinForms 写的图形界面，本质是 yt-dlp 的外壳：
粘贴链接 → 选画质 → 选目录 → 点「开始下载」。

怎么启动
--------
双击上一层的「视界下载器.exe」（启动器，会拉起本目录的 Shijie.exe）。
也可以直接双击本目录的 Shijie.exe。

界面说明
--------
- 直角扁平风格，深色卡片分组；标题栏右侧可拖动、双击最大化、边缘可拉伸。
- 标题栏右边的「设背景 / 换背景」按钮：可把任意 jpg/png/bmp/gif 设为窗口背景（自动模糊压暗）。
  右键该按钮可切背景强度：清晰（默认）/ 均衡 / 暗底，或「清除背景」；设置存在本目录 ui.cfg。
- 速度曲线卡右下角是 Y 轴刻度，每次下载实时画吞吐。

第一次用之前
------------
1) YouTube 现在会拦「疑似机器人」（整台机器的出口 IP 被限时，连不带 Cookie 的解析都会失败），
   所以下载它必须带**登录态 Cookie**。程序现在的取用顺序是：

     ① 同级目录的 cookies.txt（浏览器扩展导出，推荐）
        路径：G:\DafeiyuTools\downloader\cookies.txt
        —— 浏览器开着也能读，登录态最完整；
     ② 没有这个文件才退回读 Edge 自带的 cookie（勾「使用登录 Cookie」时），
        而且必须**完全退出 Edge**（托盘也退），新版 Edge 的加密还经常解不开。

   怎么导出 ①（一次性，两分钟）：
     a. Edge 打开 https://microsoftedge.microsoft.com/addons 搜索并安装扩展
        「Get cookies.txt LOCALLY」；
     b. 登录 youtube.com（要能正常看视频），点扩展图标 → Export / 导出；
     c. 把导出的文件另存为 G:\DafeiyuTools\downloader\cookies.txt（Netscape 格式，别改名）；
     d. 回到本程序直接下载即可，程序会自动带 `--cookies`，不用再关浏览器。

2) 如果你有代理，程序会自动读环境变量 HTTPS_PROXY / HTTP_PROXY，也会读 Windows 系统代理
   （HKCU\...\Internet Settings），并传给 yt-dlp。

画质说明
--------
tools 目录里已经有 ffmpeg.exe（约 166MB）和 yt-dlp.exe（约 23MB），
所以现在能走「视频+音频分离下载再合并」，YouTube / B 站都能出 1080p，源站有更高就出 2K / 4K。
如果哪天把 ffmpeg.exe 删了，程序会自动退回「单文件」模式（YouTube 一般最高 720p）。

改代码 / 重新编译
----------------
用 VS Code 打开本文件夹（G:\Microsoft VS Code\code.exe），按 Ctrl+Shift+B
就会调用 build.ps1，用系统自带的 csc.exe 编译（本机没装 .NET SDK，也不需要）。
build.ps1 产物：本目录 Shijie.exe + 上一层 视界下载器.exe（启动器）。

如果下载时提示「Sign in to confirm you're not a bot」
------------------------------------------------------
说明 Cookie 里没有登录态：cookies.txt 只有游客 cookie（PREF / YSC / VISITOR_INFO1_LIVE 这类），
或者文件不存在、只是从浏览器临时导出的空壳。
处理：按上面「第一次用之前」重新导出一次（导出时浏览器必须处于已登录 YouTube 的状态）；
程序不认 `--cookies-from-browser` 的主要原因就是 Edge 157 的 App-Bound Encryption。

声明
----
仅供个人学习与备份自己有权查看的内容；不要用于传播他人作品，
也不要违反 YouTube 的服务条款。
--- 支持的站点 ---
YouTube：tv_embedded 免登录拿 1080p60（被判定 bot 时需要 cookies.txt）。
B 站：bilibili.com/video/BVxxx 与 b23.tv 短链都支持；自动直连（不走代理），未登录最高 1080p；
      大会员画质（1080P+ / 4K / HDR）需要登录态：把浏览器导出的 Netscape cookies.txt 放到本目录即可自动带上。
      多 P 视频会按播放列表列出，可勾选要下载的分 P。
