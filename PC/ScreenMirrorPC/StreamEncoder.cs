using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace ScreenMirrorPC;

/// <summary>
/// ScreenCapturer'dan gelen ham BGRA frame'lerini FFmpeg'e pipe ile besler,
/// NVENC ile H.264/MPEG-TS'e encode eder ve TCP üzerinden bağlı istemciye (TV) yayınlar.
///
/// Akış:
///   ScreenCapturer (BGRA byte[]) --stdin--> FFmpeg (NVENC encode) --stdout--> TcpClient (TV)
/// </summary>
public sealed class StreamEncoder : IDisposable
{
    private readonly int _width;
    private readonly int _height;
    private readonly int _fps;
    private readonly int _bitrateKbps;

    private Process? _ffmpegProcess;
    private TcpListener? _tcpListener;
    private TcpClient? _tcpClient;
    private NetworkStream? _networkStream;
    private CancellationTokenSource? _cts;
    private Task? _copyTask;

    public event Action<string>? OnLog;
    public event Action<string>? OnClientConnected;

    public StreamEncoder(int width, int height, int fps = 60, int bitrateKbps = 20000)
    {
        _width = width;
        _height = height;
        _fps = fps;
        _bitrateKbps = bitrateKbps;
    }

    /// <summary>
    /// Belirtilen portta TCP dinlemeye başlar. TV bağlandığında FFmpeg'i başlatır.
    /// Bu metod TV bağlanana kadar bloklar; ayrı bir Task üzerinde çağrılmalı.
    /// </summary>
    public async Task StartAndWaitForClientAsync(int tcpPort, CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        _tcpListener = new TcpListener(IPAddress.Any, tcpPort);
        _tcpListener.Start();
        OnLog?.Invoke($"TCP dinleniyor: port {tcpPort}. TV bağlantısı bekleniyor...");

        _tcpClient = await _tcpListener.AcceptTcpClientAsync(_cts.Token);
        _tcpClient.NoDelay = true; // Nagle algoritmasını kapat, gecikmeyi azalt
        OnClientConnected?.Invoke(_tcpClient.Client.RemoteEndPoint?.ToString() ?? "bilinmeyen");
        OnLog?.Invoke("TV bağlandı, yayın başlıyor.");

        // DİKKAT: networkStream'i burada "using" ile açmıyoruz — metod return ettiğinde
        // otomatik dispose edilip veri akışını daha başlamadan keserdi. Stream, StreamEncoder
        // nesnesi Dispose edilene (yayın durdurulana) kadar sınıf alanı olarak açık kalmalı.
        _networkStream = _tcpClient.GetStream();

        StartFfmpegProcess();

        // FFmpeg'in stdout çıktısını (MPEG-TS paketleri) doğrudan TV'nin TCP soketine kopyala.
        // Bu task, StreamEncoder Dispose edilene ya da bağlantı kopana kadar arka planda sürer.
        _copyTask = _ffmpegProcess!.StandardOutput.BaseStream.CopyToAsync(_networkStream, 81920, _cts.Token)
            .ContinueWith(t =>
            {
                if (t.Exception is not null)
                {
                    OnLog?.Invoke($"Yayın akışı sonlandı: {t.Exception.GetBaseException().Message}");
                }
            }, TaskScheduler.Default);
    }

    /// <summary>
    /// TV bağlantısı kopana (ya da harici olarak iptal edilene) kadar bekler.
    /// StartAndWaitForClientAsync tamamlandıktan sonra çağrılmalı.
    /// </summary>
    public async Task RunUntilDisconnectedAsync()
    {
        if (_copyTask is not null)
        {
            await _copyTask;
        }
    }

    private void StartFfmpegProcess()
    {
        var ffmpegPath = FFmpegBootstrapper.GetFfmpegExePath();

        // -f rawvideo bgra: ScreenCapturer'ın ürettiği ham format
        // -c:v h264_nvenc: NVIDIA donanım encoder (düşük CPU kullanımı, düşük gecikme)
        // -preset p1 -tune ll: NVENC'in en düşük gecikme preset'i (ll = low latency)
        // -bf 0: B-frame kapalı (gecikmeyi artıran en büyük etken)
        // -g: GOP boyutu = fps (saniyede 1 keyframe, TV bağlantı toparlamasını hızlandırır)
        // -f mpegts: MPEG-TS konteyner, ExoPlayer tarafından native destekleniyor, stream'e uygun
        var args = string.Join(" ", new[]
        {
            "-loglevel info",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-video_size {_width}x{_height}",
            $"-framerate {_fps}",
            "-i pipe:0",
            "-c:v h264_nvenc",
            "-preset p1",
            "-tune ll",
            "-rc cbr",
            $"-b:v {_bitrateKbps}k",
            $"-maxrate {_bitrateKbps}k",
            $"-bufsize {_bitrateKbps / 2}k",
            "-bf 0",
            "-g " + _fps,
            "-pix_fmt yuv420p",
            "-f mpegts",
            // resend_headers + pat_pmt_at_frames: PAT/PMT tablolarını periyodik olarak
            // stream içine gömer. Aksi halde bu tablolar sadece akışın en başında bir kez
            // gönderilir; ExoPlayer (TV) TCP bağlantısını PC'nin FFmpeg'i başlatmasından
            // milisaniyeler sonra kurduğu için bu ilk paketleri kaçırabilir ve formatı hiç
            // tanıyamadan bağlantıyı kapatır — TV'de sürekli siyah ekranın asıl sebeplerinden biri budur.
            "-mpegts_flags +resend_headers+pat_pmt_at_frames",
            "-flush_packets 1",
            "-muxdelay 0",
            "-muxpreload 0",
            "pipe:1"
        });

        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = args,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        _ffmpegProcess = new Process { StartInfo = psi };
        _ffmpegProcess.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                OnLog?.Invoke($"[ffmpeg] {e.Data}");
        };

        _ffmpegProcess.Start();
        _ffmpegProcess.BeginErrorReadLine();
    }

    /// <summary>
    /// ScreenCapturer'dan gelen tek bir BGRA frame'i FFmpeg'in stdin'ine yazar.
    /// StartAndWaitForClientAsync tamamlanıp FFmpeg başladıktan sonra çağrılmalı.
    /// </summary>
    public async Task WriteFrameAsync(byte[] bgraFrame, CancellationToken ct)
    {
        if (_ffmpegProcess is null || _ffmpegProcess.HasExited)
            return;

        try
        {
            await _ffmpegProcess.StandardInput.BaseStream.WriteAsync(bgraFrame, ct);
        }
        catch (IOException)
        {
            // FFmpeg kapandıysa (TV bağlantısı koptuysa) sessizce yut, üst katman yeniden bağlanmayı yönetir.
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try
        {
            if (_ffmpegProcess is { HasExited: false })
            {
                _ffmpegProcess.StandardInput.BaseStream.Close();
                _ffmpegProcess.WaitForExit(2000);
                if (!_ffmpegProcess.HasExited)
                    _ffmpegProcess.Kill();
            }
        }
        catch { /* kapanış sırasında oluşabilecek hatalar kritik değil */ }

        _ffmpegProcess?.Dispose();
        _networkStream?.Dispose();
        _tcpClient?.Dispose();
        _tcpListener?.Stop();
    }
}
