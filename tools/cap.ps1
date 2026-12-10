param([string]$TitleLike, [string]$Out)
Add-Type -AssemblyName System.Drawing
if (-not ('CapW' -as [type])) {
Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class CapW {
 [StructLayout(LayoutKind.Sequential)] public struct R { public int L,T,Rt,B; }
 public delegate bool EnumProc(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 public static List<KeyValuePair<IntPtr,string>> All() { var l = new List<KeyValuePair<IntPtr,string>>();
  EnumWindows((h, x) => { if (IsWindowVisible(h)) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); if (sb.Length>0) l.Add(new KeyValuePair<IntPtr,string>(h, sb.ToString())); } return true; }, IntPtr.Zero); return l; }
}
'@
}
[CapW]::SetProcessDPIAware() | Out-Null
$w = [CapW]::All() | Where-Object { $_.Value.Contains($TitleLike) } | Select-Object -First 1
if (-not $w) { "no window"; return }
$r = New-Object CapW+R; [CapW]::GetWindowRect($w.Key, [ref]$r) | Out-Null
$bmp = New-Object System.Drawing.Bitmap ($r.Rt-$r.L), ($r.B-$r.T)
$g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc(); [CapW]::PrintWindow($w.Key, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc); $g.Dispose()
$bmp.Save($Out); "saved: $($w.Value) $($bmp.Width)x$($bmp.Height)"
