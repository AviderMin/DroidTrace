# DroidTrace

面向 Windows 的高性能 Android 系统级诊断、实时硬解投屏与 AI Agent 控制工作台。

基于 **.NET 10 + WinUI 3 + Direct3D 11 / Media Foundation** 构建：开箱内置官方 ADB 工具、`scrcpy-server 5.1` 与 Google USB 驱动；设备连上即自动开启实时 Logcat、性能监控（FPS / CPU / GPU / DDR）与低延迟镜像投屏，同时提供标准 **CLI & MCP (`stdio`)** 服务端，让 AI Agent 能够实时观屏、读取 UI 控件树、毫秒级操控手机并一键导出脱敏诊断包。

---

## 核心特性

### 1. 实时镜像投屏与双向触控
- **原生低延迟硬件管线**：内嵌 `scrcpy-server 5.1`，由 Windows 原生 **Media Foundation（LowLatency + DXVA）+ Direct3D 11 VideoProcessor（GPU NV12→BGRA）+ WinUI 3 `SwapChainPanel`** 零拷贝呈现，原生分辨率自适应高 DPI，无额外重型 FFmpeg/SDL 体积膨胀。
- **流畅鼠键反控**：直接经由 scrcpy 5.1 控制通道注入，支持左键点击/拖拽、右键返回/亮屏、中键主页、滚轮滚动、聚焦后键盘直接输入以及 `Ctrl+V` 中文剪贴板自动粘贴。
- **多设备自动切换**：以 ADB `transport_id` 隔离会话、按 `ro.serialno` 自动聚合 USB 与无线链路，切换设备卡片即自动切换投屏与日志上下文。

### 2. AI Agent 实时介入操控（CLI + MCP）
- **标准 MCP (`stdio`) 服务端**：内置 29 个工具，覆盖多机目标选择（`select_device` / `get_agent_status`）、设备管理、ROOT 探测、实时观屏（`get_screen`）、结构化 UI 控件树（`get_ui_tree`）、完整 Phone-Use（点按/双击/长按/滑动/滚动/按键/中英文输入/系统动作/应用启停/前台应用与包列表）、受安全护栏保护的 ADB Shell、性能采样、无线配对与诊断打包。
- **桌面端 Agent Bridge 实时联动**：当 DroidTrace 桌面端运行时，本地 CLI / MCP 请求自动经由随机 Token 保护的本机 Bridge 直连当前活跃的 `scrcpy-control` 通道与 GPU 最新帧（毫秒级响应），并在顶部设备卡片明确标注 **「Agent 目标 / Agent 专属 / Agent 控制中 / Agent 已暂停」**，同时在左侧镜像画布上实时可视化呈现 Agent 操作轨迹与命令摘要。
- **安全与随时一键接管**：内置高危 ADB 命令拦截护栏（禁止删根/系统分区、裸写块设备、刷机重启、卸载核心系统组件及未授权 `su` 提权），支持一键锁定专属目标机、暂停 Agent 介入或单独禁用 ADB Shell；桌面端未运行时 CLI/MCP 自动无缝降级至原生 ADB 且同样执行安全护栏。

### 3. 系统级日志、性能监控与诊断打包
- **实时 Logcat 与虚拟化检索**：连接即持续读取，基于固定行高虚拟化列表实现级别筛选、关键词过滤与暂停冻结，高流量下不卡顿。
- **FPS 与硬件频率监控**：实时采集并绘制帧率（FPS）、CPU 各集群频率、GPU 频率与 DDR 频率/带宽曲线，抓取结束自动汇总统计写入报告。
- **双模式权限最大化采集**：自动尝试 `su` 探测 ROOT 状态，在设备卡片直观显示授权状态与 Magisk / KernelSU 授权指引；支持 **ADB** 与 **ROOT (`uid=0`)** 两套最大化采集计划（Logcat 全缓冲区、内核 dmesg、tombstone/ANR、dumpsys、属性快照等）。
- **一键打点与脱敏归档**：支持全局 `F9` 时间轴打点与同步截屏；停止抓取自动脱敏手机号、IP、序列号、IMEI、Token，生成含 `summary.md` 与 `manifest.json`（SHA256）的标准化 ZIP 诊断包，支持一键复制文件到剪贴板直接粘贴发送。

### 4. Fluent Design 2 体验
- 完整支持浅色 / 深色 / 跟随系统主题即时切换与 Mica 窗口材质。
- 全应用通知采用顶层悬浮 Toast（自动计时消失、同文案去重、可手动关闭），彻底消除布局抖动。
- 内置局域网 mDNS 无线调试发现、Android 11+ 配对码配对与 USB 一键转无线（`tcpip:5555`）。

---

## 解决方案结构

```text
DroidTrace.slnx
├─ src/
│  ├─ DroidTrace.Core.Adb        # 原生 ADB Socket 协议（5037）、sync 文件传输、无线配对/mDNS、设备会话管理
│  ├─ DroidTrace.Core.Privilege  # ADB / ROOT(su) 权限探测、能力矩阵与最大化采集计划
│  ├─ DroidTrace.Core.Capture    # 有界 Channel 管线、Logcat/异常扫描、FPS/CPU/GPU/DDR 采样、时间轴打点
│  ├─ DroidTrace.Core.Scrcpy     # scrcpy 5.1 协议（视频握手/帧解析 + 控制编码）、UI 控件树解析、MP4 Remux
│  ├─ DroidTrace.Core.Packager   # 流式隐私脱敏、summary.md、manifest.json 与异步 ZIP 打包
│  ├─ DroidTrace.Cli             # 命令行工具、标准 MCP (stdio) 服务端与本机 Agent Bridge 客户端
│  └─ DroidTrace.App.WinUI       # WinUI 3 + Reactor 桌面端、MF/D3D11 SwapChainPanel 硬解渲染与 Agent Bridge
├─ tests/
│  └─ DroidTrace.Tests           # MSTest 单元测试与可选真机集成测试
├─ packaging/                    # Inno Setup EXE & APPX 打包脚本、双语向导与预置组件（ADB / USB 驱动 / scrcpy-server）
└─ docs/ARCHITECTURE.md          # 架构设计文档
```

