# WiFiAutoSelect

WiFiAutoSelect 是一个 Windows 桌面工具：在多个接入点共用同一 SSID 的无线网络里（校园网、企业网等），自动扫描该 SSID 下的全部 AP，逐个测量或估算它们的实际表现，按统一标准打分，选出当前最合适的一台并可将其锁定。

Windows 默认只按信号强度选 AP。同一 SSID 下各台 AP 的负载、干扰并不相同，信号最强的一台未必最快；本工具把"选哪台 AP"这件事变成一次可量化、可对比的实测。

![screenshot](docs/screenshot.png)

## 功能

- 扫描所选 SSID 下的全部 BSSID，显示信号（dBm / 质量%）、频段、信道、Wi-Fi 代际，以及信标 BSS Load 中的终端数与信道利用率
- 两种评估方式，可任选其一：
  - **完整测速**：逐台锁定连接到每个 BSSID，实测网关延迟（平均 / 最大 / 抖动 / 丢包）、HTTP 下载、HTTP 上传
  - **快速评估**：不连接，用信号质量与信标 BSS Load 估算拥挤度，数秒内给出结果
- 每台测完即出分；评分采用固定标准（绝对评分），单台有效，也可跨时间、跨 AP 对比
- 按分数排序，高亮最佳 AP；「自动测速并选最佳 AP」测完直接连接并锁定最佳 AP（不再弹窗）
- 每行有「连接」与「测试」两个按钮；正在使用的 AP 显示「已连接」并禁用连接按钮，避免误触
- 一键锁定最佳 AP（BSSID 模式；被系统漫游走时自动拉回），锁定期间保持关闭系统自动漫游所需的设置，程序退出时恢复
- 关闭窗口时可选择继续在后台运行（系统托盘，保持当前 AP 锁定）；托盘右键可彻底退出
- 速度列可在 Mbps 与 MB/s 之间切换显示
- 适配高 DPI（150% / 200% 缩放）
- 单文件程序，附安装包（桌面快捷方式、开始菜单项、卸载入口）

## 快评与完测的差别

| | 完整测速 | 快速评估 |
|---|---|---|
| 是否连接 AP | 逐台连接 | 不连接 |
| 数据来源 | 实测 ping、下载、上传 | 信标 RSSI + BSS Load（终端数、信道利用率） |
| 耗时 | 每台约 15–20 秒 | 扫描后即可得出 |
| 流量 | 会消耗（可设测速时长） | 不消耗 |
| 适用 | 需要精确结果时 | 快速初筛，或信号过弱无法稳定关联的 AP |

## 评分

评分满分 100，各项按固定阈值折算：

| 项 | 权重 | 标准 |
|---|---|---|
| 下载速度 | 30 | `min(1, Mbps / 100) × 30`，100 Mbps 得满分 |
| 上传速度 | 25 | `min(1, Mbps / 50) × 25`，50 Mbps 得满分 |
| 延迟 | 20 | `20 / (1 + 平均延迟ms / 15)` |
| 丢包 | 10 | `10 × (100 − 丢包%) / 100` |
| 信号质量 | 15 | `15 × 质量% / 100` |

快速评估的分数为 `信号质量 × (1 − 信道利用率)`，未广播 BSS Load 的 AP 按 50% 利用率估算。

## 使用

1. 在 Releases 页面下载 `WiFiAutoSelect-Setup-1.0.0.exe` 并运行（需要管理员权限，用于安装到 Program Files 与创建快捷方式）
2. 从桌面快捷方式启动，程序同样以管理员权限运行（扫描与 WLAN 查询需要提权）
3. 选择 SSID（默认选中 AP 数量最多的那个），选择评估方式，点「自动测速并选最佳 AP」
4. 测完后程序自动连接并锁定最佳 AP；也可随时点击某行的「连接」单独连接，或「测试」只测这一台（不弹窗、不锁定、不改变最佳 AP 的结果）

界面参数：

| 参数 | 说明 |
|---|---|
| 测速时长(秒) | 每台 AP 的下载、上传测速时长，默认 5 |
| Ping 次数 | 对网关发送 ping 的次数，默认 10 |
| 测速 URL | 下载测速地址，默认清华镜像 `ls-lR.gz` |
| 上传 URL | 上传测速地址（chunked POST），默认 `https://speed.cloudflare.com/__up`；使用 LibreSpeed 测速站时，下载端点为 `/backend/garbage.php?ckSize=xx`，上传端点为 `/backend/empty.php` |
| 速度用 MB/s 显示 | 下载、上传列改用 MB/s（÷8），仅影响显示 |

