using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace CodexAccountSwitcher.Core;

public readonly record struct TotpResult(string Code, int RemainingSeconds);

/// <summary>Offline six-digit, SHA-1 TOTP with a 30-second time step (RFC 6238).</summary>
public static class TotpGenerator
{
    public static bool TryGenerate(string? secret, DateTimeOffset time, out TotpResult result)
    {
        result = default;
        var seconds = time.ToUnixTimeSeconds();
        if (seconds < 0 || string.IsNullOrWhiteSpace(secret)) return false;
        // Accept formatted Base32, but require canonical lengths, padding and trailing bits.
        var normalized = new string(secret.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        var length = normalized.IndexOf('=');
        if (length < 0) length = normalized.Length;
        var remainder = length % 8;
        if (length == 0 || remainder is 1 or 3 or 6) return false;
        if (length != normalized.Length &&
            (normalized.Length % 8 != 0 || normalized.Length - length != (8 - remainder) % 8 ||
             normalized.AsSpan(length).ContainsAnyExcept('='))) return false;

        var key = new byte[length * 5 / 8];
        try {
            var buffer = 0;
            var bits = 0;
            var index = 0;
            for (var i = 0; i < length; i++) {
                var c = normalized[i];
                var value = c is >= 'A' and <= 'Z' ? c - 'A' : c is >= '2' and <= '7' ? c - '2' + 26 : -1;
                if (value < 0) return false;
                buffer = (buffer << 5) | value;
                bits += 5;
                if (bits >= 8) {
                    bits -= 8;
                    key[index++] = (byte)(buffer >> bits);
                    buffer &= (1 << bits) - 1;
                }
            }
            if (buffer != 0) return false;
            Span<byte> counter = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(counter, seconds / 30);
            Span<byte> hash = stackalloc byte[20];
            HMACSHA1.HashData(key, counter, hash);
            var offset = hash[^1] & 0x0f;
            var binary = BinaryPrimitives.ReadInt32BigEndian(hash.Slice(offset, 4)) & 0x7fffffff;
            result = new((binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture), 30 - (int)(seconds % 30));
            CryptographicOperations.ZeroMemory(hash);
            return true;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
