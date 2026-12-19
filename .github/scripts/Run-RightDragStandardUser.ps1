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
$userName = 'FilesDragTest'
$password = ConvertTo-SecureString ("A!9" + [Guid]::NewGuid().ToString('N')) -AsPlainText -Force
$user = New-LocalUser -Name $userName -Password $password -Description 'Disposable Files interaction test account'
$identity = "$env:COMPUTERNAME\$userName"
try {
    $usersGroup = Get-LocalGroup -SID 'S-1-5-32-545'
    if (-not (Get-LocalGroupMember -Group $usersGroup.Name | Where-Object { $_.SID -eq $user.SID })) {
        Add-LocalGroupMember -Group $usersGroup.Name -Member $identity
    }

    # Give only the disposable account access to these test files.
    $grant = "$($identity):(OI)(CI)M"
    & icacls.exe $root /grant $grant | Out-Null
    if ($LASTEXITCODE) { throw 'Could not grant access to CI staging directory.' }
    $testRoot = 'C:\Temp\Files.InteractionTests'
    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    & icacls.exe $testRoot /grant $grant | Out-Null
    if ($LASTEXITCODE) { throw 'Could not grant access to test data directory.' }

    # Secondary logon requires permission to the interactive desktop. Grant it
    # explicitly to this one short-lived user, not to Everyone or Users.
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
public static class RightDragDesktopAccess
{
    [DllImport("user32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    static extern IntPtr OpenWindowStation(string name, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool CloseWindowStation(IntPtr handle);
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool CloseDesktop(IntPtr handle);
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool GetUserObjectSecurity(IntPtr handle, ref uint info, byte[] buffer, uint length, out uint needed);
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool SetUserObjectSecurity(IntPtr handle, ref uint info, byte[] buffer);
    static void Grant(IntPtr handle, SecurityIdentifier sid, int mask)
    {
        if (handle == IntPtr.Zero) throw new Win32Exception();
        uint info = 4, needed;
        GetUserObjectSecurity(handle, ref info, null, 0, out needed);
        if (needed == 0) throw new Win32Exception();
        byte[] bytes = new byte[needed];
        if (!GetUserObjectSecurity(handle, ref info, bytes, needed, out needed)) throw new Win32Exception();
        var sd = new RawSecurityDescriptor(bytes, 0);
        if (sd.DiscretionaryAcl == null) throw new InvalidOperationException("No desktop DACL.");
        var ace = new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, mask, sid, false, null);
        int index = 0;
        while (index < sd.DiscretionaryAcl.Count && sd.DiscretionaryAcl[index] is QualifiedAce &&
            ((QualifiedAce)sd.DiscretionaryAcl[index]).AceQualifier == AceQualifier.AccessDenied) index++;
        sd.DiscretionaryAcl.InsertAce(index, ace);
        bytes = new byte[sd.BinaryLength];
        sd.GetBinaryForm(bytes, 0);
        if (!SetUserObjectSecurity(handle, ref info, bytes)) throw new Win32Exception();
    }
    public static void GrantTo(string sidText)
    {
        var sid = new SecurityIdentifier(sidText);
        const uint readWriteDacl = 0x00060000;
        var station = OpenWindowStation("WinSta0", false, readWriteDacl);
        try { Grant(station, sid, 0x000F037F); }
        finally { if (station != IntPtr.Zero) CloseWindowStation(station); }
        var desktop = OpenDesktop("Default", 0, false, readWriteDacl | 0x81);
        try { Grant(desktop, sid, 0x000F01FF); }
        finally { if (desktop != IntPtr.Zero) CloseDesktop(desktop); }
    }
}
'@
    [RightDragDesktopAccess]::GrantTo($user.SID.Value)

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

    $credential = [System.Management.Automation.PSCredential]::new($identity, $password)
    $script = Join-Path $root 'RightDragStandardUserTest.ps1'
    $process = Start-Process -FilePath "$PSHOME\powershell.exe" -ArgumentList "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$script`"" -WorkingDirectory $root -Credential $credential -LoadUserProfile -PassThru
    if (-not $process.WaitForExit(600000)) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        throw 'Standard-user interaction test timed out.'
    }
    # PowerShell may not expose ExitCode for a worker launched with another
    # user's credentials. Require the explicit result written by the worker.
    $resultFile = Join-Path $results 'worker-exit-code.txt'
    if (!(Test-Path -LiteralPath $resultFile)) { throw 'Standard-user worker exited without a result.' }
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
    Remove-LocalUser -Name $userName -ErrorAction SilentlyContinue
}
