namespace YooseeModern;

/// <summary>Versão mostrada na tela; o número vem de Version, no YooseeModern.csproj.</summary>
internal static class AppVersion
{
    public static string Text { get; } = typeof(AppVersion).Assembly.GetName().Version?.ToString(3) ?? "";
}
