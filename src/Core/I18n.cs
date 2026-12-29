using System.Globalization;
using System.Text.Json;

namespace Orchestrator.Core;

/// <summary>One UI language per desktop process. A missing translation falls back to its Turkish key.</summary>
public static class I18n
{
    public sealed record Pack(string Name, Dictionary<string, string> Messages);
    static readonly Dictionary<string, Pack> Packs = Load();
    static volatile string current = "en";

    static Dictionary<string, Pack> Load()
    {
        var packs = new Dictionary<string, Pack> { ["tr"] = new("Türkçe", []) };
        var dir = Path.Combine(AppContext.BaseDirectory, "locales");
        if (!Directory.Exists(dir)) return packs;
        foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var code = Path.GetFileNameWithoutExtension(path);
                if (!System.Text.RegularExpressions.Regex.IsMatch(code, @"^[a-z]{2,3}(-[A-Za-z0-9]{2,8})*$")) continue;
                _ = CultureInfo.GetCultureInfo(code);
                if (Json.Read<Pack>(File.ReadAllText(path)) is { Name.Length: > 0, Messages: not null } pack)
                    packs[code] = pack;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or CultureNotFoundException)
            {
                System.Diagnostics.Trace.TraceWarning("Skipping {0}: {1}", path, e.Message);
            }
        }
        return packs;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern ushort GetUserDefaultUILanguage();

    public static string Select(string code)
    {
        if (string.IsNullOrEmpty(code))
        {
            var culture = CultureInfo.CurrentUICulture;
            if (OperatingSystem.IsWindows())
            {
                try { culture = CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()); }
                catch (CultureNotFoundException) { culture = CultureInfo.CurrentUICulture; }
            }
            code = culture.Name;
        }
        while (!string.IsNullOrEmpty(code))
        {
            if (Packs.ContainsKey(code)) return current = code;
            var dash = code.LastIndexOf('-');
            if (dash < 0) break;
            code = code[..dash];
        }
        return current = "en";
    }
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(current);
    public static string T(string key, params object?[] args)
    {
        var code = current;
        var text = Packs.GetValueOrDefault(code)?.Messages.GetValueOrDefault(key);
        if (string.IsNullOrWhiteSpace(text)) text = key;
        if (args.Length == 0) return text;
        try { return string.Format(CultureInfo.GetCultureInfo(code), text, args); }
        catch (FormatException) { return string.Format(CultureInfo.InvariantCulture, key, args); }
    }

    public static string ClientScript()
    {
        var code = current;
        var languages = Packs.OrderBy(p => p.Value.Name, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value.Name);
        return "window.localeData = " + JsonSerializer.Serialize(new { code, languages, messages = Packs.GetValueOrDefault(code)?.Messages ?? [] }) + ";";
    }
}
