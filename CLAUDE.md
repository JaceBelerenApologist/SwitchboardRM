# CLAUDE.md: Switchboard Remote Manager

This file is read at the start of every Claude Code session in this repository. It records how the maintainer works,
how the project is built and released, how the code fits together, and the lessons that cost real time to learn.
**Treat this repository as public (MIT)** (it may be private at times, but is written to be publishable). Never
write organisation-specific data here or anywhere in the repo: no tenant IDs, app IDs, account names, role ARNs, AWS
account numbers, hostnames or certificate details.

---

## 1. What this is

**Switchboard Remote Manager** (`SwitchboardRM.exe`, called *AWS RDP Launcher* before 2.0) is a Windows desktop app
(WinForms, .NET 10, self-contained single-file) for reaching servers from one tabbed window:

- **AWS servers** (EC2, and non-EC2 machines managed by Systems Manager) listed per profile and region, connected
  through **Session Manager tunnels**: Remote Desktop (embedded MsRdpClient ActiveX) or SSH (embedded terminal). No
  open inbound ports needed. Start, stop and reboot instances.
- **Saved connections** (direct RDP / SSH, not AWS), importable from RDCMan, mRemoteNG, `.rdp` files and PuTTY.
- **VNC** in tabs (noVNC, built in): saved VNC connections, and AWS servers through a tunnel to port 5900.
- **Managing AWS servers** without the console: the Server window (details, screen and log, tags, protection,
  instance type, disks, network, images and snapshots, Run command, patches, terminate), the New server wizard,
  port forwarding, bulk start/stop/reboot, and **Volumes and snapshots** (every EBS volume and snapshot, Add disks,
  cleanup).
- **Tools** (3.35.0): SSH keys (generate, passphrase, agent, permissions, put on servers, EC2 key pairs, a key per
  server/connection, EC2 Instance Connect), a password generator with a clipboard that clears itself, and resetting a
  Windows server's local password through Run Command.
- **Local shells** in tabs (Command Prompt, PowerShell 5.1/7, Git Bash, WSL distributions), **Claude Code** in a
  terminal tab, and **claude.ai** in a web tab.
- **Comfort:** tabs and layout restored at start-up (remote tabs reconnect by themselves), automatic reconnect after a
  lost connection, Connect as, tab and server tooltips, themes/fonts, system tray, one copy at a time, self-updating.
- **Sign-in to AWS:** built-in Microsoft Entra ID (SAML) sign-in, AWS IAM Identity Center (SSO) via the AWS CLI, or
  any profile with its own keys (access keys, a role with or without MFA, `credential_process`, another tool's keys).
  Status countdown, background renewal (Entra only), sign-out on close (only what Switchboard signed in).

Primary user: the maintainer, an experienced IT administrator who signs in to AWS with a separate Entra admin account
(not the account signed in to Windows). Others may use it outside the maintainer's organisation, so generic behaviour
(SSO, no org assumptions) matters.

---

## 2. Working with the maintainer (read this first)

- **"No code changes yet" / "just discuss" means exactly that.** Explain, compare options, recommend, and wait.
  Only change code when asked ("do it", "build it", "go ahead", "make the changes").
- **Treat every detail the maintainer gives as deliberate.** Don't second-guess it or ask them to re-verify or
  troubleshoot something they've already stated. If something they report contradicts your expectations, the
  expectation is wrong: investigate the code.
- **Find the real cause before fixing.** Several bugs here took more than one attempt because the first fix treated a
  symptom (see section 9). Say plainly what the cause was, including when it was your own earlier mistake.
- **Test what can be tested, and say what can't.** Pure logic (parsing, file writers, key mapping, script steps)
  gets real tests; Windows-only UI behaviour gets a clear "check this on Windows" note. Never claim untested things work.
- **Every app change gets a version bump and a CHANGELOG entry** (section 5). Repo-only changes (workflow, scripts,
  README) don't bump the app version unless they change what a release contains and the maintainer wants it out.
- **Versions and pushing:** the maintainer pushes releases and says when a version has gone out. Until then, fold
  further fixes into the unreleased version; once it's pushed, the next change starts a new one (PATCH for fixes,
  MINOR for features). Unsure? Ask. A big feature is **one version**, not a string of revisions: settle its whole scope
  first (discuss, mock up), then build it in one go when told ("do it as a one-shot").
- **Design before code for anything visual:** offer options, mock-ups or previews (an image is fine), and let the
  maintainer choose. "Treat every detail as deliberate" applies to their choices too (exact colours, naming
  conventions, defaults).
- **Be economical with usage:** keep each session to one task; don't re-read huge files (`MainForm.cs` is ~5,500
  lines): `grep` for the method, then read just that range. Build (`dotnet build`) to find compile errors yourself
  rather than handing them back.
- **Pushing is the maintainer's decision, every time. Permanent rule.** Claude doesn't push on its own initiative;
  nothing carries the decision over from an earlier push or session. When a change is ready, say so and wait.
  **Only when the maintainer explicitly says to push** (that time), run `git-release.ps1`
  (`powershell -ExecutionPolicy Bypass -File .\git-release.ps1`): never a plain `git push`. Never tag, publish a
  release by other means, or touch GitHub settings.
