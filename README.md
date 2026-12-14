# DroidTrace

面向 Windows 的高性能 Android 系统级 Bug 与日志抓取工具：多权限模式自动探测与最大化采集、多设备独立管线、轻量投屏反控与同步录屏，最终产出可直接分享给开发者的标准化 ZIP 诊断包。

> 本项目当前为「可编译骨架 + 核心非 UI 逻辑实现与单测」阶段（方案 A）。UI 为可编译运行的最小 MVU 壳，投屏硬解/录制等依赖真机与硬件的部分以清晰接口 + TODO 占位。

## 技术栈

- **UI**：.NET 10 + WinUI 3 + Microsoft.UI.Reactor（MVU，`0.1.0-preview.16`），Fluent Design（Mica 背景）。
- **设备通信**：直连 `127.0.0.1:5037` 的原生 ADB Socket 协议（`Core.Adb`），`transport_id` 作为唯一会话主键；二进制采集统一 `exec-out` 避免 `\r\n` 污染；仅在 5037 未监听时启动一次 adb server 子进程。
- **投屏/录屏**：对接 scrcpy 5.1（`scrcpy-server` 推送至 `/data/local/tmp` 运行）。
- **数据流**：`System.Threading.Channels` 有界生产者-消费者零阻塞落盘；UI 侧环形缓冲 + 节流（日志/投屏帧不进 Reactor State）。

## 解决方案结构

```
DroidTrace.slnx
├─ src/
│  ├─ DroidTrace.Core.Adb        # 原生 ADB 协议、设备追踪、transport_id 会话、exec-out 流
│  ├─ DroidTrace.Core.Privilege  # ICaptureProvider + ADB/Shizuku/Root 三 Provider + 能力矩阵/探测
│  ├─ DroidTrace.Core.Capture    # Channel 管线、环形缓冲、日志解析、异常监听、时钟对齐、打点
│  ├─ DroidTrace.Core.Scrcpy     # scrcpy 5.1 生命周期、启动参数、输入注入模型（硬解 TODO）
│  ├─ DroidTrace.Core.Packager   # 流式脱敏、summary.md、manifest.json、异步 ZIP 归档
│  └─ DroidTrace.App.WinUI       # WinUI 3 + Reactor MVU 界面壳
├─ tests/
│  └─ DroidTrace.Tests           # MSTest 单元测试（30 项）
├─ docs/ARCHITECTURE.md
└─ Directory.Build.props
```

## 构建与测试

```powershell
dotnet build DroidTrace.slnx          # 构建全部项目
dotnet test  tests/DroidTrace.Tests   # 运行单元测试
dotnet run --project src/DroidTrace.App.WinUI   # 启动界面（需 Windows 桌面）
```

## 运行配置（环境变量）

| 变量 | 说明 |
| --- | --- |
| `DROIDTRACE_ADB` | `adb.exe` 绝对路径（不设则在 PATH / 常见 SDK 目录中查找） |
| `ANDROID_SDK_ROOT` / `ANDROID_HOME` | 若设置，优先从 `platform-tools\adb.exe` 定位 |

本地已探测到的可用二进制：

- adb：`D:\Applications\scrcpy-win64-v5.1\adb.exe` 或 `D:\Applications\Android-SDK\platform-tools\adb.exe`
- scrcpy-server：`D:\Applications\scrcpy-win64-v5.1\scrcpy-server`（版本 5.1）

使用前建议设置：

```powershell
$env:DROIDTRACE_ADB = "D:\Applications\Android-SDK\platform-tools\adb.exe"
```

## 已实现（含单测）

- **Core.Adb**：请求帧编解码、`host:devices-l`/`host:track-devices-l` 解析、`transport_id` 路由、`exec-out` 二进制流、按需启动 adb server。
- **Core.Privilege**：三模式能力矩阵（ADB / Shizuku / Root，Root 与 Shizuku-Root 自动升级）、运行时权限探测、三种 Provider 的采集计划。
- **Core.Capture**：`RingBuffer<T>`、threadtime 行解析、异常正则扫描、时钟对齐、时间轴打点、`ChannelFileWriter` 有界落盘、`CaptureRunner` 执行采集计划。
- **Core.Packager**：手机号/公网 IP/IMEI/OAID/Bearer Token 流式脱敏、`summary.md`、`manifest.json`（SHA256）、流式 ZIP。
- **Core.Scrcpy**：scrcpy 5.1 服务器参数与启动命令、server 推送/启动/清理、输入事件模型。

## 未完成 / 需真机与硬件验证（TODO）

- 投屏视频流接收与 **MediaFoundation / FFmpeg + D3D11 硬解**、`SwapChainPanel` 零拷贝渲染。
- 录制时把 H.264/H.265 流 **Remux 为 MP4**、时钟对齐联动、分段 `screenrecord` 降级。
- Shizuku **Companion App 桥接**（`IShizukuBridge` 的真实 WebSocket/TCP 实现）。
- 多设备 `DeviceSessionContext` 编排、进程/残留清理钩子的 UI 接线。
- 界面绑定真实设备发现/采集进度、日志虚拟化列表与 SwapChainPanel 宿主、F9 全局快捷键。

详见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。
