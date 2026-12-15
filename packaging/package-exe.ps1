param(
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version,
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture = 'x64',
    [bool]$WindowsAppSdkSelfContained = $false,
    [bool]$DotnetSelfContained = $false,
    [bool]$IncludeUsbDriver = $true,
    [string]$IsccPath,
    [switch]$PublishOnly
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
if (!$Version) {
    [xml]$properties = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
    $Version = @($properties.Project.PropertyGroup.Version | Where-Object { $_ })[0]
}
$null = [version]::Parse($Version)
if (!$PublishOnly) {
    if (!$IsccPath) {
        $compiler = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($compiler) { $IsccPath = $compiler.Source }
        else {
            foreach ($programRoot in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, (Join-Path $env:LOCALAPPDATA 'Programs'))) {
                if (!$programRoot) { continue }
                foreach ($major in @(7, 6)) {
                    $candidate = Join-Path $programRoot "Inno Setup $major/ISCC.exe"
                    if (Test-Path -LiteralPath $candidate) { $IsccPath = $candidate; break }
                }
                if ($IsccPath) { break }
            }
        }
    }
    if (!$IsccPath -or !(Test-Path -LiteralPath $IsccPath)) {
        throw 'Inno Setup compiler not found. Install Inno Setup 6.3+ from https://jrsoftware.org/isinfo.php, pass -IsccPath, or use -PublishOnly to prepare the payload.'
    }
}

