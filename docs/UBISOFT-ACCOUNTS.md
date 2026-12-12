# Ubisoft account switching: evidence and acceptance

## Installed TCNO investigation (2026-11-06)

This investigation read the installed application and platform configuration without executing TCNO or switching real accounts. No account names, IDs, session bytes, launcher logs, or encryption keys are included in this report.

- Artifact: `TcNo-Acc-Switcher-Server.dll`, assembly version `2025.11.20.3`, .NET 9 CIL, x64.
- SHA-256: `1875d7c50362fc34c6a521ca9416edab10577a4ddf41267d82d98b5b52f0c185`.
- MVID: `b267c56e-a77f-43c0-a16a-dadbb84cd7cc`.
- Shipped PDB SourceLink points to commit [`cbf1435d30e6027732e35c5a37cdf1c619b73b25`](https://github.com/TCNOco/TcNo-Acc-Switcher/tree/cbf1435d30e6027732e35c5a37cdf1c619b73b25). The corresponding `Pages/Basic/BasicSwitcherFuncs.cs` was inspected. The earlier date-adjacent commit was superseded by this exact SourceLink pointer; no source code was copied into this implementation.

REA artifact evidence: `ev_2eb64f2ed6596fd170a26e62232efd0e14cbf9c62aeeec0266c083b5d6b0d508`.
REA selected member/CIL evidence: `ev_584d38d98160864c7205989b3566417d17dd95ac306729c5526990344233dfda`.
REA method view: `ev_7d5c9b8b474e55ba125b6b2ec66bd5a4f65e12053c4f1770021556de239fc9a0`.
These identifiers refer to retained session evidence; they are not public URLs. Managed metadata and decoded call anchors are static evidence, not decompilation or runtime observation.

## Observed mechanism

The installed Ubisoft definition uses a shared platform engine. Its login files are `ConnectSecureStorage.dat`, `settings.yaml`, `user.dat`, and `logs/launcher_log.txt`; identity is obtained from a `User:` match in the log. `ExitBeforeInteract` is enabled. The definition lists Ubisoft processes to stop, login paths to clear, additional optional cache tools, and separate backup paths for savegames. Cache/backup declarations do not mean every switch clears or restores those paths.

REA's installed CIL call graph links `SwapToBasic` to `SwapBasicAccounts` (`0x060002bd`), then process termination, `GetUniqueId`, refresh of a known outgoing account, `ClearCurrentLoginBasic`, `BasicCopyInAccount` (`0x060002c5`), and optional launcher start. `BasicAddCurrent` (`0x060002c8`) calls process termination when configured, resolves the identity, and copies configured files. `GetUniqueId` (`0x060002cb`) routes the Ubisoft file/regex case through `RegexSearchFileOrFolder`.

The SourceLink source corroborates the ordering: read ID-to-label mapping, stop platform processes, save a recognized outgoing account, clear current paths, restore the target cache, and start Ubisoft if enabled. Saving creates an account cache and updates the ID mapping. Missing files can be tolerated when `AllFilesRequired` is false. All three local TCNO account directories were found; a sampled directory lacked `user.dat`, so requiring that file would reject an existing snapshot.

Error behavior in the matched source is mixed: process-stop and copy checks can return early, registry errors can fail the operation, missing optional files can be logged and tolerated, and selected exceptions are swallowed or shown as toasts. The inspected switch path does not establish a transaction spanning the file set or a fresh-login verification gate. This is a bounded observation about those paths, not a whole-product security assessment or a claim about every TCNO feature.

## Intentional differences

The implementation is independent C# code within the existing .NET Framework WinForms application. It encrypts its own session snapshots and metadata with DPAPI CurrentUser, uses opaque filenames and neutral labels, imports copies only, preserves original TCNO data, and never restores old logs or broad caches.

Only the three explicit session filenames can be replaced. Secure storage must be nonempty; other files can be absent, and rollback restores original absence. A durable encrypted journal is written before replacement. Failed rollback retains that journal; all ordinary client launches are blocked until explicit recovery. Linked paths are rejected. A matching fresh `User:` marker from a bounded log tail is required before game relaunch, and identity is checked again after cleanup. This is launcher account evidence, not independent server-side authentication verification. A changed Ubisoft log format fails closed and requires a compatibility update.

Recovery also records an encrypted checkpoint containing session-file fingerprints, the previous identity when known, and a hash of login evidence. It stores no additional session copy. This prevents a newer stale log marker from mislabeling restored files. After recovery, changed files without new identity evidence cannot refresh a saved account; an already verified live login may refresh its tokens under the same identity. Forget removes the account snapshot and clears its identity from a matching checkpoint. An encrypted pending journal also binds the target identity and prior evidence, allowing an explicit late **Check sign-in** to finish authentication safely without automatic game launch.

Account diagnostics deliberately omit raw exceptions and account values. The switcher makes no network requests for account handling or avatars; Ubisoft and the existing explicitly invoked report submission retain their own network behavior. No real login snapshots are test fixtures or release assets.

## Live acceptance checklist — pending

1. Exit the old Quick Actions instance before opening the accounts candidate. Import the three TCNO copies; check that only Account 1/2/3 appear and originals still exist.
2. With For Honor closed, switch through each account and back. Check the actual identity privately in Ubisoft and confirm the switcher reports matching fresh evidence.
3. Restart Quick Actions and confirm labels and account entries persist. Rename one label, refresh the matching account, and confirm a mismatched refresh is refused.
4. With For Honor running outside a match, choose **Close, switch & launch**. Confirm process exit, Ubisoft switch, and the correct account in the reopened game. Repeat across all three accounts.
5. If Ubisoft asks for authentication, complete it there. Confirm that an unconfirmed or mismatched login never automatically launches the game. If authentication completes after the initial wait, use **Check sign-in** to save the renewed session; confirm the game does not start automatically. Also test **Recover previous session** as the alternative.
6. Confirm the switcher's aliases suit recording. Ubisoft/game overlays can still reveal the real account name; this feature does not conceal those external interfaces.

7. At an account's Ubisoft login prompt, choose **Cancel sign-in wait**, select a different saved account, and switch. Repeat after a timeout and after restarting Quick Actions with the login still unconfirmed. Confirm the alternative account verifies without requiring authentication of the abandoned account, and the abandoned saved session is unchanged. The vault format is unchanged by this fix.

8. Right-click the tray icon. Confirm **Stop For Honor and Ubisoft** appears directly below the Ubisoft controls, followed by **Switch accounts**. Hover to see saved aliases. Test account selection both with the game closed and running: it should verify Ubisoft and automatically launch For Honor. Authentication failures must retain the cancel/check/recovery flow without automatically launching the game. Test Stop both: the game must exit before Ubisoft stops, with no relaunch. Failed game termination must leave Ubisoft running and offer the existing recovery flow.

Automated verification uses synthetic files and mocked clients. It cannot certify Ubisoft's current authentication behavior or live For Honor entitlement/launch acceptance.
