using System;
using System.IO;
using System.Text.Json;

namespace MelvorModLoader;

/// <summary>
/// Shared UI language for the loader and every mod. Chinese by default; the player can switch to
/// English with the language button. The choice is kept in mods\lang.json so it survives a restart.
/// Every mod links against the loader, so all of them read the same setting and update together.
/// </summary>
public static class L10n
{
    static bool s_chinese = true;
    static string FilePath => Path.Combine(Bootstrap.ModsDir, "lang.json");

    public static bool Chinese => s_chinese;
    public static string Code => s_chinese ? "zh" : "en";
    /// <summary>Raised on the main thread after the language changes; windows rebuild their text.</summary>
    public static event Action? Changed;

    internal static void Init()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                if (doc.RootElement.TryGetProperty("lang", out System.Text.Json.JsonElement v))
                    s_chinese = (v.GetString() ?? "zh") != "en";
            }
        }
        catch { }
    }

    public static void SetChinese(bool value)
    {
        if (s_chinese == value) return;
        s_chinese = value;
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(new { lang = Code })); }
        catch (Exception e) { Log.Write("lang.json could not be saved: " + e.Message); }
        try { Changed?.Invoke(); }
        catch (Exception e) { Log.Write("L10n Changed handler: " + e.Message); }
    }

    public static void Toggle() => SetChinese(!s_chinese);

    /// <summary>Pick the Chinese or English wording of a string.</summary>
    public static string T(string zh, string en) => s_chinese ? zh : en;
}
