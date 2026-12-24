using System.Collections;
using System.Resources;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using YooseeModern.Core;

namespace YooseeModern;

/// <summary>Troca as cores do aplicativo. Os temas são os arquivos da pasta Themes.</summary>
public static class ThemeManager
{
    private const string Folder = "themes/";

    public static string Current { get; private set; } = AppSettings.DefaultTheme;

    /// <summary>Lista os temas compilados no aplicativo, com o nome de exibição de cada um.</summary>
    public static IReadOnlyList<(string Id, string Name)> List()
    {
        var assembly = typeof(ThemeManager).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetName().Name + ".g.resources")!;
        using var reader = new ResourceReader(stream);
        return reader.Cast<DictionaryEntry>()
            .Select(entry => (string)entry.Key)
            .Where(key => key.StartsWith(Folder, StringComparison.Ordinal) && key.EndsWith(".baml", StringComparison.Ordinal))
            .Select(key => key[Folder.Length..^".baml".Length])
            .Select(id => (id, (string)Load(id)["ThemeName"]))
            .OrderBy(theme => theme.Item2, StringComparer.CurrentCulture)
            .ToArray();
    }

    public static void Apply(string id)
    {
        ResourceDictionary theme;
        try
        {
            theme = Load(id);
        }
        catch (System.IO.IOException)
        {
            // O tema salvo não existe mais nesta versão.
            id = AppSettings.DefaultTheme;
            theme = Load(id);
        }
        Application.Current.Resources.MergedDictionaries[0] = theme;
        Current = id;
        foreach (Window window in Application.Current.Windows)
            PaintTitleBar(window);
    }

    /// <summary>No Windows 11, a barra de título acompanha a cor do tema.</summary>
    public static void PaintTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || window.TryFindResource("Background") is not SolidColorBrush { Color: var color })
            return;
        var dark = 1;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        var caption = color.R | color.G << 8 | color.B << 16;
        DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
    }

    private static ResourceDictionary Load(string id) =>
        new() { Source = new Uri($"pack://application:,,,/{Folder}{id.ToLowerInvariant()}.xaml") };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
