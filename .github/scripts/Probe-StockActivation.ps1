# Copyright (c) Files Community
# Licensed under the MIT License.
# Disposable CI runner only. Probe an existing Microsoft-signed Windows app; no new packages downloaded, no trust-store changes, no desktop DACL changes.
param([Parameter(Mandatory)][string]$Root,[switch]$Worker)
$ErrorActionPreference = 'Stop'
if (!$Worker -and $env:GITHUB_ACTIONS -ne 'true') { throw 'Disposable CI runner only.' }
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
public static class ActivationProbe {
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint a, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern int GetPackageFullName(IntPtr process, ref uint length, StringBuilder name);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr p, uint a, out IntPtr t);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool GetTokenInformation(IntPtr t, int k, IntPtr p, uint n, out uint needed);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr p);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr p,uint n);
    public class State { public bool admin; public int elevation; public int integrity; public string sid; public string package; }
    public static State Read(int pid, bool package) {
        IntPtr p=OpenProcess(0x1000,false,pid); if(p==IntPtr.Zero) throw new Win32Exception();
        IntPtr t=IntPtr.Zero; var state=new State();
        try {
            if (!OpenProcessToken(p,0xA,out t)) throw new Win32Exception();
            using(var id=new WindowsIdentity(t)) {
                state.sid=id.User.Value; state.admin=new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            uint n; IntPtr b=Marshal.AllocHGlobal(4);
            try { if(!GetTokenInformation(t,20,b,4,out n)) throw new Win32Exception(); state.elevation=Marshal.ReadInt32(b); }
            finally { Marshal.FreeHGlobal(b); }
            GetTokenInformation(t,25,IntPtr.Zero,0,out n); b=Marshal.AllocHGlobal((int)n);
            try {
                if(!GetTokenInformation(t,25,b,n,out n)) throw new Win32Exception();
                IntPtr s=Marshal.ReadIntPtr(b); int count=Marshal.ReadByte(GetSidSubAuthorityCount(s));
                state.integrity=Marshal.ReadInt32(GetSidSubAuthority(s,(uint)(count-1)));
            } finally { Marshal.FreeHGlobal(b); }
            if(package) {
                n=0; int result=GetPackageFullName(p,ref n,null); if(result!=122) throw new Win32Exception(result);
                var name=new StringBuilder((int)n); result=GetPackageFullName(p,ref n,name);
                if(result!=0) throw new Win32Exception(result); state.package=name.ToString();
            }
            return state;
        } finally { if(t!=IntPtr.Zero) CloseHandle(t); CloseHandle(p); }
    }
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string model,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint pid);
    }
    public static int Activate(string aumid) {
        var manager=(IApplicationActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")));
        try {
            uint pid; int hr=manager.ActivateApplication(aumid,null,2,out pid);
            if(hr<0) Marshal.ThrowExceptionForHR(hr);
            return checked((int)pid);
        } finally { Marshal.ReleaseComObject(manager); }
    }
}
'@
if ($Worker) {
    $cfg = Get-Content -Raw -LiteralPath (Join-Path $Root 'config.json') | ConvertFrom-Json
    Start-Transcript -Path (Join-Path $Root 'worker.log') -Force
    $result = @{ pid = $null; window = $false; error = $null; token = $null }
    try {
        $token = [ActivationProbe]::Read($PID,$false)
        $result.token = $token
        Write-Host "Worker: $($token | ConvertTo-Json -Compress)"
        if ($token.sid -ne $cfg.sid -or $token.admin -or $token.elevation -ne 0 -or $token.integrity -ne 8192) { throw 'Worker is not a genuine standard-user token.' }
        if ((Get-Process -Id $PID).SessionId -ne $cfg.session) { throw 'Worker not in CI desktop session.' }
        Add-Type -AssemblyName System.Windows.Forms
        $form = New-Object Windows.Forms.Form
        try { if ($form.Handle -eq [IntPtr]::Zero) { throw 'Worker has no GUI desktop handle.' } } finally { $form.Dispose() }
        # Register only the existing Microsoft-signed OS package for this
        # temporary account. No certificate changes or external package installs.
        if (!(Get-AppxPackage | Where-Object PackageFullName -eq $cfg.package)) {
            Add-AppxPackage -RegisterByFamilyName -MainPackage $cfg.family
        }
        $pkg = Get-AppxPackage | Where-Object PackageFullName -eq $cfg.package | Select-Object -First 1
        if (!$pkg) { throw 'Exact stock package not registered under the new user.' }
        $id = "$($pkg.PackageFamilyName)!$($cfg.appId)"
        Write-Host "Activating $id via IApplicationActivationManager."
        $appPid = [ActivationProbe]::Activate($id)
        $result.pid = $appPid
        Set-Content -LiteralPath (Join-Path $Root 'app-pid.tmp') -Value $appPid
        Move-Item -LiteralPath (Join-Path $Root 'app-pid.tmp') -Destination (Join-Path $Root 'app-pid.txt')
        $deadline = (Get-Date).AddSeconds(45)
        do {
            $p = Get-Process -Id $appPid -ErrorAction Stop
            if ($p.MainWindowHandle -ne [IntPtr]::Zero) { $result.window = $true; break }
            Start-Sleep -Milliseconds 500
        } while ((Get-Date) -lt $deadline)
        if (!$result.window) { throw 'Activation returned a PID but no stock application window.' }
        Write-Host 'Stock app window created; awaiting independent verification.'
    } catch { $result.error = $_.Exception.ToString(); Write-Warning $result.error }
    finally {
        $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Root 'worker-result.tmp')
        Move-Item -LiteralPath (Join-Path $Root 'worker-result.tmp') -Destination (Join-Path $Root 'worker-result.json')
        Stop-Transcript | Out-Null
    }
    return
}
New-Item -ItemType Directory -Path $Root -Force | Out-Null
$user = $null
$workerProcess = $null
$appPid = $null
try {
    $pkg = $null
    foreach ($candidate in 'Microsoft.WindowsCalculator','Microsoft.WindowsNotepad','Microsoft.Paint','Microsoft.Windows.Photos') {
        $pkg = Get-AppxPackage -Name $candidate | Where-Object Publisher -match 'Microsoft Corporation' | Select-Object -First 1
        if ($pkg) { break }
    }
    if (!$pkg) { throw 'No candidate built-in Microsoft app package is currently registered.' }
    $manifest = Get-AppxPackageManifest -Package $pkg
    $appId = ($manifest.Package.Applications.Application | Select-Object -First 1).Id
    if (!$appId) { throw 'Stock package has no application ID.' }
    Write-Host "Testing existing stock package: $($pkg.PackageFullName)"
    $name = 'FilesActivationProbe'
    $password = ConvertTo-SecureString ('A!9' + [Guid]::NewGuid().ToString('N')) -AsPlainText -Force
    $user = New-LocalUser -Name $name -Password $password -Description 'Disposable Files activation probe'
    $identity = "$env:COMPUTERNAME\$name"
    $group = Get-LocalGroup -SID 'S-1-5-32-545'
    if (!(Get-LocalGroupMember -Group $group.Name | Where-Object SID -eq $user.SID)) { Add-LocalGroupMember -Group $group.Name -Member $identity }
    & icacls.exe $Root /grant "*$($user.SID.Value):(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE) { throw 'Staging ACL failed.' }
    Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $Root 'probe.ps1')
    @{ sid=$user.SID.Value; session=(Get-Process -Id $PID).SessionId; family=$pkg.PackageFamilyName; package=$pkg.PackageFullName; appId=$appId } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $Root 'config.json')
    $credential = [System.Management.Automation.PSCredential]::new($identity,$password)
    $workerScriptPath = Join-Path $Root 'probe.ps1'
    $workerArgs = @('-NoProfile','-STA','-File',('"' + $workerScriptPath + '"'),'-Root',('"' + $Root + '"'),'-Worker')
    $workerProcess = Start-Process -FilePath "$PSHOME\powershell.exe" -ArgumentList $workerArgs -WorkingDirectory $Root -Credential $credential -LoadUserProfile -PassThru
    $deadline = (Get-Date).AddMinutes(3)
    $resultPath = Join-Path $Root 'worker-result.json'
    $pidPath = Join-Path $Root 'app-pid.txt'
    while (!(Test-Path -LiteralPath $resultPath) -and (Get-Date) -lt $deadline) {
        if ($workerProcess.HasExited) { break }
        Start-Sleep -Milliseconds 500
    }
    if (!(Test-Path -LiteralPath $resultPath)) { throw 'Worker produced no result.' }
    $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
    $result | ConvertTo-Json -Depth 5 | Write-Host
    if ($result.pid) { $appPid = [int]$result.pid }
    if ($result.error -or !$appPid -or !$result.window) { throw 'Packaged activation did not produce a window.' }
    $state = [ActivationProbe]::Read($appPid,$true)
    $state | ConvertTo-Json | Tee-Object -FilePath (Join-Path $Root 'verified-token.json') | Write-Host
    if ($state.sid -ne $user.SID.Value -or $state.admin -or $state.elevation -ne 0 -or $state.integrity -ne 8192 -or $state.package -ne $pkg.PackageFullName -or (Get-Process -Id $appPid).SessionId -ne (Get-Process -Id $PID).SessionId) { throw 'Actual stock application process failed independent package/user/token/session verification.' }
    Write-Host 'Verified actual Microsoft-signed stock app window under a genuine standard user. This is infrastructure only; Files and right drag have not been tested.'
} finally {
    if ($appPid -and $user) {
        # Only terminate the app if ownership is independently confirmed.
        try { if ([ActivationProbe]::Read($appPid,$true).sid -eq $user.SID.Value) { Stop-Process -Id $appPid -ErrorAction SilentlyContinue } } catch {}
    }
    if ($workerProcess -and !$workerProcess.HasExited) { Stop-Process -Id $workerProcess.Id -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath (Join-Path $Root 'worker.log')) { Get-Content -LiteralPath (Join-Path $Root 'worker.log') -Tail 50 }
    try {
        Get-WinEvent -FilterHashtable @{LogName='Application'; StartTime=(Get-Date).AddMinutes(-8)} -ErrorAction Stop |
            Where-Object Message -match 'Calculator|Notepad|Paint|Photos|ApplicationActivation' |
            Select-Object -First 12 TimeCreated,Id,Message | Format-List | Out-File (Join-Path $Root 'activation-events.log')
    } catch {}
    if ($user) { Remove-LocalUser -Name $user.Name -ErrorAction SilentlyContinue }
}