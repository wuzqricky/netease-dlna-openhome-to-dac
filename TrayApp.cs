using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// 托盘控制器（GUI 程序，无控制台窗口）
// 职责：常驻托盘，右键控制「开始/停止推流」；实际推流由隐藏的 LoopBack.exe dlna 子进程完成。
// 用法：LoopBackTray.exe [渲染器名] [--cap 设备名] [--bits 16|24] [--noautostart]
internal static class TrayApp
{
    private static NotifyIcon s_icon;
    private static Process s_child;
    private static bool s_manualStop = false;
    private static string s_renderer = "verox";
    private static string s_cap = "CABLE Input";
    private static int s_bits = 24;
    private static bool s_autoStart = true;
    private static ToolStripMenuItem s_devicesItem;
    private static volatile List<RendererEntry> s_pendingRenderers;

    [STAThread]
    private static int Main(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--cap" && i + 1 < args.Length) s_cap = args[++i];
            else if (a == "--bits" && i + 1 < args.Length) int.TryParse(args[++i], out s_bits);
            else if (a == "--noautostart") s_autoStart = false;
            else if (!a.StartsWith("--")) s_renderer = a;
        }

        LoadConfig();

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        s_icon = new NotifyIcon();
        try { s_icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch { s_icon.Icon = SystemIcons.Application; }
        s_icon.Text = "网易云推流到 VeroX";
        s_icon.Visible = true;

        var menu = new ContextMenuStrip();
        menu.Items.Add("开始推流", null, (s, e) => StartStreaming());
        menu.Items.Add("停止推流", null, (s, e) => StopStreaming());
        menu.Items.Add(new ToolStripSeparator());

        s_devicesItem = new ToolStripMenuItem("推流设备");
        menu.Items.Add(s_devicesItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (s, e) =>
        {
            StopStreaming();
            if (s_icon != null) { s_icon.Visible = false; s_icon.Dispose(); s_icon = null; }
            Application.Exit();
        });
        s_icon.ContextMenuStrip = menu;

        EnsureCable();

        ShowToast("网易云推流已开始运行");

        if (s_autoStart) StartStreaming();

        // 后台扫描局域网设备
        StartDiscovery();

        var timer = new System.Windows.Forms.Timer();
        timer.Interval = 3000;
        timer.Tick += (s, e) => MonitorChild();
        timer.Start();

        // 轮询设备扫描结果并刷新菜单
        var discTimer = new System.Windows.Forms.Timer();
        discTimer.Interval = 500;
        discTimer.Tick += (s, e) => { if (s_pendingRenderers != null) RebuildDevicesMenu(); };
        discTimer.Start();

        Application.Run();
        return 0;
    }

