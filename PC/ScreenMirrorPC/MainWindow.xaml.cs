using System.Windows;

namespace ScreenMirrorPC;

public partial class MainWindow : Window
{
    private const int TcpStreamPort = 50001;

    private ScreenCapturer? _capturer;
    private StreamEncoder? _encoder;
    private DiscoveryService? _discovery;
    private CancellationTokenSource? _sessionCts;
    private Task? _captureLoopTask;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await EnsureFfmpegReadyAsync();
    }

    private async Task EnsureFfmpegReadyAsync()
    {
        if (FFmpegBootstrapper.IsFfmpegReady())
        {
            SetStatus("FFmpeg hazır. Yayına başlayabilirsin.");
            StartButton.IsEnabled = true;
            return;
        }

        StartButton.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;

        var progress = new Progress<(string status, int percent)>(p =>
        {
            SetStatus(p.status);
            DownloadProgress.Value = p.percent;
            AppendLog(p.status);
        });

        try
        {
            await FFmpegBootstrapper.EnsureFfmpegAsync(progress);
            SetStatus("FFmpeg kurulumu tamamlandı. Yayına başlayabilirsin.");
            StartButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            SetStatus("FFmpeg kurulumu başarısız oldu.");
            AppendLog($"HATA: {ex.Message}");
            MessageBox.Show(
                $"FFmpeg otomatik kurulamadı:\n{ex.Message}\n\nİnternet bağlantını kontrol edip uygulamayı yeniden başlat.",
                "FFmpeg Kurulum Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            DownloadProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;

        _sessionCts = new CancellationTokenSource();
        var ct = _sessionCts.Token;

        try
        {
            _capturer = new ScreenCapturer();
            AppendLog($"Ekran çözünürlüğü: {_capturer.Width}x{_capturer.Height}");

            _discovery = new DiscoveryService(TcpStreamPort);
            _discovery.OnLog += AppendLog;
            _discovery.Start();

            // Yakalama döngüsünü bir kere başlat, oturum boyunca (yeniden bağlanmalar dahil) sürsün
            _captureLoopTask = Task.Run(() => CaptureLoop(ct), ct);

            // TV bağlantısı koptuğunda (uygulama yeniden açıldığında, ağ kesintisinde vb.)
            // elle "Durdur" + "Yayını Başlat" yapmaya gerek kalmadan otomatik olarak yeni
            // bağlantı beklemeye dönüyoruz.
            while (!ct.IsCancellationRequested)
            {
                SetStatus("TV bağlantısı bekleniyor... (TV'de uygulamayı aç)");

                _encoder = new StreamEncoder(_capturer.Width, _capturer.Height, fps: 60, bitrateKbps: 20000);
                _encoder.OnLog += AppendLog;
                _encoder.OnClientConnected += ep => SetStatus($"TV bağlandı: {ep}");

                try
                {
                    await _encoder.StartAndWaitForClientAsync(TcpStreamPort, ct);
                    await _encoder.RunUntilDisconnectedAsync();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppendLog($"Bağlantı hatası: {ex.Message}");
                }
                finally
                {
                    _encoder.Dispose();
                }

                AppendLog("TV bağlantısı koptu, yeni bağlantı bekleniyor...");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"HATA: {ex.Message}");
            SetStatus("Hata oluştu, durduruldu.");
            StopStreaming();
        }
    }

    private async Task CaptureLoop(CancellationToken ct)
    {
        byte[]? lastFrame = null;
        const int targetFps = 60;
        var targetFrameTime = TimeSpan.FromSeconds(1.0 / targetFps);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        while (!ct.IsCancellationRequested)
        {
            var frameStart = stopwatch.Elapsed;

            var frame = _capturer?.CaptureFrame(timeoutMs: 500);

            // DXGI'de ekranda değişiklik olmadığında AcquireNextFrame timeout olur ve null döner.
            // FFmpeg'e "-f rawvideo" ile sabit boyutlu frame'ler beslediğimiz için (sabit framerate
            // varsayımıyla), bir frame'i atlamak pipe'ın byte hizalamasını tamamen bozar ve TV
            // tarafında hep siyah ekran / bozuk görüntüyle sonuçlanır. Bu yüzden değişiklik yoksa
            // son geçerli frame'i tekrar gönderiyoruz — ekran duruyor gibi görünse de akış senkron kalır.
            if (frame is not null)
            {
                lastFrame = frame;
            }

            if (lastFrame is not null && _encoder is not null)
            {
                await _encoder.WriteFrameAsync(lastFrame, ct);
            }

            // Ekran çok hızlı değişiyorsa (AcquireNextFrame hemen dönerse) frame üretimini
            // hedef FPS'e sabitliyoruz — FFmpeg'e "-framerate 60" dediğimiz için giriş hızının
            // bu değeri aşmaması gerekiyor, aksi halde encode tarafında zamanlama bozulur.
            var elapsed = stopwatch.Elapsed - frameStart;
            var remaining = targetFrameTime - elapsed;
            if (remaining > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(remaining, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        StopStreaming();
    }

    private void StopStreaming()
    {
        _sessionCts?.Cancel();
        _encoder?.Dispose();
        _capturer?.Dispose();
        _discovery?.Dispose();

        _encoder = null;
        _capturer = null;
        _discovery = null;

        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        SetStatus("Durduruldu.");
    }

    private void SetStatus(string text)
    {
        Dispatcher.Invoke(() => StatusText.Text = text);
    }

    private void AppendLog(string line)
    {
        Dispatcher.Invoke(() =>
        {
            LogText.Text += $"[{DateTime.Now:HH:mm:ss}] {line}\n";
            LogScroll.ScrollToEnd();
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        StopStreaming();
        base.OnClosed(e);
    }
}
