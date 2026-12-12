using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ForHonorQuickActions;

internal static class AccountsTests
{
    private sealed class FixtureContext : SynchronizationContext
    {
        private readonly Control control;
        internal FixtureContext(Control control) { this.control = control; }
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
    private static int passed;
    private const string First = "11111111-1111-1111-1111-111111111111";
    private const string Second = "22222222-2222-2222-2222-222222222222";
    private static void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); passed++; }
    private static void Reject(Action action, string name)
    { bool rejected = false; try { action(); } catch { rejected = true; } Check(rejected, name); }
    private static SavedAccount Account(string id, string alias)
    { return new SavedAccount { Identity = id, Alias = alias, Files = new[] { Encoding.UTF8.GetBytes("synthetic-secret-" + id), Encoding.UTF8.GetBytes("synthetic-settings"), null } }; }
    private static object Field(object o, string name) { return o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o); }
    private static void Set(object o, string name, object value) { o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(o, value); }
    private static object Invoke(object o, string name, params object[] args) { return o.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(o, args); }
    private static void Pump(Task task)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && clock.ElapsedMilliseconds < 6000) { Application.DoEvents(); Thread.Sleep(5); }
        Check(task.IsCompleted, "account fixture completes within budget"); task.GetAwaiter().GetResult();
    }

    private static void TestTrayPointerDismissal()
    {
        var menu = Rectangle.FromLTRB(2170, 169, 2390, 389);
        var submenu = Rectangle.FromLTRB(1970, 279, 2168, 389);
        var pointer = new MainForm.TrayPointerDismissal();
        Func<Point, long, bool> shouldClose = (position, elapsed) =>
            pointer.ShouldClose(menu.Contains(position) || submenu.Contains(position), elapsed);

        var openingPoint = new Point(menu.Right, menu.Top);
        Check(!menu.Contains(openingPoint) && !shouldClose(openingPoint, 0) && !shouldClose(openingPoint, 2000),
            "the captured right-edge opening stays visible while the pointer waits outside");
        Check(!shouldClose(new Point(menu.Left + 5, 300), 2050)
            && !shouldClose(new Point(2169, 300), 2100)
            && !shouldClose(new Point(2150, 300), 2300)
            && !shouldClose(new Point(2150, 300), 2700),
            "entering the menu and crossing the gap into the account submenu keeps it open");
        Check(!shouldClose(openingPoint, 2750) && !shouldClose(openingPoint, 3049)
            && shouldClose(openingPoint, 3050),
            "leaving both menus dismisses after 300 continuous milliseconds outside");
        pointer.Reset();
        Check(!shouldClose(openingPoint, 0) && !shouldClose(openingPoint, 2000),
            "reopening disarms pointer dismissal again");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            TestTrayPointerDismissal();
            string output = args[0];
            string root = Path.Combine(output, "accounts-fixture-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            IncidentReporting.ReportsFolder = Path.Combine(root, "reports");
            var store = new AccountStore(Path.Combine(root, "vault"));
            Check(store.Load().Count == 0 && !Directory.Exists(store.Root), "empty inspection creates no vault");
            var a = store.Save(Account(First, "Account 1"));
            var originalKey = a.Key;
            var savedBytes = File.ReadAllBytes(Directory.GetFiles(store.Root, "*.bin").Single());
            Check(!Encoding.UTF8.GetString(savedBytes).Contains(First) && !Encoding.UTF8.GetString(savedBytes).Contains("Account 1") && !Encoding.UTF8.GetString(savedBytes).Contains("synthetic-secret"), "DPAPI disk copies contain no plaintext identifiers, aliases or sessions");
            Check(store.Load().Single().Files[0].SequenceEqual(a.Files[0]), "DPAPI roundtrip preserves session bytes");
            var acl = Directory.GetAccessControl(store.Root);
            Check(acl.AreAccessRulesProtected, "vault disables inherited access rules");
            var sids = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value).ToArray();
            Check(sids.All(s => s == WindowsIdentity.GetCurrent().User.Value || s == "S-1-5-18"), "vault grants access only to current user and system");
            store.Save(Account(First, "Not a replacement label"));
            Check(store.Load().Count == 1 && store.Load()[0].Key == originalKey && store.Load()[0].Alias == "Account 1", "duplicate identity refreshes original opaque entry and retains alias");
            store.Rename(a, "Recording"); Check(store.Load().Single().Alias == "Recording", "rename persists inside encrypted payload");
            Reject(() => store.Rename(a, "invalid\nlabel"), "control characters rejected in aliases"); a.Alias = "Recording";
            Reject(() => store.Save(Account("invalid", "Account")), "invalid account identity rejected");
            var missing = Account(Second, "Account 2"); missing.Files[0] = null;
            Reject(() => store.Save(missing), "missing secure storage rejected before persistence");
            var empty = Account(Second, "Account 2"); empty.Files[0] = new byte[0];
            Reject(() => store.Save(empty), "empty secure storage rejected");
            var encryption = new AccountStore(Path.Combine(root, "failed-encryption")); encryption.Protect = bytes => { throw new CryptographicException(); };
            Reject(() => encryption.Save(Account(First, "Hidden")), "encryption failure propagates without plaintext fallback");
            Check(Directory.GetFiles(encryption.Root).Length == 0, "encryption failure leaves no payload or temporary file");
            var bad = new AccountStore(Path.Combine(root, "corrupt")); var b = bad.Save(Account(First, "Account 1"));
            var badPath = Directory.GetFiles(bad.Root, "*.bin").Single(); File.WriteAllText(badPath, "corrupt");
            Reject(() => bad.Load(), "corrupt encrypted vault fails closed");
            var denied = new AccountStore(store.Root); denied.Unprotect = bytes => { throw new CryptographicException(); };
            Reject(() => denied.Load(), "unavailable decryption fails closed");

            var folder = Path.Combine(root, "client"); Directory.CreateDirectory(folder);
            var outgoing = Account(First, "Account 1"); var target = Account(Second, "Account 2");
            UbisoftSession.Restore(folder, outgoing, () => true);
            File.WriteAllText(Path.Combine(folder, "savegame.fixture"), "preserve");
            var log = Path.Combine(folder, "launcher_log.txt"); File.WriteAllText(log, "User: " + First + "\n");
            Check(UbisoftSession.Capture(folder, First, "Account 1").Files[2] == null, "missing user.dat remains valid");
            Check(UbisoftSession.Identity("User: " + First + "\nUser: " + Second) == Second, "latest login marker identifies account");
            Check(UbisoftSession.Identity("User: not-an-id") == null, "malformed login marker is not an identity");
            var cursor = new UbisoftLoginCursor(log);
            Check(cursor.FreshIdentity() == null, "historical login marker cannot verify a new switch");
            using (var writer = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                var bytes = Encoding.UTF8.GetBytes("User: " + Second + "\n"); writer.Write(bytes, 0, bytes.Length); writer.Flush();
                Check(cursor.FreshIdentity() == Second, "fresh account evidence is readable while launcher writes log");
            }
            var rotation = new UbisoftLoginCursor(log); File.WriteAllText(log, "new log\nUser: " + First + "\n");
            Check(rotation.FreshIdentity() == First, "fresh rotated log is detected");
            File.WriteAllText(log, new string('x', 3 * 1024 * 1024) + "\nUser: " + First + "\n");
            var large = new UbisoftLoginCursor(log); File.AppendAllText(log, "User: " + Second + "\n");
            Check(large.FreshIdentity() == Second && UbisoftSession.ReadIdentity(log) == Second, "large sliding logs use a bounded recent tail");
            Reject(() => UbisoftSession.Apply(store, folder, target, () => false), "running or unknown client blocks restore before journal or writes");
            Check(!store.Pending && File.ReadAllBytes(Path.Combine(folder, AccountStore.Names[0])).SequenceEqual(outgoing.Files[0]), "blocked switch leaves outgoing session untouched");
            Reject(() => UbisoftSession.Apply(store, folder, target, () => true, i => { if (i == 0) throw new IOException(); }), "partial write failure is reported");
            Check(!store.Pending && File.ReadAllBytes(Path.Combine(folder, AccountStore.Names[0])).SequenceEqual(outgoing.Files[0]), "partial write automatically restores outgoing bytes");
            bool safe = true;
            Reject(() => UbisoftSession.Apply(store, folder, target, () => safe, i => { safe = false; throw new IOException(); }), "replacement client interrupts transaction");
            Check(store.Pending, "blocked rollback retains encrypted recovery journal");
            var reopened = new AccountStore(store.Root);
            UbisoftSession.Restore(folder, reopened.Rollback(), () => true); reopened.Commit();
            Check(!reopened.Pending && File.ReadAllBytes(Path.Combine(folder, AccountStore.Names[0])).SequenceEqual(outgoing.Files[0]), "new app instance recovers interrupted switch");
            using (var locked = new FileStream(Path.Combine(folder, AccountStore.Names[1]), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject(() => UbisoftSession.Apply(store, folder, target, () => true), "locked source prevents snapshot and all changes");
            Check(!store.Pending, "locked capture does not begin a transaction");
            FileStream destinationLock = null;
            try
            {
                Reject(() => UbisoftSession.Apply(store, folder, target, () => true, i =>
                { if (i == 0) destinationLock = new FileStream(Path.Combine(folder, AccountStore.Names[1]), FileMode.Open, FileAccess.ReadWrite, FileShare.None); }),
                    "destination lock after first replacement retains recoverable failure");
                Check(store.Pending, "failed rollback keeps its encrypted journal");
            }
            finally { if (destinationLock != null) destinationLock.Dispose(); }
            UbisoftSession.Restore(folder, store.Rollback(), () => true); store.Commit();
            Check(File.ReadAllBytes(Path.Combine(folder, AccountStore.Names[0])).SequenceEqual(outgoing.Files[0]), "unlock permits complete previous-session recovery");
            var protection = store.Protect;
            store.Protect = bytes => { throw new CryptographicException(); };
            Reject(() => UbisoftSession.Apply(store, folder, target, () => true), "rollback encryption must succeed before any active file write");
            Check(!store.Pending && File.ReadAllBytes(Path.Combine(folder, AccountStore.Names[0])).SequenceEqual(outgoing.Files[0]), "failed rollback encryption leaves client unchanged");
            store.Protect = protection;
            UbisoftSession.Apply(store, folder, target, () => true);
            Check(store.Pending && File.ReadAllBytes(Path.Combine(folder, AccountStore.Names[0])).SequenceEqual(target.Files[0]), "restored target remains pending until identity verification");
            Reject(() => store.Begin(outgoing), "second transaction cannot overwrite rollback journal");
            store.Commit();
            Check(File.ReadAllText(Path.Combine(folder, "savegame.fixture")) == "preserve" && File.Exists(log), "session restore preserves saves and logs");
            File.WriteAllText(Path.Combine(folder, "user.dat"), "temporary");
            UbisoftSession.Restore(folder, outgoing, () => true);
            Check(!File.Exists(Path.Combine(folder, "user.dat")), "rollback restores original file absence");
            store.RememberCurrent(outgoing, log);
            Check(store.Checkpoint().Files[0].Length == 32 && !store.Checkpoint().Files[0].SequenceEqual(outgoing.Files[0]), "session checkpoint stores fingerprints rather than another session copy");
            Check(UbisoftSession.ResolveIdentity(store, folder, log) == First, "recovered bytes take precedence over newer stale account log");
            var unknown = Account("44444444-4444-4444-4444-444444444444", "Unknown");
            UbisoftSession.Restore(folder, unknown, () => true);
            Check(UbisoftSession.ResolveIdentity(store, folder, log) == null, "changed session with unchanged stale login markers is not assigned to another account");
            File.AppendAllText(log, "\nUser: " + unknown.Identity + "\n");
            Check(UbisoftSession.ResolveIdentity(store, folder, log) == unknown.Identity, "new login evidence identifies a changed session after recovery");
            store.Forget(a);
            Check(store.Load().Count == 0 && store.Checkpoint().Identity == "", "forget also clears identity from matching session checkpoint");

            var cache = Path.Combine(root, "tcno", "Ubisoft"); Directory.CreateDirectory(cache);
            for (int i = 0; i < 3; i++)
            {
                var dir = Path.Combine(cache, "private-fixture-name-" + i); Directory.CreateDirectory(dir); Directory.CreateDirectory(Path.Combine(dir, "logs"));
                var id = i == 2 ? "33333333-3333-3333-3333-333333333333" : i == 1 ? Second : First;
                UbisoftSession.Restore(dir, Account(id, "Never import this"), () => true);
                File.WriteAllText(Path.Combine(dir, "logs", "launcher_log.txt"), "User: " + id);
            }
            var originals = Directory.GetFiles(cache, "*", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);
            var imported = new AccountStore(Path.Combine(root, "imported"));
            var counts = UbisoftSession.Import(imported, cache);
            Check(counts[0] == 3 && imported.Load().Count == 3 && imported.Load().All(x => x.Alias.StartsWith("Account ")), "three TCNO copies import with neutral aliases");
            Check(UbisoftSession.Import(imported, cache)[0] == 0 && imported.Load().Count == 3, "repeat import skips duplicate identities");
            Check(originals.All(x => File.ReadAllBytes(x.Key).SequenceEqual(x.Value)), "TCNO original files remain byte-for-byte unchanged");
            Check(Directory.GetFiles(imported.Root).All(p => Path.GetFileName(p).Length == 36 && !p.Contains("private-fixture-name")), "import uses opaque filenames and copies no logs");
            imported.Forget(imported.Load()[0]); Check(imported.Load().Count == 2 && originals.All(x => File.Exists(x.Key)), "forget removes only the encrypted app entry");
            var oversized = Account(First, "Account 1"); oversized.Files[1] = new byte[AccountStore.MaxFile + 1];
            Reject(() => store.Save(oversized), "oversized snapshot rejected");

            FormTests(root, output);
            Console.WriteLine("Passed " + passed + " account checks."); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
    private static void FormTests(string root, string output)
    {
        Application.EnableVisualStyles();
        using (var form = new MainForm())
        {
            form.SuppressBackgroundRefresh = true;
            form.CreateControl(); var handle = form.Handle;
            SynchronizationContext.SetSynchronizationContext(new FixtureContext(form));
            var store = new AccountStore(Path.Combine(root, "form-vault"));
            var outgoing = store.Save(Account(First, "Account 1")); var target = store.Save(Account(Second, "Account 2"));
            store.Save(Account("33333333-3333-3333-3333-333333333333", "Account 3"));
            Set(form, "accountStore", store);
            var client = Path.Combine(root, "form-client"); Directory.CreateDirectory(client);
            var launcher = Path.Combine(client, "upc.exe"); var log = UbisoftSession.LogPath(launcher); Directory.CreateDirectory(Path.GetDirectoryName(log));
            UbisoftSession.Restore(client, outgoing, () => true); File.WriteAllText(log, "User: " + First + "\n");
            form.AccountDataFolder = client; form.AccountLauncherFinder = () => launcher;
            bool game = true, ubi = true; var calls = new List<string>();
            form.GameExists = () => game; form.AccountGamePresence = () => game; form.AccountUbisoftRunning = () => ubi;
            form.LaunchObserved = () => true;
            form.TargetFinder = platform => { Check(platform == LaunchPlatform.UbisoftConnect, "account relaunch explicitly selects Ubisoft route"); return new GameLaunchTarget(platform, "Fixture", "never-started", "", ""); };
            form.CleanupProbe = () => { calls.Add("cleanup"); return CleanupState.Ready; };
            form.CleanupRunner = probe => Task.FromResult(probe()); form.LaunchSender = t => calls.Add("game-launch");
            form.StopRunner = (names, quiet) => { if (names.Contains("forhonor")) { calls.Add("game-stop"); game = false; } else { calls.Add("ubisoft-stop"); ubi = false; } return Task.FromResult(new StopResult { VerifiedAbsent = true }); };
            form.AccountStart = path => { calls.Add("ubisoft-start"); File.AppendAllText(log, "User: " + Second + "\n"); ubi = true; };
            Invoke(form, "OpenAccounts"); Set(form, "selectedAccount", target);
            Pump((Task)Invoke(form, "SwitchAccount"));
            Check(calls.Count == 0 && ((Button)Field(form, "switchAccountButton")).Text == "Close, switch & launch", "newly started game updates explicit action without interrupting it");
            var first = (Task)Invoke(form, "SwitchAccount"); var duplicate = (Task)Invoke(form, "SwitchAccount");
            Pump(first); Pump(duplicate);
            Check(calls.SequenceEqual(new[] { "game-stop", "ubisoft-stop", "ubisoft-start", "cleanup", "game-launch" }), "switch closes game and Ubisoft, verifies login, checks cleanup and launches exactly once");
            Check(!store.Pending && (string)Field(form, "verifiedAccountIdentity") == Second, "only fresh matching identity commits switch");
            Set(form, "selectedAccount", outgoing); calls.Clear(); game = false;
            form.AccountVerificationBudget = 10; form.AccountStart = p => { calls.Add("ubisoft-start"); ubi = true; };
            Pump((Task)Invoke(form, "SwitchAccount"));
            Check(store.Pending && !calls.Contains("game-launch") && ((Label)Field(form, "accountStatus")).Text.Contains("Sign-in required"), "missing fresh login evidence retains recovery and never launches game");
            calls.Clear();
            Pump((Task)Invoke(form, "RunActionAsync", MainForm.ActionKind.Open));
            Check(calls.Count == 0 && store.Pending, "pending transaction blocks ordinary game launch");
            Pump((Task)Invoke(form, "RecoverAccountTransaction"));
            Check(!store.Pending && !ubi && File.ReadAllBytes(Path.Combine(client, AccountStore.Names[0])).SequenceEqual(target.Files[0]), "recover restores prior session and leaves launcher closed");
            Check(UbisoftSession.ResolveIdentity(store, client, log) == Second, "recovery prevents stale target log from overwriting prior saved identity");
            calls.Clear(); Set(form, "selectedAccount", outgoing);
            form.AccountStart = p => { calls.Add("ubisoft-start"); ubi = true; File.AppendAllText(log, "User: " + Second + "\n"); };
            Pump((Task)Invoke(form, "SwitchAccount"));
            Check(store.Pending && !calls.Contains("game-launch") && !calls.Contains("cleanup"), "mismatched fresh account blocks game launch and retains rollback");
            Pump((Task)Invoke(form, "RecoverAccountTransaction"));
            calls.Clear(); Set(form, "selectedAccount", outgoing);
            form.AccountStart = p => { calls.Add("ubisoft-start"); ubi = true; };
            Pump((Task)Invoke(form, "SwitchAccount"));
            Check(store.Pending, "unconfirmed sign-in retains target and prior evidence for later completion");
            Pump((Task)Invoke(form, "CheckAccountSignIn"));
            Check(store.Pending, "check sign-in rejects unchanged historical evidence");
            var renewed = Account(First, "Account 1"); renewed.Files[0] = Encoding.UTF8.GetBytes("renewed-synthetic-session");
            // Simulate Ubisoft completing authentication after the initial timeout.
            UbisoftSession.Restore(client, renewed, () => true); File.AppendAllText(log, "User: " + First + "\n");
            Pump((Task)Invoke(form, "CheckAccountSignIn"));
            Check(!store.Pending && store.Load().Single(x => x.Identity == First).Files[0].SequenceEqual(renewed.Files[0]) && !calls.Contains("game-launch"), "late sign-in saves renewed credentials, completes transaction and leaves game launch explicit");
            store.RememberCurrent(renewed, log, true);
            renewed.Files[0] = Encoding.UTF8.GetBytes("refreshed-synthetic-session"); UbisoftSession.Restore(client, renewed, () => true);
            Check(UbisoftSession.ResolveIdentity(store, client, log) == First, "verified current login remains identifiable across token refresh");
            Set(form, "selectedAccount", target); form.AccountVerificationBudget = 60000;
            form.AccountStart = p => { calls.Add("ubisoft-start"); ubi = true; };
            var waiting = (Task)Invoke(form, "SwitchAccount");
            var waitClock = System.Diagnostics.Stopwatch.StartNew();
            while (!(bool)Field(form, "accountWaiting") && waitClock.ElapsedMilliseconds < 3000) { Application.DoEvents(); Thread.Sleep(5); }
            var switchButton = (Button)Field(form, "switchAccountButton");
            Check((bool)Field(form, "accountWaiting") && switchButton.Enabled && switchButton.Text == "Cancel sign-in wait" && !((Control)Field(form, "accountCards")).Enabled,
                "login wait exposes cancellation while preventing overlapping account operations");
            typeof(Button).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(switchButton, new object[] { EventArgs.Empty });
            Pump(waiting);
            Check(store.Pending && !(bool)Field(form, "accountBusy") && ((Label)Field(form, "accountStatus")).Text.Contains("cancelled"), "cancel returns immediately to account selection while retaining encrypted rollback");
            var skippedBytes = store.Load().Single(x => x.Identity == Second).Files[0];
            Set(form, "gameIsRunning", false); Set(form, "selectedAccount", outgoing); Invoke(form, "ReloadAccountCards");
            Check(switchButton.Text == "Switch account", "another selected account can switch directly from an unfinished login");
            calls.Clear();
            form.AccountStart = p => { calls.Add("ubisoft-start"); ubi = true; File.AppendAllText(log, "User: " + First + "\n"); };
            Pump((Task)Invoke(form, "SwitchAccount"));
            Check(!store.Pending && (string)Field(form, "verifiedAccountIdentity") == First && calls.SequenceEqual(new[] { "ubisoft-stop", "ubisoft-start" }),
                "switching away restores recovery then verifies the alternative account without launching the game");
            Check(store.Load().Single(x => x.Identity == Second).Files[0].SequenceEqual(skippedBytes), "abandoned login never overwrites its saved account snapshot");
            calls.Clear(); game = false; Set(form, "gameIsRunning", false);
            Invoke(form, "PopulateTrayAccounts");
            var accountsMenu = (ToolStripMenuItem)Field(form, "trayAccountsItem");
            Check(accountsMenu.DropDownItems.OfType<ToolStripMenuItem>().Take(3).Select(i => i.Text).SequenceEqual(new[] { "Account 1", "Account 2", "Account 3" }),
                "tray account submenu shows current aliases only");
            var signedInBackground = Color.FromArgb(183, 233, 187);
            Check(accountsMenu.DropDownItems.OfType<ToolStripMenuItem>()
                .Where(i => i.BackColor == signedInBackground).Select(i => i.Text).SequenceEqual(new[] { "Account 1" }),
                "tray highlights only the current signed-in account");
            ubi = false;
            Invoke(form, "PopulateTrayAccounts");
            Check(!accountsMenu.DropDownItems.OfType<ToolStripMenuItem>().Any(i => i.BackColor == signedInBackground),
                "tray does not highlight a remembered account while Ubisoft is closed");
            ubi = true;
            Invoke(form, "PopulateTrayAccounts");
            var tray = ((NotifyIcon)Field(form, "trayIcon")).ContextMenuStrip;
            var onClosing = typeof(ToolStripDropDown).GetMethod("OnClosing", BindingFlags.NonPublic | BindingFlags.Instance);
            foreach (var dropDown in new[] { tray, accountsMenu.DropDown })
            {
                var focusChange = new ToolStripDropDownClosingEventArgs(ToolStripDropDownCloseReason.AppFocusChange);
                onClosing.Invoke(dropDown, new object[] { focusChange });
                Check(focusChange.Cancel, "initial tray focus transition leaves the menu available");
                foreach (var reason in new[] { ToolStripDropDownCloseReason.AppClicked, ToolStripDropDownCloseReason.ItemClicked,
                    ToolStripDropDownCloseReason.Keyboard, ToolStripDropDownCloseReason.CloseCalled })
                {
                    var requestedClose = new ToolStripDropDownClosingEventArgs(reason);
                    onClosing.Invoke(dropDown, new object[] { requestedClose });
                    Check(!requestedClose.Cancel, "tray menu honors dismissal by " + reason);
                }
            }
            int stopBothIndex = tray.Items.IndexOf((ToolStripItem)Field(form, "trayStopBothItem"));
            Check(tray.Items[stopBothIndex - 1] == Field(form, "trayUbisoftRestartItem") && tray.Items[stopBothIndex + 1] == accountsMenu,
                "tray places stop-both below Ubisoft controls and account submenu directly beneath it");
            form.AccountStart = p => { calls.Add("ubisoft-start"); ubi = true; File.AppendAllText(log, "User: " + Second + "\n"); };
            typeof(ToolStripItem).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(accountsMenu.DropDownItems[1], new object[] { EventArgs.Empty });
            var trayClock = System.Diagnostics.Stopwatch.StartNew();
            while ((!calls.Contains("game-launch") || (bool)Field(form, "accountBusy") || ((ActionCoordinator)Field(form, "coordinator")).LaunchOutstanding) && trayClock.ElapsedMilliseconds < 6000)
            { Application.DoEvents(); Thread.Sleep(5); }
            Check(calls.SequenceEqual(new[] { "ubisoft-stop", "ubisoft-start", "cleanup", "game-launch" }) && !store.Pending,
                "tray alias click verifies and launches For Honor even when game was initially closed");
            calls.Clear(); game = true;
            form.AccountStart = p => { calls.Add("ubisoft-start"); ubi = true; File.AppendAllText(log, "User: " + First + "\n"); };
            Pump((Task)Invoke(form, "SwitchAccountFromTray", outgoing.Key));
            Check(calls.SequenceEqual(new[] { "game-stop", "ubisoft-stop", "ubisoft-start", "cleanup", "game-launch" }),
                "tray account switch closes a running game before switching and relaunches after verification");
            calls.Clear(); form.AccountGamePresence = () => null;
            Pump((Task)Invoke(form, "SaveCurrentAccount", false));
            Check(calls.Count == 0, "unknown game presence blocks save without stopping launcher");
            form.AccountGamePresence = () => false;
            // Synthetic names and data only: these renderings never read real account caches.
            Invoke(form, "ReloadAccountCards");
            var cards = (FlowLayoutPanel)Field(form, "accountCards");
            Check(cards.Controls.Count == 3 && cards.Controls.Cast<Control>().All(c => !c.Text.Contains(First) && !c.Text.Contains(Second)), "account cards display aliases without identifiers");
            foreach (var scale in new[] { 1F, 1.25F, 1.5F })
            {
                using (var fixture = new MainForm())
                {
                    fixture.SuppressBackgroundRefresh = true;
                    Set(fixture, "accountStore", store); Invoke(fixture, "OpenAccounts");
                    fixture.MinimumSize = Size.Empty; fixture.MaximumSize = Size.Empty; fixture.Scale(new SizeF(scale, scale));
                    fixture.StartPosition = FormStartPosition.Manual; fixture.Location = new Point(-3000, -3000);
                    fixture.Show(); Application.DoEvents();
                    using (var bitmap = new Bitmap(fixture.Width, fixture.Height))
                    { fixture.DrawToBitmap(bitmap, fixture.ClientRectangle); bitmap.Save(Path.Combine(output, "accounts-" + (int)(scale * 100) + ".png")); }
                    var panel = (Panel)Field(fixture, "accountsPanel");
                    Check(panel.Controls.Cast<Control>().All(c => panel.ClientRectangle.Contains(c.Bounds)), "account layout fits at " + (int)(scale * 100) + " percent");
                }
            }
            var report = IncidentReporting.Serialize(IncidentReporting.Create("account-fixture", "UbisoftConnect", "failed"));
            Check(!report.Contains(First) && !report.Contains(Second) && !report.Contains("Account 1") && !report.Contains("synthetic-secret") && !report.Contains(root), "diagnostic report excludes aliases, identities, session data and local paths");
        }
    }
}
