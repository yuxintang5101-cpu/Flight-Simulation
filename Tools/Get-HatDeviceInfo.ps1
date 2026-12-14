param([string]$OutputPath = (Join-Path $PSScriptRoot '../Docs/HAT设备核查.json'))
$ErrorActionPreference='Stop'
if (-not ('FlightSimHat.WinMM' -as [type])) {
 Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace FlightSimHat {
 [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] public struct Caps {
  public ushort Mid, Pid;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string Name;
  public uint XMin,XMax,YMin,YMax,ZMin,ZMax,Buttons,PeriodMin,PeriodMax;
  public uint RMin,RMax,UMin,UMax,VMin,VMax,Flags,MaxAxes,Axes,MaxButtons;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string RegistryKey;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Oem;
 }
 public static class WinMM {
  [DllImport("winmm.dll")] public static extern uint joyGetNumDevs();
  [DllImport("winmm.dll", CharSet=CharSet.Unicode)] public static extern uint joyGetDevCapsW(UIntPtr id,out Caps caps,uint size);
 }
}
'@
}
$devices=@()
for($index=0;$index -lt [FlightSimHat.WinMM]::joyGetNumDevs();$index++) {
 $caps=[FlightSimHat.Caps]::new()
 $errorCode=[FlightSimHat.WinMM]::joyGetDevCapsW([UIntPtr]::new([uint32]$index),[ref]$caps,[uint32][Runtime.InteropServices.Marshal]::SizeOf($caps))
 if($errorCode -ne 0){continue}
 $devices += [ordered]@{Index=$index;Name=$caps.Name;VendorId=('0x{0:X4}' -f $caps.Mid);ProductId=('0x{0:X4}' -f $caps.Pid);ButtonCount=$caps.Buttons;AxisCount=$caps.Axes;HasPovHat=($caps.Flags -band 16) -ne 0;ReportsFourDirectionPovCapability=($caps.Flags -band 32) -ne 0;ReportsContinuousPovAngleCapability=($caps.Flags -band 64) -ne 0;CapabilityFlags=$caps.Flags;RegistryKey=$caps.RegistryKey}
}
$report=[ordered]@{CapturedUtc=[DateTime]::UtcNow.ToString('o');Source='Windows WinMM joyGetDevCapsW plus present USB/HID devices';Devices=$devices;UsbHidDevices=@(Get-PnpDevice -PresentOnly | Where-Object {$_.InstanceId -match 'VID_044F'} | Select-Object FriendlyName,InstanceId);HatPressConfirmation='Requires physical actuation test; POV capabilities do not identify a press switch.';Interpretation='A continuous POV angle capability is a driver representation, not proof of two continuous X/Y axes.'}
$report | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $OutputPath -Encoding utf8
$devices | ForEach-Object { [pscustomobject]$_ } | Format-Table Index,Name,VendorId,ProductId,ButtonCount,AxisCount,HasPovHat
Write-Output ([IO.Path]::GetFullPath($OutputPath))
