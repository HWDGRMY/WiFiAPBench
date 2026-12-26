# Changelog

## 1.0.0 — 2026-12-26

- 首个版本
- 扫描所选 SSID 下的全部 BSSID（信号 / 质量 / 频段 / 信道 / Wi-Fi 代际）
- 逐个自动连接（基于 WiFiManager 的 BSSID 模式）并测：ping 网关（延迟 / 最大 / 抖动 / 丢包）+ HTTP 下载速度
- 综合评分排序，最佳 AP 高亮；可一键锁定最佳 AP
- 测试期间自动 `connectionmode=manual`，测完恢复，避免 AutoConfig 中途漫游
- 使用 WLAN API 读取当前连接（不依赖系统语言）
- 高 DPI 缩放适配（150%/200% 缩放）
- 自定义图标；安装包（管理员权限、桌面快捷方式、开始菜单、卸载入口）
