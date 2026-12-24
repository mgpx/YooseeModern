using System.Text.Json;

namespace YooseeModern.Core;

public sealed record AppCredentials(string AppId, string AppToken);

public static class YooseeAppIdentity
{
    private static readonly AppCredentials EmbeddedCredentials = new(
        "adf33ae6eaa1439b48841fc330ffef11",
        "60ded395c2bdad3a2610ac6150550f551bb911eb6e6f7106c40c3bb1457bb07d");

    public static void InitializeEnvironment()
    {
        Environment.SetEnvironmentVariable("YOOSEE_APP_ID", EmbeddedCredentials.AppId, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("YOOSEE_APP_TOKEN", EmbeddedCredentials.AppToken, EnvironmentVariableTarget.Process);
    }

    public static AppCredentials Credentials
    {
        get
        {
            var appId = Environment.GetEnvironmentVariable("YOOSEE_APP_ID");
            var appToken = Environment.GetEnvironmentVariable("YOOSEE_APP_TOKEN");
            if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appToken))
                throw new InvalidOperationException(
                    "Configure as variáveis YOOSEE_APP_ID e YOOSEE_APP_TOKEN antes de iniciar o aplicativo.");

            return new AppCredentials(appId, appToken);
        }
    }
}

public sealed record YooseeSession(
    string AccessId,
    string AccessToken,
    DateTimeOffset? ExpiresAt,
    string? UserId,
    string? Nickname);

public sealed record YooseeDevice(
    string DeviceId,
    string Name,
    string? Category,
    string? Relation,
    string? OwnerId);

public sealed record QrLoginChallenge(
    string Token,
    string Topic,
    Uri QueryUri,
    DateTimeOffset ExpiresAt);

public enum QrPollStatus
{
    Pending,
    Authorized,
    Expired
}

public sealed record QrPollResult(QrPollStatus Status, YooseeSession? Session = null, string? Problem = null);

public sealed record ApiEnvelope(JsonElement Root)
{
    public JsonElement Data => Root.TryGetProperty("data", out var data) ? data : Root;

    public string? GetString(string name)
    {
        if (Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var value))
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }

        return null;
    }
}
