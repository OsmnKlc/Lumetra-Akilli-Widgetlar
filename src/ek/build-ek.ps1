$ErrorActionPreference = 'Continue'
$B = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fw 'csc.exe'
$out = Join-Path $B 'out'; New-Item -ItemType Directory -Force $out | Out-Null
$ag = Join-Path $env:LOCALAPPDATA 'AgWidget'
$speech = Join-Path $fw 'WPF\System.Speech.dll'
if (-not (Test-Path $speech)) { $speech = Join-Path $fw 'System.Speech.dll' }
$refs = @(
  "/r:$fw\System.Windows.Forms.dll","/r:$fw\System.Drawing.dll","/r:$fw\System.Web.Extensions.dll","/r:$fw\System.Core.dll",
  "/r:$speech",
  "/r:$ag\Microsoft.Web.WebView2.Core.dll","/r:$ag\Microsoft.Web.WebView2.WinForms.dll"
)
$o = & $csc /nologo /target:winexe /platform:x64 /optimize+ /utf8output /nowarn:0108,0414,0649,0168,0219 "/out:$out\EkranCeviri.exe" @refs "$B\EkranCeviri.cs" "$B\Harden.cs" "$B\GlassComp.cs" "$B\FsStable.cs" "$B\ThemeSync.cs" 2>&1
"[ek] exit=$LASTEXITCODE"; $o | Where-Object { $_ -match 'error' } | Select-Object -First 20
Get-Item "$out\EkranCeviri.exe" | Format-List Name, Length, LastWriteTime
