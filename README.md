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
│  ├─ DroidTrace.Core.Privilege  # ICaptureProvider + ADB / ADB+su(Root) 两 Provider + 能力矩阵/探测
│  ├─ DroidTrace.Core.Capture    # Channel 管线、环形缓冲、日志解析、异常监听、时钟对齐、打点
│  ├─ DroidTrace.Core.Scrcpy     # scrcpy 5.1 生命周期、启动参数、输入注入模型（硬解 TODO）
│  ├─ DroidTrace.Core.Packager   # 流式脱敏、summary.md、manifest.json、异步 ZIP 归档
│  ├─ DroidTrace.Cli             # 跨平台命令行与标准 MCP (stdio) AI 控制服务端
│  └─ DroidTrace.App.WinUI       # WinUI 3 + Reactor MVU 桌面端（含设置/ROOT指引/主题）
├─ tests/
│  └─ DroidTrace.Tests           # MSTest 单元测试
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
- **Core.Privilege**：两模式能力矩阵（ADB / Root(ADB+su)）、运行时权限探测、两种 Provider 的采集计划。
- **Core.Capture**：`RingBuffer<T>`、threadtime 行解析、异常正则扫描、时钟对齐、时间轴打点、`ChannelFileWriter` 有界落盘、`CaptureRunner` 执行采集计划。
- **Core.Packager**：手机号/公网 IP/IMEI/OAID/Bearer Token 流式脱敏、`summary.md`、`manifest.json`（SHA256）、流式 ZIP。
- **Core.Scrcpy**：scrcpy 5.1 服务器参数与启动命令、server 推送/启动/清理、输入事件模型；视频流协议解析（64B 设备名 / 12B 帧头 / Annex-B NAL）、纯 C# H.264/H.265→MP4 Remux（avc1/hvc1）、流式 MP4 录制（`StreamingMp4Recorder`）、帧泵接口（`IVideoFrameSink`）。

## 未完成 / 需真机与硬件验证（TODO）

- **实时投屏硬解渲染**：视频流协议已解析并可由 `ScrcpyVideoPump` 分发到 `IVideoFrameSink`；MediaFoundation / FFmpeg + D3D11 硬解与 `SwapChainPanel` 零拷贝渲染需真机与硬件验证（实现一个 `IVideoFrameSink` 即可接入）。
- **录制 Remux**：H.264/H.265 → MP4 已实现（纯 C# `Mp4Muxer` + 流式 `StreamingMp4Recorder`，avc1/hvc1）；时钟对齐联动、分段 `screenrecord` 降级待补。
- 多设备清理钩子：已用 `DeviceSessionContext.AddCleanup` 接线，拔线/退出统一取消并收敛实时日志 / 性能采样 / 采集任务。
- 界面：F9 快捷键、日志虚拟化列表已完成；`SwapChainPanel` 宿主待硬解渲染就绪。

## Sprint 1 更新（已真机验证）

- **transport_id 精确路由**：统一 `host:transport-id:<id>`（修正原 `host:transport:<id>` 被当作序列号的缺陷）。
- **`exec:` 修复**：设备端原始输出服务为 `exec:`（exec-out 的客户端映射），修复后 logcat 等二进制采集恢复。
- **原生 ADB `sync`**：新增 `AdbSyncClient`（SEND 分片≤64KB / RECV / LIST），`ScrcpyServerManager` 推送改走 sync，不再调用 `adb push`。
- **无线 ADB**：`AdbClient` 新增 `ConnectAsync`/`DisconnectAsync`/`PairAsync`/`ListMdnsServicesAsync`/`EnableTcpIpAsync`/`GetDeviceIpAsync`，返回结构化结果；`AdbDevice` 新增 `AdbTransportType`（USB/无线 TCP/无线 TLS）自动识别。
- **多设备会话隔离**：新增 `DeviceSessionManager`/`DeviceSessionContext`（transport_id 主键、`ro.serialno` 聚合、USB 优先、独立 CTS/工作目录/清理钩子、断线重连）。
- **可观测性**：`CaptureRunner` 记录每任务 `JobResult`（Succeeded/Failed/Skipped/Empty、字节、耗时、错误），写入 `summary.md` 状态表与 `manifest.json`；失败/空任务不留误导性 0 字节文件。
- **Root 目录拉取**：tombstone/anr 走 `su -c tar` 流 + `System.Formats.Tar.TarReader` 解包，无 tar 时逐文件降级。

> 真机冒烟（Xiaomi 22021211RC，无线 ADB）：sync 推/拉 734514B 一致；采集 logcat_all 21.7MB、logcat_radio 20.7MB、dumpsys 1.0MB 等，产出 6.5MB ZIP，`summary.md` 含采集状态表。

详见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

## 运行（双模式启动，Sprint 2.5）

- 默认（非打包 · 框架依赖，本机已实测可启动窗口，需已安装 Windows App Runtime）：
  `dotnet run --project src/DroidTrace.App.WinUI`
- 非打包 · 自包含（免全局运行时；本机 WinAppSDK 2.7.2 自包含激活存在 0x80040111，待修复）：
  `dotnet run --project src/DroidTrace.App.WinUI -p:DroidTraceSelfContained=true`
- MSIX 打包构建：`dotnet build src/DroidTrace.App.WinUI -p:DroidTracePackaged=true`

## CLI 与 MCP AI 控制接入（`DroidTrace.Cli`）

构建后会生成 `droidtrace.exe`，支持命令行自动化调用与标准 Model Context Protocol (`stdio`)：

```powershell
# 查看在线设备与 ROOT(su) 探测状态
dotnet run --project src/DroidTrace.Cli -- devices --json

# 抓取 15 秒日志/堆栈并打包脱敏 ZIP
dotnet run --project src/DroidTrace.Cli -- capture -t 15 -p max --json

# 截图并输出路径
dotnet run --project src/DroidTrace.Cli -- screenshot --json

# 采样 FPS 与 CPU / GPU / DDR 频率（默认 1 次，可通过 --samples 指定连续次数）
dotnet run --project src/DroidTrace.Cli -- perf --samples 3 --json

# 启动 MCP stdio 服务端（供 Claude Desktop / Cursor / Antigravity 等接入，含 get_perf_snapshot 工具）
dotnet run --project src/DroidTrace.Cli -- mcp
```

MCP 客户端配置示例（也可直接在桌面端右上角「设置」弹窗中一键复制）：

```json
{
  "mcpServers": {
    "droidtrace": {
      "command": "D:\\Projects\\Github\\DroidTrace\\src\\DroidTrace.Cli\\bin\\Debug\\net10.0\\droidtrace.exe",
      "args": ["mcp"]
    }
  }
}
```
