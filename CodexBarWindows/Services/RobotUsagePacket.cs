using System.Text.Json;

namespace CodexBarWindows.Services;

/// <summary>機体が UDP で送ってくる、今月の使用量の電文。1 つの電文が 1 つの JSON。</summary>
internal sealed record RobotUsagePacket(string DeviceId, string Provider, int Month, double MonthYen, long? MonthInputTokens, long? MonthOutputTokens)
{
    public const int MaxBytes = 512;

    private const long MaxTokens = 1_000_000_000_000;
    private const double MaxYen = 1_000_000;

    /// <summary>決まりに合う電文だけ true。外れたら false で、packet は null。例外は外へ出さない。</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out RobotUsagePacket? packet)
    {
        packet = null;
        if (data.Length is < 1 or > MaxBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(data.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1)
            {
                return false;
            }

            if (!root.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() != "robot-usage")
            {
                return false;
            }

            if (!root.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String || !IsValidId(idElement.GetString()))
            {
                return false;
            }

            if (!root.TryGetProperty("provider", out var providerElement) || providerElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var provider = providerElement.GetString();
            if (provider is not ("gemini" or "openai"))
            {
                return false;
            }

            if (!root.TryGetProperty("month", out var monthElement) || monthElement.ValueKind != JsonValueKind.Number
                || !monthElement.TryGetInt32(out var month) || month < 200001 || month > 209912 || month % 100 is < 1 or > 12)
            {
                return false;
            }

            if (!root.TryGetProperty("month_yen", out var yenElement) || yenElement.ValueKind != JsonValueKind.Number
                || !yenElement.TryGetDouble(out var yen) || !double.IsFinite(yen) || yen < 0 || yen > MaxYen)
            {
                return false;
            }

            if (!TryGetOptionalTokens(root, "month_in", out var tokensIn) || !TryGetOptionalTokens(root, "month_out", out var tokensOut))
            {
                return false;
            }

            packet = new RobotUsagePacket(idElement.GetString()!, provider, month, yen, tokensIn, tokensOut);
            return true;
        }
        catch (Exception)
        {
            packet = null;
            return false;
        }
    }

    // 半角の英数字と _ - だけ。char.IsLetterOrDigit は全角も通すので使わない
    private static bool IsValidId(string? id)
    {
        if (id is null || id.Length is < 1 or > 16)
        {
            return false;
        }

        foreach (var c in id)
        {
            var ok = c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    // 無ければ null で通る。あるなら 0 以上 10 の 12 乗以下の整数だけ
    private static bool TryGetOptionalTokens(JsonElement root, string name, out long? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var number) || number < 0 || number > MaxTokens)
        {
            return false;
        }

        value = number;
        return true;
    }
}
