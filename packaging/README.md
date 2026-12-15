# DroidTrace 打包与发布指南（APPX & Inno Setup EXE）

本目录包含 DroidTrace 的 Windows 安装包构建配置、本地打包脚本、多语言安装包资源与侧载安装模板，支持 **APPX/MSIX** 与 **Inno Setup EXE** 双渠道发布（含 **x64** 与 **ARM64**，兼容 PowerShell 5.1 与 PowerShell 7+）。

---

## 目录结构

| 文件 | 用途 |
| --- | --- |
| `package-appx.ps1` | 发布自包含运行时与 CLI（共享单一 .NET 10 运行库）、生成 `resources.pri`、打包并开发证书签名 `.appx` 及分发 ZIP |
| `package-exe.ps1` | 发布自包含运行时与 CLI、校验核心资产并调用 Inno Setup 编译 `DroidTrace-Setup-<版本>-<架构>.exe` |
| `AppxManifest.xml` | APPX 清单模板（脚本会自动注入版本号与 `ProcessorArchitecture`） |
| `Install.ps1.template` | APPX 侧载安装脚本模板（构建时注入包名、SHA256 与开发证书指纹） |
| `DroidTrace.iss` | Inno Setup 安装向导脚本（支持按当前用户安装、可选安装 USB 驱动与卸载） |
| `install-adb-driver.ps1` | Google Android USB 驱动校验与按需 UAC 提权安装脚本（支持 `-ValidateOnly`） |
| `Languages/` | Inno Setup 简体中文翻译（`ChineseSimplified.isl`）及其 MIT 许可文件 |
| `vendor/` | 离线预置的官方 ADB 工具（Platform-Tools 37.0.1）与 Google USB Driver r13 |

---

## 一、APPX 打包与侧载

### 本地构建

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/package-appx.ps1 -Architecture x64
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/package-appx.ps1 -Architecture arm64
```

- **版本解析**：省略 `-Version` 时默认读取仓库根目录 [Directory.Build.props](../Directory.Build.props) 中的 `<Version>`（当前基线为 `0.1.1`）；也可传入 `-Version 0.1.2` 或四段版本号。
- **重打包加速**：已完成发布且仅调整清单/签名时，可附加 `-SkipPublish`。
- **输出位置**：
  - x64：`artifacts/appx/DroidTrace_<版本>_x64.zip`
  - ARM64：`artifacts/appx/arm64/DroidTrace_<版本>_arm64.zip`

每个分发 ZIP 仅包含以下 3 个配套文件：

1. `DroidTrace_<四段版本>_<架构>.appx`
2. `DroidTrace-Development.cer`（仅公钥，构建时生成临时 3072 位开发私钥签名后立即销毁）
3. `Install.ps1`

### 终端用户侧载安装

1. 完整解压 ZIP 到本地目录；
2. 在解压目录执行：
   ```powershell
   # 仅校验文件哈希与证书有效期（不修改系统或安装）
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -ValidateOnly

   # 信任开发证书并安装 APPX（仅导入证书阶段按需通过 UAC 提权）
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1
   ```
   - `Install.ps1` 不会导入根证书，也不删除用户数据；如因下载标记被系统拦截，请右键脚本「属性 → 解除锁定」后再运行。

### Microsoft Store 提交说明

- `AppxManifest.xml` 当前声明 `AviderMin.DroidTrace` 与 `<rescap:Capability Name="runFullTrust" />`（对应 `Windows.FullTrustApplication` 桌面入口）。提交 Partner Center 时需确认 `PublisherDisplayName`（`AviderMin`）及 `Publisher` 与商店账号「产品标识」一致，并提供 `runFullTrust` 用途说明，例如：
  > DroidTrace is a .NET / WinUI desktop diagnostic utility for Android devices. The runFullTrust capability is required to launch its Windows.FullTrustApplication desktop entry point, communicate with local ADB/scrcpy sockets, and export diagnostic capture archives to user-selected directories.

---

## 二、Inno Setup EXE 安装程序

### 前置要求

安装 [Inno Setup 6.3 或更高版本](https://jrsoftware.org/isinfo.php)。

> 若使用 `-WindowsAppSdkSelfContained:$false`（WinAppSDK 框架依赖），目标机需预先安装对应版本的 **Windows App Runtime**；若再使用 `-DotnetSelfContained:$false`（.NET 框架依赖），还需安装 **.NET 10 桌面运行时**。默认 `true` 时无需这些前置条件。

### 本地构建

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/package-exe.ps1 -Architecture x64
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/package-exe.ps1 -Architecture arm64
```

