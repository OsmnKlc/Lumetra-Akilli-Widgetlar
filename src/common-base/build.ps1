param([string]$Only = '')
$ErrorActionPreference = 'Continue'
$B = $PSScriptRoot; $L = $env:LOCALAPPDATA
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refs = '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.Core.dll','/r:System.Data.dll','/r:System.Security.dll','/r:System.Management.dll','/r:System.Xml.dll','/r:Microsoft.CSharp.dll','/r:System.Runtime.WindowsRuntime.dll'
$jobs = @(
  @{ k='ag'; exe='AgWidget'; dir='AgWidget'; files=@('AgWidget.cs','AgWidgetNet.cs','AgWidgetTpl.cs') },
  @{ k='si'; exe='SistemWidget'; dir='SistemWidget'; files=@('SistemWidget.cs') },
  @{ k='gw'; exe='GuvenlikWidget'; dir='GuvenlikWidget'; files=@('GuvenlikWidget.cs','GwSecurity.cs','GwStorage.cs','GwVault.cs','GwNative.cs') },
  @{ k='wi'; exe='WindyWidget'; dir='WindyWidget'; files=@('WindyWidget.cs','WinLoc.cs') },
  @{ k='hb'; exe='HizliBaslatici'; dir='HizliBaslatici'; src='hbwork\src'; files=@('HizliBaslatici.cs') }
)
foreach ($j in $jobs) {
  if ($Only -and $Only -ne $j.k) { continue }
  if ($j.k -eq 'hb' -and -not $Only) { '[hb] skipped — use ..\hb\build-hb.ps1 (hbwork is stale)'; continue }
  $d = Join-Path $L $j.dir; $out = Join-Path $B ("out\" + $j.k); New-Item -ItemType Directory -Force $out | Out-Null
  $sd = if ($j.src) { Join-Path $B $j.src } else { Join-Path $B ($j.k + '\src') }
  $extra = @(); if ($j.k -eq 'hb') { $extra = @("/r:$env:WINDIR\Microsoft.NET\assembly\GAC_64\PresentationCore\v4.0_4.0.0.0__31bf3856ad364e35\PresentationCore.dll","/r:$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll","/r:Microsoft.VisualBasic.dll","/r:$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Xaml\v4.0_4.0.0.0__b77a5c561934e089\System.Xaml.dll") }
  $src = @($j.files | ForEach-Object { Join-Path $sd $_ }) + (Join-Path $B 'Harden.cs') + (Join-Path $B 'WidgetLayout.cs') + (Join-Path $B 'WidgetGeo.cs') + (Join-Path $B 'FsStable.cs') + (Join-Path $B 'ThemeSync.cs')
  if ($j.k -ne 'hb') { $src += (Join-Path $B 'GlassComp.cs') } else { }
  if ($j.k -eq 'wi') { $src = $src | Where-Object { $_ -notmatch 'GlassComp' } }
  $o = & $csc /nologo /target:winexe /platform:x64 /optimize+ /nowarn:0108,0414,0649,0168,0219 "/out:$out\$($j.exe).exe" @refs @extra "/r:$d\Microsoft.Web.WebView2.Core.dll" "/r:$d\Microsoft.Web.WebView2.WinForms.dll" @src 2>&1
  "[$($j.k)] exit=$LASTEXITCODE"; $o | Where-Object { $_ -match 'error' } | Select-Object -First 15
}
