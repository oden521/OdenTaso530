using System.IO;
using System.Text.Json;

namespace OdenEditor;

internal sealed record VoiceEnginePreferences(string? Executable = null, bool AutoStart = false, int Port = 50021)
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdenEditor", "voicevox.json");

    public static VoiceEnginePreferences Load()
    {
        try
        {
            if (File.Exists(SettingsPath) && JsonSerializer.Deserialize<VoiceEnginePreferences>(File.ReadAllText(SettingsPath))
                is { Port: > 0 and <= 65535 } preferences)
                return preferences;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        string temp = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, SettingsPath, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
