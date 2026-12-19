# Copyright (c) Files Community
# Licensed under the MIT License.
# Invoked in Basic User mode under the disposable runner's existing logon.
$ErrorActionPreference = 'Stop'
$cfg = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'config.json') -Raw | ConvertFrom-Json
$results = Join-Path $cfg.root 'results'
Start-Transcript -Path (Join-Path $results 'standard-user-transcript.log') -Force
$exitCode = 1
$diagnosticOnly = $false
$filesProcess = $null
$wadProcess = $null
$appiumProcess = $null
$wadOutput = $null
$wadError = $null
try {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Refusing to run drag-and-drop tests as an administrator.'
    }
    $logon = (& whoami.exe /logonid | Out-String).Trim()
    if ($logon -ne $cfg.logon -or (Get-Process -Id $PID).SessionId -ne $cfg.session) {
        throw 'Worker did not retain the original interactive logon.'
    }
    Write-Host "Running interactive tests as standard user $env:USERNAME in session $((Get-Process -Id $PID).SessionId)."

Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class FilesCiWorkerToken {
  [StructLayout(LayoutKind.Sequential)]
  struct Label { public IntPtr Sid; public uint Attributes; }
  [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
  [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr t);
  [DllImport("advapi32.dll", SetLastError=true)] static extern bool GetTokenInformation(IntPtr t, int kind, IntPtr value, uint length, out uint needed);
  [DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool ConvertStringSidToSid(string value, out IntPtr sid);
  [DllImport("advapi32.dll")] static extern uint GetLengthSid(IntPtr sid);
  [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
  [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint n);
  [DllImport("advapi32.dll", SetLastError=true)] static extern bool SetTokenInformation(IntPtr t, int kind, ref Label value, uint length);
  static int ReadInt(IntPtr t, int kind) {
    IntPtr p = Marshal.AllocHGlobal(4);
    try { uint needed; if (!GetTokenInformation(t,kind,p,4,out needed)) throw new Win32Exception(); return Marshal.ReadInt32(p); }
    finally { Marshal.FreeHGlobal(p); }
  }
  public static int[] Read() {
    IntPtr t; if (!OpenProcessToken(GetCurrentProcess(),8,out t)) throw new Win32Exception();
    try {
      uint length; GetTokenInformation(t,25,IntPtr.Zero,0,out length);
      IntPtr p = Marshal.AllocHGlobal((int)length);
      try {
        if (!GetTokenInformation(t,25,p,length,out length)) throw new Win32Exception();
        var label = (Label)Marshal.PtrToStructure(p,typeof(Label));
        int count = Marshal.ReadByte(GetSidSubAuthorityCount(label.Sid));
        int rid = Marshal.ReadInt32(GetSidSubAuthority(label.Sid,(uint)(count-1)));
        return new int[] { ReadInt(t,20), ReadInt(t,18), rid };
      } finally { Marshal.FreeHGlobal(p); }
    } finally { CloseHandle(t); }
  }
  public static void Lower() {
    IntPtr t, sid = IntPtr.Zero; if (!OpenProcessToken(GetCurrentProcess(),0x88,out t)) throw new Win32Exception();
    try {
      if (!ConvertStringSidToSid("S-1-16-8192",out sid)) throw new Win32Exception();
      var label = new Label { Sid=sid, Attributes=0x20 };
      if (!SetTokenInformation(t,25,ref label,(uint)Marshal.SizeOf(typeof(Label))+GetLengthSid(sid))) throw new Win32Exception();
    } finally { if (sid != IntPtr.Zero) LocalFree(sid); CloseHandle(t); }
  }
}
"@
    $state = [FilesCiWorkerToken]::Read()
    if ($state[2] -gt 8192) { [FilesCiWorkerToken]::Lower() }
    $state = [FilesCiWorkerToken]::Read()
    if ($state[2] -ne 8192) { throw 'Worker is not medium integrity.' }
    Write-Host "Worker elevation flag $($state[0]), integrity RID $($state[2])."

    # The elevated install registered the packages for this runner identity.
    # Reuse registration in the reduced-privilege worker.
    foreach ($family in $cfg.frameworks) {
        if (!(Get-AppxPackage | Where-Object PackageFamilyName -eq $family)) {
            try { Add-AppxPackage -RegisterByFamilyName -MainPackage $family }
            catch { Write-Warning "Could not register $family : $_" }
        }
    }
    try {
        if (!(Get-AppxPackage -Name FilesDev | Where-Object PackageFamilyName -eq $cfg.family)) {
            Add-AppxPackage -RegisterByFamilyName -MainPackage $cfg.family
        }
    }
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
    # WinAppDriver exits when its console input reaches EOF ("Press ENTER
    # to exit"). Keep a redirected input pipe open for the driver's lifetime,
    # and drain stdout/stderr asynchronously so a busy driver cannot deadlock.
    $wadInfo = [Diagnostics.ProcessStartInfo]::new()
    $wadInfo.FileName = $cfg.wad
    $wadInfo.UseShellExecute = $false
    $wadInfo.CreateNoWindow = $true
    $wadInfo.RedirectStandardInput = $true
    $wadInfo.RedirectStandardOutput = $true
    $wadInfo.RedirectStandardError = $true
    $wadProcess = [Diagnostics.Process]::Start($wadInfo)
    $wadOutput = $wadProcess.StandardOutput.ReadToEndAsync()
    $wadError = $wadProcess.StandardError.ReadToEndAsync()
    $appiumLog = Join-Path $results 'right-drag-appium.log'
    $appiumProcess = Start-Process -FilePath $cfg.node -ArgumentList "`"$($cfg.appium)`" --address 127.0.0.1 --port 4725 --log `"$appiumLog`"" -PassThru -WindowStyle Hidden
    foreach ($url in @($env:FILES_TEST_WAD_URL, $env:FILES_TEST_APPIUM_URL)) {
        $ready = $false
        for ($i = 0; $i -lt 60; $i++) {
            if ($wadProcess.HasExited) { throw "WinAppDriver exited before the test: $($wadProcess.ExitCode)." }
            if ($appiumProcess.HasExited) { throw "Appium exited before the test: $($appiumProcess.ExitCode)." }
            try {
                $response = Invoke-WebRequest -Uri "$url/status" -UseBasicParsing -TimeoutSec 2
                if ($response.StatusCode -eq 200) { $ready = $true; break }
            } catch { Start-Sleep -Milliseconds 500 }
        }
        if (!$ready) { throw "Driver did not start at $url." }
    }
    # Launch through the registered entry point under the verified Basic User token.
    # Start the registered full-trust app with the worker's own execution alias
    # instead, preserving its identity and standard-user token, then attach WAD.
    $pkg = Get-AppxPackage -Name FilesDev | Where-Object PackageFamilyName -eq $cfg.family | Select-Object -First 1
    if (!$pkg) { throw 'Registered FilesDev package does not match the staged artifact.' }
    $alias = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\files-dev.exe'
    $manifest = Get-AppxPackageManifest -Package $pkg
    $exeName = ($manifest.Package.Applications.Application | Where-Object Id -eq 'App').Executable
    $directExe = Join-Path $pkg.InstallLocation $exeName
    # Confirm the launched process actually has this MSIX identity, not an
    # unpackaged copy or a different installed version.
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Principal;
public static class DragPackageIdentity {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    static extern int GetPackageFullName(IntPtr process, ref uint length, StringBuilder name);
    public static string Read(IntPtr process) {
        uint length = 0;
        int result = GetPackageFullName(process, ref length, null);
        if (result != 122) throw new Win32Exception(result);
        var name = new StringBuilder((int)length);
        result = GetPackageFullName(process, ref length, name);
        if (result != 0) throw new Win32Exception(result);
        return name.ToString();
    }
}
'@
    $env:FILES_TEST_WINDOW_HANDLE = $null
    $launchPaths = @()
    if (Test-Path -LiteralPath $alias) { $launchPaths += $alias }
    $launchPaths += $directExe
    foreach ($launchPath in $launchPaths) {
        try {
            Write-Host "Launching registered Files entry point: $launchPath"
            $info = [Diagnostics.ProcessStartInfo]::new()
            $info.FileName = $launchPath
            $info.UseShellExecute = $false
            $filesProcess = [Diagnostics.Process]::Start($info)
            $deadline = (Get-Date).AddSeconds(60)
            while ((Get-Date) -lt $deadline) {
                $filesProcess.Refresh()
                if ($filesProcess.HasExited) { throw "Files process exited: $($filesProcess.ExitCode)" }
                if ($filesProcess.MainWindowHandle -ne [IntPtr]::Zero) {
                    if ([DragPackageIdentity]::Read($filesProcess.Handle) -ne $pkg.PackageFullName) { throw 'Launched process identity did not match the staged package.' }
                    $env:FILES_TEST_WINDOW_HANDLE = '0x{0:X}' -f $filesProcess.MainWindowHandle.ToInt64()
                    Write-Host "Files PID $($filesProcess.Id), window $env:FILES_TEST_WINDOW_HANDLE"
                    break
                }
                Start-Sleep -Milliseconds 500
            }
            if ($env:FILES_TEST_WINDOW_HANDLE) { break }
            throw 'Files did not create a top-level window.'
        } catch {
            Write-Warning "Entry point failed: $_"
            if ($filesProcess -and !$filesProcess.HasExited) { Stop-Process -Id $filesProcess.Id -Force -ErrorAction SilentlyContinue }
        }
    }
    if (!$env:FILES_TEST_WINDOW_HANDLE) { throw 'Could not launch a registered Files window under the non-administrator account.' }
    # Token inspection is read-only, but a Basic User process may not open
    # the app's token. Let the elevated CI supervisor independently verify it.
    Set-Content -LiteralPath (Join-Path $results 'app-pid.tmp') -Value $filesProcess.Id
    Move-Item -LiteralPath (Join-Path $results 'app-pid.tmp') -Destination (Join-Path $results 'app-pid.txt')
    $approval = Join-Path $results 'app-token-verification.json'
    $deadline = (Get-Date).AddSeconds(60)
    while (!(Test-Path -LiteralPath $approval) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if (!(Test-Path -LiteralPath $approval)) { throw 'Supervisor did not verify the actual app token.' }
    $verified = Get-Content -LiteralPath $approval -Raw | ConvertFrom-Json
    if ($verified.pid -ne $filesProcess.Id -or (!$verified.ok -and !$verified.diagnosticAllowed)) { throw "App token verification failed: $($verified.error)" }
    $diagnosticOnly = !$verified.ok
    if ($diagnosticOnly) { Write-Warning 'Diagnostic-only interaction: medium integrity, non-admin but elevated-token flag retained. CI cannot report a verified pass.' }
    else { Write-Host 'Supervisor verified the actual non-elevated Files token.' }
    $dll = Get-ChildItem (Join-Path $cfg.root 'tests') -Recurse -Filter Files.InteractionTests.dll | Select-Object -First 1
    if (!$dll) { throw 'The interaction test assembly was not found.' }
    & $cfg.dotnet $dll.FullName --filter 'FullyQualifiedName~RightDragTests' --report-trx --report-trx-filename right-drag.trx --results-directory $results
    $exitCode = $LASTEXITCODE
}
catch { Write-Host ($_ | Out-String); $exitCode = 1 }
finally {
    foreach ($process in @($filesProcess, $appiumProcess, $wadProcess)) {
        if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    if ($wadProcess) { $wadProcess.WaitForExit(5000) | Out-Null }
    if ($wadOutput -and $wadOutput.IsCompleted) {
        $wadOutput.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $results 'winappdriver.log')
    }
    if ($wadError -and $wadError.IsCompleted) {
        $wadError.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $results 'winappdriver-error.log')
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
    if ($exitCode -eq 0) {
        # The actual process token was checked before attaching the driver.
        # Require a real, logged native drop in addition to the filesystem assertions.
        $nativeDrop = Get-ChildItem -LiteralPath $results -Filter 'debug_*.log' |
            Select-String -SimpleMatch 'Right drag: drop received; token read: True; valid destination: True.'
        if (!$nativeDrop) {
            Write-Host 'Test passed but no valid native drop trace was captured; result is not verified.'
            $exitCode = 1
        }
    }
    if ($diagnosticOnly -and $exitCode -eq 0) {
        Write-Host 'Diagnostic gesture/filesystem assertions passed, but the elevated-token flag prevents a verified pass.'
        $exitCode = 3
    }
    Stop-Transcript | Out-Null
    Set-Content -LiteralPath (Join-Path $results 'worker-exit-code.tmp') -Value $exitCode
    Move-Item -LiteralPath (Join-Path $results 'worker-exit-code.tmp') -Destination (Join-Path $results 'worker-exit-code.txt')
}
exit $exitCode
