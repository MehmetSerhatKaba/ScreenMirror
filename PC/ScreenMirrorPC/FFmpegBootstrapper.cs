using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace ScreenMirrorPC;

/// <summary>
/// Program ilk çalıştığında FFmpeg yoksa otomatik indirir ve tools/ffmpeg altına kurar.
/// Kullanıcının elle FFmpeg kurmasına gerek kalmaz.
/// </summary>
public static class FFmpegBootstrapper
{
    // gyan.dev derlemeleri Windows için en güncel, NVENC destekli, güvenilir statik build'ler sağlıyor.
    private const string FfmpegDownloadUrl =
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    public static string GetFfmpegDirectory()
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        return Path.Combine(baseDir, "tools", "ffmpeg");
    }

    public static string GetFfmpegExePath() => Path.Combine(GetFfmpegDirectory(), "ffmpeg.exe");

    public static bool IsFfmpegReady() => File.Exists(GetFfmpegExePath());

    /// <summary>
    /// FFmpeg kurulu değilse indirir ve açar. İlerleme yüzdesini progress callback ile bildirir.
    /// </summary>
    public static async Task EnsureFfmpegAsync(IProgress<(string status, int percent)>? progress = null, CancellationToken ct = default)
    {
        if (IsFfmpegReady())
        {
            progress?.Report(("FFmpeg zaten hazır.", 100));
            return;
        }

        var ffmpegDir = GetFfmpegDirectory();
        Directory.CreateDirectory(ffmpegDir);

        var zipPath = Path.Combine(Path.GetTempPath(), $"ffmpeg_{Guid.NewGuid():N}.zip");

        progress?.Report(("FFmpeg indiriliyor (yaklaşık 80-100 MB)...", 0));

        using (var httpClient = new HttpClient())
        {
            httpClient.Timeout = TimeSpan.FromMinutes(10);

            using var response = await httpClient.GetAsync(FfmpegDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? -1L;
            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            var buffer = new byte[81920];
            long totalRead = 0;
            int read;
            while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                totalRead += read;

                if (totalBytes > 0)
                {
                    var pct = (int)(totalRead * 100 / totalBytes);
                    progress?.Report(($"İndiriliyor... {totalRead / 1024 / 1024} MB / {totalBytes / 1024 / 1024} MB", pct));
                }
            }
        }

        progress?.Report(("Arşiv açılıyor...", 100));

        var extractTempDir = Path.Combine(Path.GetTempPath(), $"ffmpeg_extract_{Guid.NewGuid():N}");
        ZipFile.ExtractToDirectory(zipPath, extractTempDir);

        // gyan.dev zip'i "ffmpeg-X.Y-essentials_build/bin/ffmpeg.exe" şeklinde iç içe geliyor.
        // İçindeki bin klasörünü bulup gerekli exe'leri düz bir şekilde tools/ffmpeg altına taşıyoruz.
        var binDir = Directory.GetDirectories(extractTempDir, "bin", SearchOption.AllDirectories).FirstOrDefault()
                     ?? throw new DirectoryNotFoundException("İndirilen FFmpeg arşivinde 'bin' klasörü bulunamadı.");

        foreach (var file in Directory.GetFiles(binDir))
        {
            var dest = Path.Combine(ffmpegDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }

        // Geçici dosyaları temizle
        try
        {
            File.Delete(zipPath);
            Directory.Delete(extractTempDir, recursive: true);
        }
        catch
        {
            // Temizlik hatası kritik değil, sessizce geç.
        }

        progress?.Report(("FFmpeg kurulumu tamamlandı.", 100));

        if (!IsFfmpegReady())
        {
            throw new FileNotFoundException("FFmpeg kurulumu başarısız oldu, ffmpeg.exe bulunamadı.");
        }
    }
}