---

## 快速开始（开发环境）

### 环境要求
- Windows 10 21H2（19044）或 Windows 11（x64 / ARM64）
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- 如以框架依赖模式运行桌面端，需安装 [Windows App Runtime](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)

### 构建、测试与启动

```powershell
# 构建全部项目
dotnet build DroidTrace.slnx

# 运行全部单元测试
dotnet test DroidTrace.slnx --no-build

# 启动 WinUI 3 桌面端（内置 tools/adb 与 tools/scrcpy，开箱即用）
dotnet run --project src/DroidTrace.App.WinUI
```

> **提示**：小米 / HyperOS、OPPO、vivo 等机型如需启用鼠标触控与 Agent 操控，请在手机「开发者选项」中开启 **「USB 调试（安全设置）」**。

---

## CLI 与 MCP AI 控制接入

构建后生成 `droidtrace.exe`（随安装包一并分发在安装目录），支持直接命令行调用或作为 MCP Server 接入 Claude Desktop、Cursor、Antigravity 等 AI 客户端。

### 常用 CLI 命令

```powershell
# 设备与诊断
droidtrace devices --json                        # 列出在线设备与 ROOT(su) 状态
droidtrace info --json                           # 获取设备完整软硬件信息
droidtrace capture -t 15 -p max --json           # 抓取 15 秒诊断数据并导出脱敏 ZIP
droidtrace perf -n 5 --json                      # 连续采样 5 次 FPS / CPU / GPU / DDR
droidtrace shell "getprop ro.build.display.id"   # 执行 ADB shell 命令

# 投屏与 AI Agent 操控（桌面端运行时自动走 scrcpy 毫秒级通道并显示轨迹）
droidtrace select-device 3 --json                # 绑定目标操控设备并同步切换桌面投屏
droidtrace agent-status --json                   # 查看当前目标机、控制状态、安全开关与审计日志
droidtrace mirror-status --json                  # 查询桌面投屏状态、分辨率与 FPS
droidtrace current-app --json                    # 查看当前前台应用与屏幕分辨率
droidtrace packages --json                       # 列出第三方已安装应用包名
droidtrace launch com.android.settings --json    # 直接启动指定应用
droidtrace ui-tree --json                        # 导出当前页面 UI 控件树与中心坐标
droidtrace tap 540 1200 --json                   # 点按屏幕
droidtrace double-tap 540 1200 --json            # 双击屏幕
droidtrace long-press 540 1200 800 --json        # 长按 800ms
droidtrace swipe 540 1600 540 600 300 --json     # 滑动屏幕
droidtrace scroll 540 1200 -0.5 --json           # 平滑滚动
droidtrace action home --json                    # 系统动作（home/back/recents/wake/sleep/rotate）
droidtrace key 4 --json                          # 发送按键（3=HOME, 4=BACK, 66=ENTER）
droidtrace text "你好 DroidTrace" --json          # 注入中英文文本

# 无线调试
droidtrace wireless discover --json              # 局域网 mDNS 发现无线调试服务
droidtrace wireless pair 192.168.1.5:37123 123456
droidtrace wireless connect 192.168.1.5:5555
droidtrace wireless tcpip -p 5555                # USB 设备一键转无线
```

### MCP Server 配置示例

也可在桌面端右上角「设置 → AI 控制接入」中一键复制本机精确路径配置：

```json
{
  "mcpServers": {
    "droidtrace": {
      "command": "C:\\Users\\<用户名>\\AppData\\Local\\Programs\\DroidTrace\\droidtrace.exe",
      "args": ["mcp"]
    }
  }
}
```

### 环境变量（可选覆盖）

| 变量 | 说明 |
| --- | --- |
| `DROIDTRACE_ADB` | 指定自定义 `adb.exe` 绝对路径（默认优先使用内置 `tools/adb/adb.exe`） |
| `DROIDTRACE_SCRCPY_SERVER` | 指定自定义 `scrcpy-server` 绝对路径（默认优先使用内置 `tools/scrcpy/scrcpy-server`） |

---

## 安装包构建（Inno Setup EXE & APPX）

仓库 `packaging/` 目录已离线预置官方 **Platform-Tools ADB**、**Google Android USB Driver r13** 与 **`scrcpy-server 5.1`**，详细说明见 [packaging/README.md](packaging/README.md)。

```powershell
# 构建 Inno Setup EXE 安装包（默认框架依赖约 16 MB，含 ADB + scrcpy-server + 可选 USB 驱动）
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/package-exe.ps1 -Architecture x64

# 构建全自包含 EXE 安装包（免装 .NET 与 Windows App Runtime）
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/package-exe.ps1 -Architecture x64 -WindowsAppSdkSelfContained:$true -DotnetSelfContained:$true

# 构建 APPX 侧载分发包
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/package-appx.ps1 -Architecture x64
```

---

## 开源许可

本项目基于 **GNU AGPL-3.0-or-later** 发布，详见 [LICENSE](LICENSE)。内嵌第三方组件（Android Platform-Tools、Google USB Driver、scrcpy-server、Inno Setup 简体中文语言包）保留其原始许可证。
