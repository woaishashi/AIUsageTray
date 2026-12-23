using System.Net;
using System.Net.Sockets;

namespace CodexBarWindows.Services;

/// <summary>
/// 機体（CoreS3）が LAN へ送る今月の合計（UDP）を受け、RobotUsageStore へ入れる。
/// ポートを開けなくても例外は出さず、IsListening が false になるだけ。
/// </summary>
internal sealed class RobotUsageListener : IDisposable
{
    public const int DefaultPort = 47811;

    private readonly RobotUsageStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly CancellationTokenSource _stop = new();
    private readonly UdpClient? _client;
    private readonly Task? _loop;
    private bool _disposed;

    public RobotUsageListener(RobotUsageStore store, int port = DefaultPort, Func<DateTimeOffset>? clock = null)
    {
        _store = store;
        _clock = clock ?? (() => DateTimeOffset.Now);

        UdpClient? client = null;
        try
        {
            // new UdpClient(port) は作った時点で開くので使わない。ほかのソフトと共有せず、専有で開く
            client = new UdpClient(AddressFamily.InterNetwork);
            client.Client.ExclusiveAddressUse = true;
            client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            BoundPort = ((IPEndPoint)client.Client.LocalEndPoint!).Port;
            IsListening = true;
            _client = client;
        }
        catch (Exception)
        {
            client?.Dispose();
            BoundPort = 0;
            IsListening = false;
            _client = null;
        }

        if (_client is not null)
        {
            _loop = Task.Run(RunAsync);
        }
    }

    /// <summary>ポートを開けたか。</summary>
    public bool IsListening { get; }

    /// <summary>実際に開いたポート。開けなければ 0。</summary>
    public int BoundPort { get; }

    /// <summary>store の表示の数字が変わったとき。受信のスレッドから呼ぶ。</summary>
    public event Action? Changed;

    private async Task RunAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var received = await _client!.ReceiveAsync(token);
                if (!RobotUsagePacket.TryParse(received.Buffer, out var packet) || packet is null)
                {
                    continue;
                }

                if (_store.Apply(packet, _clock()))
                {
                    try
                    {
                        Changed?.Invoke();
                    }
                    catch (Exception)
                    {
                        // 呼ぶ側の例外で受信の輪を止めない
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception)
            {
                // 受信の例外で輪を止めるのは Dispose のときだけ。続けざまに失敗しても空回りしないよう少し待つ
                try
                {
                    await Task.Delay(100, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        _client?.Dispose();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // 終了時の取り消しによる例外は無視してよい
        }

        _stop.Dispose();
    }
}