## 说明

- 测速会真实下载、上传数据，流量消耗取决于测速时长、网速与 AP 数量；按流量计费或有限额的网络请在运行前确认资费。
- 测速过程中每切换一台 AP 都会断开并重新关联，网络会短暂中断。
- 扫描、连接需要管理员权限；程序清单已声明 `requireAdministrator`，启动时会请求提权。
- 锁定 AP 或测速期间，程序会临时把该 SSID 的配置改为手动连接、并把网卡「漫游积极性」调到最低有效值，以减小系统自动漫游的干扰；测完、停止或退出程序时自动恢复。程序被强制结束或异常退出时可能来不及恢复，此时可手动执行 `netsh wlan set profileparameter name="SSID" connectionmode=auto`，并将网卡属性中的 Roaming Aggressiveness 改回原值。
- 系统自身的选网与漫游策略仍可能把连接切回信号更强的 AP；与最强 AP 信号差距过大的 AP 可能无法稳定关联，这类 AP 可用快速评估获得参考分。

## 构建

所需环境：Windows 10/11 x64 与 .NET Framework 4.8（系统自带 `csc.exe`，无需 .NET SDK）。

```bat
build\build.cmd            :: 编译主程序 → dist\WiFiAutoSelect.exe
build\build-installer.cmd  :: 编译安装包 → dist\WiFiAutoSelect-Setup-1.0.0.exe
```

- 主程序：`src\WiFiAutoSelect.cs`（C# WinForms，单文件）+ `src\app.manifest` + `src\app.ico`
- 安装程序：`installer\Installer.cs`，内嵌主程序与 WiFiManager，安装到 Program Files，创建桌面/开始菜单快捷方式，写入卸载信息，支持 `--uninstall`
- 图标：`tools\make_icon.py`（Python + Pillow）
- 后端：`vendor\WiFiManager.exe`（[calanchenlins/WiFiManager](https://github.com/calanchenlins/WiFiManager)，MIT），负责 BSSID 锁定连接；扫描由程序内置的 WLAN API 实现

GitHub Actions 在 push / PR 时自动构建并上传产物；推送 `v*` 标签时自动创建 Release 并附带安装包（见 `.github/workflows/build.yml`）。

## 项目结构

```
WiFiAutoSelect/
├─ src/
│  ├─ WiFiAutoSelect.cs          主程序（C# WinForms）：扫描与 BSS Load 解析、两种评估方式、
│  │                             延迟/下载/上传测速、评分排序、BSSID 锁定、托盘后台、
│  │                             网络设置临时调整与恢复
│  ├─ app.manifest               程序清单：requireAdministrator + PerMonitorV2 DPI 感知
│  └─ app.ico                    应用图标（多尺寸）
├─ installer/
│  ├─ Installer.cs               安装/卸载程序：解出内嵌程序到 Program Files、创建桌面与
│  │                             开始菜单快捷方式、写入卸载注册表项、安装完自动关闭
│  └─ installer.manifest         安装程序清单：requireAdministrator
├─ build/
│  ├─ build.cmd                  编译主程序（.NET Framework csc）→ dist\WiFiAutoSelect.exe
│  └─ build-installer.cmd        编译安装包（内嵌主程序与 WiFiManager）→ dist\WiFiAutoSelect-Setup-1.0.0.exe
├─ vendor/
│  ├─ WiFiManager.exe            后端：BSSID 锁定连接（calanchenlins/WiFiManager，MIT）
│  └─ WiFiManager-LICENSE.txt    后端许可声明
├─ tools/
│  └─ make_icon.py               图标生成脚本（Python + Pillow）
├─ docs/
│  ├─ screenshot.png             界面截图
│  └─ icon_512.png               图标预览
├─ .github/workflows/build.yml   CI：构建、上传产物；v* 标签自动发布 Release
├─ README.md                     说明文档
├─ CHANGELOG.md                  更新记录
├─ LICENSE                       MIT
└─ .gitignore                    忽略构建产物（dist/ 等）
```

## 第三方

- [WiFiManager](https://github.com/calanchenlins/WiFiManager)（MIT）：BSSID 锁定连接
- Windows WLAN API（`wlanapi.dll`）：扫描、BSS Load 读取、当前连接查询
- 图标为本项目自制

## License

MIT
