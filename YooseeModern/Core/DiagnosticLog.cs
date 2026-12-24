using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace YooseeModern.Core;

/// <summary>
/// Log opcional em arquivo. Valores registrados com <see cref="Protect"/>, endereços com
/// parâmetros e sequências com aparência de token ou identificador são omitidos.
/// </summary>
public sealed partial class DiagnosticLog(string folder)
{
    private const string Omitted = "[omitido]";
    private readonly object _lock = new();
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YooseeModern", "logs");

    public string Folder { get; } = folder;

    public bool Enabled { get; set; }

    public void Protect(params string?[] secrets)
    {
        lock (_lock)
        {
            foreach (var secret in secrets)
                if (secret is { Length: >= 4 })
                    _secrets.Add(secret);
        }
    }

    public void Write(string message)
    {
        if (!Enabled)
            return;

        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var now = DateTimeOffset.Now;
                File.AppendAllText(Path.Combine(Folder, $"yoosee-{now:yyyy-MM-dd}.log"),
                    $"{now:HH:mm:ss.fff} {Redact(message)}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // O diagnóstico nunca deve interromper o aplicativo.
            }
        }
    }

    public void WriteException(string stage, Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            Write($"{stage}: {current.GetType().Name}: {current.Message}");
    }

    private string Redact(string text)
    {
        foreach (var secret in _secrets.OrderByDescending(value => value.Length))
            text = text.Replace(secret, Omitted, StringComparison.Ordinal);
        text = QueryPattern().Replace(text, "$1?" + Omitted);
        text = TokenPattern().Replace(text, Omitted);
        return text.ReplaceLineEndings(" ");
    }

    [GeneratedRegex(@"(https?://[^\s?]+)\?\S+")]
    private static partial Regex QueryPattern();

    // Sequências longas que contêm dígito, ou números longos como IDs de conta e de câmera.
    [GeneratedRegex(@"(?=[A-Za-z+=_-]*\d)[A-Za-z0-9+=_-]{16,}|\d{7,}")]
    private static partial Regex TokenPattern();
}
