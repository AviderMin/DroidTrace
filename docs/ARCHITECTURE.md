# DroidTrace 架构说明

## 1. 分层与职责

| 层 | 项目 | 职责 | 关键类型 |
| --- | --- | --- | --- |
| 通信 | `Core.Adb` | 原生 ADB Socket 协议，设备追踪，`transport_id` 会话，`exec-out`/`shell` 执行 | `AdbClient`、`AdbProtocol`、`AdbDeviceConnection`、`AdbDevice` |
| 权限 | `Core.Privilege` | 统一抓取抽象、三模式能力矩阵与探测、采集计划 | `ICaptureProvider`、`CapabilityMatrix`、`CapabilityProbe`、`AdbProvider`/`ShizukuBridgeProvider`/`AdbSuProvider`、`CapturePlan`/`CaptureJob` |
| 采集 | `Core.Capture` | 多路并发采集、环形缓冲、异常监听、时钟对齐、打点 | `ChannelFileWriter`、`CaptureRunner`、`RingBuffer<T>`、`LogcatParser`、`AnomalyWatcher`、`ClockAlignment`、`TimelineMarkerManager` |
| 投屏 | `Core.Scrcpy` | scrcpy-server 生命周期、启动参数、输入模型 | `ScrcpyServerManager`、`ScrcpyOptions`、`ScrcpyArgs`、`ScrcpyInput` |
| 归档 | `Core.Packager` | 流式脱敏、报告/元数据、ZIP | `Redactor`、`SummaryBuilder`、`ManifestBuilder`、`ZipPackager` |
| 界面 | `App.WinUI` | WinUI 3 + Reactor MVU 壳 | `App`、`ShellState`、`ShellMessage` |

依赖方向：`App.WinUI → (全部 Core)`；`Core.Packager → Capture/Privilege/Adb`；`Core.Capture → Privilege/Adb`；`Core.Privilege → Adb`；`Core.Scrcpy → Adb`。核心库均为 `net10.0`，与 UI 的 `net10.0-windows` 解耦，便于单测。

## 2. 三模式能力矩阵

严格对应设计蓝图。`CapabilityMatrix.Build(mode, facts)` 计算能力集：

| 能力 | ADB (uid=2000) | Shizuku（非 Root） | Shizuku（Root）/ Root (uid=0) |
| --- | --- | --- | --- |
| 全缓冲区 logcat / crash / radio | ✅ | ✅ | ✅ |
| 内核 dmesg / 重启日志 | ❌（部分机型） | ❌（受底层权限限制） | ✅ |
| DropBox | 间接（dumpsys/bugreport） | ✅ 结构化 | ✅ 结构化 |
| Tombstone / ANR 原始文件 | ❌ | ❌ | ✅ |
| SELinux avc | ✅ | ✅ | ✅ + auditd |
| 系统快照 / 包签名 / UsageStats | 部分 | ✅ | ✅ |
| 录屏 | 分段 screenrecord | MediaProjection | 同 Root + SurfaceFlinger 帧时间 |

> ADB 模式下 dmesg 仅部分机型可读，故矩阵中不默认启用内核能力；Shizuku 是否具备内核/转储能力取决于其底层是否以 Root 运行（`ShizukuRunsAsRoot`）。

## 3. 采集数据流

```
AdbClient.TrackDevicesAsync ──► 设备列表(transport_id)
        │
ICaptureProvider.ProbeAsync ──► CaptureCapabilities（能力集）
        │
ICaptureProvider.BuildPlan ──► CapturePlan（CaptureJob：exec-out/shell/ShizukuCall + 路径 + 过滤器）
        │
CaptureRunner.RunAsync
        ├─ AdbClient.ExecOutAsync(exec-out) ─┐
        ├─ AdbClient.ShellAsync(shell)       ├─► StreamSink ─► ChannelFileWriter ─► 本地文件(SSD 顺序写)
        └─ IShizukuBridge.InvokeAsync(RPC)   ┘
        │
Core.Packager: Redactor(脱敏) + SummaryBuilder(summary.md) + ManifestBuilder(manifest.json) ─► ZipPackager
```

- **零阻塞/内存红线**：`ChannelFileWriter` 使用有界 `Channel<byte[]>`（容量满施加背压而非丢数据），单一后台消费者顺序落盘；原始字节从不整体驻留内存。
- **防串流**：一切设备寻址走 `transport_id`；同一物理设备的多连接（USB/Wi-Fi）可再按 `ro.serialno` 聚合展示。

## 4. MVU 状态隔离原则（关键）

Reactor 的 `SetState` 会触发虚拟树 Diff。**每秒数千行日志与 60fps 投屏帧绝不能进入 `ShellState`**：

- 日志预览：`RingBuffer<LogEntry>` 仅常驻最新 N 条 + 每 100~200ms 节流批量通知，界面仅渲染少量预览行（进一步接 WinUI 虚拟化列表）。
- 投屏：自定义 Reactor 包装的原生 `SwapChainPanel`，由渲染线程直接刷帧，完全绕过 MVU 重绘周期。
- 当前壳以静态示例数据演示布局与 `UseReducer` 消息流；真实绑定见 TODO。

## 5. 归档结构

```
PlaintextBugReport_<Model>_<YYYYMMDD_HHmmss>.zip
├── summary.md                 # 人类可读报告（由 SummaryBuilder 生成）
├── manifest.json              # 结构化元数据（ManifestBuilder，含文件 SHA256）
├── logs/   logcat_all.txt / logcat_crash.txt / kernel_dmesg.txt / selinux_avc.txt
├── dumps/  props.txt / dumpsys_summary.txt / anr/ / tombstones/
└── media/  screen_record.mp4 / screenshots/
```

## 6. 需真机/硬件验证

- scrcpy 视频流协议握手、MediaFoundation / FFmpeg + D3D11 硬解、SwapChainPanel 零拷贝。
- H.264/H.265 → MP4 Remux 直录、设备墙钟/单调时钟对齐、分段 screenrecord 降级拼接。
- Shizuku Companion 桥接的真实传输实现（`IShizukuBridge`）。
- 多设备 `DeviceSessionContext` 生命周期与 `/data/local/tmp` 残余进程清理钩子的 UI 接线。

## 7. Sprint 1 更新（已实现）

- **协议修正**：`host:transport-id:<id>` 精确路由；设备端原始输出服务 `exec:`（`AdbDeviceConnection.ExecOutAsync`）。
- **`AdbSyncClient`**：`SEND`（≤64KB 分片、mode/mtime）/`RECV`/`LIST`；DENT 真实布局为 `id+mode+size+time+namelen+name`。
- **无线 ADB**：`AdbClient.ConnectAsync/DisconnectAsync/PairAsync/ListMdnsServicesAsync/EnableTcpIpAsync/GetDeviceIpAsync`，结构化结果 `AdbConnectResult`/`AdbPairResult`/`MdnsService`；`AdbTransportType` 三态自动识别。
- **`DeviceSessionManager`**：consume `host:track-devices-l`、断线重连、`transport_id` 主键、`ro.serialno` 物理聚合、USB 优先、独立 `CancellationTokenSource`/工作目录/清理钩子、单设备下线隔离。
- **`CaptureRunner` 可观测性**：`JobResult`（Succeeded/Failed/Skipped/Empty）写入 manifest/summary；空/失败任务不留 0 字节占位；Root tombstone/anr 用 `su tar` + `TarReader` 解包。
