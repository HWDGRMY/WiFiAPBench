# Changelog

## 1.0.0 — 2026-12-26

首个版本。

- 扫描所选 SSID 下的全部 BSSID（信号 / 质量 / 频段 / 信道 / Wi-Fi 代际 / 终端数 / 信道利用率）
  - 自行调用 WLAN API（`WlanScan` + `WlanGetNetworkBssList`）并解析信标 BSS Load（IE 11）
  - 过滤无效条目（RSSI ≥ 0 的脏 BSS、非基础设施 BSS）
- 两种方案（单选）：
  - **完整测速**：逐台 BSSID 锁定连接 → ping 网关（平均/最大/抖动/丢包）→ HTTP 下载 → HTTP 上传 → 绝对评分
  - **快速评估**：不连接，用信号质量 + 信标 BSS Load 估算（几秒出结果，不耗流量）
- 每台测完立即出分（绝对评分：下载 30 / 上传 25 / 延迟 20 / 丢包 10 / 信号 15）
- 综合排序，最佳 AP 高亮；测完弹窗询问是否连接最佳 AP；可一键锁定最佳 AP
- 每行「连接」/「测试」按钮；已连接的行显示「已连接」并禁用（防误触）
- 测试/锁定期间：SSID profile `connectionmode=manual` + 网卡「漫游积极性」最低有效值（禁用漫游），
  退出程序时自动恢复（异步，不卡窗口）
- 后台运行：点 × 弹窗——后台运行（托盘，保持 AP 锁定）/ 退出 / 取消；托盘右键可彻底退出
- 速度单位可在 Mbps / MB/s 间切换（仅显示）
- 流量提醒 + 测试期间网络会反复断开重连的提示
- 高 DPI 适配（150%/200%）；自定义图标
- 安装包：管理员清单、自动安装到 Program Files、桌面/开始菜单快捷方式、卸载信息、安装完自动关闭
- GitHub Actions：push/PR 自动构建，打 tag 自动发 Release
- 依赖：Windows 10/11 x64 + .NET Framework 4.8（系统自带 csc 编译，无需 .NET SDK）

第三方：`vendor/WiFiManager.exe`（[calanchenlins/WiFiManager](https://github.com/calanchenlins/WiFiManager)，MIT），负责 BSSID 锁定连接（扫描为内置实现）。
