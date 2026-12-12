using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ForHonorQuickActions
{
internal sealed partial class MainForm
{
    private AccountStore accountStore = AccountStore.Default();
    private Panel accountsPanel;
    private FlowLayoutPanel accountCards;
    private Label accountStatus;
    private AnimatedButton accountsButton, switchAccountButton, refreshAccountButton;
    private SavedAccount selectedAccount;
    private string verifiedAccountIdentity;
    private bool accountBusy;
    private bool accountWaiting, cancelAccountWait;
    private string pendingSwitchIdentity;
    internal Func<bool?> AccountGamePresence = ProcessActions.ForHonorPresence;
    internal Func<bool> AccountUbisoftRunning = ProcessActions.IsUbisoftRunning;
    internal Func<string> AccountLauncherFinder = GameLocator.FindUbisoftConnect;
    internal Action<string> AccountStart = delegate(string launcher)
    { Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(launcher) }); };
    internal string AccountDataFolder = UbisoftSession.DataFolder;
    internal int AccountVerificationBudget = 60000;

    private void OpenAccounts()
    {
        if (isRunning || recoveryVisible) return;
        if (accountsPanel == null) BuildAccountsView();
        showingSettings = false; settingsButton.Text = "⚙";
        mainPanel.Visible = settingsPanel.Visible = false;
        accountsPanel.Visible = true; accountsPanel.BringToFront();
        stateLabel.Text = "Private accounts"; stateDot.ForeColor = preferences.AccentColor;
        ReloadAccountCards();
    }
    private void BuildAccountsView()
    {
        accountsPanel = new Panel { Location = mainPanel.Location, Size = mainPanel.Size, BackColor = BackColor };
        var back = MakeButton("‹", new Point(18, 8), new Size(30, 28), Color.FromArgb(45, 55, 70), 12);
        back.Click += delegate { if (!accountBusy) { accountsPanel.Visible = false; mainPanel.Visible = true; RefreshGameState(); } };
        var heading = MakeLabel("ACCOUNTS", new Point(57, 7), new Size(160, 30), true);
        var import = MakeButton("Import TCNO", new Point(284, 8), new Size(124, 28), Color.FromArgb(45, 55, 70), 9);
        import.Click += async delegate
        {
            using (var picker = new FolderBrowserDialog { Description = "Select TCNO's LoginCache\\Ubisoft folder. Originals will remain untouched.",
                SelectedPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TcNo Account Switcher", "LoginCache", "Ubisoft"), ShowNewFolderButton = false })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                await AccountTask(async delegate
                {
                    var result = await Task.Run(delegate { return UbisoftSession.Import(accountStore, picker.SelectedPath); });
                    AccountMessage(result[0] + " imported; " + result[1] + " existing or unavailable. TCNO originals retained.");
                });
            }
        };
        accountCards = new FlowLayoutPanel { Location = new Point(18, 43), Size = new Size(390, 100), AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false };
        accountStatus = MakeLabel("Sessions stay encrypted on this PC.", new Point(18, 146), new Size(390, 34), false);
        accountStatus.Font = new Font("Segoe UI", 8.5F);
        switchAccountButton = MakeButton("Switch account", new Point(18, 184), new Size(390, 38), preferences.AccentColor, 10);
        switchAccountButton.Click += async delegate
        {
            if (accountWaiting) { cancelAccountWait = true; switchAccountButton.Enabled = false; return; }
            if (accountStore.Pending && selectedAccount != null && selectedAccount.Identity == pendingSwitchIdentity) await RecoverAccountTransaction();
            else await SwitchAccount();
        };
        var save = MakeButton("Save current", new Point(18, 234), new Size(110, 33), Color.FromArgb(45, 55, 70), 9);
        refreshAccountButton = MakeButton("Refresh", new Point(136, 234), new Size(86, 33), Color.FromArgb(45, 55, 70), 8);
        var rename = MakeButton("Rename", new Point(230, 234), new Size(86, 33), Color.FromArgb(45, 55, 70), 9);
        var forget = MakeButton("Forget", new Point(324, 234), new Size(84, 33), Color.FromArgb(75, 45, 50), 9);
        save.Click += async delegate { await SaveCurrentAccount(false); };
        refreshAccountButton.Click += async delegate { if (accountStore.Pending) await CheckAccountSignIn(); else await SaveCurrentAccount(true); };
        rename.Click += async delegate
        {
            if (selectedAccount == null) return;
            var alias = AskAccountAlias(selectedAccount.Alias);
            if (alias != null) await AccountTask(delegate { accountStore.Rename(selectedAccount, alias); return Task.FromResult(0); });
        };
        forget.Click += async delegate
        {
            if (selectedAccount == null) return;
            if (MessageBox.Show(this, "Forget this app's saved session? Ubisoft and TCNO accounts remain unchanged.", "Forget saved session", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            await AccountTask(delegate { accountStore.Forget(selectedAccount); selectedAccount = null; return Task.FromResult(0); });
        };
        var privacy = MakeLabel("Aliases only · Local encryption · No account uploads", new Point(18, 272), new Size(390, 22), false);
        privacy.Font = new Font("Segoe UI", 8);
        accountsPanel.Controls.AddRange(new Control[] { back, heading, import, accountCards, accountStatus, switchAccountButton, save, refreshAccountButton, rename, forget, privacy });
        Controls.Add(accountsPanel);
    }
    private string AskAccountAlias(string current)
    {
        using (var dialog = new Form { Text = "Private label", ClientSize = new Size(330, 114), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, BackColor = BackColor, ForeColor = ForeColor, Font = Font })
        {
            var entry = new TextBox { Text = current, MaxLength = 32, Location = new Point(16, 18), Width = 298 };
            var ok = new Button { Text = "Save label", DialogResult = DialogResult.OK, Location = new Point(194, 66), Size = new Size(120, 32) };
            dialog.Controls.AddRange(new Control[] { entry, ok }); dialog.AcceptButton = ok;
            return dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(entry.Text) ? entry.Text.Trim() : null;
        }
    }
    private void AccountMessage(string message) { if (accountStatus != null) accountStatus.Text = message; }
    private void ReloadAccountCards()
    {
        if (accountCards == null) return;
        try
        {
            var accounts = accountStore.Load();
            var key = selectedAccount == null ? Guid.Empty : selectedAccount.Key;
            selectedAccount = accounts.FirstOrDefault(a => a.Key == key) ?? accounts.FirstOrDefault();
            accountCards.SuspendLayout();
            foreach (Control c in accountCards.Controls.Cast<Control>().ToArray()) c.Dispose();
            foreach (var account in accounts)
            {
                var captured = account;
                var card = MakeButton("●   " + account.Alias + (account.Identity == verifiedAccountIdentity ? "   · Verified" : ""), Point.Empty,
                    new Size(365, 30), selectedAccount == account ? Color.FromArgb(50, 75, 101) : Color.FromArgb(30, 36, 46), 9.5F);
                card.TextAlign = ContentAlignment.MiddleLeft; card.Margin = new Padding(0, 0, 0, 3); card.TabStop = true;
                card.Click += delegate { selectedAccount = captured; ReloadAccountCards(); };
                accountCards.Controls.Add(card);
            }
            if (accounts.Count == 0) accountCards.Controls.Add(MakeLabel("Save your signed-in account or import TCNO copies.", Point.Empty, new Size(365, 64), false));
            pendingSwitchIdentity = accountStore.Pending ? accountStore.Rollback().TargetIdentity : null;
            accountCards.ResumeLayout(); UpdateAccountAction();
            if (accountStore.Pending) AccountMessage("Choose another account to switch, Check sign-in after login, or recover this attempt.");
        }
        catch (Exception e) { if (!UbisoftSession.Expected(e)) throw; AccountMessage("Saved accounts could not be read. Originals have been retained."); switchAccountButton.Enabled = false; }
    }
    private void UpdateAccountAction()
    {
        if (switchAccountButton == null) return;
        switchAccountButton.Text = accountWaiting ? "Cancel sign-in wait" : accountStore.Pending && selectedAccount != null && selectedAccount.Identity == pendingSwitchIdentity ? "Recover previous session" : gameIsRunning ? "Close, switch & launch" : "Switch account";
        refreshAccountButton.Text = accountStore.Pending ? "Check sign-in" : "Refresh";
        switchAccountButton.SetColors(preferences.AccentColor, Lighten(preferences.AccentColor, 20));
        var accent = preferences.AccentColor;
        switchAccountButton.ForeColor = accent.R * .299 + accent.G * .587 + accent.B * .114 > 150 ? BackColor : Color.White;
        switchAccountButton.Enabled = accountWaiting || (!accountBusy && !coordinator.LaunchOutstanding && (accountStore.Pending || selectedAccount != null));
    }
    private async Task AccountTask(Func<Task> work, bool recovery = false)
    {
        if (accountBusy || recoveryVisible || coordinator.LaunchOutstanding || !coordinator.TryBegin(false)) return;
        accountBusy = true; SetButtonsEnabled(false);
        accountsPanel.Enabled = false;
        try
        {
            if (accountStore.Pending && !recovery) { AccountMessage("Recover the previous session before making changes."); return; }
            await work();
        }
        catch (Exception)
        {
            // Intentionally no raw exception, alias, identity, path or file content in diagnostics.
            AccountMessage(accountStore.Pending ? "Switch interrupted. Close the game, then recover the previous session." : "Account action could not complete. Your saved copies were retained.");
        }
        finally
        {
            accountWaiting = false;
            accountBusy = false;
            if (!IsDisposed)
            {
                var message = accountStatus.Text;
                foreach (Control control in accountsPanel.Controls) control.Enabled = true;
                accountsPanel.Enabled = true; FinishAction(); ReloadAccountCards(); AccountMessage(message);
            }
        }
    }
    private bool AccountFilesSafe()
    { return AccountGamePresence() == false && !AccountUbisoftRunning(); }
    private async Task<bool> StopAccountClients(bool closeGame)
    {
        if (HasUnresolvedGame()) { AccountMessage("Resolve the stuck game process in Quick Actions first."); return false; }
        if (closeGame)
        {
            using (var result = await StopRunner(ProcessActions.GameProcesses, true))
                if (!result.Succeeded) { AccountMessage("Could not verify game exit. Use Quick Actions recovery first."); return false; }
        }
        if (AccountGamePresence() != false) { AccountMessage("Close For Honor before saving or recovering a session."); return false; }
        using (var result = await StopRunner(ProcessActions.UbisoftProcesses, true))
            if (!result.Succeeded) { AccountMessage("Could not verify Ubisoft exit. No session files changed."); return false; }
        if (!AccountFilesSafe()) { AccountMessage("A client is still running. No session files changed."); return false; }
        return true;
    }
    private async Task SaveCurrentAccount(bool refresh)
    {
        await AccountTask(async delegate
        {
            if (refresh && selectedAccount == null) return;
            var launcher = await Task.Run(delegate { return AccountLauncherFinder(); });
            if (launcher == null) { AccountMessage("Ubisoft Connect could not be found."); return; }
            AccountMessage("Closing Ubisoft to save its signed-in session…");
            if (!await StopAccountClients(false)) return;
            var identity = UbisoftSession.ResolveIdentity(accountStore, AccountDataFolder, UbisoftSession.LogPath(launcher));
            if (identity == null) { AccountMessage("Open Ubisoft and sign in before saving. The existing log does not identify this session safely."); return; }
            if (refresh && identity != selectedAccount.Identity) { AccountMessage("The signed-in account differs. Choose Save current instead."); return; }
            var accounts = accountStore.Load();
            var current = UbisoftSession.Capture(AccountDataFolder, identity, UbisoftSession.NextAlias(accounts));
            accountStore.Save(current); accountStore.RememberCurrent(current, UbisoftSession.LogPath(launcher));
            verifiedAccountIdentity = null;
            AccountMessage("Session saved locally. Ubisoft is closed; you can reopen it from Quick Actions.");
        });
    }
    private async Task RecoverAccountTransaction()
    {
        await AccountTask(async delegate
        {
            var rollback = accountStore.Rollback(); // Authenticate/decrypt before stopping anything.
            var launcher = await Task.Run(delegate { return AccountLauncherFinder(); });
            if (launcher == null) { AccountMessage("Ubisoft Connect could not be found. Recovery has been retained."); return; }
            if (!await StopAccountClients(false)) return;
            await Task.Run(delegate
            {
                UbisoftSession.Restore(AccountDataFolder, rollback, AccountFilesSafe);
                accountStore.RememberCurrent(rollback, UbisoftSession.LogPath(launcher)); accountStore.Commit();
            });
            verifiedAccountIdentity = null;
            AccountMessage("Previous session restored. Ubisoft remains closed.");
        }, true);
    }
    private async Task CheckAccountSignIn()
    {
        await AccountTask(async delegate
        {
            var rollback = accountStore.Rollback();
            var launcher = await Task.Run(delegate { return AccountLauncherFinder(); });
            if (launcher == null) { AccountMessage("Ubisoft Connect could not be found."); return; }
            var log = UbisoftSession.LogPath(launcher);
            if (rollback.Evidence == UbisoftSession.LoginEvidence(log) || UbisoftSession.ReadIdentity(log) != rollback.TargetIdentity)
            { AccountMessage("Sign-in required. Complete the selected account's login in Ubisoft, then check again or recover."); return; }
            var target = accountStore.Load().Single(a => a.Identity == rollback.TargetIdentity);
            if (!await StopAccountClients(false)) return;
            if (UbisoftSession.ReadIdentity(log) != target.Identity) { AccountMessage("Account changed. Recover the previous session."); return; }
            var current = UbisoftSession.Capture(AccountDataFolder, target.Identity, target.Alias);
            accountStore.Save(current); accountStore.RememberCurrent(current, log); accountStore.Commit();
            verifiedAccountIdentity = target.Identity; AccountStart(launcher);
            AccountMessage("Sign-in saved. Ubisoft is restarting; use Quick Actions to launch the game.");
        }, true);
    }
    private Task SwitchAccount() { return SwitchAccountCore(false); }

    private string FindSignedInTrayIdentity()
    {
        try
        {
            if (accountStore.Pending || !AccountUbisoftRunning()) return null;
            var launcher = AccountLauncherFinder();
            return launcher == null ? null
                : UbisoftSession.ResolveIdentity(accountStore, AccountDataFolder, UbisoftSession.LogPath(launcher));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void PopulateTrayAccounts()
    {
        foreach (ToolStripItem item in trayAccountsItem.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
        try
        {
            var accounts = accountStore.Load();
            var signedInIdentity = accounts.Count == 0 ? null : FindSignedInTrayIdentity();
            foreach (var account in accounts)
            {
                var key = account.Key;
                var item = new ToolStripMenuItem(account.Alias.Replace("&", "&&"))
                { Enabled = !isRunning && !coordinator.LaunchOutstanding };
                if (account.Identity == signedInIdentity)
                {
                    item.BackColor = Color.FromArgb(183, 233, 187);
                    item.ForeColor = Color.FromArgb(20, 55, 29);
                }
                item.Click += async delegate { await SwitchAccountFromTray(key); };
                trayAccountsItem.DropDownItems.Add(item);
            }
            if (trayAccountsItem.DropDownItems.Count == 0)
                trayAccountsItem.DropDownItems.Add(new ToolStripMenuItem("No saved accounts") { Enabled = false });
        }
        catch (Exception)
        { trayAccountsItem.DropDownItems.Add(new ToolStripMenuItem("Accounts unavailable") { Enabled = false }); }
        trayAccountsItem.DropDownItems.Add(new ToolStripSeparator());
        trayAccountsItem.DropDownItems.Add("Manage accounts…", null, delegate
        { if (!isRunning) { RestoreMainApplication(); OpenAccounts(); } });
    }

    private async Task SwitchAccountFromTray(Guid key)
    {
        if (isRunning || recoveryVisible || coordinator.LaunchOutstanding) return;
        RestoreMainApplication(); OpenAccounts();
        try
        {
            selectedAccount = accountStore.Load().Single(a => a.Key == key);
            ReloadAccountCards();
            await SwitchAccountCore(true);
        }
        catch (Exception) { AccountMessage("The selected account is unavailable. Refresh the Accounts view and try again."); }
    }

    private async Task SwitchAccountCore(bool launchAfterSwitch)
    {
        if (selectedAccount == null) return;
        var key = selectedAccount.Key;
        bool relaunch = GameExists();
        if (relaunch && !gameIsRunning && !launchAfterSwitch)
        {
            gameIsRunning = true; UpdateAccountAction();
            AccountMessage("For Honor started. Choose Close, switch & launch to continue."); return;
        }
        await AccountTask(async delegate
        {
            var target = accountStore.Load().Single(a => a.Key == key);
            AccountStore.Validate(target);
            var rollback = accountStore.Pending ? accountStore.Rollback() : null;
            var launcher = await Task.Run(delegate { return AccountLauncherFinder(); });
            if (launcher == null) { AccountMessage("Ubisoft Connect could not be found."); return; }
            var launchTarget = relaunch || launchAfterSwitch ? await Task.Run(delegate { return TargetFinder(LaunchPlatform.UbisoftConnect); }) : null;
            if ((relaunch || launchAfterSwitch) && launchTarget == null) { AccountMessage("Direct Ubisoft game launch is unavailable. Check Default Launch settings."); return; }
            AccountMessage("Closing clients and protecting the outgoing session…");
            if (!await StopAccountClients(relaunch)) return;
            string log = UbisoftSession.LogPath(launcher);
            if (rollback != null)
            {
                // Leave the unfinished login behind without ever saving it as an account.
                // Restore the original encrypted recovery copy before starting a fresh transaction.
                await Task.Run(delegate
                {
                    UbisoftSession.Restore(AccountDataFolder, rollback, AccountFilesSafe);
                    accountStore.RememberCurrent(rollback, log); accountStore.Commit();
                });
            }
            var outgoingIdentity = UbisoftSession.ResolveIdentity(accountStore, AccountDataFolder, log);
            var outgoing = accountStore.Load().FirstOrDefault(a => a.Identity == outgoingIdentity);
            if (outgoing != null) accountStore.Save(UbisoftSession.Capture(AccountDataFolder, outgoingIdentity, outgoing.Alias));
            // Saving the outgoing session may have refreshed the selected account itself.
            target = accountStore.Load().Single(a => a.Key == key);
            var cursor = new UbisoftLoginCursor(log);
            var evidence = UbisoftSession.LoginEvidence(log);
            await Task.Run(delegate { UbisoftSession.Apply(accountStore, AccountDataFolder, target, AccountFilesSafe, null, outgoingIdentity, evidence); });
            verifiedAccountIdentity = null;
            AccountStart(launcher);
            AccountMessage("Waiting for Ubisoft to confirm the account…");
            cancelAccountWait = false; accountWaiting = true;
            foreach (Control control in accountsPanel.Controls) control.Enabled = control == switchAccountButton;
            accountsPanel.Enabled = true; UpdateAccountAction();
            bool verified = false;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < AccountVerificationBudget && !IsDisposed)
            {
                if (cancelAccountWait)
                { AccountMessage("Sign-in wait cancelled. Select another account and switch, or recover the previous session."); return; }
                string identity = null;
                try { identity = cursor.FreshIdentity(); } catch (IOException) { }
                if (identity != null)
                {
                    if (identity != target.Identity) { AccountMessage("Ubisoft signed in to a different account. Close clients and recover the previous session."); return; }
                    verified = true; break;
                }
                await Task.Delay(500);
            }
            accountWaiting = false; accountsPanel.Enabled = false; UpdateAccountAction();
            if (!verified) { AccountMessage("Sign-in required or not confirmed. Complete login in Ubisoft, then Check sign-in; or recover."); return; }
            if (!AccountUbisoftRunning()) { AccountMessage("Ubisoft exited before confirmation. Recover the previous session."); return; }
            accountStore.RememberCurrent(target, log, true); accountStore.Commit(); verifiedAccountIdentity = target.Identity;
            if (!relaunch && !launchAfterSwitch) { AccountMessage("Account verified. Ready in Ubisoft Connect."); return; }
            if (!await CleanupGate.VerifyAbsenceAsync(delegate { return AccountGamePresence(); }) ||
                await CleanupRunner(CleanupProbe) != CleanupState.Ready || GameExists() || cursor.FreshIdentity() != target.Identity || !AccountUbisoftRunning())
            { AccountMessage("Account verified. Game launch postponed; use Quick Actions when ready."); return; }
            LaunchSender(launchTarget);
            waitingForGameStart = true; ObserveSentLaunch();
            AccountMessage("Account verified. For Honor launch sent through Ubisoft.");
        }, true);
    }
}
}
