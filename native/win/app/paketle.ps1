# Geçit — Windows dağıtım paketini üretir. Harici araç kullanılmaz (yalnızca .NET SDK ile derleme).
# Kullanım: pwsh native/win/app/paketle.ps1
# Çıktı (dist/windows/):
#   GecitKurulum.exe  — çalıştırınca Geçit'i kurar (yönetici yetkisi gerekmez)
#   Gecit.exe         — kurulumsuz (taşınabilir) sürüm
#   SHA256.txt        — dosya özetleri
#   OKUBENI.txt       — kısa kullanım notu
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Gecit.csproj'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..\..')
$build = Join-Path $env:TEMP 'gecit-paket-derleme'
$dist = Join-Path $root 'dist\windows'

Remove-Item $build -Recurse -Force -ErrorAction SilentlyContinue
dotnet build $project -c Release -nologo -v q -o $build
if ($LASTEXITCODE -ne 0) { throw 'Derleme başarısız.' }

Remove-Item $dist -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $dist -Force | Out-Null
$exe = Join-Path $build 'Gecit.exe'
Copy-Item $exe (Join-Path $dist 'Gecit.exe')
Copy-Item $exe (Join-Path $dist 'GecitKurulum.exe')   # aynı dosya: adı "Kurulum" içerince kurulum başlar

$version = (Get-Item $exe).VersionInfo.ProductVersion
@"
Geçit $version — Windows

Geçit, yan yana duran Windows ve macOS bilgisayarları tek fare, tek klavye ve ortak panoyla
(metin ve görsel) kullanmanı sağlar. Bağlantı uçtan uca şifrelidir, yalnızca yerel ağda çalışır.

KURULUM
  GecitKurulum.exe dosyasını çalıştır. Yönetici yetkisi gerekmez; yalnızca senin kullanıcın için kurulur.
  Windows "bilinmeyen yayımcı" uyarısı gösterebilir (dosya imzalı değil): Ek bilgi > Yine de çalıştır.
  İlk açılışta Windows Güvenlik Duvarı izin sorar: izin ver.

KURULUMSUZ KULLANIM
  Gecit.exe dosyasını istediğin klasöre koyup çalıştır.

GEREKSİNİM
  Windows 10 veya 11 (içinde hazır gelen .NET Framework 4.8). Ek kurulum gerekmez.

KALDIRMA
  Ayarlar > Uygulamalar > Geçit > Kaldır.

KULLANIM
  1. Windows'ta Geçit açılır ve 6 haneli bir PIN gösterir.
  2. Mac'te Geçit'i aç, bu bilgisayarı seç, PIN'i gir (yalnızca ilk seferde).
  3. Ekran Yerleşimi'nde Mac ekranını masandaki gerçek konumuna sürükle.
  4. Fareyi o kenardan geçir. Kontrolü geri almak için: Ctrl + Alt + Esc.
"@ | Set-Content (Join-Path $dist 'OKUBENI.txt') -Encoding UTF8

Get-ChildItem $dist -Filter *.exe | ForEach-Object {
  '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
} | Set-Content (Join-Path $dist 'SHA256.txt') -Encoding ASCII

Remove-Item $build -Recurse -Force -ErrorAction SilentlyContinue
Get-ChildItem $dist | Select-Object Name, Length
"Paket hazır: $dist (sürüm $version)"
