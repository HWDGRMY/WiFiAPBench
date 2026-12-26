# WiFiAutoSelect — WiFi AP 自动测速选优

> Windows 校园网/多 AP 环境下，自动扫描同一 SSID 的所有接入点（BSSID），逐个连接、ping 网关、下载测速，综合评分选出"当下最好"的 AP 并可选锁定它。

> ⚠️ **流量提醒**：测速会实际下载数据——默认每台 AP 测 5 秒，多台 AP 合计可能消耗几十到几百 MB（网速越快消耗越多）。**按流量计费或有限额的网络（校园网、企业网、手机热点等）请先确认资费/额度再跑，或把"测速时长"调小、只测 2–3 台。**

![screenshot](docs/screenshot.png)

## 为什么做这个

Windows 选 AP 基本只看**信号强度（RSSI）**，不管那台 AP 上挂了多少人、信道多挤。校园网同一 SSID 下有几十个 AP，你连着的最强 AP 可能很卡，而旁边一台信号弱一点反而更快。

这个工具做的事很简单——**实测一遍再选**：

```
对每个 BSSID:  锁定连接 → 等确认连上 → ping 网关 → 下载测速 → 换下一个
测完:          按 下载/上传速度 / 延迟 / 丢包 / 信号 综合打分排序（绝对评分）→ 高亮最佳 → 可一键锁定
```

## 功能

- 扫描指定 SSID 下所有 BSSID，显示信号、质量、频段、信道、WiFi 代际（Wi-Fi 4/5/6/7）、**终端数 / 信道利用率（来自信标 BSS Load）**
- 目的：**找出当下最好的 AP**（测速只是手段），最后按评分给出推荐并可选锁定
- **两种方案可选**：
  - **完整测速**：逐台连接，实测延迟（平均/最大/抖动）、丢包、**下载速度**、**上传速度**
  - **快速评估**：不连接，只看信号质量 + 信标里的 BSS Load（拥挤度）估算——几秒出结果，不消耗流量
- **手动选择 AP**：每行最右有「连接」按钮，点它即可连接；已连接的那行按钮显示「已连接」并禁用（防误触；点选行/双击行不会连接）
- **单台测试**：每行还有一个「测试」按钮，单独测这一台 AP（连接 → ping → 下载/上传 → 评分）
- 综合评分排序，最佳 AP 标绿
- 一键锁定最佳 AP（BSSID 模式，被漫游走时自动拉回）
- 锁定某个 AP 后保持 `connectionmode=manual` + 网卡「漫游积极性」最低，**直到程序退出时自动恢复**；没锁定时测完/停止即恢复
- 高 DPI 适配（150%/200% 缩放）
- **后台运行**：点 × 时弹窗——「后台运行（最小化到托盘，保持 AP 锁定）/ 退出 / 取消」；托盘图标双击可再打开、右键可退出（退出时会恢复网卡默认设置，且是异步执行不卡窗口）

## 安装 & 使用

1. 到 [Releases](../../releases) 下载 `WiFiAutoSelect-Setup-x.y.z.exe`
2. 运行安装包（会弹 UAC，因为要装到 Program Files 并创建快捷方式）
3. 桌面快捷方式「WiFi AP 自动测速选优」→ 双击运行（程序本身也要求管理员权限）
4. 选 SSID（自动选 AP 最多的那个）→ 选方案后点「自动测速并选最佳 AP」
5. 测完看评分，弹窗问是否连接最佳 AP；也可点「锁定最佳」或某一行最右的「连接」按钮

**两种方案（单选）**
- **完整测速**：逐台连接，实测 ping + 下载 + 上传，最准但每台 ~15–20 秒
- **快速评估**：不连接，用扫描到的 BSS Load（终端数、信道利用率）+ 信号质量估算，几秒出结果、不耗流量；没有 BSS Load 的 AP 按 50% 拥挤度估

界面参数：
- **测速时长(秒)**：每台 AP 的下载/上传测速时间，默认 5
- **Ping 次数**：对网关发 ping 的次数，默认 10
- **测速 URL**：下载测速地址，默认清华镜像的 `ls-lR.gz`（镜像站会拒绝非浏览器 UA，程序用 `WiFiAutoSelect/1.0` 请求）
- **上传 URL**：上传测速地址（chunked POST），默认 `https://speed.cloudflare.com/__up`；如果是 LibreSpeed 测速站（如学校自己的 speedtest），下载端点是 `/backend/garbage.php?ckSize=xx`、上传端点是 `/backend/empty.php`
- **测完锁定最佳 AP**：跳过“是否连接”的弹窗，直接锁定评分第一的 AP
- **速度用 MB/s 显示**：勾选后下载/上传列的单位由 Mbps 换成 MB/s（÷8，表头同步变），仅影响显示

