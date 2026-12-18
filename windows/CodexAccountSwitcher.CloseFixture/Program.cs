using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "launch.json"), System.Text.Json.JsonSerializer.Serialize(new {
            args, proxy = Environment.GetEnvironmentVariable("HTTPS_PROXY")
        }));
        if (args.Contains("--worker"))
        {
            if (args.Contains("--parent")) StartWorker("--worker");
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, $"child-{Environment.ProcessId}.ready"), "ready");
            Thread.Sleep(Timeout.Infinite);
            return;
        }
        var mode = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mode.txt"));
        if (mode == "delayed") Thread.Sleep(1500);
        if (mode == "tree") StartWorker("--worker --parent");
        if (mode == "headless")
        {
            Record("ready");
            Thread.Sleep(Timeout.Infinite);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new DesktopFixture(mode));
    }

    private static void StartWorker(string arguments)
    {
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "codex.exe"), arguments)
            { UseShellExecute = false, CreateNoWindow = true });
    }

    private static void Record(string action) => File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "events.txt"), action + "\n");

    private sealed class DesktopFixture : Form
    {
        private readonly string mode;
        private System.Windows.Forms.Timer? hideTimer;
        private System.Windows.Forms.Timer? contentTimer;
        protected override bool ShowWithoutActivation => true;

        public DesktopFixture(string mode)
        {
            this.mode = mode;
            Text = "Codex process termination test fixture";
            ClientSize = new Size(360, 90);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            if (mode == "minimized") WindowState = FormWindowState.Minimized;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Record("ready");
            if (mode == "loaded-interface") {
                contentTimer = new System.Windows.Forms.Timer { Interval = 5000 };
                contentTimer.Tick += (_, _) => {
                    contentTimer.Stop();
                    Controls.Add(new TextBox { Left = 12, Top = 12, Width = 200, AccessibleName = "Message" });
                    Controls.Add(new Button { Left = 225, Top = 12, Text = "Send" });
                    Record("content-ready");
                };
                contentTimer.Start();
            }
            if (mode == "transient") {
                hideTimer = new System.Windows.Forms.Timer { Interval = 250 };
                hideTimer.Tick += (_, _) => { hideTimer.Stop(); Hide(); };
                hideTimer.Start();
            }
            if (mode == "unresponsive") Thread.Sleep(Timeout.Infinite);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            e.Cancel = true;
            Hide();
            Record("hidden");
            base.OnFormClosing(e);
        }
    }
}
