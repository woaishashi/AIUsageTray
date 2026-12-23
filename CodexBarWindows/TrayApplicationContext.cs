using System.Diagnostics;
using CodexBarWindows.Providers;
using CodexBarWindows.Services;

namespace CodexBarWindows;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _showStatusItem;
    private readonly ToolStripMenuItem _refreshItem;
    private readonly ToolStripMenuItem _providersItem;
    private readonly ToolStripMenuItem _openConfigFolderItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly StatusForm _statusForm;
    private readonly ProviderCoordinator _providerCoordinator;
    private readonly ConfigLocator _configLocator;
    private readonly DeviceGaugeLink _gaugeLink = new();
    private System.Windows.Forms.Timer? _autoRefreshTimer;
    private System.Windows.Forms.Timer? _resetNotificationTimer;
    private readonly Dictionary<string, DateTimeOffset> _notifiedResetKeys = new(StringComparer.Ordinal);
    private CancellationTokenSource? _refreshCancellation;
    private IReadOnlyList<ProviderSnapshot> _snapshots = Array.Empty<ProviderSnapshot>();
    private Icon? _trayIcon;
    private bool _isRefreshing;
    private readonly RobotUsageStore _robotStore;
    private readonly RobotUsageListener? _robotListener;
    private readonly RobotUsageProvider? _robotProvider;
    private readonly SynchronizationContext? _ui;
    private bool _exiting;
    private int _robotUpdateQueued;

    public TrayApplicationContext()
    {
        _configLocator = new ConfigLocator();
        var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        _robotStore = new RobotUsageStore(RobotUsageStore.DefaultPath);
        var providers = BuildProviders(_configLocator, httpClient, _robotStore);
        _robotProvider = providers.OfType<RobotUsageProvider>().FirstOrDefault();
        _providerCoordinator = new ProviderCoordinator(providers);

        _showStatusItem = new ToolStripMenuItem(UiText.ShowStatus, null, (_, _) => ShowStatusWindow());
        _refreshItem = new ToolStripMenuItem(UiText.Refresh, null, (_, _) => _ = RefreshProvidersAsync());
        _providersItem = new ToolStripMenuItem(UiText.ProviderStatus);
        _openConfigFolderItem = new ToolStripMenuItem(UiText.OpenConfigFolder, null, (_, _) => OpenConfigFolder());
        _exitItem = new ToolStripMenuItem(UiText.Exit, null, (_, _) => ExitApplication());

        _menu = new ContextMenuStrip();
        _menu.Items.Add(_showStatusItem);
        _menu.Items.Add(_refreshItem);
        _menu.Items.Add(_providersItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_openConfigFolderItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _ui = SynchronizationContext.Current;
        if (_robotProvider is not null)
        {
            _robotListener = new RobotUsageListener(_robotStore);
            if (_ui is { } ui)
            {
                // 電文が続けて来ても、画面の作り直しは 1 本にまとめる
                _robotListener.Changed += () =>
                {
                    if (Interlocked.Exchange(ref _robotUpdateQueued, 1) == 0)
                    {
                        ui.Post(_ => OnRobotUsageChanged(), null);
                    }
                };
            }
        }

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _menu,
            Text = "AIUsageTray - " + UiText.Starting,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                ShowStatusWindow();
            }
        };
        _notifyIcon.DoubleClick += (_, _) => ShowStatusWindow();

        _statusForm = new StatusForm(
            () => _ = RefreshProvidersAsync(),
            OpenConfigFolder,
            ExitApplication);

        _snapshots = providers
            .Select(provider => ProviderSnapshot.Pending(provider.Id, provider.DisplayName))
            .ToArray();

        SetTrayIcon(_snapshots);
        UpdateProvidersMenu(_snapshots);
        _statusForm.SetSnapshots(_snapshots, UiText.FetchingProviders);

        var startupTimer = new System.Windows.Forms.Timer
        {
            Interval = 300
        };
        startupTimer.Tick += (_, _) =>
        {
            startupTimer.Stop();
            startupTimer.Dispose();
            ShowStatusWindow();
        };
        startupTimer.Start();

        _autoRefreshTimer = new System.Windows.Forms.Timer
        {
            Interval = 5 * 60 * 1000
        };
        _autoRefreshTimer.Tick += (_, _) => _ = RefreshProvidersAsync();
        _autoRefreshTimer.Start();

        _resetNotificationTimer = new System.Windows.Forms.Timer
        {
            Interval = 30 * 1000
        };
        _resetNotificationTimer.Tick += (_, _) => CheckResetNotifications();
        _resetNotificationTimer.Start();

        _ = RefreshProvidersAsync();
    }

    internal static IReadOnlyList<IUsageProvider> BuildProviders(ConfigLocator configLocator, HttpClient httpClient, RobotUsageStore robotStore)
    {
        var resolved = configLocator.Resolve();

        bool IsEnabled(string id, bool defaultValue)
        {
            return resolved.Config?.GetProvider(id)?.Enabled ?? defaultValue;
        }

        // Codex は 2026-12-21 に外した。ChatGPT と枠が統合され、ローカルの記録では正しい値が取れないため。
        var providers = new List<IUsageProvider>();
        if (IsEnabled("claude", true))
        {
            providers.Add(new ClaudeUsageProvider(httpClient));
        }

        if (IsEnabled("openai", true))
        {
            providers.Add(new OpenAIUsageProvider(configLocator, httpClient));
        }

        if (IsEnabled("robot", true))
        {
            providers.Add(new RobotUsageProvider(configLocator, httpClient, robotStore));
        }

        if (providers.Count == 0)
        {
            providers.Add(new ClaudeUsageProvider(httpClient));
        }

        return providers;
    }

    private async Task RefreshProvidersAsync()
    {
        if (_isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        _refreshCancellation?.Cancel();
        _refreshCancellation?.Dispose();
        _refreshCancellation = new CancellationTokenSource();

        _refreshItem.Enabled = false;
        _refreshItem.Text = UiText.Refreshing;
        SetTrayText("AIUsageTray - " + UiText.Refreshing);
        _statusForm.SetSnapshots(_snapshots, UiText.Refreshing);

        try
        {
            _snapshots = WithCurrentRobot(await _providerCoordinator.RefreshAllAsync(_refreshCancellation.Token));
            UpdateProvidersMenu(_snapshots);
            SetTrayIcon(_snapshots);
            UpdateTrayText(_snapshots);
            _statusForm.SetSnapshots(_snapshots, UiText.Refreshed);
            _gaugeLink.Update(_snapshots);
            CheckResetNotifications();
        }
        catch (OperationCanceledException)
        {
            SetTrayText("AIUsageTray - " + UiText.RefreshCanceled);
            _statusForm.SetSnapshots(_snapshots, UiText.RefreshCanceled);
        }
        finally
        {
            _refreshItem.Text = UiText.Refresh;
            _refreshItem.Enabled = true;
            _isRefreshing = false;
        }
    }

    private void UpdateProvidersMenu(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        _providersItem.DropDownItems.Clear();

        foreach (var snapshot in snapshots)
        {
            var providerItem = new ToolStripMenuItem(FormatProviderLine(snapshot))
            {
                ToolTipText = snapshot.Details
            };

            if (snapshot.Windows.Count == 0)
            {
                providerItem.DropDownItems.Add(new ToolStripMenuItem(UiText.NoUsageWindows)
                {
                    Enabled = false
                });
            }
            else
            {
                foreach (var window in snapshot.Windows)
                {
                    providerItem.DropDownItems.Add(new ToolStripMenuItem(FormatUsageWindow(window))
                    {
                        Enabled = false
                    });
                }
            }

            providerItem.DropDownItems.Add(new ToolStripSeparator());
            providerItem.DropDownItems.Add(new ToolStripMenuItem($"{UiText.UpdatedAt}: {snapshot.RefreshedAt.LocalDateTime:g}")
            {
                Enabled = false
            });

            _providersItem.DropDownItems.Add(providerItem);
        }
    }

    private void UpdateTrayText(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        var ok = snapshots.Count(snapshot => snapshot.Status == ProviderStatus.Available);
        var warnings = snapshots.Count(snapshot => snapshot.Status == ProviderStatus.Warning);
        var errors = snapshots.Count(snapshot => snapshot.Status == ProviderStatus.Error);
        var unavailable = snapshots.Count(snapshot => snapshot.Status == ProviderStatus.Unavailable);

        SetTrayText($"AIUsageTray - {UiText.Normal} {ok}, {UiText.Warning} {warnings}, {UiText.NotConfigured} {unavailable}, {UiText.Error} {errors}");
    }

    private void OpenConfigFolder()
    {
        try
        {
            var resolved = _configLocator.EnsureScaffold();

            // 関連付けに依存すると「何も起きない」ように見えることがあるため、
            // エクスプローラーで設定フォルダーを開いて config.json を選択状態にする
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{resolved.ConfigPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                SecretSafeText.ForDisplay(ex.Message),
                "AIUsageTray",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    // 機体から数字が届いたとき。通信はせず、ロボットの snapshot だけ作り直す
    private void OnRobotUsageChanged()
    {
        Interlocked.Exchange(ref _robotUpdateQueued, 0);
        if (_exiting || _statusForm.IsDisposed || _robotProvider is null)
        {
            return;
        }

        _snapshots = WithCurrentRobot(_snapshots);
        UpdateProvidersMenu(_snapshots);
        _statusForm.SetSnapshots(_snapshots, UiText.Refreshed);
    }

    // ロボットの 1 件を、いま手元にある数字で作り直す。
    // 取得（ほかの提供元の通信）を待つ間に届いた機体の数字を、古い結果で上書きしないため
    private IReadOnlyList<ProviderSnapshot> WithCurrentRobot(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        if (_robotProvider is null)
        {
            return snapshots;
        }

        var robot = _robotProvider.Current(DateTimeOffset.Now);
        return snapshots.Select(s => s.ProviderId == RobotUsageProvider.ProviderId ? robot : s).ToArray();
    }

    private void ExitApplication()
    {
        _exiting = true;
        _robotListener?.Dispose();
        _robotStore.Flush();
        _autoRefreshTimer?.Stop();
        _autoRefreshTimer?.Dispose();
        _resetNotificationTimer?.Stop();
        _resetNotificationTimer?.Dispose();
        _refreshCancellation?.Cancel();
        _gaugeLink.Dispose();
        _statusForm.AllowClose();
        _statusForm.Dispose();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon?.Dispose();
        _menu.Dispose();
        ExitThread();
    }

    private void ShowStatusWindow()
    {
        _statusForm.ShowStatus();
    }

    private void CheckResetNotifications()
    {
        var now = DateTimeOffset.Now;

        foreach (var snapshot in _snapshots)
        {
            foreach (var window in snapshot.Windows)
            {
                if (window.ResetsAt is null)
                {
                    continue;
                }

                var resetAt = window.ResetsAt.Value;
                if (resetAt > now || resetAt < now.AddMinutes(-2))
                {
                    continue;
                }

                var key = $"{snapshot.ProviderId}|{window.Kind}|{window.Name}|{resetAt.UtcDateTime:O}";
                if (_notifiedResetKeys.ContainsKey(key))
                {
                    continue;
                }

                _notifiedResetKeys[key] = resetAt;
                _notifyIcon.ShowBalloonTip(
                    10_000,
                    "AIUsageTray",
                    $"{snapshot.DisplayName} {window.Name} {UiText.ResetCompleted}",
                    ToolTipIcon.Info);

                _ = RefreshProvidersAsync();
            }
        }

        foreach (var key in _notifiedResetKeys
                     .Where(item => item.Value < now.AddDays(-1))
                     .Select(item => item.Key)
                     .ToArray())
        {
            _notifiedResetKeys.Remove(key);
        }
    }

    private void SetTrayIcon(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        var oldIcon = _trayIcon;
        // 通知領域のアイコンの棒は増やさない。ロボットは除く
        _trayIcon = TrayIconRenderer.Create(snapshots.Where(s => s.ProviderId != RobotUsageProvider.ProviderId).ToArray());
        _notifyIcon.Icon = _trayIcon;
        oldIcon?.Dispose();
    }

    private void SetTrayText(string text)
    {
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    private static string FormatProviderLine(ProviderSnapshot snapshot)
    {
        return $"{StatusLabel(snapshot.Status)} {snapshot.DisplayName}: {snapshot.Summary}";
    }

    internal static string FormatUsageWindow(UsageWindow window)
    {
        var line = window.Value is null
            ? $"{window.Name}: {window.Summary}"
            : $"{window.Name}: {window.Value} · {window.Summary}";
        return window.ResetsAt is null
            ? line
            : $"{line}; {UiText.Reset} {window.ResetsAt.Value.LocalDateTime:g}";
    }

    private static string StatusLabel(ProviderStatus status)
    {
        return status switch
        {
            ProviderStatus.Available => "[" + UiText.Normal + "]",
            ProviderStatus.Warning => "[" + UiText.Warning + "]",
            ProviderStatus.Unavailable => "[" + UiText.NotConfigured + "]",
            ProviderStatus.Error => "[" + UiText.Error + "]",
            _ => "[" + UiText.Checking + "]"
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _autoRefreshTimer?.Dispose();
            _resetNotificationTimer?.Dispose();
            _refreshCancellation?.Cancel();
            _refreshCancellation?.Dispose();
            _gaugeLink.Dispose();
            _robotListener?.Dispose();
            // 「終了」を通らない終わり方でも、書かずにおいた分を書く（2 回呼んでも害はない）
            _robotStore.Flush();
            _statusForm.AllowClose();
            _statusForm.Dispose();
            _notifyIcon.Dispose();
            _trayIcon?.Dispose();
            _menu.Dispose();
        }

        base.Dispose(disposing);
    }
}
