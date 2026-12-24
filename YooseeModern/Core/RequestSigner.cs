using System.Security.Cryptography;
using System.Text;

namespace YooseeModern.Core;

/// <summary>
/// Assinatura das chamadas autenticadas, conforme giote_user_signature do Yoosee.exe:
/// o accessToken recebido no login traz 96 caracteres públicos seguidos de 32 dígitos
/// hexadecimais, que formam a chave HMAC e não devem ser enviados ao servidor.
/// </summary>
public static class RequestSigner
{
    private const int PublicTokenLength = 96;
    private const int KeyHexLength = 32;

    public static string PublicToken(string accessToken)
    {
        EnsureLength(accessToken);
        return accessToken[..PublicTokenLength];
    }

    public static string Sign(string accessToken, IEnumerable<KeyValuePair<string, string>> parameters)
    {
        EnsureLength(accessToken);
        byte[] key;
        try
        {
            key = Convert.FromHexString(accessToken.AsSpan(PublicTokenLength, KeyHexLength));
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("O token de sessão não contém uma chave de assinatura válida.");
        }

        var text = string.Join('\n', parameters
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}:{pair.Value}"));
        return Convert.ToBase64String(HMACSHA1.HashData(key, Encoding.UTF8.GetBytes(text)));
    }

    private static void EnsureLength(string accessToken)
    {
        if (accessToken.Length < PublicTokenLength + KeyHexLength)
            throw new InvalidOperationException(
                $"O token de sessão tem {accessToken.Length} caracteres; são necessários pelo menos {PublicTokenLength + KeyHexLength} para assinar a chamada.");
    }
}
