param(
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version,
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture = 'x64',
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
if (!$Version) {
    [xml]$properties = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
    $Version = @($properties.Project.PropertyGroup.Version | Where-Object { $_ })[0]
}
$parsedVersion = [version]$Version
$packageVersion = if ($parsedVersion.Revision -lt 0) { "$Version.0" } else { $Version }
$appxRoot = Join-Path $repoRoot 'artifacts/appx'
$outputRoot = if ($Architecture -eq 'x64') { $appxRoot } else { Join-Path $appxRoot $Architecture }
$payload = Join-Path $outputRoot 'payload'
$desktopProj = Join-Path $repoRoot 'src/DroidTrace.App.WinUI/DroidTrace.App.WinUI.csproj'
$cliProj = Join-Path $repoRoot 'src/DroidTrace.Cli/DroidTrace.Cli.csproj'

if (!$SkipPublish) {
    $publishRoot = [IO.Path]::GetFullPath($outputRoot)
    foreach ($directory in @((Join-Path $repoRoot 'artifacts'), $appxRoot, $outputRoot) | Select-Object -Unique) {
        $item = Get-Item -LiteralPath $directory -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "APPX output directory must not be a reparse point: $directory"
        }
    }
    $null = New-Item -ItemType Directory -Force -Path $outputRoot
    foreach ($name in @('payload', 'staging-CLI')) {
        $previous = [IO.Path]::GetFullPath((Join-Path $publishRoot $name))
        if ((Split-Path -Parent $previous) -ne $publishRoot) { throw "Unexpected APPX publish directory: $previous" }
        $item = Get-Item -LiteralPath $previous -Force -ErrorAction SilentlyContinue
        if (!$item) { continue }
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Invalid APPX publish directory: $previous"
        }
        Remove-Item -LiteralPath $previous -Recurse -Force
    }

    & dotnet clean $desktopProj -c Release -r "win-$Architecture" "-p:Platform=$Architecture" `
        -p:DroidTracePackaged=false -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -m:1 -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Release clean failed.' }

    & dotnet publish $desktopProj `
        -c Release -r "win-$Architecture" --self-contained true "-p:Platform=$Architecture" `
        -p:DroidTracePackaged=false -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true `
        -p:UseSharedCompilation=false -p:PublishTrimmed=false -p:PublishReadyToRun=false `
        -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" -o $payload -m:1 -v:minimal
    if ($LASTEXITCODE -ne 0) { throw 'Self-contained publish failed.' }

    $targetDir = & dotnet msbuild $desktopProj -nologo -getProperty:TargetDir `
        -p:Configuration=Release "-p:Platform=$Architecture" "-p:RuntimeIdentifier=win-$Architecture" `
        -p:DroidTracePackaged=false -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true
    if ($LASTEXITCODE -ne 0) { throw 'Cannot locate the runtime build directory.' }
    Get-ChildItem -LiteralPath ($targetDir | Out-String).Trim() | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $payload -Recurse -Force
    }

    # CLI 与桌面端共用同一份 .NET 10 自包含运行时，合并去重并对不同内容的同名冲突报错
    $staged = Join-Path $outputRoot 'staging-CLI'
    & dotnet publish $cliProj `
        -c Release -r "win-$Architecture" --self-contained true "-p:Platform=$Architecture" `
        -p:UseSharedCompilation=false -p:PublishTrimmed=false -p:PublishReadyToRun=false `
        -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" -o $staged -m:1 -v:minimal
    if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed.' }
    if (!(Test-Path (Join-Path $staged 'droidtrace.exe'))) { throw 'CLI publish output is missing.' }

    $stagedRoot = [IO.Path]::GetFullPath($staged).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    Get-ChildItem -LiteralPath $staged -Recurse -File | ForEach-Object {
        $target = Join-Path $payload $_.FullName.Substring($stagedRoot.Length)
        if (Test-Path -LiteralPath $target) {
            if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash) {
                throw "Publish conflict: $($_.Name) differs between the desktop and CLI."
            }
            return
        }
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target)
        Copy-Item -LiteralPath $_.FullName -Destination $target
    }
    Remove-Item -LiteralPath $staged -Recurse -Force
}

if (!(Test-Path (Join-Path $payload 'DroidTrace.App.WinUI.exe'))) { throw 'Publish output is missing DroidTrace.App.WinUI.exe.' }
if (!(Test-Path (Join-Path $payload 'droidtrace.exe'))) { throw 'CLI publish output is missing droidtrace.exe.' }

