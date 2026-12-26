using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("WiFiAutoSelect")]
[assembly: System.Reflection.AssemblyProduct("WiFiAutoSelect")]
[assembly: System.Reflection.AssemblyDescription("WiFi AP 自动测速选优（基于 WiFiManager）")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace WiFiAutoSelect
{
    class Ap
    {
        public string SSID = "";
        public string Bssid = "";
        public int Rssi;
        public int Quality;
        public double Freq;
        public string Band = "";
        public int Channel;
        public string Phy = "";
        public string PhyName = "";
        public bool Tested;
        public bool Connected;
        public string Status = "未测试";
        public double PingAvg = -1, PingMax = -1, PingJitter = -1, PingLoss = -1;
        public double DownMbps = -1;
        public double Score = -1;
    }

    class PingStats
    {
        public double Avg = -1, Max = -1, Jitter = -1, Loss = -1;
    }

    // 用 WLAN API 直接读当前连接（不依赖 netsh 的本地化输出）
    static class NativeWifi
    {
        [StructLayout(LayoutKind.Sequential)]
        struct DOT11_SSID
        {
            public uint uSSIDLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] ucSSID;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WLAN_ASSOCIATION_ATTRIBUTES
        {
            public DOT11_SSID dot11Ssid;
            public int dot11BssType;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] dot11Bssid;
            public int dot11PhyType;
            public uint uDot11PhyIndex;
            public uint wlanSignalQuality;
            public uint ulRxRate;
            public uint ulTxRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WLAN_SECURITY_ATTRIBUTES
        {
            [MarshalAs(UnmanagedType.Bool)] public bool bSecurityEnabled;
            [MarshalAs(UnmanagedType.Bool)] public bool bOneXEnabled;
            public int dot11AuthAlgorithm;
            public int dot11CipherAlgorithm;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WLAN_CONNECTION_ATTRIBUTES
        {
            public int isState;
            public int wlanConnectionMode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strProfileName;
            public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
            public WLAN_SECURITY_ATTRIBUTES wlanSecurityAttributes;
        }

        [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint ver, IntPtr pReserved, out uint negotiated, out IntPtr hClient);
        [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr hClient, IntPtr pReserved);
        [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr hClient, IntPtr pReserved, out IntPtr ppInterfaceList);
        [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr hClient, ref Guid pInterfaceGuid, uint OpCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, out uint pWlanOpcodeValueType);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr pMemory);

        public static bool TryGetCurrent(out bool connected, out string ssid, out string bssid, out int quality, out uint rx, out uint tx)
        {
            connected = false; ssid = ""; bssid = ""; quality = 0; rx = 0; tx = 0;
            IntPtr h; uint neg;
            if (WlanOpenHandle(2, IntPtr.Zero, out neg, out h) != 0) return false;
            try
            {
                IntPtr pList;
                if (WlanEnumInterfaces(h, IntPtr.Zero, out pList) != 0) return false;
                try
                {
                    int n = Marshal.ReadInt32(pList);
                    if (n <= 0) return true;
                    Guid g = (Guid)Marshal.PtrToStructure(new IntPtr(pList.ToInt64() + 8), typeof(Guid));
                    IntPtr pData; uint sz; uint op;
                    if (WlanQueryInterface(h, ref g, 7, IntPtr.Zero, out sz, out pData, out op) != 0) return true;
                    try
                    {
                        WLAN_CONNECTION_ATTRIBUTES ca = (WLAN_CONNECTION_ATTRIBUTES)Marshal.PtrToStructure(pData, typeof(WLAN_CONNECTION_ATTRIBUTES));
                        connected = (ca.isState == 1);
                        if (ca.wlanAssociationAttributes.dot11Ssid.ucSSID != null)
                        {
                            int len = (int)ca.wlanAssociationAttributes.dot11Ssid.uSSIDLength;
                            if (len > 32) len = 32;
                            ssid = Encoding.UTF8.GetString(ca.wlanAssociationAttributes.dot11Ssid.ucSSID, 0, len);
                        }
                        byte[] b = ca.wlanAssociationAttributes.dot11Bssid;
                        if (b != null && b.Length == 6)
                            bssid = string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}", b[0], b[1], b[2], b[3], b[4], b[5]);
                        quality = (int)ca.wlanAssociationAttributes.wlanSignalQuality;
                        rx = ca.wlanAssociationAttributes.ulRxRate;
                        tx = ca.wlanAssociationAttributes.ulTxRate;
                    }
                    finally { WlanFreeMemory(pData); }
                }
                finally { WlanFreeMemory(pList); }
            }
            finally { WlanCloseHandle(h, IntPtr.Zero); }
            return true;
        }
    }

    class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    class MainForm : Form
    {
        ComboBox cboSsid;
        Button btnScan, btnTest, btnStop, btnLock;
        NumericUpDown numSec, numPing;
        TextBox txtUrl;
        CheckBox chkLockBest;
        DataGridView dgv;
        ProgressBar prog;
        Label lblStatus, lblCur;
        TextBox txtLog;
        System.Windows.Forms.Timer timer;

        List<Ap> aps = new List<Ap>();
        Process connectProc;
        Process lockProc;
        Thread testThread;
        volatile bool cancel;
        volatile bool testing;
        string wmExe;
        string testSsid = "";
        string origConnMode = "";

        public MainForm()
        {
            wmExe = Path.Combine(Application.StartupPath, "WiFiManager.exe");
            BuildUi();
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 2000;
            timer.Tick += delegate { UpdateCurrent(); };
            timer.Start();
        }

        // ---------------- UI ----------------
        void BuildUi()
        {
            this.Text = "WiFi AP 自动测速选优 v1.0  (基于 WiFiManager)";
            this.Size = new Size(1240, 800);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("Microsoft YaHei UI", 9F);
            this.AutoScaleMode = AutoScaleMode.None;
            try { this.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = 104;

            Label l1 = new Label(); l1.Text = "SSID:"; l1.Location = new Point(12, 12); l1.AutoSize = true;
            cboSsid = new ComboBox();
            cboSsid.Location = new Point(56, 8); cboSsid.Width = 260;
            cboSsid.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSsid.SelectedIndexChanged += delegate { RefreshGrid(); };

            btnScan = new Button(); btnScan.Text = "扫描 AP"; btnScan.Location = new Point(330, 6); btnScan.Width = 90;
            btnScan.Click += BtnScan_Click;
            btnTest = new Button(); btnTest.Text = "开始自动测速"; btnTest.Location = new Point(428, 6); btnTest.Width = 120;
            btnTest.Click += BtnTest_Click;
            btnStop = new Button(); btnStop.Text = "停止"; btnStop.Location = new Point(556, 6); btnStop.Width = 70;
            btnStop.Click += BtnStop_Click;
            btnLock = new Button(); btnLock.Text = "锁定最佳"; btnLock.Location = new Point(634, 6); btnLock.Width = 90;
            btnLock.Click += BtnLock_Click;

            Label l2 = new Label(); l2.Text = "测速时长(秒):"; l2.Location = new Point(12, 46); l2.AutoSize = true;
            numSec = new NumericUpDown();
            numSec.Location = new Point(112, 42); numSec.Width = 55; numSec.Minimum = 2; numSec.Maximum = 30; numSec.Value = 5;
            Label l3 = new Label(); l3.Text = "Ping 次数:"; l3.Location = new Point(180, 46); l3.AutoSize = true;
            numPing = new NumericUpDown();
            numPing.Location = new Point(258, 42); numPing.Width = 55; numPing.Minimum = 2; numPing.Maximum = 30; numPing.Value = 10;
            Label l4 = new Label(); l4.Text = "测速 URL:"; l4.Location = new Point(326, 46); l4.AutoSize = true;
            txtUrl = new TextBox();
            txtUrl.Location = new Point(394, 42); txtUrl.Width = 430;
            txtUrl.Text = "https://mirrors.tuna.tsinghua.edu.cn/ubuntu/ls-lR.gz";
            chkLockBest = new CheckBox();
            chkLockBest.Text = "测完锁定最佳 AP"; chkLockBest.Location = new Point(840, 42); chkLockBest.AutoSize = true;

            Label lblWarn = new Label();
            lblWarn.Text = "⚠ 测速会消耗流量：按流量计费或有限额的网络（校园网/企业网/手机热点等）请先确认，再把测速时长调小";
            lblWarn.ForeColor = Color.FromArgb(180, 90, 0);
            lblWarn.AutoSize = true;
            lblWarn.Location = new Point(12, 72);

            top.Controls.AddRange(new Control[] { l1, cboSsid, btnScan, btnTest, btnStop, btnLock,
                l2, numSec, l3, numPing, l4, txtUrl, chkLockBest, lblWarn });

            dgv = new DataGridView();
            dgv.Dock = DockStyle.Fill;
            dgv.ReadOnly = true;
            dgv.AllowUserToAddRows = false;
            dgv.AllowUserToDeleteRows = false;
            dgv.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            dgv.MultiSelect = false;
            dgv.RowHeadersVisible = false;
            dgv.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            dgv.BackgroundColor = Color.White;
            dgv.Columns.Add("rank", "#");
            dgv.Columns.Add("bssid", "BSSID");
            dgv.Columns.Add("rssi", "信号 dBm");
            dgv.Columns.Add("quality", "质量 %");
            dgv.Columns.Add("band", "频段");
            dgv.Columns.Add("channel", "信道");
            dgv.Columns.Add("phy", "代际");
            dgv.Columns.Add("status", "状态");
            dgv.Columns.Add("avg", "延迟 ms");
            dgv.Columns.Add("max", "最大 ms");
            dgv.Columns.Add("jitter", "抖动 ms");
            dgv.Columns.Add("loss", "丢包 %");
            dgv.Columns.Add("down", "下载 Mbps");
            dgv.Columns.Add("score", "评分");
            dgv.Columns["rank"].FillWeight = 22;
            dgv.Columns["bssid"].FillWeight = 105;
            dgv.Columns["rssi"].FillWeight = 40;
            dgv.Columns["quality"].FillWeight = 42;
            dgv.Columns["band"].FillWeight = 42;
            dgv.Columns["channel"].FillWeight = 32;
            dgv.Columns["phy"].FillWeight = 50;
            dgv.Columns["status"].FillWeight = 55;
            dgv.Columns["avg"].FillWeight = 42;
            dgv.Columns["max"].FillWeight = 42;
            dgv.Columns["jitter"].FillWeight = 42;
            dgv.Columns["loss"].FillWeight = 42;
            dgv.Columns["down"].FillWeight = 80;
            dgv.Columns["score"].FillWeight = 55;

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 190;

            prog = new ProgressBar();
            prog.Location = new Point(12, 4); prog.Width = 1180; prog.Height = 16;
            lblStatus = new Label();
            lblStatus.Location = new Point(12, 24); lblStatus.AutoSize = true; lblStatus.Text = "就绪";
            lblCur = new Label();
            lblCur.Location = new Point(12, 44); lblCur.AutoSize = true; lblCur.Text = "当前连接: -";

            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.Location = new Point(12, 70);
            txtLog.Width = 1180;
            txtLog.Height = 110;
            txtLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            bottom.Controls.AddRange(new Control[] { prog, lblStatus, lblCur, txtLog });

            this.Controls.Add(dgv);
            this.Controls.Add(bottom);
            this.Controls.Add(top);

            // 高 DPI 缩放：按屏幕 DPI 整体放大控件（2560x1600 150% 下文字才不被裁）
            try
            {
                float sf = 1f;
                using (Graphics g = this.CreateGraphics()) { sf = g.DpiX / 96f; }
                if (sf > 1.01f) this.Scale(new SizeF(sf, sf));
                // DataGridView 的表头高度不会跟着 Scale，高 DPI 下会被裁一半，手动设置
                dgv.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
                dgv.ColumnHeadersHeight = (int)Math.Ceiling(30 * sf);
                dgv.RowTemplate.Height = (int)Math.Ceiling(24 * sf);
                dgv.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
                dgv.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            }
            catch { }

            this.Shown += delegate { BtnScan_Click(null, EventArgs.Empty); };
            this.FormClosing += delegate {
                cancel = true;
                RestoreProfileMode();
                KillProc(connectProc);
                KillProc(lockProc);
            };
        }

        // ---------------- helpers ----------------
        void Log(string s)
        {
            if (this.InvokeRequired)
            {
                try { this.BeginInvoke(new Action<string>(Log), s); } catch { }
                return;
            }
            txtLog.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\r\n");
            if (txtLog.TextLength > 40000) txtLog.Text = txtLog.Text.Substring(txtLog.TextLength - 20000);
        }

        void SetStatus(string s)
        {
            if (this.InvokeRequired) { try { this.BeginInvoke(new Action<string>(SetStatus), s); } catch { } return; }
            lblStatus.Text = s;
        }

        string Fmt(double v)
        {
            if (v < 0) return "-";
            return v.ToString("0.0", CultureInfo.InvariantCulture);
        }

        string GetSelectedSsid()
        {
            if (cboSsid.SelectedIndex < 0) return "";
            return Convert.ToString(cboSsid.SelectedItem);
        }

        static void KillProc(Process p)
        {
            if (p == null) return;
            try { if (!p.HasExited) p.Kill(); } catch { }
        }

        // ---------------- scan ----------------
        string RunWm(string args)
        {
            if (!File.Exists(wmExe)) throw new Exception("找不到 WiFiManager.exe: " + wmExe);
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = wmExe;
            psi.Arguments = args;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string e = p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                return o + "\n" + e;
            }
        }

        // README: BSSID mode vs AutoConfig conflict -> set profile connectionmode=manual while testing
        string GetProfileConnMode(string ssid)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("netsh", string.Format("wlan show profile name=\"{0}\"", ssid));
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.Default;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);
                    Match m = Regex.Match(o, @"Connection mode\s*:\s*(.+)");
                    if (m.Success) return m.Groups[1].Value.Trim();
                }
            }
            catch { }
            return "";
        }

        void SetProfileConnMode(string ssid, string mode)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("netsh",
                    string.Format("wlan set profileparameter name=\"{0}\" connectionmode={1}", ssid, mode));
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.Default;
                using (Process p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                }
            }
            catch { }
        }

        void RestoreProfileMode()
        {
            if (testSsid == "") return;
            string ssid = testSsid;
            testSsid = "";
            string mode = (origConnMode.IndexOf("automatic", StringComparison.OrdinalIgnoreCase) >= 0) ? "auto" : "manual";
            if (origConnMode == "") mode = "auto";
            SetProfileConnMode(ssid, mode);
            Log("已恢复 " + ssid + " 的连接模式: " + mode);
        }

        void BtnScan_Click(object sender, EventArgs e)
        {
            if (testing) return;
            btnScan.Enabled = false;
            SetStatus("正在扫描...");
            Thread t = new Thread(DoScan);
            t.IsBackground = true;
            t.Start();
        }

        string PhyToName(string phy)
        {
            string p = (phy == null ? "" : phy).ToLowerInvariant();
            if (p == "ht") return "Wi-Fi 4";
            if (p == "vht") return "Wi-Fi 5";
            if (p == "he") return "Wi-Fi 6";
            if (p == "eht") return "Wi-Fi 7";
            if (p == "ofdm") return "802.11a/g";
            if (p == "dsss") return "802.11b";
            return phy;
        }

        int FreqToChannel(double f)
        {
            if (f < 3000) return (int)Math.Round((f - 2407) / 5.0);
            if (f < 5900) return (int)Math.Round((f - 5000) / 5.0);
            return (int)Math.Round((f - 5950) / 5.0) + 1;
        }

        List<Ap> ParseBssid(string output)
        {
            List<Ap> list = new List<Ap>();
            Regex re = new Regex(@"BSSID:\s*([0-9A-Fa-f:]{17})\s*,\s*SSID:\s*(.*?)\s*,\s*RSSI:\s*(-?\d+)\s*dBm\s*,\s*LinkQuality:\s*(\d+)%\s*,\s*Freq:\s*([\d.]+)\s*MHz\s*\(([^)]*)\)\s*,\s*Type:\s*\w+\s*,\s*PHY:\s*(\w+)");
            foreach (string raw in output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Match m = re.Match(raw);
                if (!m.Success) continue;
                Ap a = new Ap();
                a.Bssid = m.Groups[1].Value.ToUpperInvariant();
                a.SSID = m.Groups[2].Value;
                try { a.Rssi = int.Parse(m.Groups[3].Value); } catch { a.Rssi = 0; }
                try { a.Quality = int.Parse(m.Groups[4].Value); } catch { a.Quality = 0; }
                try { a.Freq = double.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture); } catch { a.Freq = 0; }
                a.Band = m.Groups[6].Value.Trim();
                a.Phy = m.Groups[7].Value;
                a.PhyName = PhyToName(a.Phy);
                a.Channel = FreqToChannel(a.Freq);
                list.Add(a);
            }
            return list;
        }

        void DoScan()
        {
            try
            {
                string sum = RunWm("scan");
                string det = RunWm("scan -m bssid");
                List<Ap> list = ParseBssid(det);

                Dictionary<string, string> sec = new Dictionary<string, string>();
                Regex rs = new Regex(@"SSID:\s*(.*?)\s*,\s*Signal:\s*\d+%\s*,\s*Security:\s*(.*?)\s*,\s*BSSIDs:");
                foreach (string raw in sum.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    Match m = rs.Match(raw);
                    if (m.Success)
                    {
                        string ss = m.Groups[1].Value;
                        if (!sec.ContainsKey(ss)) sec[ss] = m.Groups[2].Value;
                    }
                }

                List<string> names = list.Select(a => a.SSID).Where(s => s != "").Distinct().OrderBy(s => s).ToList();

                this.BeginInvoke(new Action(delegate
                {
                    aps = list;
                    cboSsid.Items.Clear();
                    foreach (string s in names) cboSsid.Items.Add(s);
                    if (names.Count > 0)
                    {
                        int best = 0;
                        int bestN = -1;
                        for (int i = 0; i < names.Count; i++)
                        {
                            int n = list.Count(a => a.SSID == names[i]);
                            if (n > bestN) { bestN = n; best = i; }
                        }
                        cboSsid.SelectedIndex = best;
                    }
                    RefreshGrid();
                    SetStatus(string.Format("扫描完成：{0} 个 SSID，{1} 个 BSSID", names.Count, list.Count));
                    btnScan.Enabled = true;
                }));
            }
            catch (Exception ex)
            {
                this.BeginInvoke(new Action(delegate
                {
                    SetStatus("扫描失败: " + ex.Message);
                    Log("扫描失败: " + ex.Message);
                    btnScan.Enabled = true;
                }));
            }
        }

        // ---------------- grid ----------------
        void RefreshGrid()
        {
            if (this.InvokeRequired) { try { this.BeginInvoke(new Action(RefreshGrid)); } catch { } return; }
            dgv.Rows.Clear();
            string sel = GetSelectedSsid();
            var rows = aps.Where(a => a.SSID == sel)
                          .OrderByDescending(a => a.Score)
                          .ThenByDescending(a => a.Rssi)
                          .ToList();
            int rank = 1;
            foreach (Ap a in rows)
            {
                int idx = dgv.Rows.Add(
                    rank,
                    a.Bssid,
                    a.Rssi,
                    a.Quality,
                    a.Band,
                    a.Channel,
                    a.PhyName,
                    a.Status,
                    Fmt(a.PingAvg), Fmt(a.PingMax), Fmt(a.PingJitter), Fmt(a.PingLoss),
                    Fmt(a.DownMbps),
                    Fmt(a.Score));
                if (rank == 1 && a.Score >= 0)
                    dgv.Rows[idx].DefaultCellStyle.BackColor = Color.LightGreen;
                if (a.Status == "连不上")
                    dgv.Rows[idx].DefaultCellStyle.ForeColor = Color.Gray;
                rank++;
            }
        }

        // ---------------- connect / measure ----------------
        Process StartConnect(string ssid, string bssid)
        {
            if (!File.Exists(wmExe)) throw new Exception("找不到 WiFiManager.exe: " + wmExe);
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = wmExe;
            psi.Arguments = string.Format("connect -s \"{0}\" -b \"{1}\" -i 5", ssid, bssid);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            Process p = new Process();
            p.StartInfo = psi;
            p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e2)
            {
                if (!string.IsNullOrEmpty(e2.Data)) Log("  wm: " + e2.Data);
            };
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e2)
            {
                if (!string.IsNullOrEmpty(e2.Data)) Log("  wm-err: " + e2.Data);
            };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p;
        }

        void GetNetshState(out string state, out string ssid, out string bssid, out string signal, out string rssi)
        {
            state = ""; ssid = ""; bssid = ""; signal = ""; rssi = "";
            try
            {
                bool conn; int q; uint rx, tx;
                if (!NativeWifi.TryGetCurrent(out conn, out ssid, out bssid, out q, out rx, out tx)) return;
                if (!conn) { state = "disconnected"; return; }
                state = "connected";
                signal = q.ToString();
            }
            catch { }
        }

        bool WaitConnected(string targetBssid, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cancel) return false;
                string state, ssid, bssid, sig, rssi;
                GetNetshState(out state, out ssid, out bssid, out sig, out rssi);
                if (state == "connected" && string.Equals(bssid, targetBssid, StringComparison.OrdinalIgnoreCase))
                    return true;
                Thread.Sleep(700);
            }
            return false;
        }

        string GetGateway()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                    foreach (GatewayIPAddressInformation g in ni.GetIPProperties().GatewayAddresses)
                    {
                        if (g.Address != null && g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                            !g.Address.Equals(IPAddress.Any))
                            return g.Address.ToString();
                    }
                }
            }
            catch { }
            return null;
        }

        PingStats DoPing(string gw, int count)
        {
            PingStats st = new PingStats();
            if (string.IsNullOrEmpty(gw)) return st;
            List<long> times = new List<long>();
            int ok = 0;
            Ping p = new Ping();
            for (int i = 0; i < count; i++)
            {
                if (cancel) break;
                try
                {
                    PingReply r = p.Send(gw, 1000);
                    if (r != null && r.Status == IPStatus.Success)
                    {
                        ok++;
                        times.Add(r.RoundtripTime);
                    }
                }
                catch { }
                Thread.Sleep(120);
            }
            if (count > 0) st.Loss = 100.0 * (count - ok) / count;
            if (times.Count > 0)
            {
                double sum = 0, mx = 0;
                for (int i = 0; i < times.Count; i++)
                {
                    sum += times[i];
                    if (times[i] > mx) mx = times[i];
                }
                st.Avg = sum / times.Count;
                st.Max = mx;
                if (times.Count > 1)
                {
                    double j = 0;
                    for (int i = 1; i < times.Count; i++) j += Math.Abs(times[i] - times[i - 1]);
                    st.Jitter = j / (times.Count - 1);
                }
                else st.Jitter = 0;
            }
            return st;
        }

        double DoDownload(string url, int seconds)
        {
            if (string.IsNullOrEmpty(url)) return -1;
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768 | (SecurityProtocolType)192;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 15000;
                req.ReadWriteTimeout = 8000;
                req.AllowAutoRedirect = true;
                req.UserAgent = "WiFiAutoSelect/1.0";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                {
                    byte[] buf = new byte[131072];
                    Stopwatch sw = Stopwatch.StartNew();
                    long total = 0;
                    while (sw.ElapsedMilliseconds < seconds * 1000L && !cancel)
                    {
                        int n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        total += n;
                    }
                    double el = sw.Elapsed.TotalSeconds;
                    if (el <= 0) return -1;
                    return total * 8.0 / el / 1000000.0;
                }
            }
            catch (Exception ex)
            {
                Log("下载测速失败: " + ex.Message);
                return -1;
            }
        }

        void BtnTest_Click(object sender, EventArgs e)
        {
            if (testing) return;
            string ssid = GetSelectedSsid();
            List<Ap> list = aps.Where(a => a.SSID == ssid).OrderByDescending(a => a.Rssi).ToList();
            if (list.Count == 0)
            {
                MessageBox.Show("请先扫描并选择一个 SSID");
                return;
            }
            if (MessageBox.Show(
                    "测速会实际下载数据（每台 AP 按设定秒数，多台累计可能消耗几十到几百 MB，网速越快消耗越多）。\n\n" +
                    "按流量计费或有限额的网络（校园网、企业网、手机热点等）请先确认资费/额度，确定继续？",
                    "流量提醒", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            foreach (Ap a in list)
            {
                a.Tested = false; a.Connected = false; a.Status = "未测试";
                a.PingAvg = -1; a.PingMax = -1; a.PingJitter = -1; a.PingLoss = -1;
                a.DownMbps = -1; a.Score = -1;
            }
            testing = true;
            cancel = false;
            btnTest.Enabled = false;
            btnScan.Enabled = false;
            btnLock.Enabled = false;
            txtLog.Clear();
            prog.Maximum = list.Count;
            prog.Value = 0;
            RefreshGrid();
            // 按 README 的建议：测试期间把该 SSID 的配置文件设为手动连接，
            // 防止 AutoConfig 在 BSSID 锁定中途自动漫游到更强的 AP。
            testSsid = ssid;
            origConnMode = GetProfileConnMode(ssid);
            SetProfileConnMode(ssid, "manual");
            Log("已把 " + ssid + " 设为手动连接(connectionmode=manual)，原状态: " + (origConnMode == "" ? "未知" : origConnMode));
            testThread = new Thread(new ThreadStart(delegate { DoTest(list); }));
            testThread.IsBackground = true;
            testThread.Start();
        }

        void DoTest(List<Ap> list)
        {
            int idx = 0;
            try
            {
                foreach (Ap ap in list)
                {
                    if (cancel) break;
                    idx++;
                    SetStatus(string.Format("测试 {0}/{1}: {2}  ({3}%)", idx, list.Count, ap.Bssid, ap.Quality));
                    Log("=== 测试 " + ap.Bssid + "  RSSI " + ap.Rssi + " dBm  " + ap.Band);
                    Process conn = StartConnect(ap.SSID, ap.Bssid);
                    connectProc = conn;
                    bool ok = WaitConnected(ap.Bssid, 9000);
                    if (!ok && !cancel)
                    {
                        // 被 AutoConfig 弹回时再试一次
                        KillProc(conn);
                        connectProc = null;
                        Thread.Sleep(600);
                        conn = StartConnect(ap.SSID, ap.Bssid);
                        connectProc = conn;
                        ok = WaitConnected(ap.Bssid, 9000);
                    }
                    if (!ok)
                    {
                        KillProc(conn);
                        connectProc = null;
                        ap.Tested = true;
                        ap.Status = "连不上";
                        Log(ap.Bssid + ": 连接超时/被系统弹回");
                        BeginInvoke(new Action(delegate { RefreshGrid(); prog.Value = Math.Min(idx, prog.Maximum); }));
                        continue;
                    }

                    string state, ssid, bssid, sig, rssi;
                    GetNetshState(out state, out ssid, out bssid, out sig, out rssi);
                    Log("已连接 " + bssid + "  信号 " + sig + "%");

                    string gw = GetGateway();
                    PingStats ps = DoPing(gw, (int)numPing.Value);
                    ap.PingAvg = ps.Avg;
                    ap.PingMax = ps.Max;
                    ap.PingJitter = ps.Jitter;
                    ap.PingLoss = ps.Loss;

                    int secs = (int)numSec.Value;
                    double down = DoDownload(txtUrl.Text.Trim(), secs);
                    ap.DownMbps = down;

                    ap.Tested = true;
                    ap.Connected = true;
                    ap.Status = "完成";
                    Log(string.Format("{0}: 延迟 {1:0.0} ms  丢包 {2:0.0}%  下载 {3:0.0} Mbps",
                        ap.Bssid, ap.PingAvg, ap.PingLoss, ap.DownMbps));

                    KillProc(conn);
                    connectProc = null;
                    BeginInvoke(new Action(delegate { RefreshGrid(); prog.Value = Math.Min(idx, prog.Maximum); }));
                }
            }
            catch (Exception ex)
            {
                Log("测试异常: " + ex.Message);
            }
            finally
            {
                KillProc(connectProc);
                connectProc = null;
                try { BeginInvoke(new Action(FinishTest)); } catch { }
            }
        }

        void FinishTest()
        {
            testing = false;
            string ssid = GetSelectedSsid();

            double maxDown = 0;
            foreach (Ap a in aps)
                if (a.SSID == ssid && a.Connected && a.DownMbps > maxDown) maxDown = a.DownMbps;

            foreach (Ap a in aps)
            {
                if (a.SSID != ssid || !a.Connected) continue;
                double sSpeed = (maxDown > 0 && a.DownMbps > 0) ? (a.DownMbps / maxDown) * 45.0 : 0;
                double sLat = a.PingAvg > 0 ? 25.0 / (1.0 + a.PingAvg / 15.0) : 0;
                double sLoss = a.PingLoss >= 0 ? 15.0 * (100.0 - a.PingLoss) / 100.0 : 0;
                double sSig = 15.0 * a.Quality / 100.0;
                a.Score = Math.Round(sSpeed + sLat + sLoss + sSig, 1);
            }

            RefreshGrid();
            RestoreProfileMode();
            btnTest.Enabled = true;
            btnScan.Enabled = true;
            btnLock.Enabled = true;

            List<Ap> done = aps.Where(a => a.SSID == ssid && a.Score >= 0).OrderByDescending(a => a.Score).ToList();
            if (done.Count > 0)
            {
                Ap best = done[0];
                SetStatus(string.Format("测试完成。最佳 AP: {0}  评分 {1:0.0}", best.Bssid, best.Score));
                Log(string.Format("最佳 AP: {0}  评分 {1:0.0}  下载 {2:0.0} Mbps  延迟 {3:0.0} ms",
                    best.Bssid, best.Score, best.DownMbps, best.PingAvg));
                if (chkLockBest.Checked)
                {
                    KillProc(lockProc);
                    lockProc = StartConnect(best.SSID, best.Bssid);
                    Log("已锁定到最佳 AP: " + best.Bssid);
                }
            }
            else
            {
                SetStatus("测试完成：没有可用的 AP");
            }
        }

        void BtnStop_Click(object sender, EventArgs e)
        {
            cancel = true;
            KillProc(connectProc);
            KillProc(lockProc);
            lockProc = null;
            RestoreProfileMode();
            Log("已停止");
            SetStatus("已停止");
        }

        void BtnLock_Click(object sender, EventArgs e)
        {
            string ssid = GetSelectedSsid();
            List<Ap> done = aps.Where(a => a.SSID == ssid && a.Score >= 0).OrderByDescending(a => a.Score).ToList();
            Ap target = done.Count > 0 ? done[0] : null;
            if (target == null)
            {
                if (dgv.SelectedRows.Count > 0)
                {
                    string b = Convert.ToString(dgv.SelectedRows[0].Cells["bssid"].Value);
                    target = aps.FirstOrDefault(a => a.Bssid == b);
                }
            }
            if (target == null)
            {
                MessageBox.Show("先测速，或在表格里选一行");
                return;
            }
            KillProc(lockProc);
            lockProc = StartConnect(target.SSID, target.Bssid);
            Log("锁定到 " + target.Bssid);
            SetStatus("锁定中: " + target.Bssid);
        }

        void UpdateCurrent()
        {
            string state, ssid, bssid, sig, rssi;
            GetNetshState(out state, out ssid, out bssid, out sig, out rssi);
            if (state == "connected")
                lblCur.Text = string.Format("当前连接: {0} / {1}   信号 {2}%", ssid, bssid, sig);
            else
                lblCur.Text = "当前连接: 未连接";
        }
    }
}
