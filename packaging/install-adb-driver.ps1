param(
    [switch]$ValidateOnly,
    [switch]$Elevated
)

$ErrorActionPreference = 'Stop'
try {
    $driverDir = Join-Path $PSScriptRoot 'usb_driver'
    if (!(Test-Path -LiteralPath $driverDir)) {
        $repoCandidate = Join-Path $PSScriptRoot 'vendor\usb_driver'
        if (Test-Path -LiteralPath $repoCandidate) { $driverDir = $repoCandidate }
    }

    $infPath = Join-Path $driverDir 'android_winusb.inf'
    if (!(Test-Path -LiteralPath $infPath)) {
        throw "ADB USB driver INF not found: $infPath"
    }

    $requiredCats = if ([Environment]::Is64BitOperatingSystem) { @('androidwinusba64.cat') } else { @('androidwinusb86.cat') }
    foreach ($cat in $requiredCats) {
        $catPath = Join-Path $driverDir $cat
        if (!(Test-Path -LiteralPath $catPath)) {
            throw "ADB USB driver catalog not found: $catPath"
        }
    }

    $presentCats = @('androidwinusba64.cat', 'androidwinusb86.cat') | Where-Object { Test-Path -LiteralPath (Join-Path $driverDir $_) }
    foreach ($cat in $presentCats) {
        $catPath = Join-Path $driverDir $cat
        $sig = Get-AuthenticodeSignature -LiteralPath $catPath
        if ($sig.Status -ne 'Valid') {
            throw "ADB USB driver signature invalid for ${cat}: $($sig.Status)"
        }
    }

    if ($ValidateOnly) {
        Write-Output 'Google USB Driver files and Authenticode signatures validated. No changes made.'
        return
    }

    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    $isAdministrator = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

    if (!$isAdministrator) {
        if ($Elevated) {
            throw 'Administrator permission is required to install the Android USB driver.'
        }
        $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" -Elevated'
        $process = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') `
            -ArgumentList $arguments -Verb RunAs -WindowStyle Hidden -Wait -PassThru
        if ($process.ExitCode -ne 0) {
            throw "Android USB driver installation failed or was cancelled (exit $($process.ExitCode))."
        }
        Write-Output 'Google Android USB Driver installed.'
        return
    }

    $pnpUtil = Join-Path $env:SystemRoot 'System32\pnputil.exe'
    $output = & $pnpUtil /add-driver $infPath /install 2>&1
    $code = $LASTEXITCODE
    # 0 = installed; 259 (ERROR_NO_MORE_ITEMS) = staged in driver store, no matching USB device currently attached; 3010 = reboot required
    if ($code -notin @(0, 259, 3010)) {
        throw "pnputil failed (exit $code): $($output -join ' ')"
    }
    Write-Output "Google Android USB Driver staged/installed (pnputil exit $code)."
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
