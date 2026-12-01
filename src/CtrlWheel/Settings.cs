using System.IO;
using System.Text.Json;

namespace CtrlWheel;

/// <summary>%APPDATA%\CtrlWheel\settings.json (flat). Edit it and run CtrlWheel.exe --reload, or use the tray menu.</summary>
internal sealed class Settings
{
    /// <summary>Off: Ctrl+V is left completely alone (the hook lets every key straight through).</summary>
    public bool On { get; set; } = true;
    /// <summary>How long V has to stay down (ms) before the wheel opens instead of a normal paste.</summary>
    public int HoldMs { get; set; } = 300;

    // Which sections the wheel may offer (each only when it fits what's on the clipboard).
    public bool Plain { get; set; } = true;
    /// <summary>As a list: one bullet per line.</summary>
    public bool List { get; set; } = true;
    /// <summary>A dropdown of the last 10 copied texts.</summary>
    public bool Recent { get; set; } = true;
    public bool Table { get; set; } = true;

    /// <summary>Section highlight, as RRGGBB. Default #314B8E.</summary>
    public string Accent { get; set; } = "314B8E";

    /// <summary>How solid the disk is, from 10 to 100. 100 is fully opaque.</summary>
    public int Opacity { get; set; } = 10;

    public byte DiskAlpha => (byte)(Math.Clamp(Opacity, 10, 100) * 255 / 100);

    /// <summary>The welcome note has been shown once.</summary>
    public bool Welcomed { get; set; }

    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CtrlWheel");
    public static string FilePath => Path.Combine(Dir, "settings.json");

    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    public static Settings Current { get; private set; } = Load();

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Clean(JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opts) ?? new());
        }
        catch (Exception ex) { Log.Write($"settings unreadable, using defaults: {ex.Message}"); }
        var fresh = new Settings();
        Save(fresh);
        return fresh;
    }

    public static void Reload() => Current = Load();

    public static void Save(Settings s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, Opts));
        }
        catch (Exception ex) { Log.Write($"couldn't save settings: {ex.Message}"); }
    }

    static Settings Clean(Settings s)
    {
        s.HoldMs = Math.Clamp(s.HoldMs, 150, 1500);
        s.Accent = AccentPaint.Normalize(s.Accent);
        s.Opacity = Math.Clamp(s.Opacity, 10, 100);
        return s;
    }
}

internal static class Log
{
    static readonly object Gate = new();

    /// <summary>Never logs clipboard contents, only what happened.</summary>
    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Settings.Dir);
                string path = Path.Combine(Settings.Dir, "CtrlWheel.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