# 预置官方 ADB 工具（APPX 沙箱仅内置用户态 adb.exe，不含需管理员注册的系统 INF 驱动）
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

Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $payload 'LICENSE.txt') -Force
$sourceRevision = & git -C $repoRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine source revision.' }
@"
DroidTrace source: https://github.com/AviderMin/DroidTrace
Build base revision: $sourceRevision
License: GNU AGPL-3.0-or-later; see LICENSE.txt.
Third-party components retain their own licenses and notices.
"@ | Set-Content -LiteralPath (Join-Path $payload 'SOURCE.txt') -Encoding utf8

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

$makeAppx = $null
$nugetTools = Join-Path $env:USERPROFILE '.nuget/packages/microsoft.windows.sdk.buildtools'
if (Test-Path -LiteralPath $nugetTools) {
    $found = Get-ChildItem $nugetTools -Filter makeappx.exe -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq 'x64' } |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($found) { $makeAppx = $found.FullName }
}
if (!$makeAppx) {
    $kitsBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
    if (Test-Path -LiteralPath $kitsBin) {
        $found = Get-ChildItem $kitsBin -Filter makeappx.exe -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.Directory.Name -eq 'x64' } |
            Sort-Object FullName -Descending | Select-Object -First 1
        if ($found) { $makeAppx = $found.FullName }
    }
}
if (!$makeAppx) { throw 'Windows SDK MakeAppx.exe was not found.' }
$sdkBinDir = Split-Path $makeAppx -Parent
$signTool = Join-Path $sdkBinDir 'signtool.exe'
$makePri = Join-Path $sdkBinDir 'makepri.exe'
foreach ($tool in @($signTool, $makePri)) {
    if (!(Test-Path -LiteralPath $tool)) { throw "Required SDK tool not found: $tool" }
}

[xml]$manifest = Get-Content (Join-Path $repoRoot 'packaging/AppxManifest.xml') -Raw
$manifest.Package.Identity.Version = $packageVersion
$manifest.Package.Identity.ProcessorArchitecture = $Architecture
$manifest.Save((Join-Path $payload 'AppxManifest.xml'))

