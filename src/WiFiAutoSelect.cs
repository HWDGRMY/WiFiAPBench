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
        public int Stations = -1;
        public int UtilPct = -1;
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
        public double UpMbps = -1;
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

        [DllImport("wlanapi.dll")] static extern uint WlanScan(IntPtr hClient, ref Guid pInterfaceGuid, IntPtr pDot11Ssid, IntPtr pIeData, IntPtr pReserved);
        [DllImport("wlanapi.dll")] static extern uint WlanGetNetworkBssList(IntPtr hClient, ref Guid pInterfaceGuid, IntPtr pDot11Ssid, int dot11BssType, bool bSecurityEnabled, IntPtr pReserved, out IntPtr ppWlanBssList);

        public class BssInfo
        {
            public string SSID = "";
            public string Bssid = "";
            public int Rssi;
            public int Quality;
            public int FreqKhz;
            public int PhyType;
            public int BssType;
            public bool HasLoad;
            public int Stations;
            public int Util;
        }

        // WlanScan + WlanGetNetworkBssList：解析每个 BSS 的 IE，取 BSS Load(终端数/信道利用率)
        public static bool TryScanAndGetBss(out List<BssInfo> list)
        {
            list = new List<BssInfo>();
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
                    WlanScan(h, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    Thread.Sleep(2600);
                    IntPtr bssList;
                    if (WlanGetNetworkBssList(h, ref g, IntPtr.Zero, 3, false, IntPtr.Zero, out bssList) != 0) return false;
                    try
                    {
                        int cnt = Marshal.ReadInt32(bssList, 4);
                        const int stride = 360;
                        for (int i = 0; i < cnt; i++)
                        {
                            IntPtr e = new IntPtr(bssList.ToInt64() + 8 + i * stride);
                            int len = Marshal.ReadInt32(e, 0);
                            if (len < 0) len = 0;
                            if (len > 32) len = 32;
                            byte[] sb = new byte[len];
                            Marshal.Copy(new IntPtr(e.ToInt64() + 4), sb, 0, len);
                            BssInfo b = new BssInfo();
                            b.SSID = Encoding.UTF8.GetString(sb);
                            byte[] mb = new byte[6];
                            Marshal.Copy(new IntPtr(e.ToInt64() + 40), mb, 0, 6);
                            b.Bssid = string.Format("{0:X2}:{1:X2}:{2:X2}:{3:X2}:{4:X2}:{5:X2}", mb[0], mb[1], mb[2], mb[3], mb[4], mb[5]);
                            b.BssType = Marshal.ReadInt32(e, 48);
                            b.PhyType = Marshal.ReadInt32(e, 52);
                            b.Rssi = Marshal.ReadInt32(e, 56);
                            b.Quality = Marshal.ReadInt32(e, 60);
                            b.FreqKhz = Marshal.ReadInt32(e, 92);
                            int ieOff = Marshal.ReadInt32(e, 352);
                            int ieSize = Marshal.ReadInt32(e, 356);
                            if (ieSize > 0 && ieSize < 8192)
                            {
                                byte[] ie = new byte[ieSize];
                                Marshal.Copy(new IntPtr(e.ToInt64() + ieOff), ie, 0, ieSize);
                                int p = 0;
                                while (p + 2 <= ie.Length)
                                {
                                    int id = ie[p], l = ie[p + 1];
                                    if (p + 2 + l > ie.Length) break;
                                    if (id == 11 && l == 5)
                                    {
                                        b.HasLoad = true;
                                        b.Stations = ie[p + 2] | (ie[p + 3] << 8);
                                        b.Util = ie[p + 4];
                                    }
                                    p += 2 + l;
                                }
                            }
                            list.Add(b);
                        }
                    }
                    finally { WlanFreeMemory(bssList); }
                }
                finally { WlanFreeMemory(pList); }
            }
            finally { WlanCloseHandle(h, IntPtr.Zero); }
            return true;
        }
    }

    // 可按单元格禁用的按钮列（DataGridViewButtonCell 默认不支持禁用）
    public class GridButtonCell : DataGridViewButtonCell
    {
        public bool EnabledValue = true;

        public override object Clone()
        {
            GridButtonCell c = (GridButtonCell)base.Clone();
            c.EnabledValue = EnabledValue;
            return c;
        }

        protected override void Paint(Graphics graphics, Rectangle clipBounds, Rectangle cellBounds, int rowIndex,
            DataGridViewElementStates elementState, object value, object formattedValue, string errorText,
            DataGridViewCellStyle cellStyle, DataGridViewAdvancedBorderStyle advancedBorderStyle,
            DataGridViewPaintParts paintParts)
        {
            if (EnabledValue)
            {
                base.Paint(graphics, clipBounds, cellBounds, rowIndex, elementState, value, formattedValue,
                    errorText, cellStyle, advancedBorderStyle, paintParts);
                return;
            }
            if ((paintParts & DataGridViewPaintParts.Background) == DataGridViewPaintParts.Background)
            {
                using (SolidBrush b = new SolidBrush(cellStyle.BackColor))
                    graphics.FillRectangle(b, cellBounds);
            }
            if ((paintParts & DataGridViewPaintParts.Border) == DataGridViewPaintParts.Border)
                PaintBorder(graphics, clipBounds, cellBounds, cellStyle, advancedBorderStyle);
            Rectangle r = cellBounds;
            r.Inflate(-2, -2);
            ControlPaint.DrawButton(graphics, r, ButtonState.Inactive);
            TextRenderer.DrawText(graphics, Convert.ToString(formattedValue), cellStyle.Font, r,
                SystemColors.GrayText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    public class GridButtonColumn : DataGridViewButtonColumn
    {
        public GridButtonColumn()
        {
            this.CellTemplate = new GridButtonCell();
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
        TextBox txtUpUrl;
        CheckBox chkMBps;
        RadioButton rbFull, rbQuick;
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
        string roamKeyword = "";
        string roamOrigValue = "";
        bool roamChanged = false;
        string curBssid = "";
        NotifyIcon tray;
        bool exiting = false;
        Ap lockedAp = null;      // 当前已锁定的 AP（手动连接或自动选出的最佳）
        bool singleTest = false; // 当前这轮是否为单行「测试」
        Ap singleAp = null;

        public MainForm()
        {
            wmExe = Path.Combine(Application.StartupPath, "WiFiManager.exe");
            BuildUi();
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 2000;
            timer.Tick += delegate { UpdateCurrent(); };
            timer.Start();
            SetupTray();
        }

        void SetupTray()
        {
            tray = new NotifyIcon();
            try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { tray.Icon = this.Icon; }
            tray.Text = "WiFi AP 自动测速选优";
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("显示主窗口", null, delegate { ShowFromTray(); });
            menu.Items.Add("退出程序（彻底关闭）", null, delegate { ExitApp(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowFromTray(); };
            tray.Visible = false;
        }

        void ShowFromTray()
        {
            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.Activate();
            tray.Visible = false;
        }

        void ExitApp()
        {
            exiting = true;
            DoAsyncRestore();
            KillProc(connectProc);
            KillProc(lockProc);
            if (tray != null) tray.Visible = false;
            this.Close();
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
            top.Height = 170;

            Label l1 = new Label(); l1.Text = "SSID:"; l1.Location = new Point(12, 12); l1.AutoSize = true;
            cboSsid = new ComboBox();
            cboSsid.Location = new Point(56, 8); cboSsid.Width = 260;
            cboSsid.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSsid.SelectedIndexChanged += delegate { RefreshGrid(); };

            btnScan = new Button(); btnScan.Text = "扫描 AP"; btnScan.Location = new Point(330, 6); btnScan.Width = 90;
            btnScan.Click += BtnScan_Click;
            btnTest = new Button(); btnTest.Text = "自动测速并选最佳 AP"; btnTest.Location = new Point(428, 6); btnTest.Width = 160;
            btnTest.Click += BtnTest_Click;
            btnStop = new Button(); btnStop.Text = "停止"; btnStop.Location = new Point(596, 6); btnStop.Width = 70;
            btnStop.Click += BtnStop_Click;
            btnLock = new Button(); btnLock.Text = "锁定最佳"; btnLock.Location = new Point(674, 6); btnLock.Width = 90;
            btnLock.Click += BtnLock_Click;
            chkMBps = new CheckBox(); chkMBps.Text = "速度用 MB/s 显示"; chkMBps.Location = new Point(784, 9); chkMBps.AutoSize = true;
            chkMBps.CheckedChanged += delegate { ApplySpeedUnit(); };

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

            Label l5 = new Label(); l5.Text = "上传 URL:"; l5.Location = new Point(12, 76); l5.AutoSize = true;
            txtUpUrl = new TextBox();
            txtUpUrl.Location = new Point(84, 72); txtUpUrl.Width = 560;
            txtUpUrl.Text = "https://speed.cloudflare.com/__up";

            rbFull = new RadioButton(); rbFull.Text = "完整测速（逐台连接，实测 下载/上传/延迟）";
            rbFull.Location = new Point(660, 70); rbFull.AutoSize = true; rbFull.Checked = true;
            rbQuick = new RadioButton(); rbQuick.Text = "快速评估（不连接，按信标负载估算）";
            rbQuick.Location = new Point(660, 96); rbQuick.AutoSize = true;

            Label lblWarn = new Label();
            lblWarn.Text = "⚠ 测速会消耗流量：按流量计费或有限额的网络（校园网/企业网/手机热点等）请谨慎测试\n注意：测试期间网络会反复断开重连，属正常现象";
            lblWarn.ForeColor = Color.FromArgb(180, 90, 0);
            lblWarn.AutoSize = false;
            lblWarn.Width = 1180;
            lblWarn.Height = 40;
            lblWarn.Location = new Point(12, 122);

            top.Controls.AddRange(new Control[] { l1, cboSsid, btnScan, btnTest, btnStop, btnLock, chkMBps,
                l2, numSec, l3, numPing, l4, txtUrl, l5, txtUpUrl, rbFull, rbQuick, lblWarn });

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
            dgv.CellContentClick += delegate(object s, DataGridViewCellEventArgs e2)
            {
                if (e2.RowIndex < 0 || e2.ColumnIndex < 0) return;
                string col = dgv.Columns[e2.ColumnIndex].Name;
                if (col != "action" && col != "test") return;
                string b = Convert.ToString(dgv.Rows[e2.RowIndex].Cells["bssid"].Value);
                Ap ap = aps.FirstOrDefault(a => a.Bssid == b);
                if (ap == null) return;
                if (col == "action")
                {
                    GridButtonCell cell = dgv.Rows[e2.RowIndex].Cells[e2.ColumnIndex] as GridButtonCell;
                    if (cell == null || !cell.EnabledValue) return;
                    ConnectManually(ap);
                }
                else
                {
                    TestSingle(ap);
                }
            };
            dgv.Columns.Add("rank", "#");
            dgv.Columns.Add("bssid", "BSSID");
            dgv.Columns.Add("rssi", "信号dBm");
            dgv.Columns.Add("quality", "质量%");
            dgv.Columns.Add("band", "频段");
            dgv.Columns.Add("channel", "信道");
            dgv.Columns.Add("phy", "代际");
            dgv.Columns.Add("stations", "终端数");
            dgv.Columns.Add("util", "利用率%");
            dgv.Columns.Add("status", "状态");
            dgv.Columns.Add("avg", "延迟ms");
            dgv.Columns.Add("max", "最大ms");
            dgv.Columns.Add("jitter", "抖动ms");
            dgv.Columns.Add("loss", "丢包%");
            dgv.Columns.Add("down", "下载Mbps");
            dgv.Columns.Add("up", "上传Mbps");
            dgv.Columns.Add("score", "评分");
            GridButtonColumn btnCol = new GridButtonColumn();
            btnCol.Name = "action";
            btnCol.HeaderText = "连接";
            btnCol.FillWeight = 50;
            dgv.Columns.Add(btnCol);
            GridButtonColumn testCol = new GridButtonColumn();
            testCol.Name = "test";
            testCol.HeaderText = "测试";
            testCol.FillWeight = 50;
            dgv.Columns.Add(testCol);
            dgv.Columns["rank"].FillWeight = 22;
            dgv.Columns["bssid"].FillWeight = 105;
            dgv.Columns["rssi"].FillWeight = 40;
            dgv.Columns["quality"].FillWeight = 42;
            dgv.Columns["band"].FillWeight = 42;
            dgv.Columns["channel"].FillWeight = 32;
            dgv.Columns["phy"].FillWeight = 50;
            dgv.Columns["stations"].FillWeight = 36;
            dgv.Columns["util"].FillWeight = 40;
            dgv.Columns["status"].FillWeight = 55;
            dgv.Columns["avg"].FillWeight = 42;
            dgv.Columns["max"].FillWeight = 42;
            dgv.Columns["jitter"].FillWeight = 42;
            dgv.Columns["loss"].FillWeight = 42;
            dgv.Columns["down"].FillWeight = 55;
            dgv.Columns["up"].FillWeight = 55;
            dgv.Columns["score"].FillWeight = 40;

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
                dgv.ColumnHeadersHeight = (int)Math.Ceiling(34 * sf);
                dgv.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
                dgv.RowTemplate.Height = (int)Math.Ceiling(24 * sf);
                dgv.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
                dgv.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            }
            catch { }

            this.Shown += delegate { BtnScan_Click(null, EventArgs.Empty); };
            this.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (exiting) return;
                e.Cancel = true;
                cancel = true;
                DialogResult dr = MessageBox.Show(this,
                    "是否让 WiFiAutoSelect 继续在后台运行？\n\n" +
                    "「是」：最小化到托盘，保持当前 AP 锁定\n" +
                    "「否」：退出程序（会恢复网卡默认设置）\n" +
                    "「取消」：不关闭",
                    "WiFiAutoSelect", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (dr == DialogResult.Yes)
                {
                    this.Hide();
                    tray.Visible = true;
                    tray.ShowBalloonTip(2500, "WiFiAutoSelect", "程序仍在后台运行（保持当前 AP）。双击托盘图标可打开，右键可退出。", ToolTipIcon.Info);
                }
                else if (dr == DialogResult.No)
                {
                    ExitApp();
                }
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

        // 速度显示单位：Mbps 或 MB/s（内部一律按 Mbps 计，显示时 /8）
        string FmtSpeed(double mbps)
        {
            if (mbps < 0) return "-";
            if (chkMBps != null && chkMBps.Checked) return (mbps / 8.0).ToString("0.0", CultureInfo.InvariantCulture);
            return mbps.ToString("0.0", CultureInfo.InvariantCulture);
        }

        void ApplySpeedUnit()
        {
            if (dgv == null || chkMBps == null) return;
            dgv.Columns["down"].HeaderText = chkMBps.Checked ? "下载MB/s" : "下载Mbps";
            dgv.Columns["up"].HeaderText = chkMBps.Checked ? "上传MB/s" : "上传Mbps";
            RefreshGrid();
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

        // ---------------- 网卡“漫游积极性”临时调到最低，测完/退出恢复 ----------------
        string RunPsFile(string script)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "was_" + Guid.NewGuid().ToString("N") + ".ps1");
            try
            {
                File.WriteAllText(tmp, script, Encoding.UTF8);
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File \"" + tmp + "\"");
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(20000);
                    return o;
                }
            }
            catch { return ""; }
            finally { try { File.Delete(tmp); } catch { } }
        }

        void SetRoamLowest()
        {
            if (roamChanged) return;
            try
            {
                string q =
                    "$p = Get-NetAdapterAdvancedProperty -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -match 'Roam|漫游' } | Select-Object -First 1\r\n" +
                    "if ($p) {\r\n" +
                    "  $vals = @($p.ValidRegistryValues) | Where-Object { $_ -match '^\\d+$' } | ForEach-Object { [int]$_ }\r\n" +
                    "  $min = ($vals | Measure-Object -Minimum).Minimum\r\n" +
                    "  $cur = @($p.RegistryValue)[0]\r\n" +
                    "  Write-Output ($p.RegistryKeyword + '|' + $cur + '|' + $min)\r\n" +
                    "}";
                string o = RunPsFile(q).Trim();
                string[] parts = o.Split('|');
                if (parts.Length < 3) { Log("未找到网卡“漫游积极性”属性（跳过）"); return; }
                string kw = parts[0].Trim();
                string cur = parts[1].Trim();
                string minv = parts[2].Trim();
                if (kw == "" || !Regex.IsMatch(kw, "^[A-Za-z0-9_]+$")) return;
                roamKeyword = kw;
                roamOrigValue = cur;
                if (cur == minv) { Log("漫游积极性(" + kw + ")已是最低档 " + minv); return; }
                string s = "Set-NetAdapterAdvancedProperty -RegistryKeyword '" + kw + "' -RegistryValue " + minv + " -NoRestart -ErrorAction SilentlyContinue | Out-Null";
                RunPsFile(s);
                roamChanged = true;
                Log("已把网卡漫游积极性(" + kw + ") 从 " + cur + " 调到 " + minv + "（测完/退出时恢复）");
            }
            catch { }
        }

        void RestoreRoam()
        {
            if (!roamChanged) return;
            roamChanged = false;
            try
            {
                if (roamKeyword == "") return;
                string s = "Set-NetAdapterAdvancedProperty -RegistryKeyword '" + roamKeyword + "' -RegistryValue " + roamOrigValue + " -NoRestart -ErrorAction SilentlyContinue | Out-Null";
                RunPsFile(s);
                Log("已恢复网卡漫游积极性(" + roamKeyword + ") = " + roamOrigValue);
            }
            catch { }
        }

        // 退出时用独立隐藏 cmd 异步恢复网卡设置，避免关窗口卡顿
        void DoAsyncRestore()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                string ssid = testSsid;
                string orig = origConnMode;
                testSsid = "";
                if (ssid != "")
                {
                    string m = (orig.IndexOf("automatic", StringComparison.OrdinalIgnoreCase) >= 0) ? "auto" : "manual";
                    if (orig == "") m = "auto";
                    sb.AppendLine("netsh wlan set profileparameter name=\"" + ssid + "\" connectionmode=" + m);
                }
                if (roamChanged && roamKeyword != "")
                {
                    sb.AppendLine("powershell -NoProfile -ExecutionPolicy Bypass -Command \"Set-NetAdapterAdvancedProperty -RegistryKeyword '" + roamKeyword + "' -RegistryValue " + roamOrigValue + " -NoRestart -ErrorAction SilentlyContinue\"");
                    roamChanged = false;
                }
                if (sb.Length == 0) return;
                string path = Path.Combine(Path.GetTempPath(), "was_restore_" + Guid.NewGuid().ToString("N") + ".cmd");
                File.WriteAllText(path, "@echo off\r\n" + sb.ToString() + "del /f /q \"%~f0\" >nul 2>&1\r\n", Encoding.Default);
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + path + "\"");
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
            }
            catch { }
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

        string PhyNameFromType(int t)
        {
            switch (t)
            {
                case 7: return "ht";
                case 8: return "vht";
                case 10: return "he";
                case 11: return "eht";
                case 4: return "ofdm";
                case 5: return "hrdsss";
                case 6: return "erp";
                case 2: return "dsss";
                default: return "unknown";
            }
        }

        string BandFromFreq(double mhz)
        {
            if (mhz < 3000) return "2.4 GHz";
            if (mhz < 5900) return "5 GHz";
            return "6 GHz";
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
                List<Ap> list = null;
                try
                {
                    List<NativeWifi.BssInfo> bss;
                    if (NativeWifi.TryScanAndGetBss(out bss))
                    {
                        list = new List<Ap>();
                        foreach (NativeWifi.BssInfo b in bss)
                        {
                            if (b.BssType != 1) continue;      // 只看基础设施 AP（跳过 IBSS/直连等）
                            if (b.Rssi >= 0) continue;         // RSSI 不可能为正：丢弃驱动偶发的脏条目
                            Ap a = new Ap();
                            a.Bssid = b.Bssid;
                            a.SSID = b.SSID;
                            a.Rssi = b.Rssi;
                            a.Quality = b.Quality;
                            a.Freq = b.FreqKhz / 1000.0;
                            string phy = PhyNameFromType(b.PhyType);
                            a.Phy = phy;
                            a.PhyName = PhyToName(phy);
                            a.Channel = FreqToChannel(a.Freq);
                            a.Band = BandFromFreq(a.Freq);
                            if (b.HasLoad)
                            {
                                a.Stations = b.Stations;
                                a.UtilPct = (int)Math.Round(b.Util * 100.0 / 255.0);
                            }
                            list.Add(a);
                        }
                    }
                }
                catch { list = null; }
                if (list == null || list.Count == 0)
                {
                    // 回退：用 WiFiManager 的扫描（没有 BSS Load）
                    string det = RunWm("scan -m bssid");
                    list = ParseBssid(det);
                }
                if (list == null) list = new List<Ap>();

                List<string> names = list.Where(a => a.SSID != "")
                    .GroupBy(a => a.SSID)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key)
                    .Select(g => g.Key)
                    .ToList();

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
                    a.Stations >= 0 ? a.Stations.ToString() : "-",
                    a.UtilPct >= 0 ? a.UtilPct.ToString() : "-",
                    a.Status,
                    Fmt(a.PingAvg), Fmt(a.PingMax), Fmt(a.PingJitter), Fmt(a.PingLoss),
                    FmtSpeed(a.DownMbps),
                    FmtSpeed(a.UpMbps),
                    Fmt(a.Score),
                    (curBssid != "" && string.Equals(a.Bssid, curBssid, StringComparison.OrdinalIgnoreCase)) ? "已连接" : "连接",
                    "测试");
                GridButtonCell bc = dgv.Rows[idx].Cells["action"] as GridButtonCell;
                if (bc != null)
                    bc.EnabledValue = !(curBssid != "" && string.Equals(a.Bssid, curBssid, StringComparison.OrdinalIgnoreCase));
                if (rank == 1 && a.Score >= 0)
                {
                    dgv.Rows[idx].DefaultCellStyle.BackColor = Color.FromArgb(198, 239, 206);
                    dgv.Rows[idx].DefaultCellStyle.ForeColor = Color.FromArgb(0, 110, 40);
                    dgv.Rows[idx].DefaultCellStyle.Font = new Font(dgv.Font, FontStyle.Bold);
                }
                if (a.Status == "无法连接")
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

        double DoUpload(string url, int seconds)
        {
            if (string.IsNullOrEmpty(url)) return -1;
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768 | (SecurityProtocolType)192;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 8000;
                req.UserAgent = "WiFiAutoSelect/1.0";
                req.SendChunked = true;
                req.ContentType = "application/octet-stream";
                byte[] buf = new byte[262144];
                new Random(42).NextBytes(buf);
                Stopwatch sw = Stopwatch.StartNew();
                long total = 0;
                using (Stream s = req.GetRequestStream())
                {
                    while (sw.ElapsedMilliseconds < seconds * 1000L && !cancel)
                    {
                        s.Write(buf, 0, buf.Length);
                        total += buf.Length;
                    }
                }
                try
                {
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) { }
                }
                catch { }
                double el = sw.Elapsed.TotalSeconds;
                if (el <= 0 || total <= 0) return -1;
                return total * 8.0 / el / 1000000.0;
            }
            catch (Exception ex)
            {
                Log("上传测速失败: " + ex.Message);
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
            singleTest = false;
            singleAp = null;
            if (rbQuick.Checked)
            {
                QuickSelect(list);
                return;
            }
            if (MessageBox.Show(
                    "测速会实际下载数据（每台 AP 按设定秒数，多台累计可能消耗几十到几百 MB，网速越快消耗越多）。\n\n" +
                    "按流量计费或有限额的网络（校园网、企业网、手机热点等）请先确认资费/额度，确定继续？\n\n" +
                    "注意：测试期间网络会反复断开重连，属正常现象。",
                    "流量提醒", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            foreach (Ap a in list)
            {
                a.Tested = false; a.Connected = false; a.Status = "未测试";
                a.PingAvg = -1; a.PingMax = -1; a.PingJitter = -1; a.PingLoss = -1;
                a.DownMbps = -1; a.UpMbps = -1; a.Score = -1;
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
            SetRoamLowest();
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
                        ap.Status = "无法连接";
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
                    double up = DoUpload(txtUpUrl.Text.Trim(), secs);
                    ap.UpMbps = up;

                    ap.Tested = true;
                    ap.Connected = true;
                    ap.Status = "完成";
                    Log(string.Format("{0}: 延迟 {1:0.0} ms  丢包 {2:0.0}%  下载 {3:0.0} Mbps  上传 {4:0.0} Mbps",
                        ap.Bssid, ap.PingAvg, ap.PingLoss, ap.DownMbps, ap.UpMbps));

                    KillProc(conn);
                    connectProc = null;
                    // 每完成一台立即重算评分并刷新（不等全部测完）
                    BeginInvoke(new Action(delegate { RecalcScores(); prog.Value = Math.Min(idx, prog.Maximum); }));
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

        // 每完成一台就重算评分（绝对评分，固定标准，可跨时间/跨 AP 对比）
        void RecalcScores()
        {
            if (this.InvokeRequired) { try { this.BeginInvoke(new Action(RecalcScores)); } catch { } return; }
            string ssid = GetSelectedSsid();
            foreach (Ap a in aps)
            {
                if (a.SSID != ssid || !a.Connected) continue;
                double sDown = a.DownMbps > 0 ? Math.Min(1.0, a.DownMbps / 100.0) * 30.0 : 0;
                double sUp = a.UpMbps > 0 ? Math.Min(1.0, a.UpMbps / 50.0) * 25.0 : 0;
                double sLat = a.PingAvg > 0 ? 20.0 / (1.0 + a.PingAvg / 15.0) : 0;
                double sLoss = a.PingLoss >= 0 ? 10.0 * (100.0 - a.PingLoss) / 100.0 : 0;
                double sSig = 15.0 * a.Quality / 100.0;
                a.Score = Math.Round(sDown + sUp + sLat + sLoss + sSig, 1);
            }
            RefreshGrid();
        }

        void FinishTest()
        {
            testing = false;
            string ssid = GetSelectedSsid();
            bool stopped = cancel;

            RecalcScores();
            btnTest.Enabled = true;
            btnScan.Enabled = true;
            btnLock.Enabled = true;
            prog.Value = 0;

            bool locked = false;

            if (stopped)
            {
                SetStatus("已停止");
                Log("测试已停止");
            }
            else if (singleTest)
            {
                // 单行「测试」：只测这一台，不参与“选最佳 AP”，也不弹窗询问连接
                Ap a = singleAp;
                if (a != null && a.Connected) ShowSingleResult(a);
                else if (a != null) SetStatus("测试完成：" + a.Bssid + "  无法连接");
                // 如果之前已经锁定了某台 AP，测完后恢复锁定；否则还原网卡设置
                if (lockedAp != null) { KeepSettingsForBest(lockedAp.SSID); LockBest(lockedAp); locked = true; }
            }
            else
            {
                // 「自动测速并选最佳 AP」：直接连接并锁定评分最高的 AP，不再弹窗
            List<Ap> done = aps.Where(a => a.SSID == ssid && a.Score >= 0).OrderByDescending(a => a.Score).ToList();
            if (done.Count > 0)
            {
                Ap best = done[0];
                ShowBest(best);
                Log(string.Format("最佳 AP: {0}  评分 {1:0.0}  下载 {2:0.0} Mbps  上传 {3:0.0} Mbps  延迟 {4:0.0} ms",
                    best.Bssid, best.Score, best.DownMbps, best.UpMbps, best.PingAvg));
                    KeepSettingsForBest(best.SSID);
                    LockBest(best);
                    locked = true;
                    MessageBox.Show(this,
                        "已连接最佳 AP：\n\n    " + best.Bssid +
                        "\n    评分 " + best.Score.ToString("0.0") +
                        "\n    下载 " + best.DownMbps.ToString("0.0") + " Mbps，上传 " + best.UpMbps.ToString("0.0") + " Mbps" +
                        "\n    延迟 " + best.PingAvg.ToString("0.0") + " ms" +
                        "\n\n已锁定该 AP，程序退出时会恢复网卡设置。",
                        "自动测速完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
            {
                SetStatus("测试完成：没有可用的 AP");
            }
            }
            if (!locked)
            {
                RestoreProfileMode();
                RestoreRoam();
            }
            else
            {
                Log("已保持防漫游设置（connectionmode=manual + 漫游积极性最低）以稳定所选 AP，程序退出时自动恢复");
            }
        }

        // 单行测试完成：只显示这一台的结果
        void ShowSingleResult(Ap a)
        {
            lblStatus.ForeColor = Color.FromArgb(0, 120, 0);
            lblStatus.Font = new Font(lblStatus.Font, FontStyle.Bold);
            string extra = "";
            if (a.DownMbps >= 0 || a.UpMbps >= 0)
                extra += string.Format("   下载 {0:0.0} / 上传 {1:0.0} Mbps", a.DownMbps, a.UpMbps);
            if (a.PingAvg >= 0)
                extra += string.Format("   延迟 {0:0.0} ms", a.PingAvg);
            lblStatus.Text = "测试完成：" + a.Bssid + "   评分 " + a.Score.ToString("0.0") + extra;
        }

        void ShowBest(Ap best)
        {
            if (this.InvokeRequired) { try { this.BeginInvoke(new Action<Ap>(ShowBest), best); } catch { } return; }
            lblStatus.ForeColor = Color.FromArgb(0, 120, 0);
            lblStatus.Font = new Font(lblStatus.Font, FontStyle.Bold);
            string extra = "";
            if (best.DownMbps >= 0 || best.UpMbps >= 0)
                extra += string.Format("   下载 {0:0.0} / 上传 {1:0.0} Mbps", best.DownMbps, best.UpMbps);
            if (best.PingAvg >= 0)
                extra += string.Format("   延迟 {0:0.0} ms", best.PingAvg);
            if (best.Stations >= 0)
                extra += string.Format("   终端 {0} / 利用率 {1}%", best.Stations, best.UtilPct);
            lblStatus.Text = "★ 最佳 AP：" + best.Bssid + "   评分 " + best.Score.ToString("0.0") + extra;
        }

        void LockBest(Ap best)
        {
            lockedAp = best;
            KillProc(lockProc);
            lockProc = StartConnect(best.SSID, best.Bssid);
            Log("已锁定到最佳 AP: " + best.Bssid);
            if (this.InvokeRequired) { try { this.BeginInvoke(new Action<Ap>(LockBest2), best); } catch { } return; }
            LockBest2(best);
        }

        void LockBest2(Ap best)
        {
            lblStatus.ForeColor = Color.FromArgb(0, 120, 0);
            lblStatus.Font = new Font(lblStatus.Font, FontStyle.Bold);
            lblStatus.Text = "✔ 已连接并锁定 AP：" + best.Bssid + "  （评分 " + best.Score.ToString("0.0") + "）";
        }

        // 手动选择 AP：保持设置直到程序退出，避免被 AutoConfig 漫游走
        void KeepSettingsForBest(string ssid)
        {
            if (testSsid == "") { testSsid = ssid; origConnMode = GetProfileConnMode(ssid); }
            SetProfileConnMode(ssid, "manual");
            SetRoamLowest();
        }

        void ConnectManually(Ap ap)
        {
            if (testing) return;
            KeepSettingsForBest(ap.SSID);
            LockBest(ap);
            Log("手动选择 AP，已连接并锁定: " + ap.Bssid + "  RSSI " + ap.Rssi + " dBm");
        }

        // 快速评估：不连接，只看信标 BSS Load + 信号
        void QuickSelect(List<Ap> list)
        {
            prog.Value = 0;
            foreach (Ap a in list)
            {
                double util = a.UtilPct >= 0 ? a.UtilPct / 100.0 : 0.5;   // 没有 BSS Load 的按 50% 估
                a.Score = Math.Round(a.Quality * (1.0 - util), 1);
                a.Status = "快评";
                a.PingAvg = -1; a.PingMax = -1; a.PingJitter = -1; a.PingLoss = -1;
                a.DownMbps = -1; a.UpMbps = -1;
            }
            RefreshGrid();
            List<Ap> done = list.OrderByDescending(a => a.Score).ToList();
            if (done.Count == 0) { SetStatus("没有可评估的 AP"); return; }
            Ap best = done[0];
            ShowBest(best);
            Log(string.Format("快速评估（信标负载）：最佳 {0}  评分 {1:0.0}  信号 {2} dBm  终端 {3}  利用率 {4}%",
                best.Bssid, best.Score, best.Rssi,
                best.Stations >= 0 ? best.Stations.ToString() : "?",
                best.UtilPct >= 0 ? best.UtilPct.ToString() : "?"));
            // 「自动测速并选最佳 AP」：直接连接并锁定评分最高的 AP，不再弹窗
            KeepSettingsForBest(best.SSID);
            LockBest(best);
            MessageBox.Show(this,
                "已连接最佳 AP（快速评估）：\n\n    " + best.Bssid +
                "\n    评分 " + best.Score.ToString("0.0") +
                "\n    信号 " + best.Rssi + " dBm，终端 " + (best.Stations >= 0 ? best.Stations.ToString() : "?") +
                "，信道利用率 " + (best.UtilPct >= 0 ? best.UtilPct + "%" : "?") +
                "\n\n已锁定该 AP，程序退出时会恢复网卡设置。",
                "快速评估完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // 单台测试：只测选中的这一台 AP
        void TestSingle(Ap ap)
        {
            if (testing) return;
            if (MessageBox.Show(this,
                "将单独测试 " + ap.Bssid + "\n会消耗流量（按「测速时长」设置），继续？\n\n注意：测试期间网络会反复断开重连，属正常现象。",
                "流量提醒", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            ap.Tested = false; ap.Connected = false; ap.Status = "未测试";
            ap.PingAvg = -1; ap.PingMax = -1; ap.PingJitter = -1; ap.PingLoss = -1;
            ap.DownMbps = -1; ap.UpMbps = -1; ap.Score = -1;
            testing = true;
            cancel = false;
            singleTest = true;
            singleAp = ap;
            btnTest.Enabled = false;
            btnScan.Enabled = false;
            btnLock.Enabled = false;
            prog.Maximum = 1;
            prog.Value = 0;
            RefreshGrid();
            if (testSsid == "") { testSsid = ap.SSID; origConnMode = GetProfileConnMode(ap.SSID); }
            SetProfileConnMode(ap.SSID, "manual");
            SetRoamLowest();
            Log("单独测试 " + ap.Bssid);
            List<Ap> list = new List<Ap>();
            list.Add(ap);
            testThread = new Thread(new ThreadStart(delegate { DoTest(list); }));
            testThread.IsBackground = true;
            testThread.Start();
        }

        void BtnStop_Click(object sender, EventArgs e)
        {
            cancel = true;
            KillProc(connectProc);
            KillProc(lockProc);
            lockProc = null;
            lockedAp = null;
            RestoreProfileMode();
            RestoreRoam();
            Log("已停止");
            SetStatus("已停止");
            prog.Value = 0;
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
            KeepSettingsForBest(target.SSID);
            LockBest(target);
            Log("已锁定 AP: " + target.Bssid);
        }

        void UpdateCurrent()
        {
            string state, ssid, bssid, sig, rssi;
            GetNetshState(out state, out ssid, out bssid, out sig, out rssi);
            string nb = (state == "connected") ? bssid : "";
            bool changed = !string.Equals(nb, curBssid, StringComparison.OrdinalIgnoreCase);
            curBssid = nb;
            if (state == "connected")
                lblCur.Text = string.Format("当前连接: {0} / {1}   信号 {2}%", ssid, bssid, sig);
            else
                lblCur.Text = "当前连接: 未连接";
            if (changed) RefreshGrid();
        }
    }
}
