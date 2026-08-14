using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ScreenMirrorPC;

/// <summary>
/// TV'nin ağdaki PC'yi otomatik bulabilmesi için basit bir UDP discovery servisi.
/// TV, DISCOVER_PORT'a "SCREEN_MIRROR_DISCOVER" broadcast mesajı gönderir.
/// PC bunu duyunca kendi adını ve TCP stream portunu içeren bir cevap döner.
/// Böylece kullanıcı TV tarafında IP adresi girmek zorunda kalmaz.
/// </summary>
public sealed class DiscoveryService : IDisposable
{
    private const int DiscoverPort = 50000;
    private const string DiscoverMessage = "SCREEN_MIRROR_DISCOVER";
    private const string ResponsePrefix = "SCREEN_MIRROR_HERE:";

    private readonly int _tcpStreamPort;
    private readonly string _pcName;
    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;

    public event Action<string>? OnLog;

    public DiscoveryService(int tcpStreamPort, string? pcName = null)
    {
        _tcpStreamPort = tcpStreamPort;
        _pcName = pcName ?? Environment.MachineName;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _udpClient = new UdpClient();
        _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoverPort));

        OnLog?.Invoke($"Discovery servisi başladı, UDP port {DiscoverPort} dinleniyor.");

        _ = ListenLoopAsync(_cts.Token);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await _udpClient!.ReceiveAsync(ct);
                var message = Encoding.UTF8.GetString(result.Buffer);

                if (message == DiscoverMessage)
                {
                    // Bulundum mesajını, TV'nin stream portu ve makine adı ile geri gönder
                    var response = $"{ResponsePrefix}{_pcName}:{_tcpStreamPort}";
                    var responseBytes = Encoding.UTF8.GetBytes(response);
                    await _udpClient.SendAsync(responseBytes, result.RemoteEndPoint, ct);

                    OnLog?.Invoke($"Discovery isteği alındı ({result.RemoteEndPoint}), yanıt gönderildi.");
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                OnLog?.Invoke($"Discovery hatası: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _udpClient?.Dispose();
    }
}
