# Ekran Yansıtma Projesi (PC → Android TV)

Aynı WiFi ağı üzerinde, düşük gecikmeli ekran yansıtma sistemi.

## Mimari

```
PC (Windows, C# .NET 8, WPF)                Android TV (Kotlin)
├─ ScreenCapturer.cs                        ├─ MainActivity.kt
│  (DXGI Desktop Duplication → BGRA)        │  (discovery + ExoPlayer bağlama)
├─ StreamEncoder.cs                         ├─ PcDiscovery.kt
│  (FFmpeg + NVENC → H.264 → MPEG-TS)       │  (UDP broadcast ile PC arama)
├─ FFmpegBootstrapper.cs                    ├─ TcpStreamDataSource.kt
│  (FFmpeg'i otomatik indirir)              │  (TCP soketinden ExoPlayer'a besleme)
├─ DiscoveryService.cs                      └─ ExoPlayer (Media3)
│  (UDP broadcast'e cevap verir)               (donanım H.264 decode + render)
└─ MainWindow.xaml(.cs)
   (UI: başlat/durdur, log)
```

**Akış:** PC ekranı yakalar → NVENC ile encode eder → TCP üzerinden MPEG-TS olarak
TV'ye gönderir. TV, UDP broadcast ile PC'yi otomatik bulur (IP girmene gerek yok),
TCP'ye bağlanır ve ExoPlayer ile donanım hızlandırmalı decode edip ekrana basar.

Beklenen gecikme (iyi bir WiFi ağında): **~100-200ms**.

## PC Tarafını Çalıştırma

Gereksinimler: **Visual Studio 2022** (veya `dotnet` CLI), **.NET 8 SDK**, **Windows 10 1903+**.

```bash
cd PC/ScreenMirrorPC
dotnet restore
dotnet run
```

İlk çalıştırmada FFmpeg'i otomatik indirir (~80-100 MB, birkaç dakika sürebilir).
"Yayını Başlat" butonuna basınca TV bağlantısı beklemeye başlar.

**Not:** `h264_nvenc` kullanıyoruz çünkü NVIDIA GPU'n var. NVENC destekleyen bir
sürücü (GeForce/Quadro, güncel driver) gerekiyor — zaten sistemde kuruluysa
ek bir şey yapmana gerek yok.

## Android Tarafını Çalıştırma (APK oluşturma)

Gereksinimler: **Android Studio** (Kotlin ve Gradle dahil gelir).

1. Android Studio'da `Android/` klasörünü aç ("Open an existing project").
2. Gradle sync'in bitmesini bekle (ilk açılışta bağımlılıkları indirir).
3. Android TV kutunu USB ile bilgisayarına bağla ya da ADB over network kullan
   (`adb connect <tv-ip>:5555` — TV'de "Geliştirici seçenekleri" açık olmalı).
4. Üstteki yeşil "Run" butonuna bas, cihaz olarak TV'yi seç.

APK dosyasını (kurulum dosyası olarak, TV'ye elle atmak için) oluşturmak istersen:

```bash
cd Android
./gradlew assembleRelease
```

Çıktı: `Android/app/build/outputs/apk/release/app-release.apk`
Bu dosyayı TV'ye (USB bellek, ADB, ya da "Send files to TV" tarzı bir araçla) atıp kurabilirsin.

## Kullanım Sırası

1. PC'de uygulamayı aç, "Yayını Başlat"a bas.
2. Android TV'de uygulamayı aç — otomatik olarak ağdaki PC'yi arayacak.
3. Bulunca otomatik bağlanıp yayını başlatacak.

## Bilinen Sınırlamalar / Sıradaki Adımlar

- Şu an **ses aktarımı yok** — istersen bir sonraki adımda WASAPI loopback + Opus
  encode ekleyip MPEG-TS içine audio track olarak gömebiliriz.
- Şu an **tek TV bağlantısı** destekleniyor (StreamEncoder tek client kabul ediyor).
- Bağlantı koptuğunda **otomatik yeniden bağlanma** henüz yok — TV tarafında
  "Tekrar Ara" butonuyla manuel tetiklemen gerekiyor.
- Birden fazla PC bulunursa şu an **otomatik ilkini seçiyor** — bir seçim ekranı
  eklenebilir.

Bu maddelerden hangisiyle devam etmek istersin?
