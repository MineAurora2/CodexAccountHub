namespace CodexAccountSwitcher.Checks;

internal static class CheckSupport
{
    public const string CrossLangPublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE98Eu5+u7ppwGBs4epvyjXNmXfDv+aWkwIvoOl/fg6vDTgzaB7lTcTpielAviGyZW0cfkTf9cbN3KEpDU9vYO0A==";
    public const string CrossLangManifestJson = """
        {
          "version": "0.2.1",
          "tag": "v0.2.1",
          "url": "https://github.com/MineAurora2/CodexAccountHub/releases/download/v0.2.1/CodexAccountHub-windows-x64.exe",
          "size": 123456,
          "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "releaseNotesUrl": "https://github.com/MineAurora2/CodexAccountHub/releases/tag/v0.2.1",
          "signature": "eJB8Bz/O72Q+crZdw7VgiBh8xW2oqCrwUW1tSn+Q2nqT0IG+nv8mGodWfVYXg9Mh2bahJnj3uF4yeeNYDbU1lg=="
        }
        """;

    public static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void RequireThrows<TException>(Action action, string message) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException(message);
    }

    public static async Task UntilAsync(Func<bool> condition, int timeoutSeconds = 10, int pollMilliseconds = 50)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        while (!condition()) await Task.Delay(pollMilliseconds, timeout.Token);
    }
}
