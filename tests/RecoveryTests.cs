using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using ForHonorQuickActions;

internal static class RecoveryTests
{
    private sealed class FakeTarget : ProcessTarget
    {
        public bool Alive = true;
        public bool Denied;
        public int Kills;
        public Action OnKill;
        public override bool IsAlive() { return Alive; }
        public override void TryKill() { Kills++; TerminationAttempted = true; TerminationAccepted = !Denied; Error = Denied ? 5 : 0; if (OnKill != null) OnKill(); }
    }
    private static int passed;
    private static void Check(bool value, string name) { if (!value) throw new Exception(name); passed++; Console.WriteLine("PASS " + name); }
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--probe-only")
        { Console.WriteLine("Read-only EAC state: " + EacStatus.Read()); Console.WriteLine("Native For Honor presence: " + ProcessActions.ForHonorPresence()); return 0; }
        var fixture = args[0]; var output = args[1]; Directory.CreateDirectory(output);
        IncidentReporting.ReportsFolder = Path.Combine(output, "fixture-reports");
        try
        {
            PipelineUnitTests();
            var denied = new FakeTarget { Pid = 1, Created = 1, Name = "forhonor", Denied = true };
            using (var simulated = ProcessStopper.StopCore(() => new[] { denied }, 50, 5))
                Check(!simulated.Succeeded && simulated.Targets[0].Error == 5 && simulated.ElapsedMilliseconds < 150, "simulated access denied is bounded and retained");
            var pending = new FakeTarget { Pid = 2, Created = 1, Name = "forhonor" };
            using (var simulated = ProcessStopper.StopCore(() => new[] { pending }, 50, 5))
                Check(!simulated.Succeeded && simulated.Targets[0].Error == 0, "accepted termination without exit remains failure");
            using (var first = Process.Start(new ProcessStartInfo(fixture) { WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false }))
            using (var second = Process.Start(new ProcessStartInfo(fixture) { WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false }))
            {
                Thread.Sleep(200);
                using (var result = ProcessStopper.Stop(new[] { "fhqa-test-fixture" }, 6000, 750))
                {
                    Check(result.Succeeded && result.Targets.Count == 2, "two exact targets terminate");
                    Check(result.Targets.All(t => t.Created > 0 && t.Path != null), "identity and executable captured");
                    Check(result.ElapsedMilliseconds < 6200, "global termination budget");
                }
            }
            using (var live = Process.Start(new ProcessStartInfo(fixture) { WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false }))
            {
                try
                {
                    Thread.Sleep(100);
                    var identity = ProcessTarget.Capture(Process.GetProcessById(live.Id));
                    using (identity)
                    {
                        var request = new RecoveryRequest { Targets = new[] { new RecoveryIdentity { Pid = identity.Pid, Created = identity.Created + 1, Path = identity.Path } } };
                        var response = RecoveryHelper.Recover(request);
                        Check(response.Outcome == "failed" && response.Steps[0].Stage == "validation", "PID reuse or creation mismatch fails closed");
                        live.Refresh(); Check(!live.HasExited, "validation failure leaves process alive");
                        request.Targets[0].Created = identity.Created;
                        response = RecoveryHelper.Recover(request);
                        Check(response.Outcome == "failed", "non-ForHonor executable rejected without mutation");
                        request.Targets[0].Path = null;
                        Check(RecoveryHelper.Recover(request).Outcome == "failed", "unavailable identity fails closed");
                        using (var mismatch = ProcessTarget.Capture(live.Id, "fhqa-test-fixture"))
                        {
                            mismatch.Created++; mismatch.TryKill(); live.Refresh();
                            Check(!live.HasExited && mismatch.TerminationAttempted && !mismatch.TerminationAccepted, "native creation mismatch cannot terminate reused identity");
                        }
                        using (var mismatch = ProcessTarget.Capture(live.Id, "fhqa-test-fixture"))
                        {
                            mismatch.Path += ".different"; mismatch.TryKill(); live.Refresh();
                            Check(!live.HasExited && mismatch.Error == 13 && !mismatch.TerminationAccepted, "native executable mismatch fails closed");
                        }
                        live.Kill(); live.WaitForExit();
                        Check(!identity.IsAlive(), "retained handle observes spontaneous exit");
                    }
                }
                finally { if (!live.HasExited) live.Kill(); }
            }
            Check(RecoveryHelper.RunCommand(new[] { "--recovery-helper" }) == 2, "malformed helper arguments rejected");
            for (int i = 0; i < 250; i++) IncidentReporting.Record("termination", "survived", i, 5, 6000);
            var incident = IncidentReporting.Create("Restart", "Steam", "failed");
            var json = IncidentReporting.Serialize(incident);
            File.WriteAllText(Path.Combine(output, "pipeline-report.json"), json);
            Check(incident.Events.Count <= 200 && System.Text.Encoding.UTF8.GetByteCount(json) <= 32768, "bounded timeline and report");
            Check(!json.Contains(Environment.UserName) && !json.Contains(Environment.MachineName) && !json.Contains("Path") && !json.Contains("CommandLine"), "report has no identifying paths or machine fields");
            Check(IncidentReporting.Configured, "verified production endpoint is configured");
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new MainForm())
            {
                form.GetType().GetField("accountStore", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form,
                    new AccountStore(Path.Combine(output, "recovery-account-vault-" + Guid.NewGuid().ToString("N"))));
                form.SuppressBackgroundRefresh = true;
                form.Show(); Application.DoEvents();
                Render(form, Path.Combine(output, "quick-actions.png"));
                Invoke(form, "ShowRecovery", MainForm.ActionKind.Restart, false); Application.DoEvents();
                var panel = (Panel)Field(form, "recoveryPanel");
                Check(form.ClientSize == new Size(430, 345) && panel.Visible, "recovery uses same window size");
                Check(panel.Controls.OfType<Button>().Select(b => b.Text).SequenceEqual(new[] { "Try as administrator", "Cancel" }), "consent controls and order");
                Render(form, Path.Combine(output, "recovery-consent.png"));
                Invoke(form, "LeaveRecovery"); Check(!(bool)Field(form, "recoveryVisible"), "cancel returns to Quick Actions");
                var leftover = new FakeTarget { Pid = 999, Created = 1, Name = "forhonor" };
                var unresolved = new StopResult(); unresolved.Targets.Add(leftover);
                form.GetType().GetField("unresolved", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, unresolved);
                form.RecoveryRunner = targets => System.Threading.Tasks.Task.FromResult(new RecoveryResponse { Outcome = "cancelled" });
                Invoke(form, "ShowRecovery", MainForm.ActionKind.Restart, false);
                ((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().PerformClick(); Application.DoEvents();
                Check(!(bool)Field(form, "recoveryVisible") && (bool)InvokeResult(form, "HasUnresolvedGame"), "UAC cancellation preserves unresolved target without relaunch");
                form.RecoveryRunner = targets => System.Threading.Tasks.Task.FromResult(new RecoveryResponse { Outcome = "helper-timeout" });
                Invoke(form, "ShowRecovery", MainForm.ActionKind.Restart, false);
                ((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().PerformClick(); Application.DoEvents();
                Check((bool)Field(form, "recoveryVisible") && ((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().Text == "Send report", "helper timeout enters failure view without relaunch");
                Invoke(form, "LeaveRecovery");
                form.RecoveryRunner = targets => { leftover.Alive = false; return System.Threading.Tasks.Task.FromResult(new RecoveryResponse { Outcome = "success" }); };
                Invoke(form, "ShowRecovery", MainForm.ActionKind.Close, false);
                ((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().PerformClick(); Application.DoEvents();
                Check(!(bool)Field(form, "recoveryVisible") && Field(form, "unresolved") == null, "successful administrator Close verifies exit and never relaunches");
                leftover.Alive = true; unresolved = new StopResult(); unresolved.Targets.Add(leftover);
                form.GetType().GetField("unresolved", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, unresolved);
                Invoke(form, "RunActionAsync", MainForm.ActionKind.Restart); Application.DoEvents();
                Check((bool)Field(form, "recoveryVisible") && (MainForm.ActionKind)Field(form, "recoveryAction") == MainForm.ActionKind.Restart, "main restart routes retained target to recovery");
                Invoke(form, "LeaveRecovery");
                form.GetType().GetField("gameIsRunning", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, true);
                Invoke(form, "UpdateTrayMenu");
                // Invoke the click event: a hidden ContextMenuStrip intentionally suppresses PerformClick.
                typeof(ToolStripItem).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Field(form, "trayGameRestartItem"), new object[] { EventArgs.Empty }); Application.DoEvents();
                Check((bool)Field(form, "recoveryVisible"), "tray restart shares recovery pipeline");
                Invoke(form, "LeaveRecovery");
                form.GetType().GetField("gameIsRunning", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, true);
                Invoke(form, "RunOverlayAction", MainForm.ActionKind.CleanRestart); Application.DoEvents();
                Check((bool)Field(form, "recoveryVisible") && (MainForm.ActionKind)Field(form, "recoveryAction") == MainForm.ActionKind.CleanRestart, "overlay Clean Restart shares recovery pipeline");
                Invoke(form, "LeaveRecovery"); Invoke(form, "ClearUnresolved");
                PipelineFormTests(form, output);
                form.GetType().GetField("incident", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, incident);
                Invoke(form, "ShowRecovery", MainForm.ActionKind.Restart, true); Application.DoEvents();
                panel = (Panel)Field(form, "recoveryPanel");
                Check(panel.Controls.OfType<Button>().Select(b => b.Text).SequenceEqual(new[] { "Send report", "View report", "Back" }), "failure controls and order");
                Check(panel.Controls.OfType<Button>().First().Enabled, "reporting enabled after live backend verification");
                Render(form, Path.Combine(output, "recovery-failure.png"));
                Invoke(form, "ShowReportPreview"); Application.DoEvents();
                Check(panel.Controls.OfType<TextBox>().Single().ReadOnly, "sanitized report preview is read only");
                Render(form, Path.Combine(output, "report-preview.png"));
                if (args.Length > 2)
                {
                    var liveReport = RecoveryHelper.Json.Deserialize<IncidentReport>(File.ReadAllText(args[2]));
                    form.GetType().GetField("incident", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, liveReport);
                    Invoke(form, "ShowRecovery", MainForm.ActionKind.Restart, true);
                    ((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().PerformClick();
                    var wait = Stopwatch.StartNew();
                    while (Field(form, "issueUrl") == null && wait.ElapsedMilliseconds < 22000) { Application.DoEvents(); Thread.Sleep(25); }
                    Check((string)Field(form, "issueUrl") == "https://github.com/j117mw3/ForHonorQuickActions/issues/1", "live desktop Send report returns existing synthetic issue");
                    Render(form, Path.Combine(output, "report-sent.png"));
                }
            }
            File.WriteAllText(Path.Combine(output, "pipeline-report.json"), IncidentReporting.Serialize(IncidentReporting.Create("Restart", "Automatic", "failed")));
            Console.WriteLine("Passed " + passed + " checks."); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
    private static void PipelineUnitTests()
    {
        var order = new List<string>();
        var target = new FakeTarget { Pid = 10, Created = 1, Name = "forhonor" };
        target.OnKill = () => { order.Add("kill"); target.Alive = false; };
        using (var result = ProcessStopper.StopCore(() => { order.Add("scan"); return target.Alive ? new[] { target } : new FakeTarget[0]; }, 200, 0))
            Check(result.Succeeded && target.Kills == 1 && order.Take(2).SequenceEqual(new[] { "scan", "kill" }) && result.ElapsedMilliseconds < 150,
                "termination immediately follows capture and Close completes early");
        target = new FakeTarget { Pid = 10, Created = 1, Name = "forhonor" };
        using (var result = ProcessStopper.StopCore(() => new[] { target }, 60, 0))
            Check(!result.Succeeded && target.Kills == 1 && target.TerminationAccepted, "accepted but incomplete termination is never retried");
        foreach (int replacementPid in new[] { 10, 11 })
        {
            target = new FakeTarget { Pid = 10, Created = 1, Name = "forhonor" };
            target.OnKill = () => target.Alive = false;
            var replacement = new FakeTarget { Pid = replacementPid, Created = 2, Name = "forhonor" };
            int scans = 0;
            using (var result = ProcessStopper.StopCore(() => ++scans == 1 ? new[] { target } : new[] { replacement }, 200, 0))
                Check(result.NewProcessDetected && !result.Succeeded && replacement.Kills == 0, "new or reused PID cancels without terminating replacement " + replacementPid);
        }
        using (var result = ProcessStopper.StopCore(() => new FakeTarget[0], 1200, 750))
            Check(result.Succeeded && result.ElapsedMilliseconds >= 750 && result.ElapsedMilliseconds < 1200, "restart retains 750 ms verified absence check");
        var unavailable = new StopResult(); unavailable.EnumerationErrors.Add(5);
        using (var result = ProcessStopper.StopCore(() => new FakeTarget[0], 200, 0, unavailable))
            Check(!result.Succeeded, "unavailable enumeration cannot establish absence");
        Check(System.Threading.Tasks.Task.Run(async delegate
        {
            int polls = 0;
            var result = await CleanupGate.WaitAsync(() => ++polls == 1 ? CleanupState.Pending : CleanupState.Ready, 500, 5);
            return result == CleanupState.Ready && polls == 2;
        }).GetAwaiter().GetResult(), "pending cleanup launches as soon as transition clears");
        Check(System.Threading.Tasks.Task.Run(() => CleanupGate.WaitAsync(() => CleanupState.Pending, 40, 5)).GetAwaiter().GetResult() == CleanupState.Pending, "pending cleanup has bounded timeout");
        Check(System.Threading.Tasks.Task.Run(() => CleanupGate.WaitAsync(() => CleanupState.Unavailable, 40, 5)).GetAwaiter().GetResult() == CleanupState.Unavailable, "unavailable cleanup fails closed");
        Check(System.Threading.Tasks.Task.Run(() => CleanupGate.WaitAsync(() => { Thread.Sleep(80); return CleanupState.Ready; }, 20, 5)).GetAwaiter().GetResult() == CleanupState.Unavailable, "slow native probe is bounded without mutation");
        Check(System.Threading.Tasks.Task.Run(() => CleanupGate.VerifyAbsenceAsync(() => (bool?)null, 10)).GetAwaiter().GetResult() == false, "unknown presence cannot pass absence gate");
        Check(System.Threading.Tasks.Task.Run(() => CleanupGate.VerifyAbsenceAsync(() => (bool?)true, 10)).GetAwaiter().GetResult() == false, "new instance cannot pass absence gate");
        var coordinator = new ActionCoordinator();
        Check(coordinator.TryBegin(false) && !coordinator.TryBegin(false), "one coordinator rejects overlapping actions");
        coordinator.IsBusy = false;
        Check(System.Threading.Tasks.Task.Run(async delegate
        {
            var observation = coordinator.ObserveLaunchAsync(() => false, 40, 5);
            bool blocked = !coordinator.TryBegin(true);
            bool confirmed = await observation;
            return blocked && !confirmed && !coordinator.LaunchOutstanding;
        }).GetAwaiter().GetResult(), "outstanding launch blocks duplicates and times out without zombie classification");
        using (var first = new ApplicationInstance("-test-" + Process.GetCurrentProcess().Id))
        using (var second = new ApplicationInstance("-test-" + Process.GetCurrentProcess().Id))
            Check(first.IsPrimary && !second.IsPrimary && first.ActivationRequested(), "second application instance signals primary instead of starting another UI");
    }

    private static void PipelineFormTests(MainForm form, string output)
    {
        System.Threading.SynchronizationContext.SetSynchronizationContext(new FixtureContext(form));
        var calls = new List<string>();
        bool gameAlive = true;
        form.GameExists = () => gameAlive;
        form.LaunchObserved = () => true;
        form.CleanupProbe = () => { calls.Add("cleanup"); return CleanupState.Ready; };
        form.CleanupRunner = probe => CleanupGate.WaitAsync(probe, 40, 5);
        form.TargetFinder = platform => new GameLaunchTarget(platform, "Test fixture", "not-launched", "", "");
        form.LaunchSender = target => calls.Add("launch");
        form.StopRunner = (names, quiet) =>
        {
            calls.Add(names.Contains("forhonor") ? "game" : "ubisoft");
            gameAlive = false;
            return System.Threading.Tasks.Task.FromResult(new StopResult { VerifiedAbsent = true });
        };
        RunAndPump(form, MainForm.ActionKind.Close);
        Check(calls.SequenceEqual(new[] { "game" }), "Close immediately terminates with no cleanup probe or confirmation");
        calls.Clear(); gameAlive = true;
        RunAndPump(form, MainForm.ActionKind.CloseBoth);
        Check(calls.SequenceEqual(new[] { "game", "ubisoft" }), "Stop both verifies game exit before stopping Ubisoft and never relaunches or touches EAC");
        calls.Clear(); gameAlive = true;
        var normalStop = form.StopRunner;
        form.StopRunner = (names, quiet) =>
        { calls.Add(names.Contains("forhonor") ? "game" : "ubisoft"); return System.Threading.Tasks.Task.FromResult(new StopResult()); };
        RunAndPump(form, MainForm.ActionKind.CloseBoth);
        Check(calls.SequenceEqual(new[] { "game" }), "failed game stop leaves Ubisoft untouched");
        form.StopRunner = normalStop;
        calls.Clear(); gameAlive = true;
        typeof(ToolStripItem).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Field(form, "trayStopBothItem"), new object[] { EventArgs.Empty });
        PumpUntil(() => !((ActionCoordinator)Field(form, "coordinator")).IsBusy);
        Check(calls.SequenceEqual(new[] { "game", "ubisoft" }), "tray stop-both item uses the same ordered stop pipeline");
        calls.Clear(); gameAlive = true;
        var deniedStop = new FakeTarget { Pid = 199, Created = 1, Name = "forhonor", Error = 5, Denied = true };
        var retained = new StopResult(); retained.Targets.Add(deniedStop);
        form.GetType().GetField("unresolved", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, retained);
        form.RecoveryRunner = targets =>
        { deniedStop.Alive = false; gameAlive = false; return System.Threading.Tasks.Task.FromResult(new RecoveryResponse { Outcome = "success" }); };
        Invoke(form, "ShowRecovery", MainForm.ActionKind.CloseBoth, false);
        ((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().PerformClick();
        PumpUntil(() => !((ActionCoordinator)Field(form, "coordinator")).IsBusy);
        Check(calls.SequenceEqual(new[] { "ubisoft" }), "successful administrator stop-both recovery stops Ubisoft without reopening the game");
        calls.Clear(); gameAlive = true;
        RunAndPump(form, MainForm.ActionKind.CleanRestart);
        PumpUntil(() => calls.Contains("launch"));
        PumpUntil(() => !((ActionCoordinator)Field(form, "coordinator")).LaunchOutstanding);
        Check(calls.SequenceEqual(new[] { "game", "ubisoft", "cleanup", "launch" }), "Clean Restart exits game before Ubisoft then checks cleanup and launches once");
        calls.Clear(); gameAlive = true;
        RunAndPump(form, MainForm.ActionKind.Restart);
        PumpUntil(() => calls.Contains("launch"));
        PumpUntil(() => !((ActionCoordinator)Field(form, "coordinator")).LaunchOutstanding);
        Check(calls.SequenceEqual(new[] { "game", "cleanup", "launch" }), "ordinary restart preserves Ubisoft and EAC");
        calls.Clear(); gameAlive = true;
        form.GetType().GetField("gameIsRunning", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, true);
        typeof(ToolStripItem).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Field(form, "trayGameToggleItem"), new object[] { EventArgs.Empty });
        Check(calls.SequenceEqual(new[] { "game" }), "tray Close shares instant single-request pipeline");
        calls.Clear(); gameAlive = true;
        form.GetType().GetField("gameIsRunning", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, true);
        SynchronizationContext.SetSynchronizationContext(new FixtureContext(form));
        Invoke(form, "RunOverlayAction", MainForm.ActionKind.Restart);
        PumpUntil(() => calls.Contains("launch") && !((ActionCoordinator)Field(form, "coordinator")).IsBusy && !((ActionCoordinator)Field(form, "coordinator")).LaunchOutstanding);
        Check(calls.SequenceEqual(new[] { "game", "cleanup", "launch" }), "overlay Restart shares ordered single-launch pipeline");
        calls.Clear(); gameAlive = true;
        RunAndPump(form, MainForm.ActionKind.UbisoftRestart);
        RunAndPump(form, MainForm.ActionKind.UbisoftToggle);
        Check(calls.Count == 0, "standalone Ubisoft controls refuse disruption while game exists");
        gameAlive = false; calls.Clear();
        form.CleanupProbe = () => CleanupState.Unavailable;
        RunAndPump(form, MainForm.ActionKind.Open);
        PumpUntil(() => (bool)Field(form, "recoveryVisible"));
        var panel = (Panel)Field(form, "recoveryPanel");
        Check(!calls.Contains("launch") && panel.Controls.OfType<Button>().Select(b => b.Text).SequenceEqual(new[] { "Retry checks", "View report", "Back" }), "unavailable cleanup blocks launch with in-window retry and report");
        Render(form, Path.Combine(output, "cleanup-paused.png"));
        Invoke(form, "ShowReportPreview");
        panel.Controls.OfType<Button>().Last().PerformClick();
        Check(((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().Text == "Retry checks", "cleanup preview returns to cleanup view");
        Invoke(form, "LeaveRecovery");
        form.CleanupProbe = () => CleanupState.Pending;
        RunAndPump(form, MainForm.ActionKind.Open);
        PumpUntil(() => (bool)Field(form, "recoveryVisible"));
        Check(!calls.Contains("launch"), "pending cleanup timeout never launches another game");
        Invoke(form, "LeaveRecovery");
        form.CleanupProbe = () => CleanupState.Ready;
        form.StopRunner = (names, quiet) => System.Threading.Tasks.Task.FromResult(new StopResult { NewProcessDetected = true });
        calls.Clear(); RunAndPump(form, MainForm.ActionKind.Restart);
        Check(!calls.Contains("launch") && !(bool)Field(form, "recoveryVisible"), "replacement process cancels restart without zombie claim");
        var survivor = new FakeTarget { Pid = 99, Created = 1, Name = "forhonor", TerminationAccepted = true };
        form.StopRunner = (names, quiet) => { var r = new StopResult(); r.Targets.Add(survivor); return System.Threading.Tasks.Task.FromResult(r); };
        RunAndPump(form, MainForm.ActionKind.Restart);
        Check(((Panel)Field(form, "recoveryPanel")).Controls.OfType<Button>().First().Text == "Send report" && !calls.Contains("launch"), "accepted termination without exit skips elevation and never relaunches");
        Invoke(form, "LeaveRecovery"); Invoke(form, "ClearUnresolved");
        form.LaunchObserved = () => false;
        calls.Clear(); RunAndPump(form, MainForm.ActionKind.Open);
        PumpUntil(() => calls.Contains("launch"));
        RunAndPump(form, MainForm.ActionKind.Open);
        Check(calls.Count(c => c == "launch") == 1, "second Open cannot duplicate pending launch");
        RunAndPump(form, MainForm.ActionKind.UbisoftRestart);
        Check(calls.Count(c => c == "launch") == 1, "Ubisoft restart cannot disrupt an outstanding game launch");
        ((ActionCoordinator)Field(form, "coordinator")).CancelLaunch();
        form.GameExists = ProcessActions.IsForHonorRunning;
    }
    private sealed class FixtureContext : SynchronizationContext
    {
        private readonly Control control;
        public FixtureContext(Control control) { this.control = control; }
        public override SynchronizationContext CreateCopy() { return this; }
        public override void Post(SendOrPostCallback callback, object state)
        {
            control.BeginInvoke(new Action(delegate
            {
                var previous = Current; SetSynchronizationContext(this);
                try { callback(state); } finally { SetSynchronizationContext(previous); }
            }));
        }
    }
    private static void RunAndPump(MainForm form, MainForm.ActionKind action)
    {
        SynchronizationContext.SetSynchronizationContext(new FixtureContext(form));
        var task = (System.Threading.Tasks.Task)form.GetType().GetMethod("RunActionAsync", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, new object[] { action });
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }
    private static void PumpUntil(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < 3000) { Application.DoEvents(); Thread.Sleep(5); }
        Check(condition(), "asynchronous pipeline completed within fixture budget");
    }

    private static object Field(object value, string name) { return value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(value); }
    private static void Invoke(object value, string name, params object[] args) { value.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(value, args); }
    private static object InvokeResult(object value, string name) { return value.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(value, null); }
    private static void Render(Form form, string path) { using (var bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, form.ClientRectangle); bitmap.Save(path); } }
}