# 从应用高分 logo 生成 AppxManifest 引用的包资产图标
Add-Type -AssemblyName System.Drawing
$logoSource = Join-Path $repoRoot 'src/DroidTrace.App.WinUI/Assets/Square150x150Logo.scale-200.png'
if (!(Test-Path -LiteralPath $logoSource)) { throw "Source logo not found: $logoSource" }
$null = New-Item -ItemType Directory -Force -Path (Join-Path $payload 'Assets')
$source = [System.Drawing.Image]::FromFile($logoSource)
try {
    foreach ($asset in @(
        @{ Name = 'StoreLogo.png'; Size = 50 },
        @{ Name = 'Square44x44Logo.png'; Size = 44 },
        @{ Name = 'Square150x150Logo.png'; Size = 150 }
    )) {
        $bitmap = [System.Drawing.Bitmap]::new($asset.Size, $asset.Size)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear([System.Drawing.Color]::Transparent)
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $scale = [Math]::Min($asset.Size / $source.Width, $asset.Size / $source.Height)
            $width = [int][Math]::Round($source.Width * $scale)
            $height = [int][Math]::Round($source.Height * $scale)
            $graphics.DrawImage($source, [int](($asset.Size - $width) / 2), [int](($asset.Size - $height) / 2), $width, $height)
            $bitmap.Save((Join-Path $payload "Assets/$($asset.Name)"), [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally { $graphics.Dispose(); $bitmap.Dispose() }
    }
}
finally { $source.Dispose() }

$priInputs = Join-Path $outputRoot 'pri-inputs.resfiles'
$utf8NoBom = [Text.UTF8Encoding]::new($false)
$priLines = @(Get-ChildItem $payload -Filter '*.pri' | Where-Object Name -ne 'resources.pri' | ForEach-Object FullName)
[IO.File]::WriteAllLines($priInputs, [string[]]$priLines, $utf8NoBom)
$priConfig = Join-Path $outputRoot 'priconfig.xml'
$escapedRoot = [Security.SecurityElement]::Escape($outputRoot)
$priConfigXml = @"
<?xml version="1.0" encoding="utf-8"?>
<resources targetOsVersion="10.0.0" majorVersion="1">
  <index root="$escapedRoot" startIndexAt="pri-inputs.resfiles">
    <default><qualifier name="Language" value="zh-CN" /></default>
    <indexer-config type="PRI" />
    <indexer-config type="RESFILES" qualifierDelimiter="." />
  </index>
</resources>
"@
[IO.File]::WriteAllText($priConfig, $priConfigXml, $utf8NoBom)
& $makePri new /pr $payload /cf $priConfig /mn (Join-Path $payload 'AppxManifest.xml') `
    /in $manifest.Package.Identity.Name /of (Join-Path $payload 'resources.pri') /o > (Join-Path $outputRoot 'makepri.log')
if ($LASTEXITCODE -ne 0) { throw 'Package resource index generation failed.' }
$priDump = Join-Path $outputRoot 'resources.pri.xml'
& $makePri dump /if (Join-Path $payload 'resources.pri') /of $priDump /o > (Join-Path $outputRoot 'makepri-dump.log')
if ($LASTEXITCODE -ne 0) { throw 'Package resource index validation failed.' }
if (!(Select-String -LiteralPath $priDump -Pattern 'ReactorApplication.xbf' -SimpleMatch -Quiet)) {
    throw 'Merged package resource index is missing Reactor startup resources.'
}

$package = Join-Path $outputRoot "DroidTrace_$($packageVersion)_$Architecture.appx"
& $makeAppx pack /d $payload /p $package /o > (Join-Path $outputRoot 'makeappx.log')
if ($LASTEXITCODE -ne 0) { throw 'APPX validation or packaging failed.' }

# 在内存中生成一次性自签名开发证书并签名，不在本机导入或信任，结束后删除临时私钥
$rsa = [System.Security.Cryptography.RSA]::Create(3072)
$certificate = $null
$temporaryPfx = Join-Path $outputRoot "signing-$([Guid]::NewGuid().ToString('N')).pfx"
try {
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        $manifest.Package.Identity.Publisher, $rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
        [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
    $usages = [System.Security.Cryptography.OidCollection]::new()
    $null = $usages.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $true))
    $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddYears(1))
    [IO.File]::WriteAllBytes($temporaryPfx, $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx))
    [IO.File]::WriteAllBytes((Join-Path $outputRoot 'DroidTrace-Development.cer'), $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    & $signTool sign /fd SHA256 /f $temporaryPfx $package
    if ($LASTEXITCODE -ne 0) { throw 'APPX signing failed.' }
}
finally {
    if (Test-Path -LiteralPath $temporaryPfx) { Remove-Item -LiteralPath $temporaryPfx -Force }
    if ($certificate) { $certificate.Dispose() }
    $rsa.Dispose()
}

$hash = Get-FileHash -LiteralPath $package -Algorithm SHA256
"$($hash.Hash)  $([IO.Path]::GetFileName($package))" | Set-Content (Join-Path $outputRoot 'SHA256.txt') -Encoding ascii
Get-Item -LiteralPath $package | Select-Object FullName, Length

$distribution = Join-Path $outputRoot "DroidTrace_$($Version)_$Architecture"
$null = New-Item -ItemType Directory -Force -Path $distribution
$certificatePath = Join-Path $outputRoot 'DroidTrace-Development.cer'
$publicCertificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($certificatePath)
try { $thumbprint = $publicCertificate.Thumbprint }
finally { $publicCertificate.Dispose() }
$installer = Get-Content (Join-Path $repoRoot 'packaging/Install.ps1.template') -Raw
$installer = $installer.Replace('__PACKAGE_NAME__', [IO.Path]::GetFileName($package)).Replace('__PACKAGE_HASH__', $hash.Hash).Replace('__CERT_THUMBPRINT__', $thumbprint)
$installerPath = Join-Path $distribution 'Install.ps1'
[IO.File]::WriteAllText($installerPath, $installer, [Text.UTF8Encoding]::new($true))
$distributionPackage = Join-Path $distribution ([IO.Path]::GetFullPath($package) | Split-Path -Leaf)
$distributionCertificate = Join-Path $distribution 'DroidTrace-Development.cer'
Copy-Item -LiteralPath $package -Destination $distributionPackage -Force
Copy-Item -LiteralPath $certificatePath -Destination $distributionCertificate -Force
$zipPath = Join-Path $outputRoot "DroidTrace_$($Version)_$Architecture.zip"
Compress-Archive -LiteralPath @($distributionPackage, $distributionCertificate, $installerPath) -DestinationPath $zipPath -Force
Get-Item -LiteralPath $zipPath | Select-Object FullName, Length