- 默认读取 [Directory.Build.props](../Directory.Build.props) 中的版本，也可传入 `-Version`。
- 编译器若安装在非默认路径，可传入 `-IsccPath "D:\Tools\Inno Setup 6\ISCC.exe"`。
- **WinAppSDK 运行时**：默认 `-WindowsAppSdkSelfContained:$true`（内置 WinAppSDK，安装包约 53 MB）；若目标机已装 Windows App Runtime，可传 `-WindowsAppSdkSelfContained:$false` 将体积降到约 40 MB（`.NET` 运行时仍自包含）。
- **.NET 运行时**：传 `-DotnetSelfContained:$false` 依赖目标机 .NET 10 桌面运行时，与上一项组合可降到约 16 MB。
- **USB 驱动**：x64 默认内置 Google USB 驱动（可选安装）；传 `-IncludeUsbDriver:$false` 可移除驱动与安装任务，进一步缩到约 11.8 MB。
- 如只需准备完整自包含运行目录而暂不编译安装程序，可传 `-PublishOnly`。
- 输出位置：`artifacts/installer/<架构>/DroidTrace-Setup-<版本>-<架构>.exe` 及 `.sha256` 校验文件。

### 安装向导特性

- **双语向导**：内置 `English` 与 `简体中文`（翻译及 MIT 许可证随仓库保存在 `packaging/Languages/`，打包时一并分发到 `{app}\Licenses\InnoSetup-ChineseSimplified.txt`）。
- **低权限安装**：面向 Windows 10 21H2（`10.0.19044`）及以上，默认按当前用户安装到 `%LOCALAPPDATA%\Programs\DroidTrace`，附带桌面端 `DroidTrace.App.WinUI.exe`、CLI/MCP 工具 `droidtrace.exe` 以及预置 ADB（`tools\adb\adb.exe`）。
- **可选安装 Google USB 驱动（仅 x64）**：安装向导默认勾选「安装 Google Android USB 驱动（需管理员授权）」，仅在执行 `drivers\install-adb-driver.ps1` 调用 `pnputil /add-driver ... /install` 时触发一次 UAC 提权，不强制主程序以管理员权限安装；也可安装后随时手动运行：
  ```powershell
  # 仅校验驱动文件与 Google 数字签名（不改动系统）
  powershell -NoProfile -ExecutionPolicy Bypass -File .\drivers\install-adb-driver.ps1 -ValidateOnly

  # 提权注册驱动到 Windows 驱动存储
  powershell -NoProfile -ExecutionPolicy Bypass -File .\drivers\install-adb-driver.ps1
  ```
- **APPX 限制说明**：APPX/MSIX 内置用户态 `tools/adb/adb.exe`（免装 Android SDK 开箱即用），但受 Windows 沙箱限制不包含系统级 INF 驱动；若系统缺少 USB 驱动，建议使用 Inno Setup EXE 安装包或单独运行 Google USB 驱动安装。
- **用户数据保留**：卸载安装程序仅移除应用目录，保留 `%LOCALAPPDATA%\DroidTrace` 下的设置与导出诊断包；EXE 与 APPX 属于独立安装渠道。
- **架构验证**：x64 安装包可在本机直接运行及静默安装冒烟验证；ARM64 产物为交叉编译，需在 ARM64 Windows 设备完成启动验收。

---

## 三、许可与开源说明

DroidTrace 基于 **GNU AGPL-3.0-or-later** 发布（见仓库根目录 `LICENSE`）。二进制打包产物（APPX 与 Inno Setup payload）均随包附带 `LICENSE.txt` 及包含源码提交哈希的 `SOURCE.txt`；向导多语言翻译文件保留其原始 MIT 许可证。
