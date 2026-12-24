using System.IO;
using System.Text.Json;

namespace YooseeModern.Core;

/// <summary>Preferências deste computador. A sessão da conta fica à parte, criptografada.</summary>
public sealed class AppSettings
{
    public const string DefaultTheme = "PetroleoAmbar";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string Theme { get; set; } = DefaultTheme;
    public int Layout { get; set; } = 4;
    /// <summary>Câmera de cada quadro; nulo enquanto nenhuma grade foi montada.</summary>
    public string?[]? Slots { get; set; }
    public int Selected { get; set; } = -1;
    public bool SidebarHidden { get; set; }
    public bool PauseWhenMinimized { get; set; }
    public bool LogEnabled { get; set; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YooseeModern", "settings.json");

    /// <summary>Um arquivo ausente ou danificado equivale às preferências padrão.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Perder uma preferência não deve interromper o vídeo.
        }
    }
}
