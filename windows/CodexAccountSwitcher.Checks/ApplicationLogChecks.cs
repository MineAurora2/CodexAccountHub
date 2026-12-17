using System.Text.Json;
using CodexAccountSwitcher.Core;
using static CodexAccountSwitcher.Checks.CheckSupport;

namespace CodexAccountSwitcher.Checks;

internal static class ApplicationLogChecks
{
    internal static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "switcher-log-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var time = DateTimeOffset.UtcNow;
            var log = new ApplicationLog(root, () => time);
            log.RecordState("auto", "自动切换", "当前账号额度充足。");
            log.RecordState("auto", "自动切换", "当前账号额度充足。");
            Require(log.Read().Count == 1, "Repeated state snapshots must not spam the journal.");
            log.RecordState("auto", "自动切换", null);
            time = time.AddSeconds(1);
            log.RecordState("auto", "自动切换", "当前账号额度充足。");
            log.Add("系统通知", "无可用额度会话");
            var restored = new ApplicationLog(root);
            Require(restored.Read().Count == 3, "Messages must persist across application restarts.");
            var path = Path.Combine(root, "messages.jsonl");
            File.AppendAllText(path, "{incomplete\n");
            Require(new ApplicationLog(root).Read().Count == 3, "A damaged trailing record must not hide valid history.");
            File.AppendAllText(path, "{partial");
            var recovered = new ApplicationLog(root);
            recovered.Add("恢复", "损坏尾行后的新消息");
            Require(new ApplicationLog(root).Read().Any(entry => entry.Message == "损坏尾行后的新消息"),
                "Appending after a partial write must preserve the new message across restart.");
            var resetPath = Path.Combine(root, "auto-reset.jsonl");
            var resetRecord = JsonSerializer.Serialize(new { timestamp = time.AddSeconds(5), @event = "reset_result",
                account = "fixture@example.test", outcome = "reset" }) + "\n";
            File.WriteAllText(resetPath, resetRecord);
            var merged = restored.Read();
            Require(merged[0].Category == "自动 reset" && merged[0].Message.Contains("fixture@example.test"),
                "Reset history must merge into the same chronological view.");
            Require(File.ReadAllText(resetPath) == resetRecord, "Viewing logs must not modify reset checkpoint history.");
            var owned = new FileInfo(path).GetAccessControl();
            Require(owned.AreAccessRulesProtected, "Persisted messages must retain current-user file permissions.");
            var memory = new ApplicationLog();
            Parallel.For(0, 1200, number => memory.Add("并发", "消息 " + number));
            Require(memory.Read().Count == ApplicationLog.MaximumEntries, "Concurrent messages must be bounded without loss of journal integrity.");
            var rotation = Path.Combine(root, "rotation");
            var rotating = new ApplicationLog(rotation);
            for (var number = 0; number < 1300; number++) rotating.Add("轮转", "消息 " + number);
            var rotated = new ApplicationLog(rotation).Read();
            Require(rotated.Count == ApplicationLog.MaximumEntries && rotated.Any(entry => entry.Message == "消息 1299"),
                "Journal compaction must retain the most recent messages after restart.");
            Console.WriteLine("PASS: message persistence, duplicate-state suppression, damaged records, reset history merge, private permissions, concurrency and bounded rotation.");
        }
        finally { SecureFiles.DeleteOwnedDirectory(Path.GetTempPath(), root); }
    }
}
