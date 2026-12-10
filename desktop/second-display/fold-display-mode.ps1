<#
.SYNOPSIS
  Apollo session hook: size the Fold's virtual monitor (Virtual Display Driver, "VDD by MTT") to exactly what the
  Artemis client asked for, so the stream fills the phone in whichever orientation it was started.

.DESCRIPTION
  Apollo (Sunshine fork) runs global_prep_cmd "do" commands at session start with SUNSHINE_CLIENT_WIDTH,
  SUNSHINE_CLIENT_HEIGHT and SUNSHINE_CLIENT_FPS set. This picks the virtual monitor's mode that matches best:
  exact size and refresh if offered, else exact size at the nearest refresh, else the offered mode with the closest
  aspect ratio (orientation first). Runs as the signed-in user (no admin): ChangeDisplaySettingsEx on that monitor.
  Log: %LOCALAPPDATA%\CustomGalaxy\fold-display.log
    -Width/-Height/-Fps override the environment (for testing).
  Automatic on/off (owner request): the "do" hook also attaches the monitor to the desktop (at its last position), and
  -Off (the "undo" hook, session end) detaches it, like unplugging a monitor: Windows moves its windows to the other
  screens. Its last position and Windows device name are kept in %LOCALAPPDATA%\CustomGalaxy\fold-display.json.
#>
param([int]$Width = $env:SUNSHINE_CLIENT_WIDTH, [int]$Height = $env:SUNSHINE_CLIENT_HEIGHT, [int]$Fps = $env:SUNSHINE_CLIENT_FPS, [switch]$Off)
$ErrorActionPreference = 'Stop'
$log = Join-Path $env:LOCALAPPDATA 'CustomGalaxy\fold-display.log'
function Write-Log([string]$m) { New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null; Add-Content -LiteralPath $log -Value ("{0} {1}" -f (Get-Date -Format s), $m) }

Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class FoldDisplay {
 [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DISPLAY_DEVICE { public int cb;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
  public int StateFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey; }
 [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DEVMODE {
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName; public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
  public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput; public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName; public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
  public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight; }
 [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string dev, int i, ref DISPLAY_DEVICE dd, int flags);
 [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string dev, int mode, ref DEVMODE dm);
 [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string dev, ref DEVMODE dm, IntPtr hwnd, int flags, IntPtr lParam);
 /// the \\.\DISPLAYn whose monitor is the Virtual Display Driver
 public static string Find() {
  var a = new DISPLAY_DEVICE(); a.cb = Marshal.SizeOf(a);
  for (int i = 0; EnumDisplayDevices(null, i, ref a, 0); i++) {
   var m = new DISPLAY_DEVICE(); m.cb = Marshal.SizeOf(m);
   for (int j = 0; EnumDisplayDevices(a.DeviceName, j, ref m, 0); j++)
    if ((m.DeviceString ?? "").IndexOf("VDD", StringComparison.OrdinalIgnoreCase) >= 0 || (m.DeviceID ?? "").IndexOf("MTT", StringComparison.OrdinalIgnoreCase) >= 0) return a.DeviceName;
   a = new DISPLAY_DEVICE(); a.cb = Marshal.SizeOf(a); }
  return null; }
 public static List<int[]> Modes(string dev) {
  var l = new List<int[]>(); var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
  for (int i = 0; EnumDisplaySettings(dev, i, ref dm); i++) l.Add(new[] { dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency });
  return l; }
 [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string dev, IntPtr dm, IntPtr hwnd, int flags, IntPtr lParam);
 const int DM_POSITION = 0x20, DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000, DM_DISPLAYFREQUENCY = 0x400000;
 const int CDS_UPDATEREGISTRY = 1, CDS_NORESET = 0x10000000;
 /// current mode and position, or null when the monitor is not part of the desktop
 public static int[] Current(string dev) {
  var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
  if (!EnumDisplaySettings(dev, -1, ref dm) || dm.dmPelsWidth == 0) return null;
  return new[] { dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency, dm.dmPositionX, dm.dmPositionY }; }
 /// attach (or re-mode) at a position: w x h @ hz, top-left (x, y)
 public static int Attach(string dev, int w, int h, int hz, int x, int y) {
  var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
  bool found = false;
  for (int i = 0; EnumDisplaySettings(dev, i, ref dm); i++) if (dm.dmPelsWidth == w && dm.dmPelsHeight == h && dm.dmDisplayFrequency == hz) { found = true; break; }
  if (!found) return -99;
  dm.dmPositionX = x; dm.dmPositionY = y; dm.dmFields = DM_POSITION | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
  int r = ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_NORESET, IntPtr.Zero);
  if (r != 0) return r;
  return ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero); }
 /// detach from the desktop (like unplugging)
 public static int Detach(string dev) {
  var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
  dm.dmFields = DM_POSITION | DM_PELSWIDTH | DM_PELSHEIGHT;
  int r = ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_NORESET, IntPtr.Zero);
  if (r != 0) return r;
  return ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero); }
 public static int Set(string dev, int w, int h, int hz) {
  var dm = new DEVMODE(); dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
  for (int i = 0; EnumDisplaySettings(dev, i, ref dm); i++)
   if (dm.dmPelsWidth == w && dm.dmPelsHeight == h && dm.dmDisplayFrequency == hz) { dm.dmFields = 0x80000 | 0x100000 | 0x400000; return ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, 1, IntPtr.Zero); }
  return -99; } }
