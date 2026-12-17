param([string]$Python = 'python')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    $output = Join-Path $projectRoot 'windows/artifacts/readme'
    dotnet run --project windows/CodexAccountSwitcher.UiChecks -c Release -- --readme $output
    if ($LASTEXITCODE -ne 0) { throw 'README screenshot generation failed.' }
    & $Python -c 'from pathlib import Path; from PIL import Image; names=["hero","automatic-switching","session-recovery","message-logs","account-management","usage-and-subscription"]; source=Path("windows/artifacts/readme"); target=Path("assets/readme"); target.mkdir(parents=True,exist_ok=True); [(Image.open(source/(name+".png")).convert("RGB").save(target/(name+".webp"),format="WEBP",quality=92,method=6),print(name)) for name in names]'
    if ($LASTEXITCODE -ne 0) { throw 'WebP export failed; install Pillow for Python.' }
} finally { Pop-Location }
