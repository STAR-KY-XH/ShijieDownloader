using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// 视界下载器 启动器
// 作用：双击即启动下载器；如果已经在跑，就把已有窗口叫到前台，不重复开第二个。
static class Launcher
{
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [STAThread]
    static void Main()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string target = Path.Combine(Path.Combine(baseDir, "DafeiyuTube"), "Shijie.exe");
        if (!File.Exists(target))
            target = Path.Combine(baseDir, "Shijie.exe");
        if (!File.Exists(target))
        {
            MessageBox.Show("找不到 Shijie.exe。\r\n请把本启动器放在下载器目录下（与 DafeiyuTube 文件夹同级）。",
                "视界下载器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        // 已经在运行？把窗口捞到前台即可，避免开第二个实例抢同一个下载目录。
        try
        {
            Process[] running = Process.GetProcessesByName("Shijie");
            for (int i = 0; i < running.Length; i++)
            {
                IntPtr h = running[i].MainWindowHandle;
                if (h != IntPtr.Zero)
                {
                    ShowWindow(h, 9); // SW_RESTORE
                    SetForegroundWindow(h);
                    return;
                }
            }
        }
        catch { }

        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(target);
            psi.WorkingDirectory = Path.GetDirectoryName(target);
            psi.UseShellExecute = true;
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法启动视界下载器。请确认已完整解压到当前用户可读取的目录，且运行依赖齐全。\r\n错误类型：" + ex.GetType().Name,
                "视界下载器", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
