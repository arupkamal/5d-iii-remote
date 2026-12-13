# Switches the Canon EOS 5D Mark III between Windows' own WinUSB driver and the
# normal photo-import driver. It uses only drivers that ship with Windows.
# Run as administrator.
#   set-camera-driver.ps1 -Mode WinUSB    for eos-5d3
#   set-camera-driver.ps1 -Mode Restore   back to photo import and EOS Utility
param(
    [Parameter(Mandatory)][ValidateSet('WinUSB', 'Restore')][string]$Mode,
    [string]$Log,
    [switch]$Pause
)
$ErrorActionPreference = 'Stop'
if (-not $Log) { $Log = Join-Path $PSScriptRoot 'last-run.log' }
Set-Content -Path $Log -Value "$(Get-Date) mode=$Mode arch=$env:PROCESSOR_ARCHITECTURE" -Encoding utf8
function Write-Log($text) { $text | Out-String | Add-Content -Path $Log -Encoding utf8; Write-Host $text }
function Get-DriverService($id) { (Get-PnpDeviceProperty -InstanceId $id -KeyName 'DEVPKEY_Device_Service').Data }

try {
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $admin) { throw 'Run this as administrator.' }

    # Only ever touch the 5D Mark III (USB ID 04A9:323A).
    $camera = @(Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -like 'USB\VID_04A9&PID_323A\*' })
    if ($camera.Count -ne 1) { throw "Expected one connected 5D Mark III, found $($camera.Count)." }
    $id = $camera[0].InstanceId
    Write-Log "camera: $id, driver before: $(Get-DriverService $id)"

    if ($Mode -eq 'Restore') {
        # Forget the device. Windows then picks its default driver again.
        Write-Log (& pnputil.exe /remove-device $id)
        Write-Log (& pnputil.exe /scan-devices)
        Start-Sleep 5
        Write-Log "driver after: $(Get-DriverService $id)"
        exit 0
    }

    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static class CameraDriver {
    [StructLayout(LayoutKind.Sequential)]
    struct DevInfo { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct InstallParams {
        public int cbSize; public int Flags; public int FlagsEx;
        public IntPtr hwndParent, InstallMsgHandler, InstallMsgHandlerContext, FileQueue, ClassInstallReserved;
        public int Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DrvInfo {
        public int cbSize; public int DriverType; public IntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string MfgName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ProviderName;
        public long DriverDate; public long DriverVersion;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwnd);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, int flags, ref DevInfo info);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref DevInfo info, ref InstallParams p);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref DevInfo info, ref InstallParams p);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DevInfo info, int property, byte[] data, int size);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref DevInfo info, int type);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDriverInfoList(IntPtr set, ref DevInfo info, int type);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref DevInfo info, int type, int index, ref DrvInfo drv);
    [DllImport("newdev.dll", SetLastError = true)]
    static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, ref DevInfo info, ref DrvInfo drv, int flags, out bool reboot);

    const int ClassDriver = 1;             // SPDIT_CLASSDRIVER
    const int EnumSingleInf = 0x00010000;  // DI_ENUMSINGLEINF
    const int AllowExcluded = 0x00000800;  // DI_FLAGSEX_ALLOWEXCLUDEDDRVS
    const int ClassGuidProperty = 8;       // SPDRP_CLASSGUID

    static Exception Fail(string what) {
        var e = new Win32Exception(Marshal.GetLastWin32Error());
        return new Exception(what + ": " + e.Message + " (0x" + e.NativeErrorCode.ToString("X") + ")");
    }

    static bool Find(IntPtr set, ref DevInfo dev, string inf, string name, out DrvInfo drv) {
        var p = new InstallParams(); p.cbSize = Marshal.SizeOf(typeof(InstallParams));
        if (!SetupDiGetDeviceInstallParamsW(set, ref dev, ref p)) throw Fail("get install params");
        p.Flags |= EnumSingleInf; p.FlagsEx |= AllowExcluded; p.DriverPath = inf;
        if (!SetupDiSetDeviceInstallParamsW(set, ref dev, ref p)) throw Fail("set install params");
        if (!SetupDiBuildDriverInfoList(set, ref dev, ClassDriver)) throw Fail("list drivers");
        for (int i = 0; ; i++) {
            drv = new DrvInfo(); drv.cbSize = Marshal.SizeOf(typeof(DrvInfo));
            if (!SetupDiEnumDriverInfoW(set, ref dev, ClassDriver, i, ref drv)) break;
            if (drv.Description == name) return true;
        }
        SetupDiDestroyDriverInfoList(set, ref dev, ClassDriver);
        return false;
    }

    public static string Install(string id, string inf, string name, string classGuid) {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == new IntPtr(-1)) throw Fail("create list");
        try {
            var dev = new DevInfo(); dev.cbSize = Marshal.SizeOf(typeof(DevInfo));
            if (!SetupDiOpenDeviceInfoW(set, id, IntPtr.Zero, 0, ref dev)) throw Fail("open device");
            DrvInfo drv;
            if (!Find(set, ref dev, inf, name, out drv)) {
                // The list holds only drivers of the device's current class.
                byte[] guid = System.Text.Encoding.Unicode.GetBytes(classGuid + "\0");
                if (!SetupDiSetDeviceRegistryPropertyW(set, ref dev, ClassGuidProperty, guid, guid.Length)) throw Fail("set class");
                if (!Find(set, ref dev, inf, name, out drv)) throw new Exception("'" + name + "' not found in " + inf);
            }
            bool reboot;
            if (!DiInstallDevice(IntPtr.Zero, set, ref dev, ref drv, 0, out reboot)) throw Fail("install driver");
            return "installed '" + drv.Description + "' by " + drv.ProviderName + ", restart needed: " + reboot;
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
}
'@
    Write-Log ([CameraDriver]::Install($id, "$env:windir\INF\winusb.inf", 'WinUsb Device', '{88BAE032-5A81-49f0-BC3D-A4FF138216D6}'))
    Start-Sleep 3
    Write-Log "driver after: $(Get-DriverService $id)"
    exit 0
} catch {
    Write-Log "FAILED: $($_.Exception.Message)"
    exit 1
} finally {
    if ($Pause) { [void](Read-Host 'Finished. Press Enter to close this window') }
}