'@

$state = Join-Path $env:LOCALAPPDATA 'CustomGalaxy\fold-display.json'
function Get-State { try { Get-Content -Raw $state | ConvertFrom-Json } catch { [pscustomobject]@{ dev = $null; x = 710; y = 1440 } } }
function Save-State($dev, $x, $y) { [pscustomobject]@{ dev = $dev; x = $x; y = $y } | ConvertTo-Json | Set-Content -LiteralPath $state }
try {
    $st = Get-State
    $dev = [FoldDisplay]::Find()           # only found while attached (the monitor child is listed then)
    if (-not $dev) { $dev = $st.dev }
    if (-not $dev) { Write-Log 'virtual monitor not found (Virtual Display Driver off?)'; exit 0 }
    if ($Off) {
        $cur = [FoldDisplay]::Current($dev)
        if ($cur) { Save-State $dev $cur[3] $cur[4]; $r = [FoldDisplay]::Detach($dev); Write-Log "session end: $dev off (was at $($cur[3]),$($cur[4]); result $r)" }
        else { Write-Log "session end: $dev already off" }
        exit 0
    }
    if ($Width -le 0 -or $Height -le 0) { Write-Log "no client size given (W=$Width H=$Height); left as is"; exit 0 }
    if ($Fps -le 0) { $Fps = 60 }
    $modes = [FoldDisplay]::Modes($dev) | Sort-Object { $_[0] }, { $_[1] }, { $_[2] } -Unique
    $want = $Width / $Height
    $pick = $modes | Where-Object { $_[0] -eq $Width -and $_[1] -eq $Height } | Sort-Object { [Math]::Abs($_[2] - $Fps) } | Select-Object -First 1
    if (-not $pick) {
        # same orientation first, then the closest aspect ratio, then the biggest, then the nearest refresh
        $pick = $modes | Where-Object { ($_[0] -ge $_[1]) -eq ($Width -ge $Height) } |
            Sort-Object { [Math]::Round([Math]::Abs($_[0] / $_[1] - $want), 3) }, { - $_[0] * $_[1] }, { [Math]::Abs($_[2] - $Fps) } | Select-Object -First 1
    }
    if (-not $pick) { Write-Log "no usable mode for ${Width}x$Height@$Fps"; exit 0 }
    $cur = [FoldDisplay]::Current($dev)
    if ($cur) { $x = $cur[3]; $y = $cur[4] } else { $x = [int]$st.x; $y = [int]$st.y }
    $r = [FoldDisplay]::Attach($dev, $pick[0], $pick[1], $pick[2], $x, $y)
    Save-State $dev $x $y
    Write-Log ("client {0}x{1}@{2} -> {3} {4}x{5}@{6} (result {7})" -f $Width, $Height, $Fps, $dev, $pick[0], $pick[1], $pick[2], $r)
} catch { Write-Log "error: $_" }
exit 0
