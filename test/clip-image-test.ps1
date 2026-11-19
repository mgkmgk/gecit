# Görsel pano aktarımını yerel Windows uygulaması ile JS başvuru istemcisi arasında iki yönde sınar.
# Kullanım: pwsh test/clip-image-test.ps1 -Exe <Gecit.exe yolu>
# Not: sınama sırasında Windows panosu değişir; sonunda eski metin geri konur.
param([Parameter(Mandatory = $true)][string]$Exe, [int]$Port = 46990)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$data = Join-Path $env:TEMP 'gecit-clip-test'
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $data | Out-Null
Remove-Item (Join-Path $PSScriptRoot '.interop-trust.json') -ErrorAction SilentlyContinue
'{"bridgeEnabled":false}' | Set-Content (Join-Path $data 'settings.json') -Encoding UTF8

function New-TestPng([string]$path, [int]$w, [int]$h, [System.Drawing.Color]$a, [System.Drawing.Color]$b) {
  $bmp = New-Object System.Drawing.Bitmap $w, $h
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
  $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $a, $b, 35.0
  $g.FillRectangle($brush, $rect); $g.DrawString("Gecit $w x $h", (New-Object System.Drawing.Font 'Segoe UI', 28), [System.Drawing.Brushes]::White, 20, 20)
  $g.Dispose(); $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}

$results = @()
function Check([string]$name, [bool]$ok, [string]$extra = '') { $script:results += $ok; "{0}  {1}{2}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $name, $(if ($extra) { " — $extra" } else { '' }) }

$oldText = try { [System.Windows.Forms.Clipboard]::GetText() } catch { '' }
$pngIn = Join-Path $data 'gonderilen.png'; $pngOut = Join-Path $data 'alinan.png'
New-TestPng $pngIn 1920 1080 ([System.Drawing.Color]::FromArgb(16, 185, 129)) ([System.Drawing.Color]::FromArgb(6, 182, 212))

$env:GECIT_DATA_DIR = $data; $env:GECIT_PORT = "$Port"
$app = Start-Process -FilePath $Exe -ArgumentList '--hidden' -PassThru
$env:GECIT_DATA_DIR = $null; $env:GECIT_PORT = $null
$client = $null
try {
  Start-Sleep 3
  $pin = (Get-Content (Join-Path $data 'pin.txt')).Trim()
  Check 'Uygulama başladı, PIN okundu' ($pin -match '^\d{6}$')

  # --- 1) İstemci -> Windows: istemci PNG gönderir, Windows panosunda görsel olmalı
  [System.Windows.Forms.Clipboard]::SetText('gecit-test-metni')
  $out1 = & node (Join-Path $PSScriptRoot 'interop-client.js') 127.0.0.1 $Port $pin --once "--send-image=$pngIn" 2>&1
  Check 'Eşleşme ve görsel gönderimi' ($LASTEXITCODE -eq 0) (($out1 | Select-String 'görsel gönderildi') -join '')
  Start-Sleep 1
  $img = [System.Windows.Forms.Clipboard]::GetImage()
  Check 'Windows panosuna görsel yazıldı (1920x1080)' ($img -ne $null -and $img.Width -eq 1920 -and $img.Height -eq 1080) $(if ($img) { "$($img.Width)x$($img.Height)" } else { 'görsel yok' })
  if ($img) { $img.Dispose() }

  # --- 2) Windows -> istemci: panoya yeni görsel konur, istemci dosyaya kaydeder
  $clientLog = Join-Path $data 'istemci.txt'
  $client = Start-Process node -ArgumentList "`"$(Join-Path $PSScriptRoot 'interop-client.js')`"", '127.0.0.1', "$Port", "`"--save-image=$pngOut`"" -PassThru -WindowStyle Hidden -RedirectStandardOutput $clientLog
  Start-Sleep 4
  $shot = New-Object System.Drawing.Bitmap 1280, 720
  $g = [System.Drawing.Graphics]::FromImage($shot); $g.Clear([System.Drawing.Color]::FromArgb(40, 20, 90)); $g.DrawString('Windows ekran goruntusu', (New-Object System.Drawing.Font 'Segoe UI', 32), [System.Drawing.Brushes]::White, 30, 30); $g.Dispose()
  [System.Windows.Forms.Clipboard]::SetImage($shot); $shot.Dispose()
  Start-Sleep 4
  $ok = Test-Path $pngOut
  $dims = ''
  if ($ok) { $got = [System.Drawing.Image]::FromFile($pngOut); $dims = "$($got.Width)x$($got.Height)"; $ok = ($got.Width -eq 1280 -and $got.Height -eq 720); $got.Dispose() }
  Check 'İstemci Windows panosundaki görseli aldı (1280x720)' $ok $dims
  Check 'İstemci günlüğünde görsel satırı' ([bool](Select-String -Path $clientLog -Pattern 'görsel\] clip-image image/png' -Quiet))

  # --- 3) Metin panosu hâlâ çalışıyor
  [System.Windows.Forms.Clipboard]::SetText('gorselden-sonra-metin-ığüşöç')
  Start-Sleep 2
  Check 'Görselden sonra metin de gidiyor' ([bool](Select-String -Path $clientLog -Pattern 'gorselden-sonra-metin' -Quiet))
}
finally {
  if ($client) { Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue }
  Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
  try { if ($oldText) { [System.Windows.Forms.Clipboard]::SetText($oldText) } else { [System.Windows.Forms.Clipboard]::Clear() } } catch { }
  Remove-Item (Join-Path $PSScriptRoot '.interop-trust.json') -ErrorAction SilentlyContinue
}
$failed = ($results | Where-Object { -not $_ }).Count
"`n$($results.Count - $failed)/$($results.Count) test geçti"
exit $(if ($failed) { 1 } else { 0 })
