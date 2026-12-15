# 预置 ADB 工具与 Google Android USB 驱动

本目录存放随安装包离线分发的官方 Android 调试组件，打包脚本会自动将其复制到安装包对应位置并校验完整性。

## 1. ADB 工具（`vendor/adb/`）

- **来源**：Android SDK Platform-Tools（Windows，官方发布）
- **版本**：`37.0.1`（Android Debug Bridge `1.0.41`，Revision `37.0.1-15733141`）
- **许可**：Apache License 2.0（完整第三方声明见 `adb/NOTICE.txt`）
- **包含文件**：`adb.exe`、`AdbWinApi.dll`、`AdbWinUsbApi.dll`、`NOTICE.txt`、`source.properties`
- **`adb.exe` SHA256**：`B4A6B455702684652CCCF7B46258B29E653538904359A58FD4931CF3EF286B3F`
- **分发范围**：同时内置于 **Inno Setup EXE** 与 **APPX** 包的 `tools/adb/` 目录，`AdbServerLocator` 会自动识别（仅次于用户显式设置的 `DROIDTRACE_ADB`）。

## 2. Google Android USB 驱动（`vendor/usb_driver/`）

- **来源**：https://dl.google.com/android/repository/usb_driver_r13-windows.zip
- **版本**：Google USB Driver Revision `13`
- **数字签名**：`CN=Google LLC, O=Google LLC, L=Mountain View, S=California, C=US`（`androidwinusba64.cat` / `androidwinusb86.cat` 均经 Authenticode 校验有效）
- **原始 ZIP SHA256**：`360B01D3DFB6C41621A3A64AE570DFAC2C9A40CCA1B5A1F136AE90D02F5E9E0B`
- **`android_winusb.inf` SHA256**：`CD1EBE134E3ACE2B0C20B16CE62CA8369B1C80F497D6FA584F38DFBFC0A65ADE`
- **分发范围**：仅内置于 **Inno Setup x64 EXE** 安装包的 `drivers/usb_driver/` 目录（APPX/MSIX 受 Windows 沙箱限制，无法自动向系统驱动存储注册 INF 内核/WinUSB 驱动）。

## 3. scrcpy-server（`vendor/scrcpy/`）

- **来源**：Genymobile scrcpy `v5.1`（设备端 Java/DEX 服务包）
- **许可**：Apache License 2.0（完整许可见 `scrcpy/LICENSE.txt`）
- **包含文件**：`scrcpy-server`、`LICENSE.txt`
- **分发范围**：同时内置于 WinUI / CLI 输出目录、**Inno Setup EXE** 与 **APPX** 包的 `tools/scrcpy/` 目录，`ScrcpyServerLocator` 会自动识别。
