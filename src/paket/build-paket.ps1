# Widget Paketi tray controller (WidgetPaketi.exe) + the export stub it embeds.
# Optional: put a built installer at src\paket\base\WidgetPaketi-Kurulum.exe to enable "Kurulumu exe olarak dışa aktar".
$ErrorActionPreference = 'Continue'
$B = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refs = '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.Core.dll','/r:System.Management.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll'
$out = Join-Path $B 'out'; New-Item -ItemType Directory -Force $out | Out-Null
$o = & $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /win32icon:"$B\paket.ico" "/out:$out\export-stub.exe" @refs "$B\ExportStub.cs" "$B\ExportCommon.cs" "$B\PaketState.cs" 2>&1
"[stub] exit=$LASTEXITCODE"; $o | Where-Object { $_ -match 'error' } | Select-Object -First 15
$res = @("/resource:$B\paket.ico,paket.ico", "/resource:$out\export-stub.exe,export-stub.exe")
$base = Join-Path $B 'base\WidgetPaketi-Kurulum.exe'; if (Test-Path $base) { $res += "/resource:$base,base-installer.exe" }
$o = & $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /define:NOWV2 /win32icon:"$B\paket.ico" "/out:$out\WidgetPaketi.exe" @refs @res "$B\WidgetPaketi.cs" "$B\ScheduleForm.cs" "$B\AppearanceForm.cs" "$B\Exporter.cs" "$B\ExportCommon.cs" "$B\PaketState.cs" "$B\Harden.cs" 2>&1
"[paket] exit=$LASTEXITCODE"; $o | Where-Object { $_ -match 'error' } | Select-Object -First 15
