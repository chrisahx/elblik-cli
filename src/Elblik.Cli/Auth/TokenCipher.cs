using System.Security.Cryptography;
using System.Text.Json;

namespace Elblik.Cli.Auth;

internal sealed record TokenPayload(string RefreshToken, string AccessToken)
{
    public override string ToString() => "[redacted token payload]";
}

internal static class TokenCipher
{
    private static ReadOnlySpan<byte> Purpose => "Elblik.Cli credentials v1"u8;

    internal static byte[] Encrypt(TokenPayload tokens, byte[] key)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(tokens);
        try
        {
            var result = new byte[29 + clear.Length];
            result[0] = 1;
            RandomNumberGenerator.Fill(result.AsSpan(1, 12));
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(
                result.AsSpan(1, 12),
                clear,
                result.AsSpan(29),
                result.AsSpan(13, 16),
                Purpose
            );
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    internal static TokenPayload Decrypt(byte[] encrypted, byte[] key)
    {
        if (encrypted.Length <= 29 || encrypted[0] != 1)
            throw new CryptographicException();
        var clear = new byte[encrypted.Length - 29];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(
                encrypted.AsSpan(1, 12),
                encrypted.AsSpan(29),
                encrypted.AsSpan(13, 16),
                clear,
                Purpose
            );
            return JsonSerializer.Deserialize<TokenPayload>(clear)
                ?? throw new CryptographicException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }
}