- **Build with `publish.cmd`:** after making a change, build it with `.\publish.cmd` (it runs `dotnet publish`; it
  ends with `pause`, so run it as `cmd /c "publish.cmd < nul"`) rather than `dotnet build`: that puts the change in
  `output\SwitchboardRM.exe`, the copy the maintainer runs and tests on their own PC. They don't use the GitHub
  Actions build. `publish.cmd` always exists and must always end with a working `output\SwitchboardRM.exe`; after
  running it, check the exe is there (and fix the cause if it isn't).
- **A push request means it's already tested:** the maintainer tests the `publish.cmd` build on their own device
  before asking for a push. When they say push, run `git-release.ps1` straight away: don't build again first.
- **Don't install or remove software on the maintainer's PC unless asked.**
- Answers: direct, structured, no filler. Explain the "why" briefly; give exact commands/paths when action is needed.
  Wording in the app's UI: plain English, specific, honest about limits (see section 8).

---

## 3. Build, run, release: commands

All from the project folder, on Windows, with the **.NET 10 SDK**.

| Task | Command |
|---|---|
| Build after a change (the maintainer's test copy; run it before saying a change is done) | `.\publish.cmd` (see section 2) |
| Compile check only | `dotnet build` |
| Run (development) | `dotnet run` (uses the project's own `tools\` folder in place) |
| Publish (self-contained single file) | `.\publish.cmd` → `output\SwitchboardRM.exe` + `output\tools\` + `output\fonts\` |
| Collect bundled tools into `tools\` | `powershell -ExecutionPolicy Bypass -File .\collect-tools.ps1` |
| Update installed tools, then collect | `powershell -ExecutionPolicy Bypass -File .\update-tools.ps1` (`-CheckOnly`, `-NoCollect`) |
| Build an unsigned test installer | `.\publish.cmd`, then `powershell -ExecutionPolicy Bypass -File .\build-installer.ps1` (needs Inno Setup 6) |
| Release | bump `<Version>` + CHANGELOG, then `powershell -ExecutionPolicy Bypass -File .\git-release.ps1` (it pushes: **only when the maintainer explicitly says to push, that time**) |

`git-release.ps1`: reads the version from the `.csproj`, refuses a version already released (tag exists here or on
GitHub), checks the CHANGELOG has a section for it, refuses files over 50 MB and anything that looks like a secret
(`*.pfx`, `*.p12`, `*.pem`, `*.key`, `.env`, `credentials.json`, `settings.local.json`; also in `.gitignore`), commits everything (`Release X.Y.Z` +
changelog notes), rebases onto GitHub if behind, pushes. **It does not tag**: the workflow creates the tag and the
release. `-DryRun` previews, `-Yes` skips the prompt, `-Version` overrides.

---

## 4. CI / GitHub Actions (`.github/workflows/build.yml`)

Runs on `windows-latest`.

- **Push to `main`:** full build with tools bundled. A step *"Will this build publish a release?"* decides: if
  `<Version>` has no GitHub release yet, the run publishes **Release `vX.Y.Z`** (tag created on that commit) titled
  **`SwitchboardRM vX.Y.Z`**, with the setup `.exe` and the zip, and that version's CHANGELOG section as notes; it then
  keeps **no** artifact (the release has the files). Otherwise the build is kept as an artifact for **7 days**.
  An existing release is never replaced.
- **Pull requests:** compile only (no tools, no secrets), in their own `compile` job with a read-only token. The
  workflow's default permission is `contents: read`; only the `build` job (not run for PRs) has `contents: write`.
- **Manual run:** full build (tools optional), artifact only; tick *Publish the release* to release the current version
  (**from `main` only**: other branches aren't signed, so the run fails rather than release; the publish step also
  refuses unless `SIGN` is true and the exe and setup are signed). Inno Setup is installed in its own step, before the
  signing certificate is on disk.
- **Signing:** builds of `main` run in the **`release` environment** (restricted to `main`), whose secrets
  `SIGNING_PFX_BASE64` and `SIGNING_PFX_PASSWORD` hold an organisational code-signing certificate (internal AD CS,
  not publicly trusted). `SwitchboardRM.exe`, the installer and its uninstaller are signed SHA-256 with a timestamp
  (DigiCert, fallback Sectigo) using the newest x64 `signtool.exe` from the Windows SDK. A `main` build without the
  secrets **fails** rather than publishing unsigned. The PFX is written to `RUNNER_TEMP` only for the signing step and
  deleted. The internal CA isn't trusted on GitHub's runners, so the workflow checks *signed + timestamped + signer*,
  not chain validity.
- **Check the bundle:** fails if `output\` lacks `SwitchboardRM.exe`, `tools\session-manager-plugin\…exe`,
  `tools\aws-cli\aws.exe`, `tools\conpty\conpty.dll`, `tools\conpty\OpenConsole.exe` or `THIRD-PARTY-NOTICES.txt`, or
  if retired folders (`tools\node`, `tools\aws-azure-login`, `tools\chromium`) are present.
- **Installer** built by Inno Setup (installed via Chocolatey if missing), signed via ISCC `/Ssigntool=` (lesson 4).
- Actions **storage** filled up once (artifacts of ~1 GB builds at 90-day retention). Hence 7-day retention and
  no artifact on release runs. Keep it that way.

---

## 5. Versioning and CHANGELOG

- `MAJOR.MINOR.PATCH` in `SwitchboardRM.csproj` `<Version>`. **PATCH** = fixes; **MINOR** = new features or behaviour
  changes; **MAJOR** = removing something or breaking existing setups (3.0.0 removed aws-azure-login).
- Every version has a `## X.Y.Z (YYYY-MM-DD)` section at the top of `CHANGELOG.md` (newest first). Bullets in plain
  English, user-facing, explaining what changed and why it matters; fixes start with **"Fixed:"** and state the cause.
- **The date is today's real date** (the day the version is written/released), never the previous entry's date plus
  one. Several versions on the same day share a date. Check the actual date before writing the heading.
- `CHANGELOG.md` is embedded in the exe and shown in-app (Settings > About > *What's new in this version*; Help > About opens that page). The workflow publishes the matching
  section as release notes, so it must exist before releasing.
- If several changes accumulate before a release, they share one version; if a version was already released,
  start the next one. Ask when it's unclear whether a version went out.

---

## 6. Architecture map

| File | Responsibility |
|---|---|
| `Program.cs` | Entry: `FontLoader.LoadAll()`, `TERM=xterm-256color`, crash marker (`RunMarker`), `StartupContext` (splash → `MainForm.PrepareAsync`), crash clean-up (signs out leftover keys if the last run didn't exit cleanly) |
| `AppInfo.cs`, `SplashForm.cs` | `AppInfo`: name, short name, data folder name (`DataName`, don't change), GitHub repository for updates, version/copyright read from the assembly. `SplashForm`: the start-up card (themed, own painting) showing each step while signing in and loading |
| `MainForm.cs` (~5,500 lines) | Main window: toolbar, menus, server list, tabs, docked terminal panel, connect flow, sign-in/renewal heartbeat, shells, Claude tabs, tab keys, wake/unlock handling, update notice, New server entry points, system tray |
| `AwsServices.cs` | `Aws` (config/credentials paths, `ConfigValue`, `SetConfigValues`, `SetCredentials`, `SignOutAsync`, profiles list/remove, identity), inventory (SSM + EC2 per region), Session Manager tunnel (SDK `StartSession` + `session-manager-plugin.exe`), instance actions |
| `EntraSignIn.cs` | Built-in Microsoft sign-in: SAML request, WebView2 sign-in window, hand-off capture, roles, STS `AssumeRoleWithSAML`, writes keys |
| `ProfileSetup.cs`, `ProfileForms.cs` | Add / Edit / Remove profiles in-app: Microsoft (Entra) form with *Check sign-in* (lists roles), SSO form, `AccessKeysProfileForm` (3.35.0: key ID + secret to `~/.aws/credentials` via `SetCredentials`, region to config, *Check keys* = STS GetCallerIdentity), `MfaCodeForm`. `AddProfileForm.Kind` = Microsoft / Sso / AccessKeys; `Edit` picks the form by `Aws.KindOf` / `SourceOf` (role / credential_process / another tool's keys: a note, left as is; nothing yet: asks the kind) |
| `RdpHost.cs` | MsRdpClient ActiveX host (AxHost), dynamic resolution, focus-release event sink |
| `TerminalHost.cs` | WebView2 + xterm.js terminal page, input/output bridge, fonts-folder fonts sent to the page, schemes, app shortcuts from JS, Enter = restart / Esc = close after the session ends |
| `PseudoConsole.cs` | ConPTY: Microsoft `conpty.dll` (with `ConptyReparentPseudoConsole` → WAM works) or built-in fallback; env block, working dir, job object, suspended start; `STARTF_USESTDHANDLES` with null handles (lesson 49) |
| `Shells.cs` | Shell discovery (cmd, Windows PowerShell, PowerShell 7, Git Bash, WSL — re-listed on menu open, throttled), default shell, Claude Code detection + installer command |
| `ServerLaunch.cs` | New server: curated AWS images (SSM public parameters `/aws/service/ami-windows-latest`, `ami-amazon-linux-latest`, Canonical Ubuntu) + own AMIs, instance types by architecture, VPCs/subnets/security groups, key pairs, instance profiles (IAM, flags `AmazonSSMManagedInstanceCore`), reading a server to clone, `RunInstances` (IMDSv2 required) |
| `NewServerForm.cs` | The New server wizard: 1 Server (prices, disks), 2 Network (`InterfaceEditor` per network interface), 3 Access and protection, 4 Review (cost estimate); remembered per-region choices (`AppSettings.LaunchDefaults`). The instance type box is typeable and filtered by
`ComboSearch` (lesson 51; `_allTypes` holds the full list). `_subnetLabel` loses its top gap when the VPC row is hidden. Several servers (3.35.0): `_count` (1-`MaxServers` 10), `NamesFor` (web → web-01..., counts on from a trailing number, keeps its width), spreading (`_spread`/`_spreadList`, other subnets pre-ticked by `SubnetStem`; single interface only), names dealt round-robin over `LaunchSubnets()`, one `ServerLaunch.LaunchAsync(spec, names, subnetId)` per subnet; `LaunchedServers` → MainForm `SelectServers` |
| `Updater.cs` | GitHub `releases/latest` check, install detection (Inno uninstall key `{AppId}_is1`, HKLM = all users, HKCU = per user), download (random folder, held open until run) + size/SHA-256 check, WinVerifyTrust + same-publisher check by **key** (3.32.2: trusted here = update trusted + same subject + same issuing/root CA key; untrusted here = same signing key), silent setup with `/SBUPDATE=1` (`runas` for all-users, so a declined prompt keeps the app open); policy `DisableUpdateCheck` |
| `ClaudeWeb.cs` | The claude.ai tab (WebView2, own profile, sign-in pop-ups kept, other links to the default browser) |
| `TerminalSchemes.cs` | Terminal colour schemes + generated PowerShell styling (`-EncodedCommand`, avoids execution policy) |
| `Theme.cs` | Palettes, accent math (WCAG), fonts (drop-downs, toolbar ones too, get Windows's own `DarkMode_CFD` style, and their dropped-down list `DarkMode_Explorer`; number boxes, list boxes, lists, scrolling panels and multi-line text boxes `DarkMode_Explorer`, via `NativeDarkStyle`, also once their handle exists, with the app in dark mode and the frame repainted: lesson 50; plain ListViews get `ThemedListView.HeaderPainter` through `PaintHeader`), custom controls: `ThemedCheckBox`, `ThemedListView`, `ThemedTabControl` (+ button, shell icons, close ×), `AccentSwatch`, renderers, title bar |
| `SettingsForm.cs` | Settings pages: AWS profile, RDP credentials, Terminal & SSH, Appearance, About |
| `Models.cs` | `AppSettings` (settings.json), `Instance`, OS names, `Log` (rotation) |
| `ServerAdmin.cs`, `ServerForm.cs` | The Server window (Manage server, EC2 only): pages on the left, each built on first view and themed as shown. 3.7.0: Overview (details, disks, status checks, scheduled events), Screen and log (`GetConsoleScreenshot` with WakeUp, `GetConsoleOutput` Latest with fallback), Name and tags (`CreateTags`/`DeleteTags` diff, aws: tags untouched), Protection (`ModifyInstanceAttribute` one attribute per call, `Monitor`/`UnmonitorInstances`). 3.8.0: Instance type (stop → wait → `ModifyInstanceAttribute` InstanceType → start if it was running; stop protection respected; 3.32.2: once stopped, never cancelled by the window and always restarted if it was running: on the old type if the change fails, changed back if it won't start on the new one; the window asks before closing while `_busy`) and Disks (`ModifyVolume` + wait for optimizing/completed, then `ServerAdmin.ExtendScript` through Run Command; new disks via `AddDisksForm` (created, attached, brought online; nothing formats them: the unused `AddDiskAsync` / `FormatNewDiskScript` were removed in 3.32.2); the Linux `ExtendScript` grows the partition that *starts* last (AL2023/Ubuntu number their boot partitions 127/128 and 14/15); `DetachVolume` keeps the disk). In-OS scripts find the disk by its NVMe serial (volume ID without the dash); a partition without a letter reports `[char]0`, so letter checks use `-notmatch '^[A-Za-z]$'`. `ServerAdmin.RunScriptAsync` (AWS-RunPowerShellScript / AWS-RunShellScript, polls `GetCommandInvocation`) is the building block for the Run Command page. 3.9.0: Network (per interface: `ModifyNetworkInterfaceAttribute` Groups / SourceDestCheck, `Assign`/`UnassignPrivateIpAddresses` with the wizard's address check; instance profile via `DescribeIamInstanceProfileAssociations` then Associate / Replace / Disassociate) and Images and snapshots (`CreateImage` NoReboot = !reboot, tagged SourceInstance; `CreateSnapshots` for all disks at once; restore = `CreateVolume` from the snapshot + attach + `BringOnlineScript` on Windows, never touching the original disks). Pages load their lists on first view (`ShowPage` → Load…Async by page index). 3.10.0: Run command (one `SendCommand` to this server plus ticked peers of the same platform — online, same region, passed in by MainForm as `CommandTarget`s — then `GetCommandInvocation` per server; recent commands in `AppSettings.RecentCommands`) and Patches and agent (`DescribeInstanceInformation`, `DescribeInstancePatchStates`, `DescribeInstancePatches` State=Missing/Failed, `AWS-RunPatchBaseline` Scan/Install with RebootOption NoReboot by default, `ListInventoryEntries` AWS:Application). 3.11.0: Terminate button (Protection page, `TerminateForm`) |
| `VncHost.cs`, `Assets\vnc\` | VNC tabs (3.20.0): noVNC 1.5.0 (MPL 2.0) + Switchboard's `vnc.html`, embedded (`SwitchboardRM.vnc\<path>`) and served to WebView2 from the .exe at `http://switchboard.vnc/` via `WebResourceRequested`. `VncRelay` = loopback WebSocket server (random token in the path, `WebSocket.CreateFromStream` after a hand-made 101) relaying to the VNC server or the Session Manager tunnel (port 5900). Passwords: Credential Manager key `vnc:<host:port or instance id>`, value `user\u0001password`, tried once before asking. Page <-> host by web messages (credentials, connected, disconnected, securityfailure, clipboard, reconnect / cad, paste, focus, close) |
| `VolumeAdmin.cs` | EBS across the scanned regions (3.23.0): `VolumesAsync` / `SnapshotsAsync` (with AMIs needing each snapshot, and whether its source volume exists), `KeysAsync` (customer-managed KMS keys usable for EBS + AWS managed, account EBS default marked; AWSSDK.KeyManagementService), create (waits for available), attach, detach, modify, delete, snapshot, copy, tags; `MonthlyCost` estimates (Pricing API storage + gp3/io extras scaled by the region's gp3 price); `VolumeRules.Check` = EBS limits per type (gp3 baseline 3,000 IOPS at any size; 500 IOPS/GiB above it; throughput <= IOPS/4; gp3 max 64 TiB / 80,000 IOPS / 2,000 MB/s since AWS raised them on 2025-09-26; also checked by the Server window's Grow); `NextDevice` |
| `AddDisksForm.cs` | Several disks at once: rows (drive/name, size, type, IOPS, MB/s, cost, status), encryption key (last used per region in `AppSettings.LastKmsKeys`, else account default), tags (server's offered), attach. `ForServer` (Server window Disks page; names "Server - Drive") / `Standalone` (Volumes window; zone + optional server; or from a snapshot). Callers read `CreatedVolumes` (not `Created`: that's a built-in Control member), not DialogResult |
| `VolumesForm.cs`, `VolumeDialogs.cs` | AWS > Volumes and snapshots: pages Volumes / Snapshots / Cleanup like the Server window; small dialogs: `TagsForm`, `TypedConfirmForm`, `ModifyVolumeForm`, `ChoiceForm`. Each list page's search row is a `ToolRow` (first box on the heading's edge, buttons as tall as the drop-down, all centred on one line) |
| `NotesForm.cs` | Release notes viewer (update notice's What's new, Settings > About > What's new): `NotesView` parses the CHANGELOG's markdown (## version (date), - bullets with indented continuation lines and sub-points, 1. steps, **bold**, `code`, "Fixed:" shown as a FIXED tag) and lays it out and draws it itself, in the app font (an embedded browser couldn't use fonts-folder fonts) |
| `HoverTip.cs` | The tooltip card (server list and both tab strips): a click-through, never-activated window (`ShowWindow` SW_SHOWNOACTIVATE + `SetWindowPos` HWND_TOPMOST; not `TopMost = true`, which activated it) drawing a `TipContent` (title, subtitle, label/value rows with colour, tags, note). Any control: a hit-test (`Func<Point, object>`) and a card builder; it hides when the cursor isn't over the *same* item (`StillOverHovered`), when the main window isn't in front, and ignores mouse-moves without movement |
| `ShellIcons.cs` | Each shell's own program icon (cmd, powershell, pwsh, Git Bash's git-bash.exe, wsl, claude.exe), read at run time and cached; never bundled (other companies' artwork) |
| `SessionRestore.cs` | Restoring tabs: `tabs.json` (settings folder) holds `TabState`s in tab order (main, then docked) plus the selected index; terminal output (option, off by default) in `%LOCALAPPDATA%\SwitchboardRM\scrollback\tabN.txt`, read on close through `window.sbScrollback()` in terminal.html (last 5,000 lines, wrapped lines joined; ~3 s overall limit) and replayed dimmed by `TerminalHost.Replay`. Captured in `OnFormClosing` after the sessions question (`_closeConfirmed` / `_tabsSaved` stop it asking or saving twice when the close restarts after reading output). `RestoreTabsAsync` runs at the end of start-up: local tabs at once, the first 5 remote tabs reconnect, the rest become `_placeholders` that `ReconnectPlaceholdersAsync` reconnects in batches (see lesson 28): each connects **inside its placeholder's own TabPage** (`ShowSessionTab`), created hidden and brought up on first view (`ReviveHiddenTab`). AWS tabs wait in `_pendingRestore` until `_aws` loads. Tabs not reopened yet (`_toOpen`, `_opening1`, `_pendingRestore`, or the whole file before `_restoreStarted`) are added by `CaptureTabs`, so closing mid-restore loses nothing. `_closing` (set once exit is confirmed) stops restores and reconnects; `Abandoned(into)` drops a connection whose placeholder was closed meanwhile; a restore never asks about an offline server (the placeholder says why). Claude Code reopens with `--continue`; Connect as keeps the user, never the password |
| `PortForwarding.cs`, `TerminateForm.cs` | Port forwarding: `Tunnel.StartAsync(inst, profile, remotePort, remoteHost, localPort)` uses `AWS-StartPortForwardingSessionToRemoteHost` when a host is given (else `AWS-StartPortForwardingSession`); a fixed local port is checked free first. `MainForm._forwards` (`PortForward`) is shown in the non-modal `ForwardsForm` (Server > Port forwards) and disposed on exit. Terminate: `ServerAdmin.TerminationInfoAsync` lists disks deleted/kept (DeleteOnTermination) and protection; Terminate is enabled only when the typed name matches; afterwards MainForm closes the server's tabs and forwards. Bulk: the server list is multi-select; `RunActionAsync` runs Start/Stop/Reboot on every selected EC2 server after one confirmation (other commands use the first selected) |
| `SingleInstance.cs` | One copy per Windows session (setting `SingleInstance`, default on): named mutex `Local\SwitchboardRM.Running` claimed in `Program.Main`; a second start signals `Local\SwitchboardRM.Activate` (after `AllowSetForegroundWindow`) and exits; MainForm brings itself forward (from the tray too). `--updated` (installer relaunch after an update) waits up to 45 s for the old copy to exit (its watchdog ends it after 30 s). The crash marker is unaffected: `RunMarker` already ignores a marker whose process is still a running Switchboard |
| `PopoutForm.cs` | Pop out to own window (3.24.0): any session (main or docked tab) in a window of its own. `MainForm.PopOut` moves the session's **controls** into `PopoutForm.Body` (window shown and handles created first, then the controls, then the empty page leaves its strip; never the page itself, lesson 27); `ReturnFromPopout` reverses it into the strip it came from (`Session.Docked` = home). `Session.Popout` set while out; the page stays alive, keeps the title (the window follows `Page.TextChanged`) and its Tag gives the badge (`ThemedTabControl.DrawBadge`, shared with the strips). `ContentHost(s)` = where the controls are (the reconnect overlay goes there); `ShowSession(s)` brings a session forward either way. Bar: Return, Full screen (RDP/VNC; borderless over the screen, bar kept: Esc belongs to the session), Keep on top, Ctrl+Alt+Del, Reconnect. × closes the session (`CloseRequested`, ask = false), Ctrl+Shift+W asks; MainForm closes the window itself with `ClosingQuietly`. Saved in `tabs.json` after the tabs (`TabState.PoppedOut`, `WindowBounds`, `WindowMaximized`, `WindowFullScreen`, `WindowOnTop`); restored ones always reconnect at once (no placeholder) and go back out via `PopOutRestored`. Independent windows (no owner): they don't follow the main window to the tray |
| `Backup.cs`, `BackupForms.cs` | Export / import (3.27.0): one `.sbexport` = zip of `manifest.json` (format `switchboard-export`, version 1), `settings.json` (`Backup.PortableCopy`: AppSettings minus PC-only `ThisPcOnly`: window bounds, update bookkeeping, hints, current Profile), `connections.json`, `aws-profiles.json` (`ReadAwsSections`: `[default]`, `[profile X]`, `[sso-session X]` from config only, credential keys and nested service blocks skipped; applied with `Aws.SetSectionValues` after a `config.switchboard-backup`), `tabs.json` (`CaptureTabs`, scrollback cleared; import opens them via `OpenTabsAsync`, the start-up restore path), `passwords.encrypted.json` (Credential Manager entries via `ListUsers`/`Read`, AES-256-GCM, PBKDF2-SHA256 600k; wrong password = `DecryptSecrets` null). Connections merge by ID then protocol/host/port, or replace (backup first). Settings import copies onto the live `_settings` (else the next save would overwrite it), then re-applies look and columns |
| `SerialConsole.cs` | EC2 Serial Console (3.28.0): `NewKey` (RSA 2048; PEM PKCS#1 for ssh, `OpenSshPublicKey` writes the `ssh-rsa` line itself), `SendKeyAsync` (AWSSDK.EC2InstanceConnect `SendSerialConsoleSSHPublicKey`, port 0, valid 60 s), `WriteKeyFile` (`%LOCALAPPDATA%\SwitchboardRM\serial-keys`, ACL = this user only, else OpenSSH refuses it; deleted after 30 s / on end, leftovers by `CleanUp` at start), `Command` (`<id>.port0@serial-console.ec2-instance-connect.<region>.aws`, `-e none` so ~ and Esc reach SAC, `IdentitiesOnly`, no agent, `accept-new`), `Explain` (SDK exceptions → plain text; `AccessDisabled` → MainForm offers `EnableSerialConsoleAccess`). MainForm: `OpenSerialAsync` / `RunSerialAsync`, tabs badged `COM` (red, `SerialBadge` / `SerialTitle`, not `Badged`), `Session.Serial` (Kind stays Ssh; not saved in tabs.json; Reconnect → `RunSerialAsync`). Menu items need a running EC2 server, not Online (works without SSM) |
| `ServerSignIn.cs` | Per-server sign-in for AWS servers (3.29.0): `AppSettings.ServerUsers` (instance ID -> user), password in Credential Manager as `server:<instance id>` (one per server: local accounts share names like Administrator, not passwords). Used by `StartRdpAsync` (also for Connect as with the same user) and `SshCommand`; set from right-click > Sign-in for this server (`ServerSignInForm`, which for Linux also picks the server's SSH key: `SshKeyCombo` -> `AppSettings.ServerKeys`), Connect as's *Remember for this server*, or the Server window's Overview; shown in the server tooltip; cleared on terminate; hidden from Settings > RDP credentials; exported with the other passwords |
| `WindowsPassword.cs` | Get Windows password (3.29.0): `GetAsync` (DescribeInstances for the key pair + `GetPasswordData`), `Decrypt` (`RSA.ImportFromPem`, PKCS#1 v1.5; PKCS#1 or PKCS#8 PEM; OpenSSH-format and passphrase keys refused with plain text). `WindowsPasswordForm`: key pasted or read from a file **each time, never saved or remembered** (maintainer's choice), cleared after decrypting and on close; Copy; *Use it for this server's sign-in* = `ServerSignIn.Set(.\Administrator, password)`. Right-click (Windows EC2) and the Server window's Overview. `ResetServerPasswordForm` (3.35.0, right-click > Reset a password, online Windows EC2): `InsideRunner.RunAsync(InsideScripts.ResetPassword(...), secret: password)` (the password goes through the one-off server key, never as a parameter); success = output contains "The password was changed."; `!` lines are the error; optionally `ServerSignIn.Set(.\user, password)` |
| `PasswordGen.cs` | Password generator (3.35.0): `PasswordOptions` (in `AppSettings`), `PasswordGen.Generate` (`RandomNumberGenerator`; characters by rejection sampling until every chosen set appears; words from the embedded EFF large word list `Assets\wordlist\`, CC BY 3.0 US, credited in the README), `Bits` / `Strength` / `MeetsWindowsComplexity`. `SecureClipboard.Copy` sets ExcludeClipboardContentFromMonitorProcessing, CanIncludeInClipboardHistory = 0 and CanUploadToCloudClipboard = 0, clears after 30 s if unchanged, `ClearNow` on exit. `PasswordGeneratorForm`: `ShowTool` (Tools menu, one window), `Pick` (modal, "Use this password"), `DiceButton(settings, boxes)` next to new-password boxes; length/words = `ThemedSlider` (`Slider.cs`: own-drawn, accent fill, round handle, mouse/wheel/keys; TrackBar ignores the dark theme); a new password from the arrow inside the password box (`Theme.AddBoxButton`, the same in-box button as the password eye) or F5 |
| `SshKeys.cs` | SSH keys (3.35.0): `Scan` (~/.ssh private keys + key files chosen anywhere), `Read` parses OpenSSH (`openssh-key-v1`, cipher none = no passphrase, public blob in clear) and PEM (RSA/EC via .NET; encrypted PEM = type only, the .pub gives the rest); fingerprint = SHA256 base64 without padding (matches `ssh-keygen -l`). `OthersCanRead` (any allow entry but me, SYSTEM, Administrators) / `RestrictToMe`. `AgentAsync` (`ssh-add -l -E sha256`: exit 1 = running, empty; 2 = not reachable), `EnableAgentAsync` (elevated `Set-Service ssh-agent`). `RunPromptedAsync` drives ssh-keygen / ssh-add in a hidden `PseudoConsole` and types each answer when its prompt appears (passphrases never on a command line); `GenerateAsync`, `SetPassphraseAsync`, `AddToAgentAsync`. `AuthorizedKeysScript` (bash for Run Command: values in base64, key matched by its blob, `!` lines = errors). `SendInstanceConnectKeyAsync` (`SendSSHPublicKey`). Key choice values: a path, `InstanceConnect`, `UsualKeys`, "" = Settings |
| `SshKeysForm.cs` | Tools > SSH keys (3.35.0, the approved mock-up): `ThemedListView` with state dots (green passphrase, amber none, red others can read), notes with links (Fix permissions, passphrase, Show in folder), agent state + *Turn on the SSH agent*; dialogs `NewSshKeyForm`, `PassphraseForm`, `SecretPrompt`, `PutKeyForm` (plain ListView: ThemedListView draws no tick boxes; *Use this key for these servers' SSH tabs*), `ImportKeyPairForm` (`ImportKeyPair`; the .NET SDK wants `PublicKeyMaterial` already base64-encoded; EC2 takes RSA and ed25519 only), `SshKeyCombo` (the key picker in ServerSignInForm and ConnectionForm). `SshKeyContext` = what MainForm passes (servers, saved connections, regions, default user) |
| `InsideRunner.cs`, `InsideScripts.cs`, `InsidePage.cs` | Inside the server (3.30.0), Server window page 10, all through Run Command. `InsideRunner.RunAsync(body, ct, timeout, secret)` wraps the body (`WindowsWrap` / `LinuxWrap`: helpers `F` tab-joined row, `Native`, `D`, `Arg`; Linux body in `sb_body()`, so `return 1`, not `exit`), gzips + base64s the output (`SBZ1:` one piece, `SBZN:<n>:` parts kept in `%windir%\Temp\sbrm-<token>.txt` / `/tmp/sbrm-<token>` and fetched 23,000 chars at a time: GetCommandInvocation stops at 24,000). Output lines: tab-separated rows, `!` errors, `#` summary, char 31 = newline in a field. Script values go in base64 (`InsideScripts.A`). **Passwords never go in parameters:** a first command makes a one-off RSA key on the server (Windows machine CSP container `SwitchboardRM-<key>`; Linux openssl, umask 077), the client encrypts (PKCS#1), `SecretPrelude` decrypts into `$sbSecret` / `$sb_secret` and deletes the key. `SgRule` / `SecurityRules` = the server's security group rules (view only) and `Covers` / `Dangerous`, also matched to listening ports. `InsidePage` = sections (buttons; selected one Tag "primary" so `Theme.Apply` keeps it) of `InsideView`s (table or text, options, filters, `Post`, actions = `InsidePlan`s), shown by `InsideTable`; `AskForm` = small input dialog. `Get-Process -IncludeUserName` needs elevation (falls back without users); CPU % is sampled over 1 s (the perf counter class reads 0 for most); Store-app firewall rule names are `@{...}` resource strings (shown shortened, the real name kept as the last field for toggling) |
| `CloudWatchAdmin.cs`, `MetricChart.cs`, `ServerFormGraphs.cs` | Graphs and alarms (3.30.0), Server window page 11 (`GraphsPage`; ServerForm is `partial`, the page lives in `ServerFormGraphs.cs`). `CloudWatchAdmin.ChartsAsync`: one paginated `GetMetricData` for AWS/EC2 (CPU avg/max, Network/EBS sums converted to Mbit/s, MB/s, ops/s by the period, status checks, `CPUCreditBalance` for t types) plus CWAgent metrics found by `ListMetrics` with dimension InstanceId (`mem_used_percent` / `Memory % Committed Bytes In Use`; `disk_used_percent` by `path` / `LogicalDisk % Free Space` by `instance`, shown as used = 100 - free, `_Total` skipped). Periods: `RangeFor` (60 s only with detailed monitoring, 900 s for 3 days, 3600 s for 7/30). `AlarmsAsync`: `DescribeAlarms` (MetricAlarm) filtered to dimension InstanceId = this server (also inside metric-math alarms); `Condition` = readable text; `SetActionsAsync` = Enable/DisableAlarmActions. `MetricChart` = own GDI+ graph: validated categorical colours (light/dark steps), 2 px lines broken at gaps > 2.5 periods, scale from 0 to a nice top (`NiceCeiling`, `Ticks` always reach the top), dashed alarm thresholds (only alarms on the same metric and unit: `ChartSpec.AlarmMetrics`), shared crosshair (`HoverChanged` / `HoverTime`), right-click CSV. Its method is `Display`, not `Show` (Control.Show) |
| Server window, modeless (3.32.0) | `ManageServerAsync(inst, page)` opens a `ServerForm` with `Show()` (unowned, own taskbar button), one per server in `MainForm._serverWindows` (open again = `OpenPage` + Activate); `ServerPage` enum = page indices; Changed / Terminated handled in `FormClosed`. The Close button calls `Close()` (a DialogResult closes only dialogs). Main window close: `CloseServerWindows()` first (each guard may ask; one kept open cancels the exit); `OnFormClosed` uses `CloseQuietly()`. Toolbar `_btnServer` (drop-down of pages) and right-click Inside / Graphs |
| `ServerPanel.cs` | Details panel under the server list (3.32.0): owner-drawn `ServerPanel` (docked bottom in `_split.Panel1`, WinForms `Splitter` above it; `AppSettings.DetailsHeight` / `DetailsCollapsed`, sized by `MainForm.SizeDetails`). Fed by `UpdateActionStates` (`ShowServer(Selected(), Profile)`: the same server again only redraws), rows from `MainForm.TipFor` (so it matches the tooltip). EC2 only: `ServerAdmin.ScreenshotAsync` (WakeUp, as the Server window), `CloudWatchAdmin.CpuLastHourAsync`, `AlarmsAsync(..., maxAge)` (region alarms cached and shared); loads 400 ms after the selection settles, cached per profile+server (screenshot 60 s, CPU 1 min in 1-minute periods (3.36.0), alarms 5 min; a state change makes them stale), only while expanded and the window is showing. Links / header button call `ManageServerAsync(inst, ServerPage)`. Helpers are `Draw` / `Measure`, not `Text` / `Width` (Control members). 3.32.1: the body scrolls (`_scroll`, own thin bar `_bar` / `_thumb`, wheel, drag, page click; `_contentHeight` from the last paint, repainted when the bar appears/goes); `TextRenderer` ignores `Graphics.SetClip`, so the header (local `Header()`) is drawn again after the body when scrolled; body hits above the header line don't count. Truncated lines (`_clipped`) show their full text as a tooltip |
| `ListChrome.cs` | The server list's look (3.34.0): `ChipToggle` (a CheckBox drawn as a pill: the Hide offline / Windows only filters, on their own row under the search box with `_shownCount`) and `ListScrollHost` (the list inside an inner clip panel sized so its native bars fall just outside it; thin themed bars in strips on the right and, when the columns don't fit, the bottom read `GetScrollInfo` and scroll with `LVM_SCROLL`; wheel over the bottom bar or with Shift scrolls sideways). `ThemedListView` (Theme.cs) has no border, draws no row lines, a status dot (`DotColor`, from `MainForm.DotColorFor`) before the first column, a flat header (own WM_PAINT, lesson 32), muted Status text (coloured only when it needs attention), and gets its row height from an empty `ImageList` (font height + 9 px). Its `ScrollChanged` fires only for messages that can move the view (size, keys, scroll, wheel, item insert/delete, ensure visible, `LVM_SCROLL`) and never while the host is handling one (lesson 44) |
| `UnsavedGuard.cs` | "Close without saving?" (3.30.0). `UnsavedGuard.Attach(form)` hooks every input (incl. ones added later via ControlAdded) and counts a change only while that control `ContainsFocus`, so values filled in by code never count; read-only boxes and Tag `UnsavedGuard.Ignore` skipped. `Extra` = the window's own list of unsaved things (Server window: `UnsavedPages()` compares the pages with `_details`; Settings: a typed, unsaved RDP password), `KeepEditing` shows where, `Reset()` after a save, `Enabled = false` to close without asking. Never asks for DialogResult.OK or a close that isn't the user's (shutdown, app exit). Used by ServerForm, SettingsForm, ConnectionForm, profile forms, ServerSignInForm, NewServerForm, AddDisksForm, TagsForm, ModifyVolumeForm; not by prompts/launchers (Connect as, port forward, AskForm, confirmations) |
| `ConnectAsForm.cs` | Connect as dialog; the session carries `AsUser` / `AsPassword` (memory only), used by `StartRdpAsync` and `SshCommand`, kept on reconnect; Connect as always opens its own tab |
| `Connections.cs`, `ConnectionImport.cs` | Saved connections (connections.json), connection dialog (also "connect now"), importers |
| `CredentialStore.cs` | Windows Credential Manager (`SwitchboardRM:<user>`) |
| `Tools.cs` | Bundled tool locations (`tools\`), About-page tool list |
| `ProcessJob.cs` | Job object (kill-on-close) for every helper process; `RunMarker` (crash detection) |
| `TabHotkeyHook.cs` | Low-level keyboard hook for Ctrl+Alt+Left/Right inside Remote Desktop |
| `FontLoader.cs` | Fonts from `fonts\` next to the exe (private to the app) |
| `AppIcon.cs` | Icon + `TaskbarIcon` (class icon fallback, re-sent on wake/display change). The icon (3.34.0) is drawn from `Assets\icon-source\icon.svg` (48 px and up) and `icon-small.svg` (32 px and down: no border, heavier strokes), rendered per size and packed into `app.ico` (BMP frames up to 128, PNG at 256) + `app.png` |
| `Cli.cs` | Runs helper CLIs hidden (used for `aws sso login/logout`) |
| `installer\SwitchboardRM.iss` | Inno Setup: per-user or all-users install, upgrades, silent install, signing hook |
| `Assets\terminal\` | `terminal.html` (placeholders `/*THEME*/`, `/*FONT_FAMILY*/`, `/*FONT_SIZE*/`), xterm.js 5.5.0 + fit 0.10.0 |
| Scripts | `collect-tools.ps1`, `update-tools.ps1`, `build-installer.ps1`, `git-release.ps1`, `publish.cmd` |

---

## 7. How the key parts work

### 7.1 Microsoft (Entra ID) sign-in: `EntraSignIn.cs`
Reads the profile's `~/.aws/config` keys **under aws-azure-login's names** (kept for compatibility):
`azure_tenant_id`, `azure_app_id_uri`, `azure_default_username`, `azure_default_role_arn`,
`azure_default_duration_hours`, `azure_default_remember_me`, `region`.
1. Builds the SAML `AuthnRequest` exactly as aws-azure-login did (NameIDPolicy `emailAddress`), raw-deflate + base64
   → `https://login.microsoftonline.com/<tenant>/saml2?SAMLRequest=…&login_hint=<account>`. ACS endpoint by region:
   `signin.aws.amazon.com/saml`, GovCloud `signin.amazonaws-us-gov.com/saml`, China `signin.amazonaws.cn/saml`.
2. Sign-in window = WebView2 with its own user data folder `%LOCALAPPDATA%\SwitchboardRM\SignIn`,
   `AllowSingleSignOnUsingOSPrimaryAccount = false` (never silently uses the Windows account).
3. `AddWebResourceRequestedFilter` on the ACS endpoints **before** navigating, so the POST with `SAMLResponse` is
   always caught (no race), answered locally ("Signed in…"), window closed.
4. Roles from the `https://aws.amazon.com/SAML/Attributes/Role` attribute (pair order either way): the only one,
   the profile default, or a picker (interactive only).
5. STS `AssumeRoleWithSAML` with `AnonymousAWSCredentials`, duration from the profile; keys written to the profile's
   `[name]` section in `~/.aws/credentials`: `aws_access_key_id`, `aws_secret_access_key`, `aws_session_token`,
   `aws_expiration` (ISO 8601 UTC). Only those keys change; written via temp file + move.
- **Background renewal:** same flow in a hidden off-screen window; succeeds only with a remembered session
  ("Stay signed in"); gives up after 45 s and the status asks the user to sign in.
- Returns `(Code, Out, Err)`: 0 = signed in, -2 = cancelled, else failure text.
- `GetSamlAsync` is reused by the profile form's *Check sign-in* (no keys written).

### 7.2 SSO profiles
Detected by `sso_start_url` / `sso_session`. Sign-in/out run `aws sso login/logout --profile X` through the bundled
or installed AWS CLI. SSO form writes `sso_start_url`, `sso_region`, `sso_account_id`, `sso_role_name`, `region`.
The AWS CLI is bundled **only** for this and for `aws` in shells (decision: keep it bundled for now; SDK-based SSO
deferred because nobody can test SSO yet).

### 7.2b Profiles with their own keys (3.35.0)
`Aws.KindOf(profile)`: **Microsoft** (`azure_tenant_id`), **Sso** (`sso_start_url` / `sso_session`), else **Other**
(`SourceOf`: AccessKeys, TemporaryKeys = another tool's, Role = `role_arn`, Process = `credential_process`, None).
For Other, Sign in = `CheckOwnKeysAsync` (identity check, plain advice per source if it fails); no renewal (`ShouldRenew`
/ `EnsureSignedInAsync` only renew Microsoft); Sign out refuses (a message) and `SignOutAsync` never touches them.
**MFA** (`role_arn` + `mfa_serial`): the SDK gives `AssumeRoleAWSCredentials`; `Aws.Credentials` sets
`Options.MfaTokenCodeCallback` → `Aws.MfaCodePrompt` (MainForm `AskMfaCode`, on the UI thread, `MfaCodeForm`) and keeps
that credentials object per profile until the AWS files' write times change (`ForgetMfa` on Sign in / Sign out), so the
code is asked once per role session. `Aws.Quietly()` (AsyncLocal) wraps background work (`QuietIdentityAsync` for the
start-up and heartbeat checks, automatic refresh): there the callback throws `Aws.MfaNeeded` instead of prompting
(matched by `LoginPattern` → "Signed out"). A cancelled prompt isn't repeated for 20 s (parallel region calls).

### 7.3 Sign-in status and renewal (MainForm)
Expiry from `aws_expiration` in the credentials file; countdown in the toolbar; periodic AWS identity check;
"Keep me signed in" renews in the background before expiry; paused while Windows is locked/asleep (cancels a running
renewal); sign-out on close removes only temporary keys (never the `[profile]` heading), and only of the profiles
`Aws.ProfilesToSignOut` picks (see lesson 11).

### 7.3b Automatic refresh of the server list
`AppSettings.AutoRefreshMinutes` (default 5, 0 = off; Settings > AWS profile > Server list). `_autoRefreshTimer`
ticks each minute; `AutoRefreshTickAsync` reloads when `_lastInventoryLoad` (set by every load) is older than the
interval, skipping while signed out, `_paused`, `_busy`/`_renewing`, minimized/hidden or the list menu is open. Any
region error keeps the old list (logged; no dialog, no `SetAuth`). `ApplyInventoryQuietly` keeps all selected IDs
and the top visible item.

### 7.4 Tunnels, RDP, SSH
SDK `StartSession` (port forwarding) → `session-manager-plugin.exe` carries the data channel to a local port →
RDP ActiveX connects to `localhost:<port>` (dynamic resolution via `UpdateSessionDisplaySettings`), or `ssh.exe`
runs in a terminal against it: `ssh user@<instance-id> -o HostName=127.0.0.1 -p <port>` plus `ProxyCommand=none`,
`ProxyJump=none` and `HostKeyAlias=<instance-id>` (`MainForm.ThroughTunnel`, 3.35.0), so `Host i-...` entries in
`~/.ssh/config` apply while the tunnel is still used. Linux defaults to SSH, Windows to RDP. Through a
tunnel, Remote Desktop's own reconnect (`EnableAutoReconnect`) is **off**: it retries the dead tunnel's local port for
minutes; Switchboard's reconnect (fresh tunnel) takes over at once (lesson 26). Direct connections keep it on.
SSH keys (3.35.0): `MainForm.KeyChoice(inst)` = the saved connection's `KeyFile`, else the server's
`AppSettings.ServerKeys` entry, else EC2 Instance Connect if `SshInstanceConnect` is on (EC2 only), else Settings'
`SshKeyFile` / ssh's defaults. A chosen file is passed as `-i <file> -o IdentitiesOnly=yes`. Instance Connect:
`RunSshAsync` makes a key (`SerialConsole.NewKey`), sends it with `SendSSHPublicKey` for `SshUser(inst)`, writes it
with `SerialConsole.WriteKeyFile` (deleted after 30 s / at the end; leftovers by `SerialConsole.CleanUp`); every
reconnect goes through `RunSshAsync` again, so it gets a new key.

### 7.5 Terminals and shells
`TerminalHost` = WebView2 (`%LOCALAPPDATA%\SwitchboardRM\WebView2`) + xterm.js; `PseudoConsole` runs the program.
Shells start in the user folder with `AWS_PROFILE` = current profile and bundled `aws-cli` + `session-manager-plugin`
first on `PATH`. PowerShell tabs get the colour scheme's styling via `-NoExit -EncodedCommand` (runs after the user's
profile; replaces only PowerShell's default prompt). Docked panel (shared, collapsible strip) holds terminals only.
Claude Code is just another terminal tab (`claude.exe` from PATH or `%USERPROFILE%\.local\bin`, or npm `claude.cmd`
via `cmd /c`); if missing, the menu offers Anthropic's installer (`irm https://claude.ai/install.ps1 | iex`) in a tab.
Since 3.25.0 Claude Code (only) starts in `ProjectsFolder` (Settings > Terminal & SSH) when set, and *Claude Code in*
lists its subfolders (read each time the menu opens; hidden, system and dot folders skipped); a project tab is named
after its folder. The start folder is `Session.StartFolder`, saved as `TabState.Folder`, so a restored Claude Code tab
`--continue`s in the same folder (tabs saved before 3.25.0 have none: user folder). A missing folder falls back to
the user folder with a status-bar note.

### 7.6 Keyboard
Main window: Enter connect, Ctrl+T new shell, Ctrl+Shift+T new shell (also from terminals), Ctrl+L list, Ctrl+1/2
list tabs, F5 refresh, Ctrl+, settings, Ctrl+Tab / Ctrl+Shift+Tab and **Ctrl+Alt+Right/Left** next/previous tab
(Ctrl+Alt+arrows also inside Remote Desktop via `TabHotkeyHook`), Ctrl+Shift+W close tab (asks; × and middle-click
don't), Ctrl+` dock panel. Terminals keep Ctrl+W/Ctrl+T/Ctrl+C for the shell; app keys are intercepted in
`terminal.html` (`appShortcut`).

### 7.7 New server and updates
- **New server:** everything is read-only until Launch on the review screen; the writes are `RunInstances` (one per
  subnet, `MinCount = MaxCount` = its servers; tags on instance + volumes, but with several the Name is set after
  launch by `CreateTags` per instance, then on its volumes once `DescribeInstances` lists them, up to ~30 s) and, only when an interface has source/destination check off,
  `ModifyNetworkInterfaceAttribute` after launch (RunInstances can't set it). Specific private IPs are checked first
  (subnet range, AWS's 5 reserved addresses, `DescribeNetworkInterfaces` for in-use). Prices: Pricing API (`us-east-1`
  endpoint, filters `regionCode`, `operatingSystem`, `tenancy=Shared`, `preInstalledSw=NA`, `capacitystatus=Used`,
  `licenseModel=No License required`), cached 3 days in `%LOCALAPPDATA%\SwitchboardRM\prices`. Data disks use device
  names `xvdf…` (Windows) / `/dev/sdf…` (Linux). A public IPv4 can only be requested with a single interface. Needs EC2 describe/run permissions, `iam:ListInstanceProfiles`,
  `iam:ListAttachedRolePolicies` and `iam:PassRole`. The SDK v4 returns null for empty lists and some numbers: read
  them through the null-safe helpers in `ServerLaunch` (`L`, `N`, `B`).
- **Updates:** automatic check at most every 20 h (first a minute after start), quiet on failure; a skipped version
  stays skipped for automatic checks. Update now (installed copies only): download → verify → `RunSetup` → close with
  `_updating` set (no exit questions, **no sign-out**, so the relaunched copy is still signed in). The installer's
  `[Run]` entry with `Check: IsAppUpdate` restarts the app only for `/SBUPDATE=1`. Unsigned (development) copies refuse
  to self-update and offer the release page.

### 7.8 System tray (Settings > Appearance > Window)
- Settings: `MinimizeToTray`, `CloseToTray` (both off by default), `CloseChoiceMade`, `TrayHintShown`.
- `OnFormClosing`: only `CloseReason.UserClosing` that isn't Exit (`_exitRequested`) or an update (`_updating`) is
  diverted. If `CloseToTray` is on, the window hides to the tray. If it's off and `CloseChoiceMade` is false, a
  `TaskDialog` asks first (Keep running in the tray / Exit / Cancel, *Don't ask me again*, footnote pointing to
  Settings). The tick sets `CloseToTray` + `CloseChoiceMade`; without it the answer is for that time only. Changing
  the option in Settings also sets `CloseChoiceMade`. Shutdown, sign-out and updates always close normally.
- `ExitApp()` (tray menu and File > Exit) sets `_exitRequested`, restores the window if hidden (so the "close open
  sessions?" question has an owner) and closes; if that question is answered "no", `_exitRequested` is reset.
- Minimize to tray: the `Resize` handler hides the window when minimized; `_restoreState` remembers Normal/Maximized
  for `RestoreFromTray()`. The tray icon is visible while either option is on, or while the window is hidden; it's
  disposed in `OnFormClosed` (otherwise it lingers until hovered). The "still running" balloon shows once
  (`TrayHintShown`), and not at all if the first-close dialog just explained it.

### 7.9 Robustness features
Job object kills all helper processes when the app ends (even on crash); crash marker → next start removes leftover
AWS keys (if sign-out-on-close is on); taskbar icon set as class icon + re-sent on unlock/wake/display change; full
redraw after wake (now, +1 s, +3 s); `app.log` rotates at 10 MB to `app.1.log`; tunnel logs deleted after 7 days.

---

## 8. Conventions

**C#**: .NET 10 WinForms, `ImplicitUsings` on, `Nullable` **disabled**, file-scoped `namespace SwitchboardRM;`,
classes `internal` unless needed otherwise. Comments explain *why* (the code shows *what*). UI work on the UI thread
(`BeginInvoke` from events raised elsewhere; never dispose a control inside its own event, defer it). Log with
`Log.Write` (never throws). Scale pixel values with `LogicalToDeviceUnits` / `DeviceDpi`. Themed colours from
`Theme.Current`; new windows call `Theme.Apply(form, Theme.Current.IsDark)` and `Theme.ApplyTitleBar` in
`OnHandleCreated`. Settings: add properties to `AppSettings` with safe defaults; removed properties are simply ignored
when old `settings.json` files load. **Never write next to the exe** (it may live in Program Files): use
`%APPDATA%\SwitchboardRM` (settings) or `%LOCALAPPDATA%\SwitchboardRM` (logs, WebView2 data).

**Errors shown to the user** go through `Aws.Friendly(ex)` (or `Aws.FriendlyText` for plugin/CLI output): a one-line
summary for known AWS codes (not running, agent not connected, no permission with the action named, sign-in expired,
throttled, not found ...), else AWS's first sentence without codes/request IDs/blobs; it logs the full error itself.
`Aws.Describe` is for log lines only. **Don't offer what the server's state can't do:** grey it out and say why
(Server window: `Gate(Need.Running|Agent, ...)` + `NeedNote`, applied by `ApplyAvailability` after each details load;
`ServerDetails.AgentOnline` null = unknown, which doesn't block). Start / start-and-connect stay available.

**UI text**: plain, specific English. Say what will happen and what it affects ("The server keeps running; only this
tab closes."). No jargon where a plain word works. Dialog questions for destructive actions; none for harmless ones.

**PowerShell scripts**: **CRLF line endings, ASCII only** (enforced by `.gitattributes`; non-ASCII breaks
Windows PowerShell 5.1 and Inno Setup). Must run under **Windows PowerShell 5.1 and PowerShell 7**. Judge native
commands by `$LASTEXITCODE`, never by stderr (lesson 1). Parse-check with
`[System.Management.Automation.Language.Parser]::ParseFile(...)` after editing.

**Repo hygiene**: never commit `tools\`, `output\`, `bin\`, `obj\`, `installer-output\`, PFX files, or secrets.
`fonts\` is not ignored: commit only fonts whose licence allows it.

---

## 9. Hard-won lessons (don't relearn these)

Numbered in one sequence and referred to elsewhere as "lesson N", so numbers never change: a new lesson takes the next
free number (48, 49 ...) and goes at the end of the list, never a sub-number like "25b".

### Scripts, installer and release

1. **Windows PowerShell 5.1 + `$ErrorActionPreference='Stop'` + a native command writing to stderr = fatal**, even
   for harmless Git warnings (`LF will be replaced by CRLF`) or `git push` progress. `git-release.ps1` routes Git
   through `Git-Raw` (local `ErrorActionPreference='Continue'`, `2>&1 | % { "$_" }`, `-c core.safecrlf=false`) and
   checks exit codes. PowerShell 7 doesn't show this, so tests on pwsh 7 alone miss it.
2. **PowerShell passes `$null` to a C# `string` parameter as `""`.** Use `string.IsNullOrEmpty`.
3. **PowerShell function names are case-insensitive and shadow programs**: a function named `Git` calls itself.
4. **Inno Setup sign command placeholders:** `$q` = quote, `$f` = file, literal `$` = `$$` (passwords!).
5. **Tools are collected on the build machine**, so what a release contains depends on that machine; `Check the
   bundle` exists because a release once shipped without its browser.
6. **The AWS CLI v2 is thousands of files** (bundled Python, `botocore\data`). `awscli\examples` (~4,000 help files)
   is removed by `collect-tools.ps1`; the rest is required while the CLI is bundled.
7. **GitHub answers 404, not 401/403, for a private repository to unauthenticated API calls**, so the updater's
   `releases/latest` check fails while the repository is private (it's public now; see section 14).
8. **Before delivering a zip, check it matches the working copy** (unzip and `diff -rq`): a zip packaged before a
   fix once shipped the bug that had already been fixed.

### Sign-in and AWS files

9. **Microsoft sign-in must never use Edge's Windows-account SSO or the Windows account.** (A fallback to Edge once
   signed in straight to the AWS console with the wrong account.) The WebView2 sign-in has OS-account SSO disabled
   and a private profile.
10. **Sign-in race (historical, aws-azure-login):** it launched Chromium already on the sign-in URL, then turned on
    interception; remembered sessions completed first and the window landed on the AWS console. The built-in sign-in
    sets the filter before navigating. Don't reintroduce a navigate-then-intercept order.
11. **Credential and config writers must touch only their own keys** and write via temp file + move. Never rewrite
    or reorder a user's `~/.aws/config` / `credentials` beyond the profile being changed. All writes go through
    `Aws.WriteFileSafely` (retries while another program has the file open, always deletes the temp file, throws
    `Aws.FileWriteException`); sections are matched with `Aws.SameHeader` (profile names case-sensitive, as the CLI).
    **Sign-out removes only temporary keys** (section has a session token or expiry): before 3.32.2 it deleted long-term
    IAM keys. `AppSettings.SignedInProfiles` = profiles **Switchboard itself** signed in (`RecordSignedIn`, after its
    Microsoft sign-in, renewal or own `aws sso login`); on close / after a crash `Aws.ProfilesToSignOut` = those + the
    current profile if Microsoft, never Other. Before 3.35.0 every profile *found* signed in was recorded, so closing ran
    `aws sso logout` for SSO profiles signed in outside Switchboard and deleted other tools' temporary keys.
    Import never writes `credential_process` or values with line breaks.
12. **Profile listing reads `~/.aws/config` and `~/.aws/credentials` directly**, not through the SDK's credential
    chain (which needs working keys), so signed-out profiles still appear.

### AWS SDK for .NET (v4)

13. **WinForms projects implicitly import `System.Drawing` and `System.Windows.Forms`**, which clash with AWS SDK
    names: `Image` (use `using Ec2Image = Amazon.EC2.Model.Image;`). AWS service namespaces also clash with each other
    (`ResourceType` is in both `Amazon.EC2` and `Amazon.SimpleSystemsManagement`). In a file using several services,
    import only one service namespace, alias the others' models (`using Ssm = Amazon.SimpleSystemsManagement.Model;`)
    and write their clients and enum types in full (`Amazon.EC2.ResourceType.Instance`, `Amazon.Pricing.FilterType`).
14. **The SDK flattens some API structures:** `RunInstancesRequest.Monitoring` is a plain `bool` (there's no
    `RunInstancesMonitoringEnabled` class). Check property types against the SDK, not the API reference. SDK v4 also
    returns `null` for empty lists and many numbers/bools: read through null-safe helpers (`L`, `N`, `B` in `ServerLaunch`).
15. **A .NET class can't have a property with its own name, so the SDK renames such fields:** EC2's
    `InstanceStatus.InstanceStatus` is `InstanceStatus.Status` in .NET.
16. **Response shapes differ per call:** `CreateSnapshot` returns the snapshot on `.Snapshot` (`.Snapshot.SnapshotId`),
    `CreateVolume` on `.Volume`, while `CopySnapshot` has `.SnapshotId` directly. Check the response type, don't assume.

### C# and .NET

17. **Don't name members after built-in Control/Form members** (`Layout`, `Text`, `Tag`, `Region`, `Font`, `Created`,
    `Update`, `Size`, `Show` ...): it hides them (CS0108) or clashes. Use `Arrange`, `Draw`, `AddText`, `DrawTag`,
    `Display`, `SelectedRegion` and the like.
18. **C# forbids reusing a local name in a nested scope, even if the outer one is declared later in the method**
    (CS0136): give disk/type/etc. variables distinct names (`wantDisk`, `wantImage`).
19. **`X509Certificate.CreateFromSignedFile` is marked obsolete (SYSLIB0057)** but is still the only built-in way to
    read a signed exe's signer; it's used deliberately in `Updater.cs` with the warning suppressed around it.
20. **A public property on a control needs `[DesignerSerializationVisibility(Hidden)]`** (or a field instead), or the
    WinForms analyzer fails the build with WFO1000.

### Terminals, Remote Desktop and WebView2

21. **The built-in Windows pseudo-console gives each terminal a hidden console window with no owner**, so WAM
    sign-in windows (`Connect-MgGraph`, `Connect-AzAccount`) are invisible. Fix in use: Microsoft's `conpty.dll` +
    `OpenConsole.exe` (Windows Terminal project, MIT, from NuGet `Microsoft.Windows.Console.ConPTY`) and
    `ConptyReparentPseudoConsole(hpc, mainWindow)`; MSAL takes `GetAncestor(GetConsoleWindow(), GA_ROOTOWNER)` as the
    parent. Use the **same** DLL for create/resize/close. They must be real files in `tools\conpty` (the DLL launches
    `OpenConsole.exe`), not embedded in the single-file exe.
22. **Job object + ConPTY:** start the child `CREATE_SUSPENDED`, assign to the job, then `ResumeThread`, so
    grandchildren are in the job too.
23. **xterm.js sends Esc as `"\x1b"` alone; arrows/function keys send sequences starting with it.** Compare exactly.
24. **WebView2: one environment per user data folder, with consistent options.** Separate folders are used for
    terminals (`WebView2`), Entra sign-in (`SignIn`) and claude.ai (`ClaudeWeb`).
25. **The RDP ActiveX control reads the keyboard outside the app's message loop.** `ProcessCmdKey`, `IMessageFilter`
    and its own `OnFocusReleased` event all failed. What works: a `WH_KEYBOARD_LL` hook, re-installed whenever an RDP
    tab is selected/focused or the window activates (newest hook runs first), tracking modifiers itself, swallowing
    only the arrow (down, repeats and up).
26. **A dropped RDP connection isn't necessarily the end.** `RdpHost.Disconnected` (the control's `OnDisconnected`,
    DISPID 4, plus `ExtendedDisconnectReason`) is recorded on the session; `MainForm.IsDeliberateEnd` closes the tab
    only for reason 1 (this side) or 2 (remote user), or extended 1, 2, 5, 11, 12 (admin disconnect/logoff, replaced,
    user disconnect/logoff). Everything else goes to `AutoReconnectAsync`: same tab, `Session.Overlay`, new tunnel,
    `StartRdpAsync` on the same control; retries 5 s then 15 s up to 10 min, at once on `NetworkAvailabilityChanged`. While
    Windows is locked or asleep (`Away`: `_locked` / `_asleep`, from SessionSwitch / PowerModeChanged) the loop waits
    without counting; `ResumeReconnects` on unlock/wake resets `ReconnectAttempt` / `ReconnectUntil` and retries at once.
27. **Taking an RDP page out of its TabControl (even briefly) drops the connection; moving the session's controls
    does not.** `ThemedTabControl.MoveTab` reorders by assigning positions (`TabPages[i] = page`, which only relabels
    the native tab items) in neighbour swaps, then sets `SelectedIndex`; dragging a tab and the tab menu's Move
    left/right use it. Moving the session's **controls** (not the page) to another parent, even another window, keeps
    the connection: confirmed on Windows with a live RDP session (3.24.0 pop-out). Give the new parent its handle
    before moving them in.
28. **Restoring tabs: the first `ReconnectAtStart` (5) remote tabs reconnect at once; the rest start as placeholders
    and `ReconnectPlaceholdersAsync` reconnects them in batches of 5, `ReconnectBatchPause` apart**, via
    `ActivatePlaceholderAsync(page, background: true)` (back in the placeholder's position, selection unchanged). AWS tabs
    whose server isn't listed (not signed in) wait and are retried each pass. Remote tabs go into the strip through
    `ShowSessionTab`, which returns the page to use: replacing a placeholder (`_replacing`), the connection's controls
    move into the placeholder's own TabPage (no insert/remove/re-select, so the visible page isn't repainted) and, in the
    background, their windows are created without showing the tab (`c.Handle`; the RDP AxHost needs one for `GetOcx`).
    Only if that fails is the tab shown for an instant under WM_SETREDRAW off. Swapping pages flashed the screen.

### WinForms look and behaviour

29. **`Theme.Apply(form, ...)` only themes controls that are in the form's control tree at that moment.** In a
    wizard that swaps screens in and out, theme each screen as it's shown (`ShowPage` calls it); controls added later
    (rows, editors) are themed when added. Forgetting this left the 3.3.0 wizard's controls white in dark mode.
30. **DPI: the app is `PerMonitorV2` (since 3.17.0; it was `SystemAware`, which made Windows bitmap-stretch it on
    screens scaled differently from the sign-in primary: maximized windows a pixel short, blurry text).** Every form
    gets `Theme.EnableDpiRescaling` (from `Theme.Apply` / `ApplyTitleBar`): `AutoScaleMode = Dpi` with
    `AutoScaleDimensions = CurrentAutoScaleDimensions`, so it keeps the sizes it was built with on its first screen and
    WinForms rescales it when it moves to another DPI. Size new UI with `LogicalToDeviceUnits` / `DeviceDpi` where it
    must track the current screen. `ThemedTabControl` sizes its own drawing with `Px(n)` (n pixels at 100%, scaled by
    `DeviceDpi`), derives the badge font from the tab font, and resets its tab padding in `RescaleConstantsForDpi`.
31. **Always make styled fonts with `Theme.CreateFont(family, size, style)`, never `new Font(someFont, FontStyle.Bold)`.**
    A fonts-folder family often has only a regular file; asking for its bold directly makes Windows substitute some
    other font that has one (it drew the tray menu's bold item in the terminal font). `CreateFont` falls back to the
    family's regular style when the requested one doesn't exist, and records it in `Theme.IsFauxBold`;
    `ThemedRenderer.OnRenderItemText` then draws menu text twice (+1 px) for a fake bold; labels and flat buttons get
    a Paint handler (`Theme.AttachFauxBold`, from `ApplyFont`) that repaints background + text twice when their font is
    a fake bold (checked at paint time); owner-drawn text (HoverTip, TerminalPreview) does the same itself.
32. **ListView owner-draw headers fail with fonts-folder fonts:** before raising `DrawColumnHeader`, WinForms calls
    `Font.FromHfont` on the header's font, which throws "Only TrueType fonts are supported" for privately loaded fonts;
    WinForms swallows it and Windows draws a plain white header. `ThemedListView` therefore paints its header in the
    header window's own WM_PAINT (`HeaderPainter`, a NativeWindow on `LVM_GETHEADER`). **Test UI with a fonts-folder
    font** (the maintainer uses one): Segoe UI hides this kind of bug.
33. **`TextRenderer` ignores `Graphics.TranslateTransform` unless given `TextFormatFlags.PreserveGraphicsTranslateTransform`,
    and ignores `Graphics.SetClip`.** In a scrolled, owner-drawn view (NotesView), text without the flag stays put while
    shapes move. Also invalidate fully in `OnScroll` / `OnMouseWheel`, since scrolling only repaints the revealed strip.
34. **`&` in WinForms text is a mnemonic marker** ("Terminal & SSH" became "Terminal _SSH"). Use
    `UseMnemonic = false` on labels / `TextFormatFlags.NoPrefix` when drawing.
35. **A `ToolStripDropDown` inherits its owner item's font.** The terminal button uses the icon font (Segoe MDL2),
    which has no letters → fallback font. Set `owner.Font = _menu.Font` when building menus.
36. **`ThemedCheckBox`**: padding must never be subtracted from the text area (it was, so "widening" did nothing);
    the toolbar's "Keep me signed in" is sized from its text in the current font and re-sized on font/text change.
37. **`TabControl` reports its empty strip area as `HTTRANSPARENT`**, so a "+" drawn there gets no clicks. Override
    `WM_NCHITTEST` → `HTCLIENT`.
38. **The tab strip's overflow arrows are a native `msctls_updown32` child** that the theme can't reach: `ThemedTabControl`
    finds it (`ScrollArrowsRect`) and skins it with a `NativeWindow` (classic style via `SetWindowTheme`, redrawn after
    paint and mouse messages). Since 3.21.0 the tabs are `TabSizeMode.Fixed` (`UpdateTabWidths`: 240-120 px, sharing
    the strip) and **the + is a hidden last TabPage (`_plusPage`) kept inside the strip**: `TabCount` is hidden (`new`)
    to count real tabs only (use `base.TabCount` for the raw count inside the class), `KeepPlusLast` adds/moves/removes
    it (keeping the selected tab), it's never selected (`OnSelectedIndexChanged` redirects), and clicks on its slot are
    handled in WndProc. Outside the class, use the strip as `ThemedTabControl`, never as a plain `TabControl` (that
    would count the + tab). Repaint fully on WM_HSCROLL (Windows shifts pixels when scrolling).
39. **Take a tab out of a strip with `ThemedTabControl.RemoveTab(page)`, never `TabPages.Remove`** (3.31.0): a plain
    removal of the selected tab leaves none chosen, so Windows selects the first tab and scrolls back to the start;
    `RemoveTab` selects the right-hand neighbour (left if last) first and restores the scroll position
    (`FirstVisibleTab` / `ScrollTo`, again after `KeepPlusLast`).
40. **Setting a TabControl's `ItemSize` re-enters `OnResize`** (the tab control nudges its size by a pixel to re-lay
    out), so `UpdateTabWidths` guards against re-entry; without it, the app died at start-up with a stack overflow (no
    log, no dialog).
41. **Open menus with `Theme.ShowMenuOnScreen(menu, screenPoint)`**, not `menu.Show(...)`: WinForms lets a menu run
    onto the next screen when opened near a screen edge.
42. **Tab icons and badges are drawn by `ThemedTabControl`, in room made with leading spaces in the tab text** (the
    native control sizes tabs from their text). Shell tabs: `Tag = ShellTag`, text `IconSpace + name`. Remote tabs:
    `Tag = BadgeTag(badge)`, text `BadgeRoom(badge) + title` (spaces measured in the strip's font). Badges: `AWS` (AWS server
    over Remote Desktop), `AWS-SSH` / `AWS-VNC` (split pill: AWS orange + the protocol's colour; `AwsBadge`, `BadgeParts`,
    static `BadgeWidth`; 3.35.0), `RDP` / `SSH` / `VNC` (saved connections), `COM` (serial console). Every remote title change must go through
    `MainForm.Badged(...)` or the badge overlaps the name.
43. **Don't use ListView's own item tooltips (`ShowItemToolTips`) for the server list:** the native tip appears under
    the cursor and captures the mouse when moving down, so hover tracking stops. `HoverTip` is a click-through layered
    window (`WS_EX_TRANSPARENT` + `HTTRANSPARENT`) driven by the list's MouseMove. It draws a `TipContent` card
    (title, subtitle, label/value rows with optional colour, tags, note) from `MainForm.TipFor`, falling back to the
    item's `ToolTipText`.
44. **Reacting to a control's messages must not trigger the same messages.** `ThemedListView.ScrollChanged` first fired
    for every LVM_* message; the scroll host's own queries (`LVM_GETHEADER`, item bounds) raised it again, for ever,
    and painting stopped. React only to the messages that matter, and ignore those raised while handling one.
45. **Taskbar icon turns generic after unlock** when the app is busy: set the window *class* icon too, and re-send
    icons on unlock/wake/display change. Windows also sometimes skips repainting after wake: force `RedrawWindow`.
46. **Anything saved only in `OnFormClosing` is lost on a Windows shutdown or restart** if the close stops to ask a
    question: Windows ends the app first. Layout is saved shortly after each change (`LayoutChanged` → `SaveLayoutNow`,
    1 s timer), and `CloseReason.WindowsShutDown` / `TaskManagerClosing` (raised at WM_QUERYENDSESSION, which Windows can
    still cancel) **only save** layout, tabs and settings and let the close go ahead: no questions, no teardown, never
    `e.Cancel` (3.32.3; the teardown there left a cancelled shutdown with every session closed and made Windows list
    the app as "preventing shutdown"). With sign-out on close, `RunMarker.KeepForNextStart` leaves the crash marker
    so the next start removes the keys. `tabs.json` is written via temp file + move. Window bounds are stored as the
    *normal* bounds (`RestoreBounds` when maximized) plus a maximized flag, and only reapplied if a decent part of them
    is on a connected screen.
47. **`Environment.GetFolderPath` ignores the `APPDATA` / `LOCALAPPDATA` environment variables**, so a second copy
    can't be isolated that way: it reads the real settings, finds the running copy (single instance) and hands over to
    it. Test UI in a small harness instead (a WinForms project that loads the built `SwitchboardRM.dll` and creates the
    internal controls by reflection).
48. **The SDK wraps a role profile's errors as "Error calling AssumeRole for role ..."**, hiding the reason (wrong MFA
    code, role not assumable, or Switchboard's own `MfaNeeded`) in `InnerException`. `Aws.Friendly` / `Describe` unwrap
    it (`Aws.Unwrap`). Also: a test harness that *references* `SwitchboardRM.dll` gets its own copy in its `bin`, and
    `Assembly.LoadFrom` on the original path then returns that copy; rebuild the harness after each app build, and if a
    change seems missing, check the DLL actually contains it (an incremental `dotnet build` once skipped an edit made
    seconds before; `--no-incremental` fixed it).
49. **A ConPTY child inherits Switchboard's own standard handles unless `STARTF_USESTDHANDLES` is set (with null
    handles).** Started normally Switchboard has none, so terminals looked fine; but run from a harness or a script
    with output redirected, the child wrote straight to that pipe and only `/dev/tty`-style prompts reached the pseudo
    console, so `RunPromptedAsync` never saw ssh-keygen's "incorrect passphrase". `PseudoConsole` sets the flag (3.35.0).

50. **Dark scroll bars on a window's own bars (panels with AutoScroll, multi-line text boxes, a drop-down's list)
    need three things** (3.35.0, found by trying each): the app in dark mode (uxtheme `SetPreferredAppMode`, ordinal
    135, + `AllowDarkModeForWindow`, 133), `SetWindowTheme(hwnd, "DarkMode_Explorer")` **after** the window is created
    and on screen (set during creation it's ignored; text boxes ignore it until shown), and a frame repaint
    (`SWP_FRAMECHANGED` + `RedrawWindow(RDW_FRAME)`). `Theme.NativeDarkStyle` does all three (and again on
    `VisibleChanged`); a drop-down's list window comes from `GetComboBoxInfo`. **`PrintWindow` draws these scroll bars
    light whatever their real look**, so harness screenshots can't confirm them: only the screen can. Also: the app's
    windows save `AppSettings` to the real `%APPDATA%` (the folder can't be redirected), so a harness must back up and
    restore `settings.json` / `connections.json` itself (one run overwrote the maintainer's settings).
51. **WinForms `AutoCompleteMode` on a box shows Windows' "Auto-Suggest Dropdown"**, a window of its own whose list
    ignores `SetWindowTheme` and `LVM_SETBKCOLOR` / `LVM_SETTEXTCOLOR` (tried, also re-applied on each keystroke): it
    stays white in the dark theme. Don't use AutoComplete; filter the drop-down's own list with `ComboSearch.Attach`
    (NewServerForm.cs), which keeps the full list itself (read the choice from that, not from `Items`). Also: a harness
    window started with `Start-Process -WindowStyle Hidden` is hidden itself (the first `ShowWindow` takes the start-up
    state) and a screen copy then catches whatever is on screen; capture with `DrawToBitmap` (layout only: it leaves out
    native text such as a drop-down's) or start it normally.

---

## 10. User's PC: data locations

| What | Where |
|---|---|
| Settings, saved connections, crash marker | `%APPDATA%\SwitchboardRM\` (`settings.json`, `connections.json`, `running.marker`) |
| Logs | `%LOCALAPPDATA%\SwitchboardRM\logs\` (`app.log`, `app.1.log`, `tunnel-*.log`) |
| WebView2 data | `%LOCALAPPDATA%\SwitchboardRM\WebView2` (terminals), `\SignIn` (Entra), `\ClaudeWeb` |
| Price cache (New server) | `%LOCALAPPDATA%\SwitchboardRM\prices\` (kept 3 days) |
| Saved passwords | Windows Credential Manager, `SwitchboardRM:<user>` |
| AWS profiles / keys | `~/.aws/config`, `~/.aws/credentials` (or `AWS_CONFIG_FILE` / `AWS_SHARED_CREDENTIALS_FILE`) |
| Profile removal backups | `*.switchboard-backup` next to the AWS files |
| Install (installer) | `%LOCALAPPDATA%\Programs\Switchboard Remote Manager` (per user) or `C:\Program Files\Switchboard Remote Manager` |

Bundled next to the exe: `tools\session-manager-plugin\`, `tools\aws-cli\`, `tools\conpty\`, optional
`tools\openssh\`, `tools\THIRD-PARTY-NOTICES.txt`; optional `fonts\`. **No longer bundled (3.0.0):** Node.js,
aws-azure-login, Puppeteer's Chromium, the login-hint shim. `~/.aws/chromium` is a leftover that can be deleted.

---

## 11. Installer (`installer\SwitchboardRM.iss`)

- **AppId `{3E4F5DA2-D33A-402B-8839-516C3670C9B2}` — never change it** (it's how upgrades find the install).
- `PrivilegesRequired=lowest` + `PrivilegesRequiredOverridesAllowed=dialog commandline`: "Install for me only"
  (default, no admin) or "all users" (UAC). `{autopf}` follows the choice.
- Silent: `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS` or `/CURRENTUSER`. Uninstall keeps settings.
- `[InstallDelete]` wipes `{app}\tools` on upgrade so retired tools disappear (`Check: IsUpgrade`: only when the exe is
  already in `{app}`, never on a first install into an existing folder). `MinVersion=10.0.17763` (ConPTY).
- Publisher shown in Apps & features: `AppPublisher` define (default the copyright holder).
- File must stay **ASCII**.

---

## 12. Code signing (context)

Organisational code-signing certificate from an internal AD CS Enterprise CA (template based on *Code Signing*,
exportable key, manager approval), requested by an admin account, exported as PFX, stored only as GitHub environment
secrets. Trusted on the organisation's PCs only; gives no SmartScreen reputation elsewhere. Third-party binaries are
**never** re-signed (they keep their makers' signatures; Microsoft ConPTY is Microsoft-signed). A Defender for
Endpoint *certificate allow indicator* would use the public `.cer` (extractable from a signed exe), never the PFX.

---

## 13. Testing approach

- Pure logic: compile the relevant C# into a harness with `Add-Type` (pwsh) or a small console project and run
  realistic cases (SAML request/role parsing, config/credentials writers, key mapping, Esc handling, log rotation,
  WSL refresh throttling). PowerShell steps: parse-check, then run against stand-ins.
- UI: a small WinForms harness project in the scratchpad that loads the built `bin\Debug\...\SwitchboardRM.dll`,
  creates the internal controls by reflection, sets `Theme.Current`, calls `FontLoader.LoadAll` (with a fonts-folder
  font copied next to it, lesson 32) and saves a screenshot of itself. A second copy of the app can't be isolated
  (lesson 47).
- Windows-only behaviour needs a real run; describe exactly what to check. Typical manual checks: sign-in (window +
  background renewal, log lines `Built-in sign-in: …`), RDP tab keys, terminals (WAM via `Connect-MgGraph` after
  `Disconnect-MgGraph`), docking, theme/font changes, wake/unlock, installer per-user vs all-users.
- CI is the real test of the workflow and installer; read failing step logs and fix the actual cause.

---

## 14. Open items / roadmap (discussed, not built unless noted)

**Version:** `<Version>` in the `.csproj` is the one being worked on. The maintainer says when it's pushed; the
`Release X.Y.Z` commits in `git log` show what has gone out.

**Resolved:**
- 3.35.0: `~/.ssh/config` entries apply to AWS servers (`ThroughTunnel`), AWS tab badges show the protocol with an
  split pill for SSH / VNC (AWS + the protocol's colour, in place of the ` · SSH` suffix; AWS over RDP unchanged), and the list's horizontal bar is thin and themed.
- Background-reconnected tabs' display (closed 2026-12-17): tabs reconnected while hidden are brought up on first view
  (`ReviveHiddenTab`); 37 in the log since 2026-11-10, no failures, and the maintainer has never seen a blank one. If
  one ever does show nothing, the fallback is to connect while briefly shown with drawing paused, then redraw only the
  strip.
- 3.35.0: New server launches several identical servers at once (numbered names, optional spread across zones).
- Storing key-pair PEMs (decided 2026-12-17: **no**, not even TPM-bound): they stay pasted or read from a file each
  time. Shared, long-lived keys don't belong on one admin's PC; if more is wanted, the direction is rotating Windows
  passwords into Secrets Manager / Parameter Store and EC2 Instance Connect for SSH (discussed, not built).
- Single-file compression (`EnableCompressionInSingleFile`), tried 2026-12-17 and **not used**: the exe went from 155 to
  63 MB, but zipped it saved only ~2.4 MB (the zip and LZMA2 installer already pack it), at the cost of a slower start
  every time; ~90 MB on disk wasn't worth that.
- Package versions are **pinned** (3.30.0) to the last tested build (AWS SDK packages, WebView2); update them
  deliberately: change the versions in the `.csproj`, build, test, release. WebView2 1.0.4402.50 since 3.32.3.
- The updater vs. a private repository (lesson 7): the repository is **public** now and the updater works as built
  (`DisableUpdateCheck` policy still available for Intune-managed installs).

**Open, in rough priority order:**
- **Exit hang: a session that never finishes closing.** The 30 s exit watchdog (`StartExitWatchdog`) ended the app 5
  times between 2026-12-08 and 2026-12-17, each time stuck at `Closing: ending N session(s)` with no per-session
  `took N ms` line after it, so one `CloseSession(s)` call (in the loop in `OnFormClosing`) never returned. The user
  sees nothing wrong (the window is already hidden; leftover keys are removed at the next start), but the clean-up
  after it (stopping port forwards, signing out) is skipped. 3.34.1 records each step of `CloseSession` (and the later
  exit phases) in `_closeStep` (`Step(...)`), and the watchdog's line ends with `stuck at: <tab> (<kind>): <step>`:
  read that from the next occurrence, then fix that path. 3.27.2 already moved pseudo-console closing to a background
  thread (3 s, then `TerminateProcess`).
- **Before a public release** (the maintainer is the only user so far): versioning clean-up (possibly restarting the
  version line, condensing the CHANGELOG; pruning GitHub releases/tags is the maintainer's to do), and code signing for
  people outside the organisation (no paid certificate wanted; options are SignPath Foundation, which would need the
  updater's publisher check tightened since every SignPath-signed exe shares its subject, or shipping unsigned).
- **Sign-in methods other than Entra are untested against real AWS** (3.35.0 built them with unit tests only): SSO
  (needs IAM Identity Center, free in a test account inside an AWS Organization), access keys and a role with MFA (a
  throwaway IAM user + phone authenticator), `credential_process` (a script printing keys as JSON).
- **SSO sign-in via the AWS SDK** (would drop the bundled AWS CLI): deferred until someone with SSO can test it.
- Ideas only: an **MCP server** exposing Switchboard to Claude (list, start/stop, run commands); a native Claude panel
  on the API; a Linux/macOS port (Avalonia, FreeRDP, Unix PTYs).

---

## 15. Before finishing any change

1. Version bumped (if the app changed) and CHANGELOG section written.
2. Structure/compile check; tests for testable logic; scripts parse; workflow YAML valid.
3. README updated if behaviour, setup, files or commands changed.
4. No org-specific data, secrets or bundled tools added to the repo.
5. Summarise for the maintainer: what changed, why (cause), what was tested, what to check on Windows.
