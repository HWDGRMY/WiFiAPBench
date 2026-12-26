using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("WiFiAutoSelect Installer")]
[assembly: System.Reflection.AssemblyProduct("WiFiAutoSelect")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace WiFiAutoSelectInstaller
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--uninstall")
            {
                Uninstall.Run();
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallForm());
        }
    }

    static class Util
    {
        public const string AppName = "WiFiAutoSelect";
        public const string DisplayName = "WiFi AP 自动测速选优 (WiFiAutoSelect)";
        public const string Version = "1.0.0";
        public const string ShortcutName = "WiFi AP 自动测速选优";
        public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WiFiAutoSelect";
        public static readonly string DefaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName);

        public static string DesktopLnk
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName + ".lnk"); }
        }

        public static string StartMenuDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName); }
        }

        public static string StartMenuLnk
        {
            get { return Path.Combine(StartMenuDir, ShortcutName + ".lnk"); }
        }

        public static void Extract(string resName, string dest)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
            {
                if (s == null) throw new Exception("缺少内嵌资源: " + resName);
                using (FileStream f = File.Create(dest)) s.CopyTo(f);
            }
        }

        public static void CreateShortcut(string lnk, string target, string workDir, string desc, string icon)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
            st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { icon });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        public static void DeleteShortcut(string lnk)
        {
            try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }
        }

        public static void KillApp()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("WiFiAutoSelect"))
                {
                    try { p.Kill(); p.WaitForExit(2000); } catch { }
                }
            }
            catch { }
        }
    }

    class InstallForm : Form
    {
        TextBox txtDir;
        CheckBox chkDesktop, chkRun;
        Button btnInstall, btnCancel, btnBrowse;
        Label lblStatus;

        public InstallForm()
        {
            this.Text = "WiFiAutoSelect 安装程序";
            this.Size = new Size(520, 300);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.Font = new Font("Microsoft YaHei UI", 9F);
            try { this.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Label lblTitle = new Label();
            lblTitle.Text = "安装 WiFi AP 自动测速选优 (WiFiAutoSelect)";
            lblTitle.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            lblTitle.Location = new Point(16, 14);
            lblTitle.AutoSize = true;

            Label lblVer = new Label();
            lblVer.Text = "版本 1.0.0   ·   需要管理员权限（已在清单中声明）";
            lblVer.Location = new Point(18, 44);
            lblVer.AutoSize = true;
            lblVer.ForeColor = Color.Gray;

            Label lblDir = new Label();
            lblDir.Text = "安装到：";
            lblDir.Location = new Point(16, 84);
            lblDir.AutoSize = true;

            txtDir = new TextBox();
            txtDir.Location = new Point(84, 80);
            txtDir.Width = 330;
            txtDir.Text = Util.DefaultDir;

            btnBrowse = new Button();
            btnBrowse.Text = "浏览...";
            btnBrowse.Location = new Point(420, 79);
            btnBrowse.Width = 70;
            btnBrowse.Click += delegate
            {
                FolderBrowserDialog d = new FolderBrowserDialog();
                d.SelectedPath = txtDir.Text;
                if (d.ShowDialog(this) == DialogResult.OK) txtDir.Text = d.SelectedPath;
            };

            chkDesktop = new CheckBox();
            chkDesktop.Text = "创建桌面快捷方式";
            chkDesktop.Checked = true;
            chkDesktop.AutoSize = true;
            chkDesktop.Location = new Point(84, 116);

            chkRun = new CheckBox();
            chkRun.Text = "安装完成后运行程序";
            chkRun.Checked = true;
            chkRun.AutoSize = true;
            chkRun.Location = new Point(84, 140);

            lblStatus = new Label();
            lblStatus.Text = "";
            lblStatus.AutoSize = true;
            lblStatus.Location = new Point(18, 176);
            lblStatus.ForeColor = Color.DimGray;

            btnInstall = new Button();
            btnInstall.Text = "安装";
            btnInstall.Location = new Point(300, 214);
            btnInstall.Width = 90;
            btnInstall.Click += BtnInstall_Click;

            btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.Location = new Point(400, 214);
            btnCancel.Width = 90;
            btnCancel.Click += delegate { this.Close(); };

            this.Controls.AddRange(new Control[] { lblTitle, lblVer, lblDir, txtDir, btnBrowse,
                chkDesktop, chkRun, lblStatus, btnInstall, btnCancel });

            // 高 DPI 缩放（与主程序一致）：150%/200% 缩放下控件和文字不被裁
            this.AutoScaleMode = AutoScaleMode.None;
            try
            {
                float sf = 1f;
                using (Graphics g = this.CreateGraphics()) { sf = g.DpiX / 96f; }
                if (sf > 1.01f) this.Scale(new SizeF(sf, sf));
            }
            catch { }

            this.AcceptButton = btnInstall;
            this.CancelButton = btnCancel;
        }

        void BtnInstall_Click(object sender, EventArgs e)
        {
            string dir = txtDir.Text.Trim();
            if (dir == "")
            {
                MessageBox.Show(this, "请选择安装目录");
                return;
            }
            try
            {
                btnInstall.Enabled = false;
                lblStatus.Text = "正在安装...";
                Application.DoEvents();

                Util.KillApp();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                string appExe = Path.Combine(dir, "WiFiAutoSelect.exe");
                string wmExe = Path.Combine(dir, "WiFiManager.exe");
                string unExe = Path.Combine(dir, "uninstall.exe");

                Util.Extract("WiFiAutoSelect.exe", appExe);
                Util.Extract("WiFiManager.exe", wmExe);
                try
                {
                    File.Copy(Application.ExecutablePath, unExe, true);
                }
                catch { }

                if (chkDesktop.Checked)
                {
                    if (File.Exists(Util.DesktopLnk)) File.Delete(Util.DesktopLnk);
                    Util.CreateShortcut(Util.DesktopLnk, appExe, dir, "WiFi AP 自动测速选优", appExe + ",0");
                }

                try
                {
                    if (!Directory.Exists(Util.StartMenuDir)) Directory.CreateDirectory(Util.StartMenuDir);
                    if (File.Exists(Util.StartMenuLnk)) File.Delete(Util.StartMenuLnk);
                    Util.CreateShortcut(Util.StartMenuLnk, appExe, dir, "WiFi AP 自动测速选优", appExe + ",0");
                }
                catch { }

                // 卸载信息
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(Util.UninstallKey))
                {
                    k.SetValue("DisplayName", Util.DisplayName);
                    k.SetValue("DisplayVersion", Util.Version);
                    k.SetValue("Publisher", "WiFiAutoSelect");
                    k.SetValue("InstallLocation", dir);
                    k.SetValue("DisplayIcon", appExe + ",0");
                    k.SetValue("UninstallString", "\"" + unExe + "\" --uninstall");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    try
                    {
                        string[] files = Directory.GetFiles(dir);
                        long size = 0;
                        foreach (string f in files) size += new FileInfo(f).Length;
                        k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                    }
                    catch { }
                }

                lblStatus.Text = "安装完成";
                btnInstall.Enabled = true;

                if (chkRun.Checked)
                {
                    try { Process.Start(new ProcessStartInfo(appExe) { WorkingDirectory = dir, UseShellExecute = true }); }
                    catch { }
                }
                MessageBox.Show(this, "安装完成！\n\n快捷键：" + (chkDesktop.Checked ? "已创建桌面快捷方式" : "未创建桌面快捷方式"),
                    "WiFiAutoSelect", MessageBoxButtons.OK, MessageBoxIcon.Information);
                this.Close();
            }
            catch (Exception ex)
            {
                btnInstall.Enabled = true;
                lblStatus.Text = "安装失败";
                MessageBox.Show(this, "安装失败:\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    static class Uninstall
    {
        public static void Run()
        {
            if (MessageBox.Show("确定要卸载 WiFi AP 自动测速选优 (WiFiAutoSelect) 吗？", "卸载",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            string dir = Path.GetDirectoryName(Application.ExecutablePath);
            try { Util.KillApp(); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(Util.UninstallKey, false); } catch { }
            Util.DeleteShortcut(Util.DesktopLnk);
            Util.DeleteShortcut(Util.StartMenuLnk);
            try { if (Directory.Exists(Util.StartMenuDir)) Directory.Delete(Util.StartMenuDir, true); } catch { }

            // 删除自身：延迟后由 cmd 删除目录
            try
            {
                string cmd = "/c ping -n 2 127.0.0.1 >nul & del /f /q \"" + Application.ExecutablePath + "\" & rmdir /s /q \"" + dir + "\"";
                Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                {
                    WindowStyle = ProcessWindowStyle.Hidden,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch { }

            MessageBox.Show("已卸载。", "WiFiAutoSelect", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
