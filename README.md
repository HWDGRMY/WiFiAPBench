# WiFiAutoSelect — WiFi AP 自动测速选优

> Windows 校园网/多 AP 环境下，自动扫描同一 SSID 的所有接入点（BSSID），逐个连接、ping 网关、下载测速，综合评分选出"当下最好"的 AP 并可选锁定它。

> ⚠️ **流量提醒**：测速会实际下载数据——默认每台 AP 测 5 秒，多台 AP 合计可能消耗几十到几百 MB（网速越快消耗越多）。**按流量计费或有限额的网络（校园网、企业网、手机热点等）请先确认资费/额度再跑，或把"测速时长"调小、只测 2–3 台。**

![screenshot](docs/screenshot.png)

## 为什么做这个

Windows 选 AP 基本只看**信号强度（RSSI）**，不管那台 AP 上挂了多少人、信道多挤。校园网同一 SSID 下有几十个 AP，你连着的最强 AP 可能很卡，而旁边一台信号弱一点反而更快。

这个工具做的事很简单——**实测一遍再选**：

```
对每个 BSSID:  锁定连接 → 等确认连上 → ping 网关 → 下载测速 → 换下一个
测完:          按 下载速度 / 延迟 / 丢包 / 信号 综合打分排序 → 高亮最佳 → 可一键锁定
```

## 功能

- 扫描指定 SSID 下所有 BSSID，显示信号、质量、频段、信道、WiFi 代际（Wi-Fi 4/5/6/7）
- 自动逐个测试：延迟（平均/最大/抖动）、丢包、HTTP 下载速度
- 综合评分排序，最佳 AP 标绿
- 一键锁定最佳 AP（BSSID 模式，被漫游走时自动拉回）
- 测试期间自动把该 SSID 配置文件设为 `connectionmode=manual`（防 AutoConfig 漫游），测完/停止/关闭时自动恢复
- 高 DPI 适配（150%/200% 缩放）

## 安装 & 使用

1. 到 [Releases](../../releases) 下载 `WiFiAutoSelect-Setup-x.y.z.exe`
2. 运行安装包（会弹 UAC，因为要装到 Program Files 并创建快捷方式）
3. 桌面快捷方式「WiFi AP 自动测速选优」→ 双击运行（程序本身也要求管理员权限）
4. 选 SSID（自动选 AP 最多的那个）→ 点「开始自动测速」
5. 测完看评分，可点「锁定最佳」或勾选「测完锁定最佳 AP」

界面参数：
- **测速时长(秒)**：每台 AP 的下载测速时间，默认 5
- **Ping 次数**：对网关发 ping 的次数，默认 10
- **测速 URL**：下载测速用的地址，默认清华镜像的 `ls-lR.gz`（国内能通，实测 ~3.6 MB/s）
- **测完锁定最佳 AP**：测完自动锁定评分第一的 AP

### 评分规则

| 项 | 权重 | 说明 |
|---|---|---|
| 下载速度 | 45% | 按本轮最高值归一 |
| 延迟 | 25% | `25 / (1 + 平均延迟ms / 15)` |
| 丢包 | 15% | 丢包越少分越高 |
| 信号质量 | 15% | 扫描得到的 LinkQuality |

## 注意事项 / 已知限制

- **需要管理员权限**：`WlanScan` 和 WLAN 查询要求提权（UAC）；没有管理员权限时扫描会是 0 个。
- 测试过程会**反复断网重连**，每台约 15~20 秒，测试期间不要做重要的事。
- 结果只代表**测试那一刻**；AP 负载随时变，建议固定位置重复跑。
- Windows 的 WLAN AutoConfig 即使在 BSSID 模式下也可能自动漫游到更强的 AP（本工具已按 WiFiManager README 的建议在测试期间设 `connectionmode=manual`；若仍频繁被弹回，把目标 AP 的信号环境调好，或改用"网关模式"的连通性检测思路）。
- 信号弱太多的 AP（比如比当前 AP 弱 20 dB）可能根本锁不住——AutoConfig 会立刻弹回强 AP，这属于信号环境问题。
- 校园网门户认证（NWUNET 是 Open + 网页门户）：换 AP 一般不用重新登录（会话按账号/MAC），但门户若绑 AP 则会掉线需重登。
- 部分校园网控制器会做负载均衡/踢人，锁定 BSSID 不保证一直稳。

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
