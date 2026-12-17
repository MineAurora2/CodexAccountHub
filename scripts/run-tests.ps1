param([switch]$LiveProxy)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    function Invoke-Check([string]$Executable, [string[]]$Arguments) {
        & $Executable @Arguments
        if ($LASTEXITCODE -ne 0) { throw "Check failed: $Executable $Arguments" }
    }
    Invoke-Check 'node' @('--test', 'scripts/tests/*.test.mjs')
    Invoke-Check 'dotnet' @('build', 'windows/CodexAccountSwitcher', '-c', 'Release', '--nologo')
    Invoke-Check 'dotnet' @('build', 'windows/CodexAccountSwitcher.Checks', '-c', 'Release', '--nologo')
    $previousFixture = $env:SWITCHER_TEST_RPC_EXE
    try {
        $env:SWITCHER_TEST_RPC_EXE = Join-Path $projectRoot 'windows/CodexAccountSwitcher.Checks/bin/Release/net10.0-windows/CodexAccountSwitcher.Checks.exe'
        Invoke-Check 'swift' @('test', '--build-system', 'native')
    } finally { $env:SWITCHER_TEST_RPC_EXE = $previousFixture }
    Invoke-Check 'swift' @('build', '--build-system', 'native', '-c', 'release', '--product', 'SwitcherHost')
    $bin = & swift build --build-system native -c release --show-bin-path
    if ($LASTEXITCODE -ne 0) { throw 'Could not locate the Swift backend.' }
    $hostPath = Join-Path $bin 'SwitcherHost.exe'
    Invoke-Check 'dotnet' @('run', '--project', 'windows/CodexAccountSwitcher.Checks', '-c', 'Release', '--', $hostPath)
    $proxyArguments = @('run', '--project', 'windows/CodexAccountSwitcher.Checks', '-c', 'Release', '--', 'proxy', $hostPath)
    if ($LiveProxy) { $proxyArguments += '--live' }
    Invoke-Check 'dotnet' $proxyArguments
    foreach ($check in @('totp', 'batch-login', 'windows-update', 'host-exit', 'runtime-cache', 'desktop-resume', 'desktop-handoff', 'message-log')) {
        Invoke-Check 'dotnet' @('run', '--project', 'windows/CodexAccountSwitcher.Checks', '-c', 'Release', '--', $check)
    }
    Invoke-Check 'dotnet' @('build', 'windows/CodexAccountSwitcher.CloseFixture', '-c', 'Release', '--nologo')
    $desktopFixture = Join-Path $projectRoot 'windows/CodexAccountSwitcher.CloseFixture/bin/Release/net10.0-windows/ChatGPT.exe'
    Invoke-Check 'dotnet' @('run', '--project', 'windows/CodexAccountSwitcher.Checks', '-c', 'Release', '--', 'desktop-close', $desktopFixture)
    Invoke-Check 'dotnet' @('run', '--project', 'windows/CodexAccountSwitcher.UiChecks', '-c', 'Release')
} finally { Pop-Location }
