# Copyright (c) Files Community
# Licensed under the MIT License.
# Invoked with the non-administrator account created on the disposable runner.
$ErrorActionPreference = 'Stop'
$cfg = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'config.json') -Raw | ConvertFrom-Json
$results = Join-Path $cfg.root 'results'
Start-Transcript -Path (Join-Path $results 'standard-user-transcript.log') -Force
$exitCode = 1
$wadProcess = $null
$appiumProcess = $null
try {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Refusing to run drag-and-drop tests as an administrator.'
    }
    Write-Host "Running interactive tests as standard user $env:USERNAME in session $((Get-Process -Id $PID).SessionId)."

    # The elevated install staged these packages machine-wide. Register them for
    # this test user; do not change the app's elevation or drag/drop policy.
    foreach ($family in $cfg.frameworks) {
        if (!(Get-AppxPackage | Where-Object PackageFamilyName -eq $family)) {
            try { Add-AppxPackage -RegisterByFamilyName -MainPackage $family }
            catch { Write-Warning "Could not register $family : $_" }
        }
    }
    try { Add-AppxPackage -RegisterByFamilyName -MainPackage $cfg.family }
    catch {
        Write-Warning "Registration failed; trying the staged MSIX bundle: $_"
        $pkg = Get-ChildItem (Join-Path $cfg.root 'package') -Recurse -Include *.msixbundle, *.msix | Where-Object { $_.DirectoryName -notmatch '\\Dependencies\\' } | Select-Object -First 1
        $deps = @(Get-ChildItem (Join-Path $cfg.root 'package') -Recurse -Filter *.appx | Where-Object { $_.DirectoryName -match '\\Dependencies\\' } | ForEach-Object FullName)
        if (!$pkg) { throw 'No development package was staged.' }
        if ($deps.Count -gt 0) { Add-AppxPackage -Path $pkg.FullName -DependencyPath $deps }
        else { Add-AppxPackage -Path $pkg.FullName }
    }
    if (!(Get-AppxPackage -Name FilesDev)) { throw 'FilesDev is not registered for the test user.' }

    # WinAppDriver permits non-admin execution at its default loopback listener.
    # Use Appium as a proxy on a different loopback port, not an elevated WAD.
    $env:APPIUM_HOME = Join-Path $cfg.root 'appium-home'
    $env:FILES_TEST_APPIUM_URL = 'http://127.0.0.1:4725'
    $env:FILES_TEST_WAD_URL = 'http://127.0.0.1:4723'
    $wadProcess = Start-Process -FilePath $cfg.wad -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $results 'winappdriver.log') -RedirectStandardError (Join-Path $results 'winappdriver-error.log')
    $appiumLog = Join-Path $results 'right-drag-appium.log'
    $appiumProcess = Start-Process -FilePath $cfg.node -ArgumentList "`"$($cfg.appium)`" --address 127.0.0.1 --port 4725 --log `"$appiumLog`"" -PassThru -WindowStyle Hidden
    foreach ($url in @($env:FILES_TEST_WAD_URL, $env:FILES_TEST_APPIUM_URL)) {
        $ready = $false
        for ($i = 0; $i -lt 60; $i++) {
            try {
                $response = Invoke-WebRequest -Uri "$url/status" -UseBasicParsing -TimeoutSec 2
                if ($response.StatusCode -eq 200) { $ready = $true; break }
            } catch { Start-Sleep -Milliseconds 500 }
        }
        if (!$ready) { throw "Driver did not start at $url." }
    }
    $dll = Get-ChildItem (Join-Path $cfg.root 'tests') -Recurse -Filter Files.InteractionTests.dll | Select-Object -First 1
    if (!$dll) { throw 'The interaction test assembly was not found.' }
    & $cfg.dotnet $dll.FullName --filter 'FullyQualifiedName~RightDragTests' --report-trx --report-trx-filename right-drag.trx --results-directory $results
    $exitCode = $LASTEXITCODE
}
catch { Write-Host ($_ | Out-String); $exitCode = 1 }
finally {
    foreach ($process in @($appiumProcess, $wadProcess)) {
        if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    $pkg = Get-AppxPackage -Name FilesDev | Select-Object -First 1
    if ($pkg) {
        $local = Join-Path $env:LOCALAPPDATA "Packages\$($pkg.PackageFamilyName)\LocalState"
        Get-ChildItem -LiteralPath $local -Filter 'debug_*.log' -ErrorAction SilentlyContinue | Copy-Item -Destination $results -Force
    }
    foreach ($name in @('right-drag-failure.png','right-drag-ui.xml')) {
        $file = Join-Path $env:TEMP $name
        if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $results -Force }
    }
    if ($exitCode -eq 0 -and !(Test-Path (Join-Path $results 'debug_unprivileged.log'))) {
        Write-Host 'Test passed but no unprivileged Files log was captured; result is not verified.'
        $exitCode = 1
    }
    Stop-Transcript | Out-Null
}
exit $exitCode
