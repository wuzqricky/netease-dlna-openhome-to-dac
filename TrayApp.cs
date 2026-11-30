using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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
        menu.Items.Add("退出", null, (s, e) =>
        {
            StopStreaming();
            if (s_icon != null) { s_icon.Visible = false; s_icon.Dispose(); s_icon = null; }
            Application.Exit();
        });
        s_icon.ContextMenuStrip = menu;

        ShowToast("网易云推流已开始运行");

        if (s_autoStart) StartStreaming();

        var timer = new System.Windows.Forms.Timer();
        timer.Interval = 3000;
        timer.Tick += (s, e) => MonitorChild();
        timer.Start();

        Application.Run();
        return 0;
    }

    private static string LoopBackExe
    {
        get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "LoopBack.exe"); }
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
