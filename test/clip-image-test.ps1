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

  # --- 4) Dosya panosu, Windows -> istemci: Gezgin'de kopyalanmış gibi panoya tek dosya konur
  $fileOut = Join-Path $data 'rapor ığüşöç.bin'
  $bytes = New-Object byte[] 700000; (New-Object System.Random 7).NextBytes($bytes); [System.IO.File]::WriteAllBytes($fileOut, $bytes)
  $list = New-Object System.Collections.Specialized.StringCollection; [void]$list.Add($fileOut)
  [System.Windows.Forms.Clipboard]::SetFileDropList($list)
  Start-Sleep 4
  Check 'İstemci Windows panosundaki dosyayı aldı (700000 bayt, adıyla)' ([bool](Select-String -Path $clientLog -Pattern 'clip-file application/octet-stream 700000 bayt .*ad=rapor ığüşöç\.bin' -Quiet))
  Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue; $client = $null; Start-Sleep 1

  # --- 5) Dosya panosu, istemci -> Windows: kötü niyetli bir adla gönderilir; ad temizlenmeli,
  #        dosya yalnızca "Gelen" klasörüne yazılmalı ve panoya dosya olarak konmalı
  $fileIn = Join-Path $data 'kaynak.bin'
  $bytes2 = New-Object byte[] 300000; (New-Object System.Random 11).NextBytes($bytes2); [System.IO.File]::WriteAllBytes($fileIn, $bytes2)
  $out5 = & node (Join-Path $PSScriptRoot 'interop-client.js') 127.0.0.1 $Port --once "--send-file=$fileIn" '--send-file-name=..\..\kotu/../CON.txt' 2>&1
  Check 'İstemci dosya gönderdi' ($LASTEXITCODE -eq 0) (($out5 | Select-String 'dosya gönderildi') -join '')
  Start-Sleep 1
  $drop = [System.Windows.Forms.Clipboard]::GetFileDropList()
  $got = if ($drop.Count -eq 1) { $drop[0] } else { '' }
  Check 'Windows panosunda tek dosya var' ($drop.Count -eq 1) $got
  $incoming = Join-Path $data 'Gelen'
  Check 'Dosya yalnızca Gelen klasörüne yazıldı (klasör dışına çıkılmadı)' ($got -and (Split-Path (Split-Path $got -Parent) -Parent) -eq $incoming) $got
  Check 'Ayrılmış aygıt adı temizlendi (CON.txt → _CON.txt)' ((Split-Path $got -Leaf) -eq '_CON.txt') (Split-Path $got -Leaf)
  Check 'Dosya içeriği aynı' ($got -and (Get-FileHash $got).Hash -eq (Get-FileHash $fileIn).Hash)
  Check 'Veri klasörünün dışında "kotu" adlı bir şey oluşmadı' (-not (Test-Path (Join-Path (Split-Path $data -Parent) 'kotu')))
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
