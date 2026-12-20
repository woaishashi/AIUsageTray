using System.IO.Ports;
using Microsoft.Win32;
using CodexBarWindows.Providers;

namespace CodexBarWindows.Services;

/// <summary>
/// USB でつないだ残量計（Arduino UNO＋丸型LCD）へ、最新の残量を送り続ける。
/// 残量計がつながっていなければ何もしない。抜き差しされたら次の周期でつなぎ直す。
/// </summary>
internal sealed class DeviceGaugeLink : IDisposable
{
    /// <summary>ポート名を固定したいときの環境変数（例: COM8）。未設定なら Arduino を自動で探す。</summary>
    private const string PortEnvironmentVariable = "AIUSAGETRAY_GAUGE_PORT";

    // 残量計は 3 分更新が無いと「NO PC」と表示する。リセットまでの分も進むので、取得の合間にも送り直す
    private static readonly TimeSpan SendInterval = TimeSpan.FromSeconds(30);

    // ポートを開いた直後に UNO が再起動することがある。起動して受け取れるようになるまで待つ
    private static readonly TimeSpan BootWait = TimeSpan.FromSeconds(3);

    private static readonly string[] ArduinoUsbIdPrefixes = ["VID_2341", "VID_2A03"];

    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Task _loop;
    private IReadOnlyList<ProviderSnapshot>? _snapshots;
    private SerialPort? _port;
    private bool _disposed;

    public DeviceGaugeLink()
    {
        _loop = Task.Run(RunAsync);
    }

    public void Update(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _snapshots = snapshots;
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
    }

    private async Task RunAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(SendInterval, token);

                IReadOnlyList<ProviderSnapshot>? snapshots;
                lock (_gate)
                {
                    snapshots = _snapshots;
                }

                if (snapshots is not null)
                {
                    await SendAsync(GaugeLine.Build(snapshots, DateTimeOffset.Now), token);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // 抜かれた、ほかのソフトが使用中、など。閉じておき、次の周期でつなぎ直す
                ClosePort();
            }
        }

        ClosePort();
    }

    private async Task SendAsync(string line, CancellationToken token)
    {
        if (_port is null)
        {
            var portName = FindPortName();
            if (portName is null)
            {
                return;
            }

            var port = new SerialPort(portName, 115200)
            {
                NewLine = "\n",
                WriteTimeout = 2000,
                DtrEnable = false,
                RtsEnable = false
            };
            port.Open();
            _port = port;
            await Task.Delay(BootWait, token);
        }

        _port.DiscardInBuffer();
        _port.WriteLine(line);
    }

    private void ClosePort()
    {
        var port = _port;
        _port = null;
        try
        {
            port?.Dispose();
        }
        catch (IOException)
        {
            // 抜かれた後の後始末で出る例外は無視してよい
        }
    }

    internal static string? FindPortName()
    {
        var present = SerialPort.GetPortNames();

        var configured = Environment.GetEnvironmentVariable(PortEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return present.FirstOrDefault(name => name.Equals(configured.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        // USB の機器一覧から Arduino（純正の USB ID）を探し、割り当てられた COM ポート名を得る
        using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb is null)
        {
            return null;
        }

        foreach (var deviceId in usb.GetSubKeyNames())
        {
            if (!ArduinoUsbIdPrefixes.Any(prefix => deviceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            using var device = usb.OpenSubKey(deviceId);
            if (device is null)
            {
                continue;
            }

            foreach (var instance in device.GetSubKeyNames())
            {
                using var parameters = device.OpenSubKey(instance + @"\Device Parameters");
                if (parameters?.GetValue("PortName") is string portName
                    && present.Contains(portName, StringComparer.OrdinalIgnoreCase))
                {
                    return portName;
                }
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // 終了時の取り消しによる例外は無視してよい
        }

        ClosePort();
        _stop.Dispose();
        _wake.Dispose();
    }
}
