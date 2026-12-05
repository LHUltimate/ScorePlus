using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;
using Scoreboard.Desktop;

namespace UiSmoke;

/// <summary>
/// Stage 8 through the real windows and the real link: the operations desk opens with its seven
/// pages, a score is attributed to the signed-in operator, rehearsal holds a publish, monitoring
/// lists the console and its display, and two consoles exchange a signed heartbeat and show over
/// the loopback.
/// </summary>
internal static class Stage8Smoke
{
    static void Fail(string message) => throw new Exception("FAIL: " + message);

    static void Show(Window window)
    {
        window.WindowState = WindowState.Normal;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.Topmost = false;
        window.Opacity = 0;
        App.ShowQuiet(window);
    }

    static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static T WaitFor<T>(Task<T> task)
    {
        while (!task.IsCompleted) Pump(TimeSpan.FromMilliseconds(10));
        return task.GetAwaiter().GetResult();
    }

    public static void Run()
    {
        var operationsPath = Path.Combine(Path.GetTempPath(), $"smoke-ops-{Guid.NewGuid():N}.json");
        var catalogPath = Path.Combine(Path.GetTempPath(), $"smoke-ops-scorebug-{Guid.NewGuid():N}.json");
        try
        {
            var catalog = new ScorebugCatalog(catalogPath);
            var engine = new GameEngine();
            var venue = new VenueEngine(catalog, engine);
            var store = new OperationsStore(operationsPath);
            var riley = store.AddOperator("Riley", OperatorRole.Scorekeeper, "1942");
            if (!store.SignIn(riley.Id, "1942", out var signIn)) Fail($"an operator could not sign in ({signIn})");

            var window = new OperationsWindow(catalog, engine, venue, store, "Dark", () => new[] { catalogPath });
            Show(window);
            window.UpdateLayout();
            Pump(TimeSpan.FromMilliseconds(120));
            if (window.Pages.Items.Count != 7)
                Fail($"the operations desk has {window.Pages.Items.Count} pages, not seven");
            // A tab's content is skipped by the theme pass, and an unstyled ListBox keeps the
            // system's white plate: every list in this window used to be a white block.
            var listBackground = window.OperatorList.Background as SolidColorBrush;
            if (listBackground is null || listBackground.Color.R > 0x30)
                Fail($"the operator list is painted {listBackground?.Color} instead of the dark input shade");

            engine.Score(true, 6);
            var answer = store.Audit.Answer(DateTimeOffset.Now, "score");
            if (!answer.Contains("Riley") || !answer.Contains("+6"))
                Fail($"the audit trail does not name the operator who changed the score ({answer})");

            var display = catalog.ActiveDisplay;
            var published = display.PublishedIndex;
            store.State.Rehearsal.Start("Riley");
            catalog.Rehearsal = store.State.Rehearsal;
            catalog.PublishLayout(display.Id, 0);
            if (display.PublishedIndex != published || store.State.Rehearsal.Held.Count != 1)
                Fail("rehearsal let a publish reach the audience output");

            if (window.MonitorList.Items.Count < 2)
                Fail($"monitoring listed {window.MonitorList.Items.Count} surfaces, not the console and its display");
            if (window.FailoverText.Text.Length == 0)
                Fail("the failover page has no state label");
            Console.WriteLine("PASS: the operations desk opens with seven pages, credits the score to the signed-in operator, holds a publish in rehearsal and lists the building");
            window.Close();

            Link();
        }
        finally
        {
            try { if (File.Exists(operationsPath)) File.Delete(operationsPath); } catch { }
            try { if (File.Exists(catalogPath)) File.Delete(catalogPath); } catch { }
        }
    }

    static void Link()
    {
        const string token = "smoke-token";
        var sealedShow = FailoverLink.Seal("{\"Game\":\"hidden\"}", token);
        if (sealedShow.Contains("hidden")) Fail("the sealed show still reads as plain text");
        if (!FailoverLink.TryOpen(sealedShow, token, out var opened) || !opened.Contains("hidden"))
            Fail("the sealed show does not open with the venue token");
        if (FailoverLink.TryOpen(sealedShow, "other-token", out _))
            Fail("the sealed show opened with a different token");
        const int portA = 18971;
        const int portB = 18972;
        var clusterA = new FailoverCluster();
        var clusterB = new FailoverCluster();
        var settingsA = new FailoverSettings
        {
            Enabled = true, MachineName = "SMOKE-A", Port = portA,
            PeerUrl = $"http://127.0.0.1:{portB}", Token = token, LeaseSeconds = 8
        };
        var settingsB = new FailoverSettings
        {
            Enabled = true, MachineName = "SMOKE-B", Port = portB,
            PeerUrl = $"http://127.0.0.1:{portA}", Token = token, LeaseSeconds = 8
        };
        var received = "";
        using var linkA = new FailoverLink(settingsA, clusterA, () => "{\"Game\":\"smoke\"}", _ => { });
        using var linkB = new FailoverLink(settingsB, clusterB, () => "", json => received = json);
        if (!linkA.Start(out var startA)) Fail($"the primary's link did not start ({startA})");
        if (!linkB.Start(out var startB)) Fail($"the backup's link did not start ({startB})");

        FailoverRules.Claim(clusterA, "SMOKE-A", DateTimeOffset.Now, 8);
        if (!WaitFor(linkA.SendSnapshotAsync())) Fail("the primary could not send its show to the backup");
        if (received.Length == 0) Fail("the backup received no show");

        if (!WaitFor(linkB.SendHeartbeatAsync())) Fail("the backup's heartbeat did not reach the primary");
        if (!string.Equals(clusterB.PrimaryMachine, "SMOKE-A", StringComparison.OrdinalIgnoreCase))
            Fail($"the backup did not learn who holds the lease ({clusterB.PrimaryMachine})");

        using var intruder = new HttpClient();
        var body = new StringContent("{\"Game\":\"intruder\"}", Encoding.UTF8, "application/json");
        var reply = intruder.PostAsync($"http://127.0.0.1:{portB}/failover/snapshot", body).GetAwaiter().GetResult();
        if ((int)reply.StatusCode != 403 || received.Contains("intruder"))
            Fail($"an unsigned snapshot was accepted ({(int)reply.StatusCode})");

        Console.WriteLine("PASS: two consoles exchange the show and the lease over the loopback, and an unsigned snapshot is refused");
    }
}
