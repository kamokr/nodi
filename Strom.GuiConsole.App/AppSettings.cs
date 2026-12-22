using System.Text.Json;

namespace Strom.GuiConsole.App;

/// <summary>What the console remembers between runs: the address of the last server and the last login. Never a password or a token.</summary>
internal sealed record AppSettings(string? Address, string? Login)
{
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StromConsole", "settings.json");

    /// <summary>What was saved, or nothing if nothing was, or it cannot be read.</summary>
    public static AppSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(null, null);
        }
    }

    /// <summary>Saves it. A failure only means that the next run does not remember it.</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