    private static string LoopBackExe
    {
        get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "LoopBack.exe"); }
    }

    private static string ConfigPath
    {
        get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "config.ini"); }
    }

    private static void LoadConfig()
    {
        try
        {
            string path = ConfigPath;
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path))
            {
                int idx = line.IndexOf('=');
                if (idx <= 0) continue;
                string key = line.Substring(0, idx).Trim();
                string val = line.Substring(idx + 1).Trim();
                if (key == "renderer" && !string.IsNullOrEmpty(val))
                    s_renderer = val;
            }
        }
        catch { }
    }

    private static void SaveConfig()
    {
        try
        {
            File.WriteAllText(ConfigPath, "renderer=" + s_renderer + "\r\n", Encoding.UTF8);
        }
        catch { }
    }

    private static void StartStreaming()
    {
        if (s_child != null && !s_child.HasExited) return;
        try
        {
            var psi = new ProcessStartInfo();
            psi.FileName = LoopBackExe;
            psi.Arguments = "dlna " + s_renderer + " --cap \"" + s_cap + "\" --bits " + s_bits;
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            s_child = Process.Start(psi);
            s_manualStop = false;
            s_icon.Text = "网易云推流到 VeroX（推流中）";
            ShowToast("已开始推流");
        }
        catch (Exception ex)
        {
            s_icon.ShowBalloonTip(4000, "网易云推流", "启动失败: " + ex.Message, ToolTipIcon.Error);
        }
    }

    private static void StopStreaming()
    {
        s_manualStop = true;
        if (s_child != null)
        {
            try { if (!s_child.HasExited) s_child.Kill(); } catch { }
            try { s_child.Dispose(); } catch { }
            s_child = null;
        }
        s_icon.Text = "网易云推流到 VeroX（已停止）";
        ShowToast("已停止推流");
    }

    private static void MonitorChild()
    {
        if (s_child != null && s_child.HasExited)
        {
            try { s_child.Dispose(); } catch { }
            s_child = null;
            s_icon.Text = "网易云推流到 VeroX（已停止）";
            if (!s_manualStop)
                s_icon.ShowBalloonTip(3000, "网易云推流", "推流进程已结束", ToolTipIcon.Warning);
        }
    }

    private static void EnsureCable()
    {
        if (s_cap.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) < 0) return;
        if (CheckCableInstalled()) return;
        var r = MessageBox.Show(
            "未检测到 VB-Audio Virtual Cable（用于“只推网易云”的捕获设备）。\n\n是否现在下载并安装？",
            "网易云推流", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r == DialogResult.Yes) InstallCable();
    }

    private static bool CheckCableInstalled()
    {
        try
        {
            var psi = new ProcessStartInfo();
            psi.FileName = LoopBackExe;
            psi.Arguments = "checkcable";
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            using (var p = Process.Start(psi))
            {
                p.WaitForExit(8000);
                return p.ExitCode == 0;
            }
        }
        catch { return true; }
    }

    private static void InstallCable()
    {
        try
        {
            const string url = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack43.zip";
            string zip = Path.Combine(Path.GetTempPath(), "VBCABLE_Driver_Pack43.zip");
            string dir = Path.Combine(Path.GetTempPath(), "VBCABLE_Install");

            using (var wc = new WebClient())
            {
                wc.Proxy = null;
                wc.DownloadFile(url, zip);
            }

            if (Directory.Exists(dir)) { try { Directory.Delete(dir, true); } catch { } }
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, dir);

            string setup = null;
            foreach (var f in Directory.GetFiles(dir, "VBCABLE_Setup_x64.exe", SearchOption.AllDirectories))
            { setup = f; break; }
            if (setup == null)
            {
                MessageBox.Show("安装包解压后未找到 VBCABLE_Setup_x64.exe，请手动到 https://vb-audio.com/Cable 下载安装。",
                    "网易云推流", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var psi = new ProcessStartInfo();
            psi.FileName = setup;
            psi.Verb = "runas"; // 装驱动需要管理员，触发 UAC
            psi.UseShellExecute = true;
            try
            {
                Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) // 用户取消了 UAC
                {
                    MessageBox.Show("已取消安装。", "网易云推流", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                throw;
            }

            MessageBox.Show("已启动 VB-Cable 安装程序，请在弹出的安装窗口里按提示完成安装（如弹出 UAC 和“是否安装此设备软件”请允许）。\n\n安装完成后建议重启电脑；重启后再运行本程序即可正常“只推网易云”。",
                "网易云推流", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("下载/安装 VB-Cable 失败：" + ex.Message + "\n\n请手动到 https://vb-audio.com/Cable 下载安装。",
                "网易云推流", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void StartDiscovery()
    {
        s_pendingRenderers = null;
        SetScanningMenu();
        Thread t = new Thread(() =>
        {
            var list = new List<RendererEntry>();
            try
            {
                var psi = new ProcessStartInfo();
                psi.FileName = LoopBackExe;
                psi.Arguments = "listrenderers";
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                using (var p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    foreach (var line in output.Split('\n'))
                    {
                        var parts = line.Trim().Split('\t');
                        if (parts.Length >= 2 && !string.IsNullOrEmpty(parts[0]) && !string.IsNullOrEmpty(parts[1]))
                            list.Add(new RendererEntry { Ip = parts[0].Trim(), Name = parts[1].Trim() });
                    }
                }
            }
            catch { }
            s_pendingRenderers = list;
        });
        t.IsBackground = true;
        t.Start();
    }

    private static void SetScanningMenu()
    {
        if (s_devicesItem == null) return;
        s_devicesItem.DropDownItems.Clear();
        var refreshItem = new ToolStripMenuItem("刷新设备列表");
        refreshItem.Click += (s, e) => StartDiscovery();
        s_devicesItem.DropDownItems.Add(refreshItem);
        s_devicesItem.DropDownItems.Add(new ToolStripSeparator());
        s_devicesItem.DropDownItems.Add(new ToolStripMenuItem("扫描中…") { Enabled = false });
    }

    private static void RebuildDevicesMenu()
    {
        if (s_devicesItem == null) return;
        var list = s_pendingRenderers;
        if (list == null) return;
        s_pendingRenderers = null;

        s_devicesItem.DropDownItems.Clear();
        var refreshItem = new ToolStripMenuItem("刷新设备列表");
        refreshItem.Click += (s, e) => StartDiscovery();
        s_devicesItem.DropDownItems.Add(refreshItem);
        s_devicesItem.DropDownItems.Add(new ToolStripSeparator());

        if (list.Count == 0)
        {
            s_devicesItem.DropDownItems.Add(new ToolStripMenuItem("（未发现设备）") { Enabled = false });
            return;
        }
        foreach (var r in list)
        {
            var item = new ToolStripMenuItem(r.Name);
            item.Tag = r.Ip;
            item.Checked = r.Ip == s_renderer ||
                r.Name.IndexOf(s_renderer, StringComparison.OrdinalIgnoreCase) >= 0;
            item.Click += (s, e) => SwitchTo(r.Ip, r.Name);
            s_devicesItem.DropDownItems.Add(item);
        }
    }

    private static void SwitchTo(string ip, string name)
    {
        s_renderer = ip;
        SaveConfig();
        foreach (ToolStripItem it in s_devicesItem.DropDownItems)
        {
            var mi = it as ToolStripMenuItem;
            if (mi != null && mi.Tag is string)
                mi.Checked = (string)mi.Tag == ip;
        }
        StopStreaming();
        StartStreaming();
        ShowToast("已切换到 " + name);
    }

    private sealed class RendererEntry
    {
        public string Ip;
        public string Name;
    }

    private static readonly List<ToastForm> s_toasts = new List<ToastForm>();

    private static void ShowToast(string text)
    {
        try
        {
            var f = new ToastForm();
            f.Width = 300;
            f.Height = 64;
            var wa = Screen.PrimaryScreen.WorkingArea;
            f.Location = new Point(wa.Right - f.Width - 24, wa.Bottom - f.Height - 48);

            var lbl = new Label();
            lbl.Dock = DockStyle.Fill;
            lbl.Text = text;
            lbl.TextAlign = ContentAlignment.MiddleCenter;
            lbl.ForeColor = Color.White;
            lbl.Font = new Font("Microsoft YaHei UI", 10f);
            lbl.Padding = new Padding(8);
            f.Controls.Add(lbl);

            lock (s_toasts) s_toasts.Add(f);
            f.FormClosed += (s, e) => { lock (s_toasts) s_toasts.Remove(f); };
            f.Show();
        }
        catch { }
    }

    private sealed class ToastForm : Form
    {
        private System.Windows.Forms.Timer _timer;

        public ToastForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(32, 32, 32);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE：不抢焦点
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW：不出现在 Alt+Tab
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _timer = new System.Windows.Forms.Timer { Interval = 2500 };
            _timer.Tick += (s, ev) => { _timer.Stop(); Close(); };
            _timer.Start();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (_timer != null) _timer.Dispose();
        }
    }
}
