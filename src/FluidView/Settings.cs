using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace FluidView;

/// <summary>
/// User preferences, saved as JSON in %APPDATA%\FluidView\settings.json.
/// "Start with Windows" is not stored here: it is the Run entry in the registry itself.
/// </summary>
internal sealed class Settings
{
    /// <summary>0 = long swipe needed, 1 = short swipe opens everything.</summary>
    public double Sensitivity { get; set; } = 0.5;

    /// <summary>Multiplies the speed of every spring: 0.6 (calmer) to 1.6 (snappier).</summary>
    public double AnimationSpeed { get; set; } = 1.0;

    /// <summary>Show the title of the window under the mouse.</summary>
    public bool HoverTitles { get; set; } = true;

    /// <summary>Fraction of the pad's height that opens the view completely (0.55 .. 0.25).</summary>
    [JsonIgnore] public double Travel => 0.55 - 0.30 * Math.Clamp(Sensitivity, 0, 1);

    [JsonIgnore] public double Speed => Math.Clamp(AnimationSpeed, 0.6, 1.6);

    public static Settings Current { get; private set; } = Load();

    public static event Action? Changed;

    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FluidView");
    private static string FilePath => Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* unreadable file: start from the defaults */ }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { /* settings still apply for this session */ }
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ start with Windows

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("FluidView") is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("FluidView", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("FluidView", throwOnMissingValue: false);
        }
    }

    // ------------------------------------------------------------ Windows' own 3-finger gesture

    /// <summary>
    /// True when Windows still uses three-finger swipes itself (Task View etc.): it then fights
    /// with FluidView over the same gesture. Settings > Touchpad > Three-finger gestures > Swipes: Nothing
    /// stores ThreeFingerSlideEnabled = 0.
    /// </summary>
    public static bool WindowsGestureConflicts
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad");
            return key?.GetValue("ThreeFingerSlideEnabled") is not int v || v != 0;
        }
    }
}
