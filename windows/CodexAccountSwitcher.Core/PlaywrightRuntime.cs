using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace CodexAccountSwitcher.Core;

public static class PlaywrightRuntime
{
    private static readonly object Gate = new();
    private static bool initialized;

    public static void Initialize(Assembly application)
    {
        lock (Gate) {
            if (initialized) return;
            using var embedded = application.GetManifestResourceStream("PlaywrightRuntime.zip");
            if (embedded == null) return; // Development uses the NuGet output directory.
            using var payload = new MemoryStream();
            embedded.CopyTo(payload); payload.Position = 0;
            var digest = Convert.ToHexString(SHA256.HashData(payload)); payload.Position = 0;
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Codex Account Switcher Browser Runtime", digest);
            Extract(payload, root);
            Environment.SetEnvironmentVariable("PLAYWRIGHT_DRIVER_SEARCH_PATH", root);
            initialized = true;
        }
    }

    internal static void Extract(Stream payload, string root)
    {
        SecureFiles.CreatePrivateDirectory(root);
        var driverRoot = Path.Combine(root, ".playwright");
        SecureFiles.CreatePrivateDirectory(driverRoot);
        var prefix = Path.GetFullPath(driverRoot) + Path.DirectorySeparatorChar;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries) {
            var path = Path.GetFullPath(Path.Combine(driverRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.FullName.Contains(':') || (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                throw new IOException("浏览器运行时压缩包路径无效。");
            if (entry.Name.Length == 0) continue;
            SecureFiles.RejectLinks(path);
            using var bytes = new MemoryStream();
            using (var source = entry.Open()) source.CopyTo(bytes);
            var expected = bytes.ToArray();
            if (File.Exists(path)) {
                using var file = File.OpenRead(path);
                if (SHA256.HashData(file).AsSpan().SequenceEqual(SHA256.HashData(expected))) continue;
            }
            SecureFiles.CreatePrivateDirectory(Path.GetDirectoryName(path)!);
            SecureFiles.AtomicWrite(path, expected);
        }
        if (!File.Exists(Path.Combine(driverRoot, "node", "win32_x64", "node.exe")) || !File.Exists(Path.Combine(driverRoot, "package", "cli.js")))
            throw new IOException("浏览器运行时不完整。");
    }
}
