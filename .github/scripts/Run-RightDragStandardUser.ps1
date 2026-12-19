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

    # Inspect only; no token changes, no elevation of the tested process.
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
public static class FilesCiTokenVerifier {
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    static extern int GetPackageFullName(IntPtr process, ref uint length, StringBuilder name);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool GetTokenInformation(IntPtr token, int informationClass, out int value, uint size, out uint needed);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError=true, EntryPoint="GetTokenInformation")]
    static extern bool ReadTokenBuffer(IntPtr token, int informationClass, IntPtr value, uint size, out uint needed);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint n);
    static int Integrity(IntPtr token) {
        uint length;
        ReadTokenBuffer(token, 25, IntPtr.Zero, 0, out length);
        IntPtr buffer = Marshal.AllocHGlobal((int)length);
        try {
            if (!ReadTokenBuffer(token, 25, buffer, length, out length)) throw new Win32Exception();
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return Marshal.ReadInt32(GetSidSubAuthority(sid,(uint)(count-1)));
        } finally { Marshal.FreeHGlobal(buffer); }
    }
    public static int Verify(int pid, string expectedPackage, string expectedSid) {
        IntPtr process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) throw new Win32Exception();
        IntPtr token = IntPtr.Zero;
        try {
            uint length = 0;
            int result = GetPackageFullName(process, ref length, null);
            if (result != 122) throw new Win32Exception(result);
            var name = new StringBuilder((int)length);
            result = GetPackageFullName(process, ref length, name);
            if (result != 0) throw new Win32Exception(result);
            if (name.ToString() != expectedPackage) throw new InvalidOperationException("Unexpected package identity.");
            if (!OpenProcessToken(process, 0xA, out token)) throw new Win32Exception();
            int elevated;
            uint needed;
            if (!GetTokenInformation(token, 20, out elevated, 4, out needed)) throw new Win32Exception();
            Console.WriteLine("Files TokenElevation: " + elevated);
            using (var identity = new WindowsIdentity(token)) {
                if (identity.User.Value != expectedSid) throw new InvalidOperationException("Unexpected Files user.");
                var principal = new WindowsPrincipal(identity);
                if (principal.IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("Files process has administrator membership.");
            }
            int integrity = Integrity(token);
            Console.WriteLine("Files integrity RID: " + integrity);
            if (integrity != 8192) throw new InvalidOperationException("Files process is not medium integrity.");
            // Return the elevation flag. An inherited elevated flag prohibits a
            // verified result, but a medium, non-admin process may collect
            // diagnostic traces on this disposable runner.
            return elevated;
        } finally {
            if (token != IntPtr.Zero) CloseHandle(token);
            CloseHandle(process);
        }
    }
}
'@
    $script = Join-Path $root 'RightDragStandardUserTest.ps1'
    $command = "& '$script'"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $exe = "$PSHOME\powershell.exe"
    $process = Start-Process -FilePath runas.exe -ArgumentList ('/trustlevel:0x20000 "' + $exe + ' -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand ' + $encoded + '"') -PassThru
    # runas returns before its child completes; require the worker's own result.
    $resultFile = Join-Path $results 'worker-exit-code.txt'
    $appPidFile = Join-Path $results 'app-pid.txt'
    $approval = Join-Path $results 'app-token-verification.json'
    $deadline = (Get-Date).AddMinutes(10)
    while (!(Test-Path -LiteralPath $resultFile) -and (Get-Date) -lt $deadline) {
        if ($process.HasExited -and $process.ExitCode -ne 0) { throw "Basic User launch failed: $($process.ExitCode)" }
        if ((Test-Path -LiteralPath $appPidFile) -and !(Test-Path -LiteralPath $approval)) {
            $appPid = [int](Get-Content -LiteralPath $appPidFile -Raw).Trim()
            $check = @{ pid = $appPid; ok = $false; diagnosticAllowed = $false; error = $null }
            try {
                if ((Get-Process -Id $appPid).SessionId -ne (Get-Process -Id $PID).SessionId) { throw 'Files session mismatch.' }
                $elevation = [FilesCiTokenVerifier]::Verify($appPid, $pkg.PackageFullName, $sid)
                $check.ok = $elevation -eq 0
                $check.diagnosticAllowed = $elevation -ne 0
                if ($check.diagnosticAllowed) {
                    Write-Warning 'Medium-integrity non-admin Files retains elevated-token flag; diagnostic only, no verified result permitted.'
                } else { Write-Host 'Verified non-admin, non-elevated medium-integrity Files process.' }
            } catch {
                $check.error = $_.Exception.Message
                Write-Warning "Actual Files token: $($check.error)"
            }
            $check | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $results 'app-token-verification.tmp')
            Move-Item -LiteralPath (Join-Path $results 'app-token-verification.tmp') -Destination $approval
        }
        Start-Sleep -Milliseconds 500
    }
    if (!(Test-Path -LiteralPath $resultFile)) { throw 'Basic User worker did not produce a result before timeout.' }
    $result = (Get-Content -LiteralPath $resultFile -Raw).Trim()
    if ($result -ne '0') { throw "Standard-user interaction test exited with code $result." }
    if (!(Test-Path -LiteralPath $approval) -or !(Get-Content -LiteralPath $approval -Raw | ConvertFrom-Json).ok) { throw 'Verification gate: non-elevated Files token was not established.' }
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
