using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Lumen.Core;

public sealed class AppSettings
{
    public bool Power { get; set; } = true;
    public int Mode { get; set; } = (int)EffectMode.Rainbow;
    public int Brightness { get; set; } = 80;
    public int Speed { get; set; } = 35;
    public string Color1 { get; set; } = "#00A2FF";
    public string Color2 { get; set; } = "#FF2DAA";
    public int LedCount { get; set; } = 40;

    public bool CloseToTray { get; set; } = true;
    public bool ForceShutdown { get; set; }
    public int TimerAction { get; set; } = (int)Core.TimerAction.Shutdown;
    public int TimerMinutes { get; set; } = 60;
    public string? LastPort { get; set; }
    public bool TrayHintShown { get; set; }

    public const int MinTimerMinutes = 1;
    public const int MaxTimerMinutes = 24 * 60;

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lumen");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public EffectMode EffectMode => Modes.IsDefined(Mode) ? (EffectMode)Mode : EffectMode.Static;
    public Core.TimerAction Action => Enum.IsDefined(typeof(Core.TimerAction), TimerAction)
        ? (Core.TimerAction)TimerAction : Core.TimerAction.Shutdown;

    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            s = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath, Encoding.UTF8), Json) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Write("Settings unreadable, using defaults: " + ex.Message);
            s = new AppSettings();
        }
        s.Normalize();
        return s;
    }

    public void Normalize()
    {
        if (!Modes.IsDefined(Mode)) Mode = (int)EffectMode.Static;
        Brightness = Math.Clamp(Brightness, 0, 100);
        Speed = Math.Clamp(Speed, 0, 100);
        LedCount = Math.Clamp(LedCount, 1, 600);
        TimerMinutes = Math.Clamp(TimerMinutes, MinTimerMinutes, MaxTimerMinutes);
        if (!Enum.IsDefined(typeof(Core.TimerAction), TimerAction)) TimerAction = 0;
        Color1 = Rgb.Parse(Color1, new Rgb(0, 162, 255)).ToHex();
        Color2 = Rgb.Parse(Color2, new Rgb(255, 45, 170)).ToHex();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json), Encoding.UTF8);
            File.Move(tmp, FilePath, true);   // atomic replace: never a half-written file
        }
        catch (Exception ex)
        {
            Log.Write("Settings save failed: " + ex.Message);
        }
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.Folder);
                var path = Path.Combine(AppSettings.Folder, "lumen.log");
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 256 * 1024) info.Delete();
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never throw.
        }
    }
}