### 评分规则

| 项 | 权重 | 绝对标准 |
|---|---|---|
| 下载速度 | 30% | `min(1, Mbps / 100) × 30`，100 Mbps 拿满 |
| 上传速度 | 25% | `min(1, Mbps / 50) × 25`，50 Mbps 拿满 |
| 延迟 | 20% | `20 / (1 + 平均延迟ms / 15)` |
| 丢包 | 10% | `10 × (100 − 丢包%) / 100` |
| 信号质量 | 15% | `15 × 质量% / 100` |

绝对评分（固定标准）——不随本轮其他 AP 变化，单台也能量化，可跨时间/跨 AP 对比。

## 注意事项 / 已知限制

- **需要管理员权限**：`WlanScan` 和 WLAN 查询要求提权（UAC）；没有管理员权限时扫描会是 0 个。
- 测试过程会**反复断网重连**，每台约 15~20 秒，测试期间不要做重要的事。**测试期间网络反复断开重连属正常现象**（每次切换 AP 都会重连，程序界面会提示）。
- 结果只代表**测试那一刻**；AP 负载随时变，建议固定位置重复跑。
- Windows 的 WLAN AutoConfig 即使在 BSSID 模式下也可能自动漫游到更强的 AP（本工具已按 WiFiManager README 的建议在测试期间设 `connectionmode=manual`；若仍频繁被弹回，把目标 AP 的信号环境调好，或改用"网关模式"的连通性检测思路）。
- 信号弱太多的 AP（比如比当前 AP 弱 20 dB）可能根本锁不住——AutoConfig 会立刻弹回强 AP，这属于信号环境问题。
- 校园网门户认证（NWUNET 是 Open + 网页门户）：换 AP 一般不用重新登录（会话按账号/MAC），但门户若绑 AP 则会掉线需重登。
- 部分校园网控制器会做负载均衡/踢人，锁定 BSSID 不保证一直稳。
- **快速评估只是估算**：用信标里的 BSS Load（终端数/信道利用率），不测真实速度；AP 没广播 BSS Load 时按 50% 估。要准确结果请用「完整测速」。
- **恢复设置**：锁定某个 AP 后保持 `connectionmode=manual` + 网卡漫游积极性最低，**直到程序退出时自动恢复**；没锁定时测完/停止即恢复。如果程序被任务管理器强杀或崩溃，可能来不及恢复：手动执行 `netsh wlan set profileparameter name="SSID" connectionmode=auto`，并在设备管理器→网络适配器→网卡属性→高级→Roaming Aggressiveness 改回原来的值。

## 构建

环境：Windows 10/11 x64、.NET Framework 4.8（系统自带 `csc.exe`，**不需要装 .NET SDK**）。

```bat
build\build.cmd            :: 编译主程序 → dist\WiFiAutoSelect.exe
build\build-installer.cmd  :: 编译安装包 → dist\WiFiAutoSelect-Setup-1.0.0.exe
```

- 主程序：`src\WiFiAutoSelect.cs`（C# WinForms，单文件）+ `src\app.manifest`（requireAdministrator + PerMonitorV2）+ `src\app.ico`
- 安装程序：`installer\Installer.cs`（内嵌主程序与 WiFiManager，装到 Program Files、创建桌面/开始菜单快捷方式、写卸载信息，支持 `--uninstall`）
- 图标：`tools\make_icon.py`（Python + Pillow 生成多尺寸 ico）
- 后端：`vendor\WiFiManager.exe`（[calanchenlins/WiFiManager](https://github.com/calanchenlins/WiFiManager)，MIT，负责 `scan -m bssid` 与 `connect -s SSID -b BSSID` 锁定）

GitHub Actions 会自动构建并上传 `dist/` 产物（见 `.github/workflows/build.yml`）。

## 项目结构

```
WiFiAutoSelect/
├─ src/            WiFiAutoSelect.cs, app.manifest, app.ico
├─ vendor/         WiFiManager.exe (+ LICENSE 声明)
├─ installer/      Installer.cs, installer.manifest
├─ build/          build.cmd, build-installer.cmd
├─ tools/          make_icon.py
├─ docs/           screenshot.png, icon_512.png
└─ .github/workflows/build.yml
```

## 致谢 / 第三方

- [WiFiManager](https://github.com/calanchenlins/WiFiManager)（MIT）：扫描 & BSSID 锁定连接，本项目的后端
- Windows WLAN API（`wlanapi.dll`）读取当前连接
- 图标为自制

## License

MIT
