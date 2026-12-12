$ErrorActionPreference = 'Continue'
$B = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$d = Join-Path $env:LOCALAPPDATA 'HizliBaslatici'
$out = Join-Path $B 'out'; New-Item -ItemType Directory -Force $out | Out-Null
$refs = '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.Core.dll','/r:System.Data.dll','/r:System.Security.dll','/r:System.Management.dll','/r:System.Xml.dll','/r:Microsoft.CSharp.dll','/r:Microsoft.VisualBasic.dll'
$extra = @(
  "/r:$env:WINDIR\Microsoft.NET\assembly\GAC_64\PresentationCore\v4.0_4.0.0.0__31bf3856ad364e35\PresentationCore.dll",
  "/r:$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll",
  "/r:$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Xaml\v4.0_4.0.0.0__b77a5c561934e089\System.Xaml.dll"
)
# Do not include ShellXstub.cs (CS0101 clash with the real ShellX in this tree when present).
$o = & $csc /nologo /target:winexe /platform:x64 /optimize+ /nowarn:0108,0414,0649,0168,0219 "/out:$out\HizliBaslatici.exe" @refs @extra "/r:$d\Microsoft.Web.WebView2.Core.dll" "/r:$d\Microsoft.Web.WebView2.WinForms.dll" "$B\HizliBaslatici.cs" "$B\Harden.cs" "$B\WidgetLayout.cs" "$B\WidgetGeo.cs" "$B\FsStable.cs" "$B\IconPx.cs" "$B\ThemeSync.cs" 2>&1
"[hb] exit=$LASTEXITCODE"; $o | Where-Object { $_ -match 'error|warning CS' } | Select-Object -First 20
Get-Item "$out\HizliBaslatici.exe" | Format-List Name, Length, LastWriteTime
