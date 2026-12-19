# Copyright (c) Files Community
# Licensed under the MIT License.
# This script is for the disposable GitHub Windows runner only.
param(
    [Parameter(Mandatory)][string]$PackageDir,
    [Parameter(Mandatory)][string]$TestBin,
    [Parameter(Mandatory)][string]$ResultsDir
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This script is only for a disposable CI runner.' }

# The hosted runner is an administrator. Files deliberately disables drag-and-drop
# for elevated apps; do not bypass its security policy to make a test pass.
$root = "C:\FilesRightDragCI-$env:GITHUB_RUN_ID"
$results = Join-Path $root 'results'
New-Item -ItemType Directory -Path $root, $results, $ResultsDir -Force | Out-Null
# The Windows Basic User launch probe verified that runas can retain the
# runner's existing interactive logon while removing administrator membership.
# Unlike a secondary logon, this preserves the app model activation context.
try {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $sid = $identity.User.Value
    $grant = "*${sid}:(OI)(CI)M"
    & icacls.exe $root /grant $grant | Out-Null
    if ($LASTEXITCODE) { throw 'Could not grant access to CI staging directory.' }
    $testRoot = 'C:\Temp\Files.InteractionTests'
    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    & icacls.exe $testRoot /grant $grant | Out-Null
    if ($LASTEXITCODE) { throw 'Could not grant access to test data directory.' }
    Copy-Item -LiteralPath $TestBin -Destination (Join-Path $root 'tests') -Recurse
    Copy-Item -LiteralPath $PackageDir -Destination (Join-Path $root 'package') -Recurse
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'RightDragStandardUserTest.ps1') -Destination $root
    $node = (Get-Command node.exe).Source
    $dotnet = (Get-Command dotnet.exe).Source
    $appium = Join-Path $root 'tools\node_modules\appium\index.js'
    $env:APPIUM_HOME = Join-Path $root 'appium-home'
    & npm.cmd install --prefix (Join-Path $root 'tools') appium@3
    if ($LASTEXITCODE) { throw 'Appium installation failed.' }
    & $node $appium driver install --source=npm appium-windows-driver@6
    if ($LASTEXITCODE) { throw 'Appium Windows driver installation failed.' }

    $pkg = Get-AppxPackage -Name FilesDev | Select-Object -First 1
    if (!$pkg) { throw 'FilesDev must first be staged on the runner.' }
    $frameworks = @(Get-AppxPackage | Where-Object {
        $_.Name -like 'Microsoft.WindowsAppRuntime.*' -or
        $_.Name -like 'MicrosoftCorporationII.WindowsAppRuntime.*' -or
        $_.Name -like 'Microsoft.WinAppRuntime.DDLM.*' -or
        $_.Name -like 'Microsoft.VCLibs.*'
    } | Select-Object -ExpandProperty PackageFamilyName -Unique)
    $wad = @(
        "$env:ProgramFiles\Windows Application Driver\WinAppDriver.exe",
        "${env:ProgramFiles(x86)}\Windows Application Driver\WinAppDriver.exe"
    ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$wad) { throw 'WinAppDriver is not installed on the runner.' }
    @{
        root = $root; dotnet = $dotnet; node = $node; appium = $appium; wad = $wad
        family = $pkg.PackageFamilyName; frameworks = $frameworks
        logon = (& whoami.exe /logonid | Out-String).Trim(); session = (Get-Process -Id $PID).SessionId
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'config.json')

    $script = Join-Path $root 'RightDragStandardUserTest.ps1'
    $command = "& '$script'"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $exe = "$PSHOME\powershell.exe"
    $process = Start-Process -FilePath runas.exe -ArgumentList ('/trustlevel:0x20000 "' + $exe + ' -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand ' + $encoded + '"') -PassThru
    # runas returns before its child completes; require the worker's own result.
    $resultFile = Join-Path $results 'worker-exit-code.txt'
    $deadline = (Get-Date).AddMinutes(10)
    while (!(Test-Path -LiteralPath $resultFile) -and (Get-Date) -lt $deadline) {
        if ($process.HasExited -and $process.ExitCode -ne 0) { throw "Basic User launch failed: $($process.ExitCode)" }
        Start-Sleep -Milliseconds 500
    }
    if (!(Test-Path -LiteralPath $resultFile)) { throw 'Basic User worker did not produce a result before timeout.' }
    $result = (Get-Content -LiteralPath $resultFile -Raw).Trim()
    if ($result -ne '0') { throw "Standard-user interaction test exited with code $result." }
}
finally {
    Get-ChildItem -LiteralPath $results -Force -ErrorAction SilentlyContinue | Copy-Item -Destination $ResultsDir -Recurse -Force
    $transcript = Join-Path $results 'standard-user-transcript.log'
    if (Test-Path -LiteralPath $transcript) { Get-Content -LiteralPath $transcript -Tail 60 }
    # Record recent app activation errors without exposing credentials.
    try {
        Get-WinEvent -FilterHashtable @{LogName='Application'; StartTime=(Get-Date).AddMinutes(-15)} -ErrorAction Stop |
            Where-Object { $_.Message -match 'FilesDev|Files\.App|files-dev\.exe' } |
            Select-Object -First 15 TimeCreated, ProviderName, Id, Message |
            Format-List | Out-File (Join-Path $ResultsDir 'application-events.log')
    } catch { Write-Host "Application event capture: $_" }
}
