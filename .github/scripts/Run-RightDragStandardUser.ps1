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
# Keep the runner's actual interactive logon session and package registrations.
# A different user started with secondary logon cannot activate packaged apps
# in this session (HRESULT 0x80070520). Lower privileges instead of changing
# the Files elevation guard or granting new logon rights.
try {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $grant = "*${sid}:(OI)(CI)M"
    & icacls.exe $root /grant $grant | Out-Null
    if ($LASTEXITCODE) { throw 'Could not grant access to CI staging directory.' }
    $testRoot = 'C:\Temp\Files.InteractionTests'
    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    & icacls.exe $testRoot /grant $grant | Out-Null
    if ($LASTEXITCODE) { throw 'Could not grant access to test data directory.' }

    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class RightDragRestrictedLauncher
{
    [StructLayout(LayoutKind.Sequential)]
    struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct StartupInfo
    {
        public int cb;
        public string reserved, desktop, title;
        public uint x, y, xSize, ySize, xChars, yChars, fill, flags;
        public ushort show, reserved2;
        public IntPtr reservedPtr, stdIn, stdOut, stdErr;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr process, thread; public uint processId, threadId; }
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError=true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetExitCodeProcess(IntPtr handle, out uint exitCode);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool TerminateProcess(IntPtr handle, uint exitCode);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    static extern bool ConvertStringSidToSid(string value, out IntPtr sid);
    [DllImport("advapi32.dll")] static extern uint GetLengthSid(IntPtr sid);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool CreateRestrictedToken(IntPtr token, uint flags, uint disableCount, ref SidAndAttributes disabled,
        uint deleteCount, IntPtr deleted, uint restrictCount, IntPtr restricted, out IntPtr result);
    [DllImport("advapi32.dll", SetLastError=true)]
    static extern bool SetTokenInformation(IntPtr token, int informationClass, ref SidAndAttributes value, uint length);
    [DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr token, string application, StringBuilder command,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags,
        IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo process);

    public static uint Run(string executable, string arguments, string directory)
    {
        IntPtr token = IntPtr.Zero, restricted = IntPtr.Zero, adminSid = IntPtr.Zero, mediumSid = IntPtr.Zero;
        ProcessInfo process = new ProcessInfo();
        try
        {
            // TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT.
            if (!OpenProcessToken(GetCurrentProcess(), 0x008B, out token)) throw new Win32Exception();
            if (!ConvertStringSidToSid("S-1-5-32-544", out adminSid)) throw new Win32Exception();
            var admin = new SidAndAttributes { Sid = adminSid };
            // DISABLE_MAX_PRIVILEGE; the Administrators SID becomes deny-only.
            if (!CreateRestrictedToken(token, 1, 1, ref admin, 0, IntPtr.Zero, 0, IntPtr.Zero, out restricted))
                throw new Win32Exception();
            if (!ConvertStringSidToSid("S-1-16-8192", out mediumSid)) throw new Win32Exception();
            var label = new SidAndAttributes { Sid = mediumSid, Attributes = 0x20 };
            // TokenIntegrityLevel (25), SE_GROUP_INTEGRITY (0x20), medium IL.
            uint length = (uint)Marshal.SizeOf(typeof(SidAndAttributes)) + GetLengthSid(mediumSid);
            if (!SetTokenInformation(restricted, 25, ref label, length)) throw new Win32Exception();
            var startup = new StartupInfo { cb = Marshal.SizeOf(typeof(StartupInfo)), desktop = "WinSta0\\Default" };
            var command = new StringBuilder("\"" + executable + "\" " + arguments);
            // Use the same session and user SID, but with reduced privileges. No
            // token elevation, policy change or alternate account is involved.
            if (!CreateProcessAsUser(restricted, executable, command, IntPtr.Zero, IntPtr.Zero, false,
                0x08000000, IntPtr.Zero, directory, ref startup, out process)) throw new Win32Exception();
            uint wait = WaitForSingleObject(process.process, 600000);
            if (wait == 258) { TerminateProcess(process.process, 1); throw new TimeoutException("Restricted test worker timed out."); }
            if (wait != 0) throw new Win32Exception();
            uint result;
            if (!GetExitCodeProcess(process.process, out result)) throw new Win32Exception();
            return result;
        }
        finally
        {
            if (process.process != IntPtr.Zero) CloseHandle(process.process);
            if (process.thread != IntPtr.Zero) CloseHandle(process.thread);
            if (mediumSid != IntPtr.Zero) LocalFree(mediumSid);
            if (adminSid != IntPtr.Zero) LocalFree(adminSid);
            if (restricted != IntPtr.Zero) CloseHandle(restricted);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }
}
'@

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
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'config.json')

    $script = Join-Path $root 'RightDragStandardUserTest.ps1'
    $arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$script`""
    $launchResult = [RightDragRestrictedLauncher]::Run("$PSHOME\powershell.exe", $arguments, $root)
    Write-Host "Restricted worker exit code: $launchResult"
    # Require the explicit result written by the worker as a second check.
    $resultFile = Join-Path $results 'worker-exit-code.txt'
    if (!(Test-Path -LiteralPath $resultFile)) { throw 'Standard-user worker exited without a result.' }
    $result = (Get-Content -LiteralPath $resultFile -Raw).Trim()
    if ($launchResult -ne 0 -or $result -ne '0') { throw "Standard-user interaction test exited with code $result." }
}
finally {
    Get-ChildItem -LiteralPath $results -Force -ErrorAction SilentlyContinue | Copy-Item -Destination $ResultsDir -Recurse -Force
    $transcript = Join-Path $results 'standard-user-transcript.log'
    if (Test-Path -LiteralPath $transcript) { Get-Content -LiteralPath $transcript -Tail 60 }
}
