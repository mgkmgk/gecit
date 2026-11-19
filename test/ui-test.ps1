# Yerel Windows uygulamasının arayüzünü, pencereye gönderilen fare/klavye mesajlarıyla sınar
# (gerçek imleç hareket etmez). Sınama kopyası ayrı portta ve ayrı veri klasöründe çalışır.
# Kullanım: pwsh test/ui-test.ps1 -Exe <Gecit.exe yolu> [-Shot <png>]
param([Parameter(Mandatory = $true)][string]$Exe, [int]$Port = 46990, [string]$Shot = '')

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -Namespace T -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
[DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, int[] r);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, int[] r);
[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
'@

$data = Join-Path $env:TEMP 'gecit-ui-test'
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $data | Out-Null
'{"bridgeEnabled":true,"launchAtLogin":false}' | Set-Content (Join-Path $data 'settings.json') -Encoding UTF8

$results = @()
function Check([string]$name, [bool]$ok, [string]$extra = '') { $script:results += $ok; "{0}  {1}{2}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $name, $(if ($extra) { " — $extra" } else { '' }) }
function Settings { Get-Content (Join-Path $data 'settings.json') -Raw | ConvertFrom-Json }

$env:GECIT_DATA_DIR = $data; $env:GECIT_PORT = "$Port"
$app = Start-Process -FilePath $Exe -PassThru
$env:GECIT_DATA_DIR = $null; $env:GECIT_PORT = $null
try {
  Start-Sleep 3
  $h = (Get-Process -Id $app.Id).MainWindowHandle
  $rc = New-Object int[] 4; [void][T.U]::GetClientRect($h, $rc)
  $scale = $rc[2] / 1040.0
  Check 'Pencere açıldı, sabit mantıksal boyut 1040x640' ([math]::Abs($rc[3] / $scale - 640) -lt 2) "$($rc[2])x$($rc[3]) (ölçek $scale)"

  function LParam([double]$x, [double]$y) { [IntPtr](([int][math]::Round($y * $scale) -shl 16) -bor ([int][math]::Round($x * $scale) -band 0xFFFF)) }
  function Click([double]$x, [double]$y) {
    [void][T.U]::PostMessage($h, 0x0200, [IntPtr]0, (LParam $x $y)); [void][T.U]::PostMessage($h, 0x0201, [IntPtr]1, (LParam $x $y))
    [void][T.U]::PostMessage($h, 0x0202, [IntPtr]0, (LParam $x $y)); Start-Sleep -Milliseconds 350
  }
  function Drag([double[]]$from, [double[][]]$path) {
    [void][T.U]::PostMessage($h, 0x0201, [IntPtr]1, (LParam $from[0] $from[1])); Start-Sleep -Milliseconds 80
    foreach ($pt in $path) { [void][T.U]::PostMessage($h, 0x0200, [IntPtr]1, (LParam $pt[0] $pt[1])); Start-Sleep -Milliseconds 60 }
    $last = $path[-1]; [void][T.U]::PostMessage($h, 0x0202, [IntPtr]0, (LParam $last[0] $last[1])); Start-Sleep -Milliseconds 400
  }
  function Key([int]$vk) { [void][T.U]::PostMessage($h, 0x0100, [IntPtr]$vk, [IntPtr]0); [void][T.U]::PostMessage($h, 0x0101, [IntPtr]$vk, [IntPtr]0); Start-Sleep -Milliseconds 350 }

  # --- Bağlantı sekmesi: PIN yenile
  $pin1 = (Get-Content (Join-Path $data 'pin.txt')).Trim()
  Click 998 194
  $pin2 = (Get-Content (Join-Path $data 'pin.txt')).Trim()
  Check 'PIN yenile düğmesi' ($pin2 -match '^\d{6}$' -and $pin2 -ne $pin1) "$pin1 → $pin2"

  # --- Geçit açık/kapalı
  Click 609 89
  Check '"Geçit Açık" düğmesi kapatıyor' ((Settings).bridgeEnabled -eq $false)
  Click 609 89
  Check '"Geçit Açık" düğmesi açıyor' ((Settings).bridgeEnabled -eq $true)

  # --- Ekranı sürükle: sağdan sola (ortalı hizaya mıknatıslanmalı)
  Drag @(604, 327) @(@(500, 328), @(380, 331), @(240, 336), @(120, 340))
  $s = Settings
  Check 'Sürükleme: uzak ekran sola taşındı' ($s.edge -eq 'left') $s.edge
  Check 'Sürükleme: ortalı hizaya oturdu' ([math]::Abs($s.offset - 0.0833) -lt 0.002) $s.offset
  # --- üste sürükle
  Drag @(125, 340) @(@(200, 280), @(300, 200), @(360, 160))
  Check 'Sürükleme: uzak ekran üste taşındı' ((Settings).edge -eq 'top') (Settings).edge

  # --- Ok tuşları: sağ ok kenar boyunca kaydırır, aşağı ok alta taşır
  $before = (Settings).offset
  Key 0x27
  Check 'Sağ ok: kenar boyunca kaydırdı' ([math]::Abs((Settings).offset - ($before + 0.05)) -lt 0.002) "$before → $((Settings).offset)"
  Key 0x28
  Check 'Aşağı ok: uzak ekran alta taşındı' ((Settings).edge -eq 'bottom')

  # --- Ayarlar sekmesi
  Click 949 77
  $rows = @(@('swapCtrlCmd', 160), @('clipboardSync', 204), @('imageClipboard', 248), @('cornerGuard', 292), @('skipFullscreen', 336), @('hotkeys', 380))
  foreach ($row in $rows) {
    $was = (Settings).($row[0]); Click 876 $row[1]; $now = (Settings).($row[0])
    Check "Ayar düğmesi: $($row[0])" ($now -eq (-not $was)) "$was → $now"
    Click 876 $row[1]
  }
  Click 1004 488
  Check 'Fare hassasiyeti kaydırıcısı (en sağ = 2.0)' ([math]::Abs((Settings).mouseSensitivity - 2.0) -lt 0.01) (Settings).mouseSensitivity
  Click 876 542
  Check 'Kenar gecikmesi kaydırıcısı (orta = 125 ms)' ((Settings).edgeDelayMs -eq 125) (Settings).edgeDelayMs

  if ($Shot) {
    $r = New-Object int[] 4; [void][T.U]::GetWindowRect($h, $r)
    $bmp = New-Object System.Drawing.Bitmap ($r[2] - $r[0]), ($r[3] - $r[1]); $g = [System.Drawing.Graphics]::FromImage($bmp)
    $dc = $g.GetHdc(); [void][T.U]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose(); $bmp.Save($Shot); $bmp.Dispose()
  }

  # --- Kapatma düğmesi uygulamayı kapatmaz, tepsiye gizler
  [void][T.U]::PostMessage($h, 0x0010, [IntPtr]0, [IntPtr]0); Start-Sleep 1
  $alive = Get-Process -Id $app.Id -ErrorAction SilentlyContinue
  Check 'Pencere kapatılınca uygulama çalışmaya devam ediyor' ($alive -ne $null -and $alive.MainWindowHandle -eq 0)
  Check 'Arka planda dinlemeye devam ediyor' ((Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Measure-Object).Count -eq 1)
}
finally {
  Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
}
$failed = ($results | Where-Object { -not $_ }).Count
"`n$($results.Count - $failed)/$($results.Count) test geçti"
exit $(if ($failed) { 1 } else { 0 })
