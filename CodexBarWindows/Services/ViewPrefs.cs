namespace CodexBarWindows.Services;

/// <summary>画面の表示の好み（いまは縮小表示に Codex を出すかだけ）を、利用者ごとに覚えておく。</summary>
internal static class ViewPrefs
{
    public static string FilePath { get; set; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageTray", "view.txt");

    public static bool LoadShowCodex()
    {
        try
        {
            return File.Exists(FilePath) && File.ReadAllLines(FilePath).Any(line => line.Trim() == "show-codex=1");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void SaveShowCodex(bool show)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, show ? "show-codex=1\n" : "show-codex=0\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 覚えられなくても表示は続ける。
        }
    }
}
