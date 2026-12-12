# For Honor Quick Actions

A fast, mouse-only Windows utility for players who need to close or restart For Honor without opening Task Manager.

[Download the Windows EXE from GitHub Releases](https://github.com/j117mw3/ForHonorQuickActions/releases/latest).

The Edge Fade appearance uses rounded window and button edges, a subtle hover transition, and title-bar controls that blend into the background at rest. The main-window emblem fades into the surrounding surface, while the executable and notification-area icon retain the original artwork.

## Actions

- **Open/Close For Honor** changes with the current game state, and **Close and reopen For Honor** becomes available while the game is running.
- **Start/Stop Ubisoft** and **Restart Ubisoft** share one row. They refuse to stop Connect while For Honor is running or a game launch is outstanding.
- **Clean restart** immediately force-closes For Honor, waits for verified exit, then stops Ubisoft Connect and reopens the game. It never kills EAC.
- The tray right-click menu adds **Stop For Honor and Ubisoft** below the Ubisoft controls. It verifies game exit before stopping Ubisoft, offers the existing recovery flow if needed, and never relaunches either application.
- Directly beneath it, **Switch accounts** expands on hover to show saved aliases. Selecting an alias closes For Honor if running, switches and verifies Ubisoft, then launches For Honor through Ubisoft Connect. Missing authentication stops automatic launch and opens the Accounts view with the existing cancel/check/recovery controls.

Close is immediate and requires no confirmation. Quick Actions captures the existing process identities, sends one forced termination request to each, and observes actual exit within a six-second total budget. It does not repeatedly kill targets or terminate replacement instances. Close finishes as soon as exit is verified; restarting requires 750 ms of verified absence.

Before a launch, the app queries EAC services and kernel drivers without changing them. Running shared EAC components are allowed; starting or stopping components postpone launch for up to 30 seconds. Unavailable or still-pending state shows Retry checks, View report, and Back in the same window. There is no fixed ten-second cooldown. One outstanding launch request is allowed for up to 60 seconds; a slow launch is never classified as a zombie. A second copy of the app activates the existing window instead of opening another controller.

If Windows denies process access, **Stuck Process Recovery** offers an administrator helper that validates and retries termination of only the original For Honor process. It does not stop EAC services or drivers. If an accepted termination fails to complete, the app offers diagnostics directly and never relaunches automatically. Startup speed and absent or minimized game windows are not used to diagnose a stuck process.

Forced closure can still encounter an independent game/driver hang, and the app cannot guarantee avoiding a restart or a server-side penalty. A captured incident involved Ubisoft overlay initialization querying an EAC-blocked thread. Disabling Ubisoft Connect's in-game overlay before a future launch is an optional, unverified prevention test; Quick Actions does not change that global setting and it cannot clear an already-blocked call.

Unsuccessful recovery offers a sanitized report preview and local saving. **Send report** publishes those diagnostics as a public GitHub issue with one click and no GitHub account, through the verified Cloudflare reporting service. Reports exclude usernames, machine names, full paths, command lines, unrelated process inventories, and raw system logs. The latest 20 reports are retained in `%LOCALAPPDATA%\ForHonorQuickActions\reports`. GitHub credentials stay in Cloudflare secrets; see [reporting-worker/README.md](reporting-worker/README.md).

Run `tests/run.ps1` for controlled-process and recovery-view checks. Test reports and rendered fixtures are isolated under the ignored `test-output` directory. Real EAC hangs still require incident-based verification; administrator recovery cannot guarantee avoiding a Windows restart.

The main controls and settings now live in one borderless window. The title-bar settings button switches views, and the two equal-width settings tabs cover **Default Launch** and **Appearance**. The settings controls are created only when Settings is first opened. Default Launch detects Steam and Ubisoft Connect, supports a saved forhonor.exe, and remembers the selected launch method; launcher discovery is cached only in memory for the current app session. Appearance controls whether minimizing sends the app to the system tray (the default) or leaves it in the taskbar, window transparency, accent color, tooltips, and optional **Try Hard mode**. Try Hard mode is off by default; when enabled, it launches Quick Actions automatically at Windows sign-in and starts minimized using the selected tray or taskbar behavior. Preferences are saved per Windows user and apply immediately.

The title-bar X minimizes the utility, and **Exit** in the tray menu shuts it down. Once For Honor's actual game window is available, the in-game quick-actions overlay pops out automatically; it waits through the launcher/splash phase and appears only once per game session. The overlay selects the display containing the largest visible For Honor window, including borderless/fullscreen layouts on multi-monitor systems. `ForHonorQuickActions/Logo.ico` is compiled into the EXE, window, and tray icon.

The app automatically searches the saved game location, Steam libraries (including extra Steam library drives), Ubisoft Connect registry entries, and common folders on every fixed drive—including paths such as `F:\ForHonor\forhonor.exe`. If it cannot find the game, use the **Game location** button once to choose `forhonor.exe`; the selection is saved in the current user's local app-data folder and remains available after the app is closed and reopened.

## Private Ubisoft accounts

**Accounts** opens an alias-only account picker in the same window. Choose **Import TCNO** to select the existing `LoginCache\Ubisoft` folder, or sign in through Ubisoft Connect and choose **Save current**. Saving closes Ubisoft so the session can be captured; close For Honor first. Imported accounts receive neutral labels such as Account 1. Rename changes only the local label; Refresh updates the selected account only when the current launcher identity matches it. Forget removes this app's saved copy.

Select a card, then choose **Switch account**, or **Close, switch & launch** when For Honor is running. The second action explicitly closes the game, switches Ubisoft, checks fresh launcher account evidence and anti-cheat readiness, and sends a direct Ubisoft game launch. A sent launch is distinct from observing the game start. An expired login or missing/mismatched identity stops automatic game launch. Complete authentication only in Ubisoft Connect. After an unconfirmed switch, **Check sign-in** can save a subsequently completed login: it closes Ubisoft to capture the renewed session, then reopens the launcher without automatically starting the game. Alternatively, close the game and use **Recover previous session** before retrying. Recovery leaves Ubisoft closed.

Saved sessions, labels, account IDs, and rollback snapshots are encrypted with Windows DPAPI for the current Windows user under `%LOCALAPPDATA%\ForHonorQuickActions\accounts`. The directory grants access only to that user and SYSTEM. There is no account upload, cloud synchronization, master password, session export, or TCNO dependency. DPAPI is protection for stored copies, not protection from software running as your Windows user; moving the vault to another PC or losing the Windows profile can require signing in again. Ubisoft's active session files retain their native format, and pre-existing TCNO copies remain untouched and outside this encryption.

You can abandon an unfinished login without authenticating. During the initial wait, choose **Cancel sign-in wait**; after cancellation or timeout, select another account card and choose **Switch account**. The app stops Ubisoft, restores the protected previous session, and switches to the newly selected account. Selecting the unfinished account itself offers **Recover previous session**. The abandoned login is never saved over its account snapshot.

Switching touches only `ConnectSecureStorage.dat`, `settings.yaml`, and optional `user.dat`; it preserves saves, logs, and unrelated caches. Interrupted replacements keep an encrypted recovery journal and block client launches until recovered. Account values and raw account exceptions never enter the public diagnostic-report flow. Aliases protect the switcher's own display; they do not hide names inside Ubisoft Connect or For Honor.

`tests/run.ps1` runs recovery and synthetic account tests, including encrypted storage, copy-only imports, rollback failures, fresh identity checks, launch ordering, and rendered account layouts. Live three-account acceptance is still pending. Investigation evidence and the acceptance checklist are in [docs/UBISOFT-ACCOUNTS.md](docs/UBISOFT-ACCOUNTS.md).

## Build the single EXE

On Windows, run:

```powershell
.\build.ps1
```

Distribute `release\ForHonorQuickActions.exe`. It is a single small native Windows application and uses the .NET Framework already included with supported Windows 10 and 11 installations; players do not need to install .NET or configure a game shortcut first.

## Signing

The GitHub release EXE is unsigned.
