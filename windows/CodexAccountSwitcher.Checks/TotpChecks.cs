using CodexAccountSwitcher.Core;

namespace CodexAccountSwitcher.Checks;

internal static class TotpChecks
{
    public static void Run()
    {
        const string rfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        // RFC 6238 Appendix B SHA-1 values, reduced to the configured six digits.
        foreach (var (seconds, expected) in new (long, string)[] {
            (59, "287082"), (1111111109, "081804"), (1111111111, "050471"),
            (1234567890, "005924"), (2000000000, "279037"), (20000000000, "353130")
        }) {
            CheckSupport.Require(TotpGenerator.TryGenerate(rfcSecret, DateTimeOffset.FromUnixTimeSeconds(seconds), out var result)
                && result.Code == expected && result.RemainingSeconds == 30 - seconds % 30,
                "RFC SHA-1 vector and countdown must match.");
        }

        const string suppliedSecret = "ER5HB5I72UDKN4VTRQI4HOLHYS7HHEZ2";
        // Independently computed with Python base64, hmac, hashlib and struct.
        foreach (var (seconds, expected) in new (long, string)[] {
            (0, "132976"), (29, "132976"), (30, "766595"), (59, "766595"), (60, "459864"), (20000000000, "803698")
        }) {
            var now = DateTimeOffset.FromUnixTimeSeconds(seconds);
            CheckSupport.Require(TotpGenerator.TryGenerate(suppliedSecret, now, out var result) && result.Code == expected,
                "Supplied test secret must match the independent reference.");
            CheckSupport.Require(TotpGenerator.TryGenerate(suppliedSecret.ToLowerInvariant().Insert(8, " \r\n\t"), now.ToOffset(TimeSpan.FromHours(8)), out var formatted)
                && formatted == result, "Whitespace, case and timezone must not affect the code.");
        }

        var instant = DateTimeOffset.FromUnixTimeSeconds(29).AddMilliseconds(999);
        CheckSupport.Require(TotpGenerator.TryGenerate(suppliedSecret, instant, out var before) && before.RemainingSeconds == 1,
            "The final fraction of a time step must show one second remaining.");
        CheckSupport.Require(TotpGenerator.TryGenerate(suppliedSecret, instant.AddMilliseconds(1), out var after)
            && after.RemainingSeconds == 30 && after.Code != before.Code, "The exact boundary must generate the next code.");

        foreach (var padded in new[] { "MY======", "MZXQ====", "MZXW6===", "MZXW6YQ=", "MZXW6YTB", "MZXW6YTBOI======" }) {
            CheckSupport.Require(TotpGenerator.TryGenerate(padded, instant, out var value)
                && TotpGenerator.TryGenerate(padded.TrimEnd('='), instant, out var unpadded) && value == unpadded,
                "All legal Base32 terminal lengths must work with and without padding.");
        }
        foreach (var invalid in new string?[] { null, "", " \t", "=", "A", "AAA", "AAAAAA", "M1", "M0", "M8", "M!", "MZ", "MY=", "MY=======", "MY======A", "M=Y=====", "MZXW6YTB========", "密钥", "otpauth://totp/test?secret=MY" }) {
            CheckSupport.Require(!TotpGenerator.TryGenerate(invalid, instant, out var value) && value == default,
                "Invalid Base32 must fail without leaving a result.");
        }
        CheckSupport.Require(!TotpGenerator.TryGenerate(suppliedSecret, DateTimeOffset.UnixEpoch.AddTicks(-1), out _),
            "Times before the Unix epoch must be rejected.");
        Console.WriteLine("PASS: TOTP RFC vectors, supplied secret, boundaries, timezones and Base32 validation.");
    }
}