$outputRoot = Join-Path $repoRoot "artifacts/installer/$Architecture"
$payload = Join-Path ([IO.Path]::GetTempPath()) ('DroidTrace-payload-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $outputRoot -Force
$null = New-Item -ItemType Directory -Path $payload -Force
$desktopProj = Join-Path $repoRoot 'src/DroidTrace.App.WinUI/DroidTrace.App.WinUI.csproj'
$cliProj = Join-Path $repoRoot 'src/DroidTrace.Cli/DroidTrace.Cli.csproj'
$wasdValue = if ($WindowsAppSdkSelfContained) { 'true' } else { 'false' }
$dotnetScValue = if ($DotnetSelfContained) { 'true' } else { 'false' }

try {
    function Merge-Payload([string] $source, [string] $destination) {
        $root = [IO.Path]::GetFullPath($destination).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        $sourceRoot = [IO.Path]::GetFullPath($source).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        Get-ChildItem -LiteralPath $source -Recurse -File | ForEach-Object {
            $relative = $_.FullName.Substring($sourceRoot.Length)
            $target = Join-Path $root $relative
            if (Test-Path -LiteralPath $target) {
                if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash) {
                    throw "Publish conflict: $relative differs between the desktop and CLI executable."
                }
                return
            }
            $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target)
            Copy-Item -LiteralPath $_.FullName -Destination $target
        }
    }

    & dotnet clean $desktopProj -c Release -r "win-$Architecture" "-p:Platform=$Architecture" `
        -p:DroidTracePackaged=false -p:WindowsPackageType=None "-p:WindowsAppSDKSelfContained=$wasdValue" -m:1 -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Release clean failed.' }

    & dotnet publish $desktopProj `
        -c Release -r "win-$Architecture" --self-contained $dotnetScValue "-p:Platform=$Architecture" `
        -p:DroidTracePackaged=false -p:WindowsPackageType=None "-p:WindowsAppSDKSelfContained=$wasdValue" `
        -p:UseSharedCompilation=false -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:PublishSingleFile=false `
        -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" -o $payload -m:1 -v:minimal
    if ($LASTEXITCODE -ne 0) { throw 'Self-contained publish failed.' }

    $targetDir = & dotnet msbuild $desktopProj -nologo -getProperty:TargetDir `
        -p:Configuration=Release "-p:Platform=$Architecture" "-p:RuntimeIdentifier=win-$Architecture" `
        -p:DroidTracePackaged=false -p:WindowsPackageType=None "-p:WindowsAppSDKSelfContained=$wasdValue"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot locate the runtime build directory.' }
    Get-ChildItem -LiteralPath ($targetDir | Out-String).Trim() | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $payload -Recurse -Force
    }

    # WindowsAppSDK 自包含时校验其运行时资源；框架依赖时这些由目标机 Runtime 提供。
    $required = @('DroidTrace.App.WinUI.exe', 'DroidTrace.App.WinUI.dll', 'DroidTrace.App.WinUI.pri', 'Assets/AppIcon.ico')
    if ($DotnetSelfContained) {
        $required += 'coreclr.dll'
    }
    if ($WindowsAppSdkSelfContained) {
        $required += @('Reactor.pri', 'Microsoft.UI.Xaml.Controls.pri', 'Microsoft.UI.Xaml.dll')
    }
    foreach ($requiredItem in $required) {
        if (!(Test-Path -LiteralPath (Join-Path $payload $requiredItem))) { throw "Publish output is missing $requiredItem" }
    }

    $staging = Join-Path ([IO.Path]::GetTempPath()) ('DroidTrace-companions-' + [guid]::NewGuid().ToString('N'))
    try {
        $staged = Join-Path $staging 'cli'
        & dotnet publish $cliProj `
            -c Release -r "win-$Architecture" --self-contained $dotnetScValue "-p:Platform=$Architecture" `
            -p:UseSharedCompilation=false -p:PublishTrimmed=false -p:PublishReadyToRun=false `
            -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" -o $staged -m:1 -v:minimal
        if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed.' }
        if (!(Test-Path (Join-Path $staged 'droidtrace.exe'))) { throw 'CLI publish output is missing droidtrace.exe.' }
        Merge-Payload $staged $payload
    }
    finally {
        if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    }
    if (!(Test-Path -LiteralPath (Join-Path $payload 'droidtrace.exe'))) { throw 'Merged payload is missing droidtrace.exe' }

    # 预置官方 ADB 工具（免装 Android SDK 开箱即用）
    $adbVendor = Join-Path $repoRoot 'packaging/vendor/adb'
    if (!(Test-Path -LiteralPath (Join-Path $adbVendor 'adb.exe'))) {
        throw "Bundled ADB directory is missing adb.exe: $adbVendor"
    }
    $adbDest = Join-Path $payload 'tools/adb'
    $null = New-Item -ItemType Directory -Path $adbDest -Force
    Copy-Item -Path (Join-Path $adbVendor '*') -Destination $adbDest -Recurse -Force
    foreach ($required in @('tools/adb/adb.exe', 'tools/adb/AdbWinApi.dll', 'tools/adb/AdbWinUsbApi.dll', 'tools/adb/NOTICE.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $payload $required))) { throw "Bundled ADB asset missing: $required" }
    }

    # 预置 scrcpy-server 5.1（实时硬解投屏与低延迟触控反控）
    $scrcpyVendor = Join-Path $repoRoot 'packaging/vendor/scrcpy'
    if (!(Test-Path -LiteralPath (Join-Path $scrcpyVendor 'scrcpy-server'))) {
        throw "Bundled scrcpy directory is missing scrcpy-server: $scrcpyVendor"
    }
    $scrcpyDest = Join-Path $payload 'tools/scrcpy'
    $null = New-Item -ItemType Directory -Path $scrcpyDest -Force
    Copy-Item -Path (Join-Path $scrcpyVendor '*') -Destination $scrcpyDest -Recurse -Force
    foreach ($required in @('tools/scrcpy/scrcpy-server', 'tools/scrcpy/LICENSE.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $payload $required))) { throw "Bundled scrcpy asset missing: $required" }
    }

    # x64 安装包附带官方签名的 Google Android USB 驱动（仅含 amd64 文件以精简体积）与提权安装脚本
    if ($Architecture -ne 'arm64' -and $IncludeUsbDriver) {
        $drvVendor = Join-Path $repoRoot 'packaging/vendor/usb_driver'
        if (!(Test-Path -LiteralPath (Join-Path $drvVendor 'android_winusb.inf'))) {
            throw "Bundled USB driver directory is missing android_winusb.inf: $drvVendor"
        }
        $drvDest = Join-Path $payload 'drivers/usb_driver'
        $null = New-Item -ItemType Directory -Path $drvDest -Force
        foreach ($drvFile in @('android_winusb.inf', 'androidwinusba64.cat', 'source.properties')) {
            $srcFile = Join-Path $drvVendor $drvFile
            if (Test-Path -LiteralPath $srcFile) {
                Copy-Item -LiteralPath $srcFile -Destination (Join-Path $drvDest $drvFile) -Force
            }
        }
        $amd64Src = Join-Path $drvVendor 'amd64'
        if (!(Test-Path -LiteralPath $amd64Src)) {
            throw "Bundled USB driver directory is missing amd64 folder: $amd64Src"
        }
        Copy-Item -LiteralPath $amd64Src -Destination $drvDest -Recurse -Force
        Copy-Item -LiteralPath (Join-Path $repoRoot 'packaging/install-adb-driver.ps1') -Destination (Join-Path $payload 'drivers/install-adb-driver.ps1') -Force
        foreach ($required in @('drivers/install-adb-driver.ps1', 'drivers/usb_driver/android_winusb.inf', 'drivers/usb_driver/androidwinusba64.cat', 'drivers/usb_driver/amd64/WdfCoInstaller01009.dll')) {
            if (!(Test-Path -LiteralPath (Join-Path $payload $required))) { throw "Bundled USB driver asset missing: $required" }
        }
    }

    $resolvedPayload = [IO.Path]::GetFullPath($payload).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    # 裁剪除中英文外的第三方/系统卫星语言资源目录（仅包含 .mui / .resources.dll 的纯语言目录）
    $keepLocales = @('en', 'en-US', 'zh-Hans', 'zh-CN')
    Get-ChildItem -LiteralPath $payload -Directory | Where-Object {
        $_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}$' -and $keepLocales -notcontains $_.Name
    } | ForEach-Object {
        $files = @(Get-ChildItem -LiteralPath $_.FullName -Recurse -File)
        if ($files.Count -gt 0 -and ($files | Where-Object { $_.Name -notmatch '\.(mui|resources\.dll)$' }).Count -eq 0) {
            Remove-Item -LiteralPath $_.FullName -Recurse -Force
        }
    }

    Get-ChildItem -LiteralPath $payload -Filter '*.pdb' -Recurse -File | ForEach-Object {
        if (!$_.FullName.StartsWith($resolvedPayload, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Symbol path is outside the publish payload.'
        }
        Remove-Item -LiteralPath $_.FullName -Force
    }

    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $payload 'LICENSE.txt')
    $revision = & git -C $repoRoot rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read source revision.' }
    @"
DroidTrace source: https://github.com/AviderMin/DroidTrace
Build base revision: $revision
License: GNU AGPL-3.0-or-later; see LICENSE.txt.
Third-party components retain their own licenses and notices.
"@ | Set-Content -LiteralPath (Join-Path $payload 'SOURCE.txt') -Encoding utf8

    $payloadBytes = (Get-ChildItem -LiteralPath $payload -Recurse -File | Measure-Object -Property Length -Sum).Sum
    Write-Output ("Published payload: {0} ({1:N1} MB, one shared .NET runtime)" -f $payload, ($payloadBytes / 1MB))
    if ($PublishOnly) { return }

    $includeDriverDefine = if ($Architecture -ne 'arm64' -and $IncludeUsbDriver) { '1' } else { '0' }
    & $IsccPath "/DAppVersion=$Version" "/DAppArchitecture=$Architecture" "/DPayloadDir=$payload" "/DOutputDir=$outputRoot" "/DIncludeAdbDriver=$includeDriverDefine" (Join-Path $repoRoot 'packaging/DroidTrace.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

    $installer = Join-Path $outputRoot "DroidTrace-Setup-$Version-$Architecture.exe"
    if (!(Test-Path -LiteralPath $installer)) { throw 'Installer output is missing.' }
    (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash | Set-Content -LiteralPath "$installer.sha256" -Encoding ascii
    Write-Output "Installer: $installer"
}
finally {
    if (!$PublishOnly -and (Test-Path -LiteralPath $payload)) {
        Remove-Item -LiteralPath $payload -Recurse -Force
    }
}
