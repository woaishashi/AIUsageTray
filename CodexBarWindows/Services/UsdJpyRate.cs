using System.Globalization;
using System.Text.Json;

namespace CodexBarWindows.Services;

/// <summary>
/// 1 ドルが何円か。月（UTC）が変わって最初の更新で取り直し、その月のあいだ同じ値を使う。
/// 取った値は円の単位に丸め、設定のフォルダの usdjpy.json に覚える。
/// 取れないときは前の値（無ければ Fallback）のまま、1 時間あけて取り直す。
/// </summary>
internal sealed class UsdJpyRate
{
    public const decimal Fallback = 162m;
    public const decimal Min = 50m;
    public const decimal Max = 500m;
    public const string CacheFileName = "usdjpy.json";
    // 欧州中央銀行の参考レートを返す公開の API。鍵もアカウントも要らず、こちらからは何も送らない
    public const string Endpoint = "https://api.frankfurter.dev/v1/latest?base=USD&symbols=JPY";
    public static readonly TimeSpan RetryInterval = TimeSpan.FromHours(1);

    private readonly object _gate = new();
    private string? _loadedPath;
    private string? _month;
    private decimal _value = Fallback;
    private DateTimeOffset? _failedAt;

    /// <summary>いま使う値。通信しない。</summary>
    public decimal Value
    {
        get
        {
            lock (_gate)
            {
                return _value;
            }
        }
    }

    /// <summary>覚えている値が今月のものでなければ取りに行く。失敗しても例外を出さない。</summary>
    public async Task RefreshAsync(HttpClient http, string cachePath, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var month = now.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        lock (_gate)
        {
            if (_loadedPath != cachePath)
            {
                Load(cachePath);
            }

            if (_month == month)
            {
                return;
            }

            if (_failedAt is DateTimeOffset failedAt && now >= failedAt && now - failedAt < RetryInterval)
            {
                return;
            }
        }

        decimal? fetched = null;
        try
        {
            fetched = Parse(await http.GetStringAsync(Endpoint, cancellationToken));
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // 取れなければ前の値のまま
        }

        lock (_gate)
        {
            if (fetched is not decimal value)
            {
                _failedAt = now;
                return;
            }

            _month = month;
            _value = value;
        }

        try
        {
            File.WriteAllText(cachePath, JsonSerializer.Serialize(new Dictionary<string, object> { ["month"] = month, ["rate"] = fetched.Value }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 書けなくても、動いているあいだは覚えている
        }
    }

    // 応答から円の値を取り出す。範囲の外は null。形が違えば例外（呼ぶ側が受ける）
    private static decimal? Parse(string body)
    {
        using var document = JsonDocument.Parse(body);
        return Accept(document.RootElement.GetProperty("rates").GetProperty("JPY"));
    }

    private static decimal? Accept(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDecimal(out var raw))
        {
            return null;
        }

        var rounded = Math.Round(raw, 0, MidpointRounding.AwayFromZero);
        return rounded >= Min && rounded <= Max ? rounded : null;
    }

    // 覚えたファイルを読む。無い・壊れているときは、何も覚えていない状態にする
    private void Load(string cachePath)
    {
        _loadedPath = cachePath;
        _month = null;
        _value = Fallback;
        _failedAt = null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(cachePath));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("month", out var month) && month.ValueKind == JsonValueKind.String
                && root.TryGetProperty("rate", out var rate) && Accept(rate) is decimal value)
            {
                _month = month.GetString();
                _value = value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 読めなければ取り直す
        }
    }
}
