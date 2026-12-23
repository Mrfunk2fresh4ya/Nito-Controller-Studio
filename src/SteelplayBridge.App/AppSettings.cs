using System.IO;
using System.Text.Json;
using SteelplayBridge.Output;

namespace SteelplayBridge.App;

/// <summary>Per-user app preferences (not per-profile), stored next to the profile folder.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public VirtualPadType PadType { get; set; } = VirtualPadType.DualShock4;
    public string LastProfile { get; set; } = ProfileLibrary.DefaultName;
    /// <summary>Start the virtual controller as soon as a controller is connected (like DS4Windows).</summary>
    public bool AutoStartRemapper { get; set; }
    /// <summary>Which physical controller drives the virtual pad: Auto follows the one you last used.</summary>
    public InputPreference InputPreference { get; set; } = InputPreference.Auto;
    public bool DuplicateInputAcknowledged { get; set; }

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NitoControllerStudio", "Public", "settings.json");

    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 16 * 1024) return new();
            var value = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
            if (value is null || !Enum.IsDefined(value.PadType) || !Enum.IsDefined(value.InputPreference)
                || string.IsNullOrWhiteSpace(value.LastProfile)) return new();
            value.AutoStartRemapper &= value.DuplicateInputAcknowledged;
            return value;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }
}
