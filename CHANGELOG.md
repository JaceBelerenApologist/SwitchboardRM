# Changelog

All notable changes to Switchboard Remote Manager (called AWS RDP Launcher before 2.0). Versions follow MAJOR.MINOR.PATCH:
PATCH for fixes, MINOR for new features, MAJOR for changes that break existing setups.

## 3.36.0 (2026-12-17)

- The CPU graph in the details panel now refreshes every minute instead of every 5 minutes, and shows 1-minute points
  for servers with detailed monitoring (60 an hour instead of 12). Servers without it still have a point every 5 minutes
  (that's all CloudWatch records for them), but a new one now appears within about a minute of reaching CloudWatch.
  It's one small CloudWatch request a minute, for the selected server only, and only while the panel is open; alarms
  are still read every 5 minutes.

## 3.35.0 (2026-12-17)

- **SSH keys** (new Tools menu): every key in your `.ssh` folder with its type, fingerprint, whether it has a
  passphrase, is in the Windows SSH agent, and which servers use it. A coloured dot shows its state: green (passphrase,
  safe), amber (no passphrase: anyone who copies the file can use it), red (other users on the PC can read it, so
  OpenSSH refuses it, with a *Fix permissions* link).
  - **Generate key** (ed25519 or RSA 4096) with a passphrase, and add it to the SSH agent in one go; **Import key
    file** copies a key (an EC2 `.pem`, say) into `.ssh`, readable by you only; add, change or remove a passphrase;
    **Add to agent**; **Delete**. If the Windows SSH agent is off, it offers to turn it on.
  - Passphrases are typed into ssh-keygen and ssh-add the way you would, through a hidden console: never on a
    command line, where other programs could read them.
  - **Put on AWS servers** adds (or removes) the public key in a user's `authorized_keys` on online Linux servers,
    through Run Command, creating the file with the right permissions; tick *Use this key for these servers' SSH tabs*
    and those tabs sign in with it. **Import into EC2** makes it an EC2 key pair in the regions you tick.
  - Each AWS server (right-click > Sign-in for this server) and each saved SSH connection can have its own key; it's
    used alone (`IdentitiesOnly`), so other keys don't use up the server's login attempts. The server tooltip shows it.
- **EC2 Instance Connect** for SSH (optional): Settings > Terminal & SSH, or per server. Each connection (and each
  reconnect) makes a new key, AWS puts it on the server for 60 seconds, and the key file is deleted within 30
  seconds: nothing to keep, copy or lose. Needs the server's `ec2-instance-connect` package (Amazon Linux and Ubuntu
  have it).
- **Reset a password** (right-click a Windows EC2 server): sets a new password for a local user through Run Command,
  without the key pair or Remote Desktop, and can save it as the server's sign-in. The password is encrypted for that
  server and never sent as a command parameter.
- **Password generator** (Tools menu, and a dice button next to new-password boxes): random characters (length, sets,
  no look-alikes, no characters that break scripts) or words from the EFF word list, with the strength in bits and
  whether Windows' complexity rules are met. Copy keeps it out of Windows clipboard history and cloud clipboard and
  clears it after 30 seconds (also when Switchboard closes). *Get Windows password*'s Copy does the same now. A new
  password is one click on the circular arrow at the end of the password box (or F5), and the length (or number of
  words) is set with a slider, its number shown beside it.
- Sign-in works for people who don't use Microsoft Entra ID. Any profile the AWS CLI can use now works as it is:
  - **Sign in** on a profile with its own keys (access keys, a role, `credential_process`, or keys written by another
    sign-in tool such as saml2aws) checks who the keys belong to instead of opening the Microsoft sign-in, and says
    plainly what to do if they don't work. Background renewal is only tried for Microsoft profiles.
  - **Add profile** has a third choice, **Access keys (IAM user)**, with a *Check keys* button.
  - A role that needs **MFA** (`mfa_serial`) asks for the code, then keeps the role's access until it runs out
    (usually an hour) instead of asking on every call. Background checks never pop up the prompt.
  - Edit profile opens the right form for each kind of profile, and a profile set up elsewhere is left as it is.
  - Messages no longer assume Microsoft sign-in, and the README has a *Signing in* section for each method.
- Fixed: closing Switchboard could sign other tools out. With *Sign out of AWS when Switchboard closes* on, any
  profile merely found signed in was signed out: an SSO profile got `aws sso logout` (ending the SSO session for the
  AWS CLI too), and temporary keys another tool wrote were deleted. The cause was that every working profile was
  recorded as "signed in by Switchboard". Now only profiles Switchboard signed in itself (and the current Microsoft
  profile) are signed out, and keys it didn't create are never removed, also when you click Sign out.
- Fixed: in the dark theme, scroll bars stayed light in Settings, the Server window, New server, multi-line boxes
  (tags, scripts, logs) and the lists that drop down from drop-downs. Windows only draws a window's own scroll bars dark
  when the app opts in to its dark mode and the style is set once the window exists; the theme set it too early (so it
  was ignored) and never asked for dark mode. Both are done now.
- Fixed: the column headers of Port forwards and Volumes and snapshots were white in the dark theme. Those lists used
  Windows' plain header, which ignores the theme's colours; they now get the same painted header as the server list.
- Fixed: when a role profile failed, the error only said "Error calling AssumeRole for role ...": the real reason
  from AWS (a wrong MFA code, a role that can't be assumed) is shown now.
- Fixed: New server's instance type showed a white list of suggestions while typing. That list is Windows'
  auto-complete, a window of its own that ignores the theme's colours. Typing now filters the box's own list instead
  (types containing what you type, those starting with it first), which follows the theme.
- Fixed: odd alignment in a few places. In Volumes and snapshots, the search box, filter and Refresh sat at different
  heights; they now line up on one row with the heading. In New server's Network step, Subnet sat lower than Hostname
  when the account has only one VPC (the hidden VPC row left its gap). In the password generator, "Leave out
  look-alikes" sat a little right of the A-Z row.
- New server can launch several identical servers at once: set **How many** (up to 10) next to the name, and they're
  numbered from it (web gives web-01, web-02 ...; a name already ending in a number counts on from it, so web-05 gives
  web-05, web-06 ...). Names already used in the region are pointed out. On the Network step, **Spread across
  availability zones** deals them out over subnets in other zones (the ones named like the chosen subnet are ticked
  for you). In one subnet they launch together, so either all start or none do; spread, each zone launches on its
  own, and if one fails the others still start and you're told which didn't. Specific private addresses can only be
  given to a single server. The review shows the cost of each and the total, and afterwards the new servers are
  selected in the list.
- AWS tabs over SSH or VNC now show it in their badge: a split pill, AWS in orange joined to SSH (magenta) or VNC
  (teal), in place of " · SSH" / " · VNC" after the server's name. AWS tabs over Remote Desktop keep the plain AWS
  badge, and saved connections keep their RDP / SSH / VNC badges.
- SSH to AWS servers now uses your own SSH settings: Switchboard gives ssh the server's instance ID as its name, so a
  `Host i-0abc...` (or `Host i-*`) entry in `~/.ssh/config` applies, for example to pick the key for that server. ssh
  is still pointed at Switchboard's tunnel, and a ProxyCommand set up there for `aws ssm start-session` is skipped
  for these connections (the tunnel is already open).
- The server list's horizontal scroll bar (shown when the columns are wider than the list) is now thin and themed
  like the vertical one. The mouse wheel scrolls sideways over it, or anywhere in the list with Shift held.
- Exiting sometimes didn't finish: the window closed, but Switchboard stayed running until its 30-second safety net
  ended it, so the clean-up after closing the tabs (stopping port forwards, signing out of AWS) was skipped that time.
  It happened on about 1 exit in 6, always while closing the open tabs, but the log couldn't say which tab or which
  step. Each step of closing a tab is now recorded, and if the safety net has to step in, its log line names the exact
  tab and step that got stuck (for example a Remote Desktop tab while disposing it), so the next occurrence shows what to fix.

## 3.34.0 (2026-12-17)

- A new app icon: two offset chevrons, purple and lavender, on a dark rounded tile. It replaces the old icon, whose
  details turned into a blur at the small sizes Windows uses in title bars, the taskbar and the tray. Drawn for
  Switchboard (the source drawings are in Assets\icon-source), with heavier strokes at the smallest sizes.
- A cleaner server list:
  - No lines between rows, and slightly taller rows.
  - A small status dot before each name (green online, amber changing, red not answering, grey off), so the Status
    column no longer turns into a wall of green; its text is coloured only when something needs attention.
  - A flat column header, without dividers.
  - A thin scroll bar in place of Windows' wide one, and no light 3D frame around the list.
- Search has a row of its own, so its hint is no longer cut short. "Hide offline" and "Windows only" are small
  toggles on the row below, next to a count of what's shown ("70 of 72 shown").
- Fixed: the server list's column header was white (Windows' own) when the list used a font from the fonts folder.
  Before drawing a header, Windows Forms turns its font back into a .NET font, which fails for privately loaded fonts;
  the error was swallowed and Windows drew the header instead. The list now paints its header itself.

## 3.33.0 (2026-12-17)

- The enlarged screenshot (click the picture in the details panel) can now be updated: it has a Refresh button (or
  press F5) and an "Update every 10 seconds" option, handy for watching a server start up or shut down. It shows when
  the picture was taken, says when a new one is being taken or couldn't be, and also follows a refresh made from the
  details panel. It stays on the server it was opened for, even if you select another one in the list.

## 3.32.3 (2026-12-17)

- Updated the WebView2 component (the part Switchboard uses to host terminals, VNC, sign-in and claude.ai) to
  1.0.4402.50, the release matching Edge 159. The browser engine itself is the WebView2 Runtime that Windows keeps up
  to date with Edge, so security fixes reach it through Windows/Edge updates.
- Fixed: closing Switchboard (or a Windows restart) before the tabs from last time had all reopened saved only the
  ones open so far, so the rest were lost for good. This happened most easily when starting signed out: AWS tabs wait
  for sign-in, and exiting before signing in dropped them all. Tabs not reopened yet are now saved too, with their
  terminal output.
- Fixed: on a Windows shutdown or restart, Switchboard closed every session and hid its window as soon as Windows
  asked, and held the shutdown while it signed out, so Windows showed it as "preventing shutdown". If the shutdown
  was then cancelled, the sessions were gone and Switchboard quit 30 seconds later. Now it only saves the layout and
  tabs and lets Windows go ahead; AWS keys are removed at the next start (when "Sign out when Switchboard closes" is
  on), as after a crash.
- Fixed: tabs.json is now written safely (to a temporary file, then moved into place): a power cut or a forced end
  during the save could leave it half-written, which lost every saved tab.
- Fixed: a restored tab closed while it was reconnecting in the background came back a few seconds later as a new
  tab, selected.
- Fixed: tabs still reconnecting after a restore carried on after choosing Exit, and could open new connections or
  show messages while Switchboard was closing.
- Fixed: restoring a tab for a stopped or offline server asked "Start it and connect?" or showed "Can't connect", in
  the middle of start-up, and answering No dropped the tab. It now waits as a placeholder saying why; Reconnect there
  connects (or offers to start the server) as usual.
- Fixed: starting Switchboard again while it was exiting brought the closing window back for a moment.
- Fixed: after an update, the new copy waited only 20 seconds for the old one to finish closing; a slow close could
  leave nothing running. It now waits up to 45 seconds.
- Fixed: a restored tab for an AWS server that no longer exists kept a background check running every few seconds
  for as long as Switchboard was open.
- The What's new window scrolls smoothly now. It used to lay out and measure the whole changelog (every word of every
  version) on each scroll step; it now lays it out once, draws only what's on screen, and glides with the mouse
  wheel, touchpad and keys (Page Up/Down, Space, Home/End) instead of jumping.

## 3.32.2 (2026-12-16)

- The copying of settings and saved passwords from AWS RDP Launcher (versions before 2.0) at every start is gone: it
  was needed once, when the app was renamed, and nobody is still on those versions.
- Fixed: a saved Remote Desktop password you deleted could come back the next time Switchboard started. That start-up
  copy brought back any password still saved under AWS RDP Launcher's old name in Windows Credential Manager whenever
  Switchboard had none for that user. Old "AwsRdpLauncher:" entries in Credential Manager and the
  %APPDATA%\AwsRdpLauncher folder are no longer used and can be deleted.
- Fixed: signing out of AWS (including the sign-out when Switchboard closes, on by default) could delete a profile's
  long-term access keys from ~/.aws/credentials for good. Sign-out removed the keys of any profile that wasn't SSO,
  without checking they were the temporary keys a sign-in writes. It now removes keys only from a profile that has
  a session token or an expiry; long-term keys (an IAM user's, from "aws configure") are never touched.
- Fixed: after switching profile, closing Switchboard signed out only the profile in use at the end, leaving the
  others' temporary keys on disk until they ran out (the clean-up after a crash had the same gap). Switchboard now
  remembers every profile signed in while it runs and signs them all out.
- Fixed: Import settings wrote any setting from the file into ~/.aws/config. A file someone gave you could add
  credential_process (a program AWS tools run) or, through a line break in a value, whole new sections. Import now
  leaves out settings that run a program, refuses names and values with line breaks or brackets, and lists anything
  left out when it finishes.
- Fixed: a sign-in or renewal at the moment another program (such as the AWS CLI) had ~/.aws/credentials open failed
  with "AWS didn't accept the sign-in", and left a temporary file holding the new keys in the .aws folder. The write
  is now retried for a couple of seconds, the temporary file is always removed, and a failure says it was the file.
- Fixed: if the background renewal of the sign-in failed unexpectedly, Sign in only said "Already renewing" until
  Switchboard was restarted, and Sign out stayed greyed out.
- Fixed: profile names are now matched case-sensitively in the AWS files, as the AWS CLI does: signing in or out as
  "dev" no longer touches the keys of a separate "Dev" profile. Removing a profile now also writes the files safely
  (via a temporary file), like every other change to them.
- Fixed: a damaged or tampered export file could freeze Import settings while it checked the password (the file sets
  how many rounds the check takes); absurd values are now refused.
- Fixed: closing a Remote Desktop or VNC tab while it was reconnecting left the new Session Manager tunnel running
  (its plugin, a local port and a session in AWS) until Switchboard exited, because the tunnel arrived after the tab
  had gone; a VNC tab could also show an "Unexpected error". A tunnel that arrives for a closed tab is now closed at
  once.
- Fixed: choosing Reconnect twice quickly on an SSH or VNC tab opened two tunnels and left the first one running. The
  newer reconnect now takes over and the older one closes its tunnel.
- Fixed: when Switchboard closed, port forwards were stopped only after signing out of AWS, so ending their Session
  Manager sessions failed and AWS kept them open until they timed out. They now stop with the tabs, before sign-out.
- Fixed: when a Remote Desktop tab gave up reconnecting after 10 minutes, its last tunnel stayed open until the tab
  was closed. It now closes when the tab gives up (Reconnect now opens a fresh one).
- Fixed: a tunnel counted as ready as soon as anything was listening on its local port. If another program took the
  port in the moment between Switchboard choosing it and the Session Manager plugin starting, Remote Desktop could
  have connected, and sent the sign-in, to that program. A tunnel is now ready only once the plugin reports it
  opened that port.
- Fixed: closing a Remote Desktop tab in its first seconds could show "Could not start Remote Desktop: Cannot access a
  disposed object".
- Fixed: Update now's check that an update comes from the same publisher compared only the certificates' names, which
  anyone can copy into a certificate of their own. It now checks keys: where this PC trusts Switchboard's signature,
  the update must be trusted too and issued by the same certificate authority (the same CA key); elsewhere, it must
  be signed with the same key as the copy that's running. A new signing key therefore needs one manual install.
- Fixed: for a Switchboard installed for all users, declining Windows' permission prompt for an update left
  Switchboard closed. The prompt now comes before Switchboard closes, and declining it keeps Switchboard open.
- The downloaded update is kept in a new folder with a random name, held so nothing else can change it between being
  checked and being run, and deleted if the download fails part-way; earlier updates' downloads are cleaned up.
- Fixed: the setup's clean-up of the bundled tools ran on a first install too, so installing into an existing folder
  deleted that folder's own "tools" subfolder. It now runs only when upgrading an existing Switchboard.
- Fixed: changing a running server's instance type could leave it stopped: if AWS refused the new type, or had no
  capacity to start it, nothing started it again, and closing the Server window part-way abandoned it between steps.
  A server that was running is now always started again: on its old type if the change fails, or changed back to
  the old type if it won't start on the new one. Once the server has been stopped, closing the window doesn't stop
  the change, and closing the window while any change is running asks first.
- Fixed: growing the system disk of an Amazon Linux 2023 or Ubuntu server grew the disk in AWS but never extended
  its file system. The script picked the highest-numbered partition, which on those images is a small boot
  partition (127/128, or 14/15), not the root partition at the end of the disk. It now picks the partition that
  starts last on the disk.
- Fixed: the Server window's Terminate asked to type an empty name for a server without a Name tag, so a single space
  enabled it. A server without a name is now confirmed by its instance ID.
- Attaching a copy of a Linux server's own system disk now warns that, while the copy is attached, a restart may
  start the server from the copy (both disks have the same file-system ID), and suggests detaching it first.
- Fixed: Grow disk on the Server window didn't check EBS's limits (it offered st1/sc1 for the system disk, and sizes
  the type doesn't allow), leaving AWS's error to explain. It now checks them first, as the Volumes window does.
- gp3 disks can now be up to 64 TiB, with up to 80,000 IOPS and 2,000 MB/s, the limits AWS raised them to in
  September 2025 (Switchboard still allowed only 16 TiB, 16,000 IOPS and 1,000 MB/s).
- Fixed: Inside the server could leave its one-off key, or a large command output file, on the server when a command
  was cancelled or failed part-way (both readable by SYSTEM / root only; no password is ever in them). They are now
  removed in every case.
- Fixed: End process used the process list as it was when last read, and process IDs get reused, so it could end a
  different process that had taken the same ID. It now ends a process only if that ID is still the same program,
  started at the same time, and says which were skipped.
- Fixed: waiting for a Run Command could go on until the window closed if the server never picked the command up.
- Fixed: dropping a file or link onto a terminal tab replaced the terminal with that page while the shell kept running
  underneath, and the page could then type into the shell. Nothing can replace the terminal page now, and only the
  terminal page itself can send keystrokes or use the clipboard.
- Fixed: a Claude Code tab restored from saved tabs (or from an imported backup) put its saved conversation ID on
  Claude Code's command line unchecked; only a real conversation ID (a GUID) is used now.
- Links that programs print in a terminal now open in the default browser (web addresses only), not in a bare
  window inside Switchboard.
- Right-click paste in a terminal now pastes as a paste, like Ctrl+V, so a shell doesn't run a multi-line paste line
  by line as it arrives.
- Fixed: every terminal start or reconnect left two Windows handles open until Switchboard closed, and resizing the
  window at the moment a terminal's program ended could crash Switchboard.
- Fixed: if the embedded browser failed to start once, every later terminal and claude.ai tab failed until
  Switchboard was restarted; the next tab now tries again.
- Fixed: Claude Code installed with npm didn't start from a user folder with &, ( ) or ^ in its name.

## 3.32.1 (2026-12-16)

- The details panel under the server list no longer repeats the server's Name tag at the bottom: the name is already
  its heading. Other tags are still listed.
- The details panel scrolls when there's more than fits: with the mouse wheel, or by dragging the thin bar on its
  right (click above or below the bar for a page). The name and state stay at the top, and choosing another server
  starts from the top again. No more resizing the panel to see the tags or links.
- The app folder no longer contains two .xml files (WebView2's programmer documentation, copied in by the build and
  never used by the app).

## 3.32.0 (2026-12-16)

- New **details panel under the server list**: the selected server's details at a glance, without opening anything.
  For AWS (EC2) servers it shows a small picture of the server's screen (click it for full size; the corner button
  takes a new one), how long it has been running, its type and addresses, CPU for the last hour, how many of its
  CloudWatch alarms are in alarm, and links straight to the Server window's pages (Overview, Screen and log, Inside
  the server, Graphs and alarms, Run command). Saved connections show their address, user and description. Drag the
  bar above the panel to resize it, or click its header to fold it down to one line; both are remembered.
  AWS is read only for the server you select, once you stop moving through the list, and kept for a while (the
  picture for a minute, CPU and alarms for five) so going back and forth doesn't read it again. The picture is taken
  the same way as on the Screen and log page, which wakes the server's display so it isn't black.
- New **Server** button on the toolbar: opens the selected server's window straight at a page (Overview, Screen and
  log, Inside the server, Graphs and alarms, Run command, Patches and agent). The server list's right-click menu also
  has Inside the server and Graphs and alarms.
- The **Server window is now a window of its own** instead of a dialog: the main window stays usable while it's open,
  so you can keep graphs or Inside the server next to a Remote Desktop tab, and open several servers at once (one
  window per server; opening a server again brings its window forward at the page you chose). Each has a taskbar
  button. Closing Switchboard closes them, asking first if one has unsaved changes.
- In the details panel, a line too long to fit ends in "..."; pointing at it shows the whole line.
- Security: the CBOR library the AWS SDK uses to read CloudWatch's answers (System.Formats.Cbor) is now 11.0.1. The
  11.0.0 it came with can be made to use a lot of CPU by specially crafted data (CVE-2026-128145). The only data it
  reads comes from AWS, so the risk was low.

## 3.31.0 (2026-12-10)

- Server tooltips (the server list, and AWS tabs) show how long a server has been running and when it was started,
  or how long it has been stopped. The time comes from EC2 (when it last started the server), so a restart from
  inside Windows or Linux, or a Reboot, doesn't reset it; only a stop and start does. Nothing extra is read from AWS.
- Fixed: closing the tab you were on selected the first tab and scrolled the tab strip back to the start, losing your
  place when there are more tabs than fit. Nothing chose which tab to show next, so Windows fell back to the first one.
  Now the tab to its right is selected (the one to its left if it was the last tab), as in a web browser, and the
  strip stays scrolled where it was. Closing a tab you're not on keeps your tab and the strip where they are. The same
  applies to the docked terminal panel, and when a tab is docked, undocked or popped out to its own window.

## 3.30.0 (2026-12-09)

- New page in the Server window: **Inside the server**. It shows what's happening inside the operating system without
  Remote Desktop or SSH. Everything goes through the SSM agent (Run Command), so it needs the agent online. Commands
  run as SYSTEM (Windows) or root (Linux) and appear in the server's Run Command history. Sections:
  - At a glance: uptime, last boot, pending restart (and why), CPU and memory, disks, domain, the server's clock
    against this PC's, the time zone, and the SSM and CloudWatch agents. Restart with a message and a delay, cancel a pending restart,
    update the SSM agent.
  - Sessions: who's signed in, disconnected sessions included. Sign out, disconnect, send a message.
  - Services: filter to running, stopped, or "automatic but not running" (Linux: failed, "enabled but not running").
    Start, stop, restart, change the startup type (Linux: enable, disable, show status).
  - Processes: CPU (measured over a second), memory, user, path and command line. End a process.
  - Logs: the event logs (or the system journal) by level, period and text; the last lines of any log file.
  - Users: local users with enabled, locked, last sign-in and group membership. Reset a password (sent encrypted
    with a one-off key made on the server, so it never appears in the Run Command history; on Windows it can become
    the server's sign-in), unlock, enable or disable, add to or remove from Administrators or Remote Desktop Users
    (Linux: the sudo group), create a user. Windows also lists the members of Administrators and Remote Desktop
    Users; Linux shows a user's SSH keys.
  - Scheduled jobs: Task Scheduler (Windows's own tasks optional) or systemd timers and cron. Run, end, enable,
    disable.
  - Network:
    - Listening ports, with what the security groups let in on each one. "Anyone (internet)" is highlighted.
    - Active connections.
    - The firewall: Windows rules can be turned on or off.
    - The security group rules, view only. Read from AWS, so this works even without the agent. Red marks a risky
      port, or everything, open to the whole internet.
    - IP settings, routes, the hosts file, and a connection test (DNS, then TCP port or ping) from the server.
  - Disk space: the biggest folders (double-click to go inside). Clean-up measures temp files, the Windows Update
    cache, recycle bins, crash dumps, error reports, IIS logs and the component store (Linux: package caches, old
    journal, old kernels, /tmp, rotated logs), then deletes only what you choose.
  - Software: installed programs, roles and features, Windows Update history (Linux: installed packages).
  - Windows extras: certificates with days left (amber within 30 days, red when expired); IIS sites and app pools
    (start, stop, recycle); shares; files open on the shares (close them); and a check of the domain trust.
- New page in the Server window: **Graphs and alarms** (CloudWatch). It works whether the server is running or not,
  and doesn't need the SSM agent.
  - Graphs for the last hour, 6 hours, 24 hours, 3 days, 7 days or 30 days: CPU (average and highest), network
    (Mbit/s), disk throughput (MB/s) and operations per second, status check failures, and the CPU credit balance on
    t-family servers. If the CloudWatch agent sends them, memory in use and disk space used per drive or mount too.
  - Hover over a graph to see the values at that moment, on every graph at once. Right-click a graph to copy its data
    (CSV). Gaps in the data show as gaps, not as straight lines across. Refresh every minute is optional.
  - The alarms that watch the server: state (in alarm, OK, not enough data), condition, and why it's in its state.
    Their thresholds show as dashed lines on the matching graph (red while in alarm). Actions can be turned off
    for maintenance (the alarm keeps changing state but doesn't notify or act) and back on.
- The AWS SDK and WebView2 libraries are pinned to the exact versions this release was tested with. Builds used to
  take the newest version available at build time, so a release could contain library code that was never tested.
  Updates are now made on purpose and tested before release.
- Long results are compressed and fetched in parts, so big lists (every process, every firewall rule) aren't cut off
  at Run Command's output limit.
- The Server window opens taller (up to the height of the screen), so lists and pages have more room.
- Fixed: lists, drop-downs, number boxes and list boxes in the Server window (and other windows) didn't follow the
  dark theme: list headers stayed light, and drop-downs had a light arrow button and odd borders. The Server window's
  lists are now the app's own themed list (as in the main window), and Windows draws drop-downs, number boxes and
  list boxes in its own dark style. The toolbar's AWS profile drop-down now uses the same style: it went through a
  separate (older) path for toolbar items, which is why the two looked different.
- Fixed: on Inside the server, options that wrapped onto a second row sat directly on the first row's drop-downs,
  hiding their bottom border (they looked cramped and three-sided), and the row above each list (Filter and Show) was
  sized a pixel short, before its drop-down reached its final height. Rows now have a gap and are measured once the
  drop-downs are themed; the lists no longer show a
  sideways scrollbar for a pixel or two.
- Windows now ask before closing with changes that haven't been saved ("Close without saving?" / "Keep editing"):
  - the Server window: Name and tags, Protection, an instance type chosen but not changed, and Network (security
    groups, source/destination check, instance profile). It compares the pages with what AWS last reported, so
    changing something back counts as no change, and Keep editing shows the page with the change;
  - the connection editor, the Microsoft and SSO profile forms, Sign-in for this server, the New server wizard, Add
    disks (until the disks are created), and the Volumes window's Name and tags and Modify dialogs;
  - Settings, only for a password typed on the RDP credentials page and not saved (everything else in Settings is saved
    as it changes).
  Only changes you make count, not values the window fills in itself. Saving or OK never asks, and neither does
  Windows shutting down.
## 3.29.0 (2026-12-09)

- Sign-in per server: an AWS server can sign in as a user of its own instead of the default from Settings > RDP
  credentials. Useful for a server that isn't on the domain, where the default (domain) account can't sign in. Set it
  from:
  - right-click the server > Sign-in for this server, a choice between the default and an account of its own;
  - Connect as > Remember for this server, which sets it the first time you connect;
  - the Server window's Overview page > Sign-in > Change.
- On a Windows server it's the Remote Desktop user (for a local account: `.\Administrator` or `SERVER\user`) and,
  optionally, its password. On a Linux server it's the SSH login name.
- The password is saved in Windows Credential Manager for that server only. Local accounts often share a name
  (Administrator) but not a password, so two servers never overwrite each other's.
- It's used for every connection to the server, including automatic reconnects and tabs restored at start-up, and the
  server's tooltip shows "Signs in as ...". Every AWS server's tooltip now says who it signs in as, the default
  account marked "(default)". It's included in export and import (the password in the encrypted part),
  and removed when the server is terminated from Switchboard.
- Get Windows password: right-click a Windows EC2 server (or the Server window's Overview > Sign-in) to get its
  Administrator password, as the AWS console does. Paste the key pair's private key or choose its `.pem` file. The
  password is decrypted on this PC; the key is never sent to AWS, saved or remembered, so you give it each time.
  Copy the password, or use it for the server's sign-in in one click. It's the password Windows set at first start: if
  someone has changed it since, AWS still returns the original. Needs `ec2:GetPasswordData`.

## 3.28.1 (2026-12-09)

- Fixed: the serial console wrote all over the screen on Windows servers (a SAC cmd channel's prompt appeared in the
  middle of earlier output, lines half overwritten). Cause: a serial line has no way to tell the server the window's
  size, so SAC draws on a fixed 80 x 24 screen and moves the cursor to exact positions on it, while the tab's terminal
  was the size of the tab. Serial console tabs are now exactly 80 x 24; the text gets smaller only if the tab is too
  small to show all of it.

## 3.28.0 (2026-12-08)

- Serial console: right-click an EC2 server (or Server menu) > Serial console opens the server's serial port in a
  terminal tab, the same connection as the AWS web console's EC2 Serial Console. It goes through AWS rather than
  Session Manager, so it works when the server's network, SSM agent, Remote Desktop or SSH are broken. Windows servers
  answer with SAC (the SAC> prompt): the tab starts with a reminder of the SAC commands (cmd, ch -si 1, Esc Tab to
  switch channels, Esc Tab 0 back to SAC). Every key, including Esc and ~, goes to the server. Serial console tabs
  have a red COM badge, so they can't be mistaken for the same server's Remote Desktop or SSH tab (orange AWS).
  - Each connection uses a new key: its public half is sent to AWS, which accepts it for 60 seconds, and its private
    half is written to a file only you can read and deleted within 30 seconds.
  - Needs a Nitro-based instance type, outbound port 22 to AWS, and on Linux a user with a password. If serial console
    access is off for the account in that region, Switchboard says so and offers to turn it on (it asks first: it's an
    account-wide setting).
  - AWS allows one serial console session per server, so serial tabs aren't reopened at start-up. Enter reconnects an
    ended one, with a new key.
- The server list refreshes itself: every 5 minutes by default (Settings > AWS profile > Server list: off, or every 2
  minutes to every hour), so servers started, stopped or added elsewhere show up without pressing F5. It's quiet: your
  selection and scroll position stay, nothing pops up, and if a region can't be reached the list stays as it was until
  the next try. It waits while you're signed out, Windows is locked or asleep, or Switchboard is minimized or in the
  tray.
- Shorter, clearer error messages across the app. Errors from AWS were shown as AWS sent them (error codes, request
  IDs, long encoded blobs); now each is a one-line summary, such as "The server isn't running", "The server's SSM agent
  isn't connected", "Your AWS role isn't allowed to do this (ec2:GetConsoleScreenshot)" or "Your AWS sign-in has
  expired. Sign in again." The full error still goes to the log.
- Actions a server can't do in its current state are no longer offered:
  - Server window: Screen and log needs a running server; Run command, patches and "extend the partition" need its SSM
    agent connected. Otherwise the buttons are greyed out and the page says why (for example "web01 is stopped. Start
    it to use this."), instead of trying and showing AWS's error.
  - Main window: Port forwarding and Connect as are greyed out for a server whose agent isn't connected. Start, and
    connecting to a stopped server (start, then connect), still work, and so does the serial console on a running server.

## 3.27.2 (2026-12-08)

- Fixed: after a night of sleep with screens being disconnected and reconnected, the toolbar's text (and the menu
  bar's) could stay at the laptop screen's scaling, larger than the rest of the window, until Switchboard was
  restarted. The toolbar uses Windows' default toolbar font, which is rescaled step by step as the window moves between
  screens, and a step could be missed while the window was minimized. Its size is now worked out from the scaling of
  the screen the window is actually on: after waking, after a display change, when the window is restored and when it
  moves to another screen. A correction is noted in the log.
- Fixed: closing Switchboard could now and then leave it running with no window and a tray icon that didn't respond,
  until it was ended in Task Manager. Closing a terminal tab waited for its console to shut down on the window's own
  thread, while the console (whose hidden window belongs to Switchboard's window) could be waiting for that same
  thread: each waited for the other. Terminals are now closed in the background, and their program is ended if it's
  still running after 3 seconds.
- Closing is safer and easier to diagnose: the tray icon goes as soon as the window does, each step of exiting is
  logged ("Closing: ..." lines in app.log), and if exiting is still stuck after 30 seconds Switchboard ends itself
  instead of needing Task Manager.

## 3.27.1 (2026-12-04)

- Fixed: after the laptop slept (or screens were connected or disconnected), the text in the tab strips and the
  server list could come back several sizes too small or too large, until Switchboard was restarted. Windows rescales
  the window's text when the display scaling changes, but re-applying the theme (which happens when a Remote Desktop
  tab shows its reconnecting notice after waking) put every font back to the size it had at start-up. Fonts now keep
  their current scaling when the theme or the app font is applied.

## 3.27.0 (2026-12-03)

- Export and import settings: File > Export settings and connections, and File > Import settings and connections
  (also in Settings > About > Backup). One `.sbexport` file can hold any of these, ticked in the export window:
  - Settings: appearance, fonts, list columns, regions, SSH, recent commands, New server defaults and the rest. Things
    that belong to one PC are left out: the window's position, update-check details, and which AWS profile is in use.
  - Saved connections.
  - AWS profiles: each profile's sign-in settings from `~/.aws/config` (Microsoft or SSO, with SSO sessions). AWS keys
    are never exported.
  - Open tabs: importing opens them next to the tabs already open.
  - Saved passwords (RDP and VNC, off by default): encrypted with a password you choose (AES-256), which import asks
    for. Windows Credential Manager's own encryption only works for your account on your PC, so this is the only way
    they can move.
- Importing shows what the file holds and lets you choose what to bring in. Saved connections can be added (updating
  ones you already have) or replace your list. AWS profiles are added or updated, and your other profiles stay. Before
  anything changes, the current saved connections and `~/.aws/config` are copied to `*.switchboard-backup` files.
  Settings apply straight away.

- Send Windows keys to Remote Desktop: a new switch in the View menu and in Settings > RDP credentials > Keyboard.
  When it's on, Windows key combinations such as Win+R, Win+E and Alt+Tab go to the Remote Desktop session you're in,
  whether it's docked, in a tab or popped out, instead of opening things on your own PC. Until now they only reached
  the session in full screen (Windows' default), and Switchboard's tabs never are. It's off by default.
  - Ctrl+Alt+Del and Win+L always stay on your PC (Windows reserves them). Ctrl+Alt+End still sends Ctrl+Alt+Del to
    the session.
  - Ctrl+Alt+Left / Right still switch tabs.
  - Remote Desktop reads this when it connects, so tabs already open may need Reconnect to follow a change.

## 3.26.1 (2026-12-01)

- Fixed: hovering over a saved connection's tab always showed "Status: Checking ..." in yellow, and it never changed.
  The cause: the tab's tooltip used the server's details from the moment it connected, before the reachability check
  had answered, and that check only updates the server list. The tab tooltip now shows the server as the list has it
  now. This also keeps AWS tabs' status, state and addresses current after the list refreshes.

## 3.26.0 (2026-12-01)

- Server tooltips (in the server list and on AWS tabs) now show the server's IP addresses: the private IP, and the
  public IP when it has one. For a machine that isn't in EC2, it's the address its Systems Manager agent reports. The
  list's search box also finds servers by public IP.
- Fixed: restoring tabs at start-up could put one server's session in another server's tab, and that other server's
  tab disappeared. The cause: the tab a reconnect should take over was kept in one shared setting, and connections
  overlap. While one restored tab was still opening its tunnel, another connection (the next restored tab, Reconnect
  now, or a server opened from the list) used and cleared that setting, so the first session landed in the wrong tab.
  The tidy-up afterwards then closed the tab that now held it. Each connection now carries its own target tab, so
  connections can't mix them up.
- Fixed: an SSH or VNC tab reconnected from a placeholder at start-up (or with Reconnect now) was still treated as a
  placeholder. Closing it removed the tab but left the connection running in the background. The cause: Switchboard
  was still pointing at the temporary tab the connection had started in, not the tab it moved into.

## 3.25.1 (2026-11-30)

- Fixed: a Claude Code tab sometimes didn't come back when Switchboard restarted. It said "No conversation found to
  continue", and pressing Enter gave the same error. The cause: restored tabs ran `claude --continue`, which fails when
  the folder has no saved conversation. That happens when nothing had been typed in the tab yet, because Claude Code
  only saves a conversation after the first message. Each Claude Code tab now has its own conversation, so restoring it
  (or pressing Enter after Claude Code exits) reopens that conversation, or starts a new one if nothing was ever sent.
  This also fixes two Claude Code tabs in the same folder both reopening the same conversation.
  - Tabs saved by 3.25.0 reopen that folder's newest conversation once, then keep their own from then on.
  - If you use `/clear` in a tab, Claude Code starts a new conversation that Switchboard can't see, so a restore brings
    back the conversation from before the `/clear`.

## 3.25.0 (2026-11-27)

- Claude Code projects folder (Settings > Terminal & SSH): point it at the folder that holds your projects. Claude Code
  starts there instead of your user folder, and a new Claude Code in menu, next to Claude Code wherever shells are
  offered, lists its folders, so a session can start straight in a project, with that project's CLAUDE.md, memory and
  permissions. The tab is named after the project. If the folder isn't there (moved, or a drive that isn't connected),
  Claude Code starts in your user folder and the status bar says why.
- Restored Claude Code tabs come back in the folder they started in, so they pick up that project's last conversation.
  Other local shells still start in your user folder.

## 3.24.0 (2026-11-27)

- Pop out to own window: right-click any tab (Remote Desktop, SSH, VNC, a local shell, Claude Code, claude.ai, docked
  terminals too) and choose Pop out to own window. The session moves into a window of its own without disconnecting,
  with its own taskbar button, so it can sit on another screen. A thin bar at the top shows its badge and name, with
  Return to main window (back to its tab, or to the docked panel if it came from there), Full screen (Remote Desktop
  and VNC: covers the screen it's on, the bar stays so there's always a way back), Keep on top, Ctrl+Alt+Del and
  Reconnect, where they apply. The window's × closes the session, as a tab's × does; Ctrl+Shift+W asks first.
- Popped-out windows come back next time with your tabs: in the same place and size, on the same screen if it's
  still connected, maximized, full screen or on top as they were. They reconnect straight away rather than waiting
  their turn.
- Settings: Restore my tabs (and Also restore terminal output) moved from Terminal & SSH to Appearance, under Tabs
  at start-up, since they cover every kind of tab, not just terminals. Your choices carry over.
- Settings is a little larger, and its sizes now follow Windows' display scaling, so no page needs a sideways scroll
  bar (the longest options were just wider than the page, more so on screens scaled above 100%).
- Fixed: Remote Desktop tabs that lost their connection while the PC was locked or asleep kept trying (and counting
  attempts, and running down their time limit) while nobody was there. Reconnecting now waits while Windows is locked
  or asleep, and starts fresh on unlock or wake: attempt 1, straight away, including tabs that had given up.
- Fixed: on the "connection lost" notice, Close tab sat a little lower than Reconnect now.

## 3.23.0 (2026-11-26)

- Add disks (Server window > Disks): several disks in one go, each with its own size, type, IOPS and throughput (gp3 at
  3,000 / 125 to start, with AWS's limits checked as you type), named after the server and drive letter ("SQL01 -
  E"), encrypted with a KMS key (your customer-managed keys listed, the account's EBS default or the key you used last
  selected), tagged (the server's tags offered to copy), and attached, with each disk's cost and the total shown first.
  Delete on termination stays off. Formatting is left to the operating system.
- The Disks page lists unattached disks in the server's zone, with Attach.
- AWS > Volumes and snapshots: every volume and snapshot in your regions. Volumes: search and filters (unattached, gp2,
  unencrypted, no recent snapshot), sizes and estimated costs with totals, and New volumes, Modify, Attach, Detach,
  Snapshot now, Name and tags, and Delete (unattached only, optionally after a final snapshot). Snapshots: what each
  came from, which images need it, and New volume from snapshot, Copy to another region, Name and tags, and Delete
  (refused while an image needs it). Cleanup: unattached volumes newest first (for disks made by mistake) and
  snapshots whose volume is gone, with what they cost.

## 3.22.1 (2026-11-26)

- Fixed: a tab's tooltip stayed up after the mouse moved off the tab onto the session below it, until clicked. It now
  goes as soon as the cursor isn't over that tab, whatever it's over instead.

## 3.22.0 (2026-11-26)

- Tabs have tooltips: hovering a remote tab shows the same card as the server list (status, instance ID, region, tags
  ...), with how the tab is connected (Remote Desktop, SSH or VNC, through Session Manager, as which user) and its
  state (connected, reconnecting, disconnected) first. A tab waiting to reconnect shows its server's card too, and a
  local shell or Claude tab says what it is.
- Fixed: after a network drop, Remote Desktop tabs to AWS servers showed Remote Desktop's own "Reconnecting ... attempt
  1 of 5" for minutes before Switchboard reconnected them. That built-in reconnect retries the old Session Manager
  tunnel, which dies with the connection, so it couldn't succeed. It's off for AWS servers now: Switchboard reconnects
  straight away with a fresh tunnel. Direct connections keep it, since their address is still good.
- Fixed: the "connection lost, reconnecting" notice on a Remote Desktop tab sat off to the left, with its text and
  buttons out of line. It's centred in the tab now, text and buttons alike.
- Fixed: at start-up only the first five remote tabs reconnected; the rest waited as "Reconnect" placeholders until
  clicked. They now all reconnect by themselves, five at a time a few seconds apart, each in its own place and without
  changing the tab you're on. A tab that can't reconnect yet (not signed in to AWS) says so and reconnects as soon as
  you sign in. Reconnect now on a placeholder still connects it straight away. A tab reconnects inside its
  placeholder's own tab, so nothing moves and the screen doesn't flash.

## 3.21.0 (2026-11-25)

- Tabs share the strip like a browser's: up to 240 pixels each, all narrowing together as more open (long titles
  shortened, the badge and × always shown), down to 120 pixels. The scroll arrows only appear past that.
- The + is the last slot in the strip, so it's never on top of a tab: scrolled to the end, the last tab and its × are
  fully visible, with the + after them. It's drawn like a tab's ×: an accent-coloured circle under the mouse.

## 3.20.1 (2026-11-25)

- Fixed: with more tabs than fit, the tab strip's scroll arrows weren't themed and covered the + button. They're drawn
  in the theme's colours now (with a themed highlight under the mouse), and the + sits just to their left.
- The mouse wheel over the tab strip scrolls the tabs when there are more than fit: up for left, down for right (a
  tilt wheel or horizontal touchpad scroll too). It doesn't change which tab is selected.
- Fixed: scrolling the tab strip could leave a copy of the + button behind, moving along with the tabs.
- Fixed: menus opened near the edge of a screen (the + menus, a tab's right-click menu, the column menu) could open
  across onto the next screen. They now open leftwards or upwards to stay on the screen they were opened on.

## 3.20.0 (2026-11-23)

- VNC in tabs. Saved connections can be VNC (default port 5900), and AWS servers have Connect with VNC on their
  right-click menu, through a Session Manager tunnel like the rest. The remote screen fits the tab; its password (and
  a user name for servers that ask for one) is asked for when it connects, and can be saved in Windows Credential
  Manager. Text copied on the remote machine lands on this PC's clipboard; the tab menu's Send clipboard text puts
  this PC's clipboard text on the remote one. Send Ctrl+Alt+Del, Reconnect, the VNC / AWS badge and restoring tabs
  work as for Remote Desktop. Built on noVNC (MPL 2.0), included in the app; it talks to the VNC server through a
  relay inside Switchboard that only this PC can use.
- Tab badges have their own fixed colours, no longer the accent colour: RDP in indigo, SSH in magenta and VNC in teal,
  alongside AWS in orange. Saved SSH and VNC tabs no longer repeat "· SSH" / "· VNC"
  after the name, since their badge says it; AWS tabs keep it, as their badge says AWS whatever the protocol.
- Fixed: a server tooltip could stay on screen, on top of other windows and other apps, when a dialog opened (adding
  a connection, Manage server ...) or another app came forward while it was showing. It now hides whenever
  Switchboard's main window stops being the active one, and as soon as the cursor leaves the list.

## 3.19.1 (2026-11-23)

- Release notes look the part: the update notice's What's new and Settings > About > What's new show a header, each
  version as a heading with its date, bullets with proper indents, "Fixed:" items tagged FIXED, and bold and code
  formatted, in the app's theme and font. The update notice's notes have an Update now button.

## 3.19.0 (2026-11-23)

- Fake bold throughout: with an app font that has no bold style, bold text everywhere (headings in Settings and the
  dialogs, the Server window's selected page, the New server wizard's titles, the Settings terminal preview) is drawn
  thicker by hand, as the menus already were, instead of falling back to regular text.
- The tab strip follows each screen's scaling: the close button, shell icons and AWS / RDP / SSH badges are sized for
  the screen the window is on, and resize with the tab text when the window moves to a screen with different scaling.
  On screens scaled above 100% they're now proportionally larger, matching the text, rather than staying at their
  100% size. Shell icons are read at that size, so they stay crisp.
- New server: the steps are a column down the left, like Settings and the Server window, with the current step
  highlighted. Clicking an earlier step goes back to it; a later one goes forward through each screen's checks.

## 3.18.1 (2026-11-23)

- Fixed: server tooltips didn't follow the cursor down the list. Windows' own list tooltips appear under the cursor and
  took the mouse when it moved onto them, so the list stopped noticing which server was under the cursor. The list now
  has its own tooltip that the mouse passes straight through, in the app's colours, beside the cursor.
- Server tooltips are formatted: the server's name as a bold title, its type and OS (or "Saved Remote Desktop
  connection") beneath, then aligned label / value rows with the status in colour (green up, amber changing, red
  down), tags under their own heading, and a saved connection's description at the bottom. In the app font.
- Fixed: the password fields' eye button covered the right edge of the box's border. It now sits just inside it.
- Fixed: "Open Switchboard" in the system tray icon's menu was drawn in a different font from the rest of the app: at
  first Windows' default menu font, and with an app font from the fonts folder that has no bold style, whatever other
  font Windows substituted. It now uses the app font.
- Bold menu items (the tray's Open Switchboard, Connect on a server's right-click menu) stay bold with an app font
  that has no bold style: menus draw a fake bold (the text again, a pixel to the right), as browsers do.

## 3.18.0 (2026-11-23)

- Send Ctrl+Alt+Del on a Remote Desktop tab's right-click menu (while connected): opens the server's security screen
  (lock, sign out, change password, Task Manager), or its sign-in at a lock screen. Pressing Ctrl+Alt+Del yourself
  always goes to this PC; Ctrl+Alt+End inside the session does the same as this menu item.
- Password fields (Settings > RDP credentials, the connection editor, Connect as) have an eye button: click it to show
  the password and check it for typos before saving, and again to hide it.

## 3.17.1 (2026-11-20)

- Fixed: a Remote Desktop tab closed as soon as its connection dropped, even when that was a network blip (switching
  from cable to Wi-Fi, sleep, a dead tunnel) or the server restarting. Now only a deliberate end closes it: signing
  out or choosing Disconnect inside the server, another connection taking over, or closing the tab. A lost connection
  reconnects in the same tab instead, behind a "connection lost" notice with Reconnect now and Close tab: a fresh
  Session Manager tunnel for AWS servers, retries every 5 seconds and then every 15 for up to 10 minutes, straight away
  when the network comes back, and a wait while there's no network or the AWS sign-in has expired. Windows keeps the
  session on the server, so it comes back as it was.

## 3.17.0 (2026-11-20)

- Per-monitor display scaling: Switchboard now draws its windows natively at each screen's own scaling instead of
  having Windows stretch them. Fixed: a maximized window could fall a pixel short of the screen's edges (a line of
  wallpaper showing, and clicks at the very top going to the window behind it), and text could look slightly blurry,
  on screens whose scaling differs from the main one at sign-in, or after the scaling changed. Windows look the same as
  before on the screen they open on, and rescale when moved to a screen with different scaling.

## 3.16.0 (2026-11-17)

- Reconnect on a tab's right-click menu: for a session left stale, for example after Windows was locked long enough
  for its tunnel to time out. Remote Desktop gets a fresh connection and tunnel with the same user (including a
  Connect as user and a typed or one-off password, kept in memory) and stays in the same tab position; SSH reconnects
  in place. Restored tabs waiting to reconnect also get a right-click menu (Reconnect, Close tab).
- Shell tabs show their own program's icon instead of one shared terminal glyph: Command Prompt, Windows PowerShell,
  PowerShell 7, Git Bash, WSL and Claude Code each look like themselves (read from the program, as Windows shows it).
  The shell menus show the same icons. Shells without an icon of their own keep the terminal glyph.

## 3.15.0 (2026-11-17)

- Remote tabs show where they connect, as a small badge before the name: AWS (in AWS orange) for servers reached
  through Session Manager, RDP or SSH (in the accent colour) for saved connections. Before the name, so long names
  don't hide it.
- Server window, Screen and log: the console screenshot refreshes every 5 seconds while that page is showing ("Refresh
  every 5 seconds", on by default), with the time it was taken under it. It stops when another page is shown or the
  window closes.

## 3.14.0 (2026-11-16)

- Tabs can be rearranged: drag a tab along the strip (main tabs and the docked panel), or right-click it > Move left /
  Move right. Remote Desktop tabs stay connected while moving: tabs are reordered without taking their page out of
  the window. The new order is what's restored next time.

## 3.13.1 (2026-11-13)

- The layout is remembered: the window's position, size and maximized state (on whichever screen it was, or the
  default if that screen is gone), along with the columns, the list width and the docked panel's height. It's saved a
  moment after each change instead of only on exit.
- Fixed: column widths and other layout changes could be lost. They were only written when Switchboard closed
  normally, and a Windows shutdown or restart with sessions open stopped at the "close them and exit?" question until
  Windows ended the app. Now a Windows shutdown or sign-out saves the layout and tabs and closes without asking.

## 3.13.0 (2026-11-13)

Everything since 3.7.0:

- Restore my tabs when Switchboard starts (Settings > Terminal & SSH, on by default): the tabs open when Switchboard
  closed reopen next time, in order, docked where they were, with the same tab selected. Shells reopen; Claude Code
  continues its last conversation; claude.ai reopens; Remote Desktop and SSH tabs reconnect (Connect as tabs with the
  same user; typed passwords aren't kept). The first five remote tabs reconnect at start-up and any more open as
  Reconnect placeholders, so a big set doesn't hit every server at once. AWS tabs follow once you're signed in and the
  server list has loaded. Windows keeps a disconnected Remote Desktop session on the server, so reconnecting lands
  back in it with its apps still open.
- Also restore terminal output (off by default): terminals' scrollback (the last 5,000 lines) is kept on this PC until
  the next close and shown dimmed above the new shell, under a "restored from last session" line. What was running
  can't come back; shells keep their own command history (PowerShell's PSReadLine, bash's history file).
- Server list font (Settings > Appearance > Fonts): the server list can have a font of its own, separate from the
  app font: any of the text or monospace fonts offered, or one from the fonts folder. "Same as the app font" is the
  default, as before.
- Fixed: the Server window's page buttons ignored the app font. Their font was set after the theme from the window's
  own base font (Segoe UI), undoing the theme for those buttons only.
- Port forwarding (right-click an AWS server > Port forwarding): forward any port on the server (SQL Server,
  HTTPS, WinRM ... presets, or any number), or on a host reached through it (an RDS database, an internal site), to
  localhost on this PC, through Session Manager. A fixed local port, or any free one. The address is copied to the
  clipboard. Server > Port forwards lists the active forwards with Copy address, Open in browser (web ports) and
  Stop; forwards end when Switchboard closes.
- Several servers can be selected in the list (Ctrl/Shift-click): Start, Stop and Reboot then apply to every selected
  AWS server after one confirmation listing them. Everything else acts on the first selected server.
- Terminate (right-click an AWS server, or the Server window's Protection page): says which disks are deleted with
  the server and which are kept, refuses while termination protection is on, and only terminates once the server's
  name is typed. Its open tabs and forwards are closed afterwards.
- Server window, Run command page: run a PowerShell (Windows) or shell (Linux) script through Systems Manager on the
  server, and optionally on other online servers in the same region with the same platform, all at once. Each
  server's output is shown with its result; running on several servers asks first. The last ten commands are kept
  for reuse.
- Server window, Patches and agent page: the Systems Manager agent's status (online or connection lost, version and
  whether it's the latest, OS, last check-in), patch compliance (missing, failed, waiting for a reboot, installed,
  last operation, baseline) with the missing and failed patches listed (KB, title, classification, severity). Scan
  for patches now, or install them now (no reboot by default; "reboot if needed" on request), using AWS's patch
  baseline. Installed applications from Systems Manager inventory, with a filter.
- Server window, Network page: per network interface, its security groups (from the VPC's) and source/destination
  check; secondary private IPv4 addresses, added (a specific address, checked against the subnet and what's in use,
  or the next free one) or removed. The server's instance profile (IAM role) can be attached, changed or removed, with
  a warning when the role lacks Session Manager permissions: the way to fix a server Switchboard can't reach.
- Server window, Images and snapshots page: create an image (AMI) of the server, rebooting it first for a consistent
  image (recommended) or not; the account's own images with their state; snapshot all the server's disks at once; the
  server's snapshots; and attach a copy of a snapshot as a new disk to recover files, without touching the server's
  own disks (on Windows it's brought online with a drive letter).
- Server window, Instance type page: the current type with its price, and every type that runs on the server's
  architecture with its price and the monthly difference. Change type stops the server (after asking), waits for it
  to stop, changes the type and starts it again if it was running, showing each step. Stop protection is respected.
- Server window, Disks page: the server's disks (device, size, type, IOPS, throughput, encryption).
  - Grow a disk (optionally changing its type, e.g. gp2 to gp3) while the server runs, then extend its partition and
    file system inside the OS through Systems Manager: Windows extends the disk's last partition (found by the volume
    ID; a last partition without a drive letter is left alone), Linux grows the partition and the XFS or ext4 file
    system.
  - Add a disk (size, type, encryption) in the server's zone at the next free device name; on Windows it can be
    initialized and formatted (GPT, NTFS, next free letter) straight away.
  - Detach a disk (not the system disk); the disk is kept and can be attached again.

## 3.7.0 (2026-11-13)

- Server window (right-click an AWS server > Manage server, or Server > Manage server), with its pages on the left:
  - Overview: instance type, state, zone, platform, image, launch time, IP addresses, instance profile, key pair,
    security groups, disks (size, type, IOPS, encryption), AWS status checks (system and instance) and scheduled
    events (maintenance, retirement), protections and monitoring.
  - Screen and log: a console screenshot and the system log, which work even when Remote Desktop and Session Manager
    can't reach the server.
  - Name and tags: rename the server and edit its tags (AWS's own aws: tags are left alone).
  - Protection: termination and stop protection, what an OS shutdown does (switching to "terminate" asks first), and
    detailed monitoring.
  More pages follow in later versions.

## 3.6.0 (2026-11-13)

- Allow only one copy of Switchboard (Settings > Appearance > Window, on by default): starting Switchboard again
  brings the open window to the front (from the tray or minimized too) instead of opening a second copy. One copy per
  Windows session, so each user on a shared server has their own. Untick it to run several copies.

## 3.5.0 (2026-11-13)

- Connect as (right-click a server): connect with another user, in a tab of its own (titled with the user), even when
  you're already connected as yourself. Remote Desktop: DOMAIN\user or user@domain and an optional password; left
  empty, the password saved for that user is used, or Remote Desktop asks. A typed password stays in memory for that
  tab only, unless "Save the password" stores it in Windows Credential Manager. SSH: the login name (the password or
  key is entered in the terminal). Reconnecting the tab keeps its user. Recently used users are offered in a list.

## 3.4.0 (2026-11-12)

- System tray options (Settings > Appearance > Window), both off by default: Minimize to the system tray, and Close to
  the system tray (the close button keeps Switchboard running). Sessions, tunnels and sign-in renewal carry on in the
  tray. Click the tray icon to open the window again (as it was, maximized included); right-click it for Open or
  Exit. Exit (tray menu or File) really closes, with the usual question about open sessions; Windows shutting down,
  signing out and updates close it normally.
- The first time the close button is used, Switchboard asks whether to keep running in the tray or exit, with
  "Don't ask me again" (which sets the option) and a note that it can be changed in Settings. Without the tick, the
  answer is for that time only. Choosing the option in Settings means it isn't asked.

## 3.3.0 (2026-11-12)

- New server is now a four-screen wizard (Back / Next):
  1. Server: region, image, instance type with its on-demand price (per hour and per month, for the image's OS;
     Windows includes its licence), name, tags, system disk and extra data disks, with the disks' monthly cost.
  2. Network: VPC, subnet, tenancy, placement group, hostname type and DNS records, and the network interfaces. Each
     interface: a specific primary private IPv4 or automatic, secondary IPv4s (a number or addresses), IPv6 addresses,
     security groups, description, source/destination check, and a public IPv4 only on a single-interface server.
     Specific addresses are checked before launch (in the subnet's range, not one of AWS's reserved addresses, not in
     use), and "Show addresses already in use" lists the subnet's used addresses. Interfaces are limited to what the
     instance type allows.
  3. Access and protection: instance profile (Session Manager checked), key pair, termination and stop protection,
     what an OS shutdown does, detailed monitoring, metadata tokens and hop limit, and user data.
  4. Review: everything, with the estimated cost (instance + disks, on-demand list price in USD; discounts not
     included), then Launch.
- New server like this one copies all of that from the server, including its interfaces and data disks, but never
  its addresses.
- Prices come from the AWS Pricing API (needs pricing:GetProducts) and are kept for three days.

## 3.2.0 (2026-11-10)

- New server (AWS > New server): create an EC2 server from one screen. Image: AWS's current Windows Server, Amazon
  Linux and Ubuntu builds, or your own images (newest first). Instance type: every type that can run the image, with
  vCPUs and memory (type to search). Disk size and type, name (with a warning if the name is already used in the
  region) and optional tags. Network: subnet (the VPC is only asked when there's more than one), security groups, and
  a public IP only if wanted. Instance profile: listed with a mark when it has Session Manager permissions, and a
  warning when it doesn't (Switchboard can't connect without them). Optional key pair. A review lists everything
  before anything is created; instance metadata is set to tokens only (IMDSv2). Choices are remembered per region.
- New server like this one (right-click an EC2 server): the same screen, filled in from that server's image, type,
  disk, subnet, security groups, instance profile, key pair and tags.
- Updates: Switchboard checks GitHub for a newer release once a day (and on Help > Check for updates) and shows a
  notice under the toolbar: What's new, Update now, Later, Skip this version. Update now downloads the setup, checks
  it (size, checksum, an intact signature from the same publisher as the running copy) and installs it silently for
  the same scope, then Switchboard starts again, still signed in. Copies that weren't installed with the setup open
  the release page instead. Settings > About turns the daily check off; administrators can turn it off with
  DisableUpdateCheck = 1 under HKLM or HKCU\SOFTWARE\Policies\SwitchboardRM.

## 3.1.1 (2026-11-10)

- Fixed: the toolbar terminal button's dropdown didn't use the app font (Settings > Appearance) like the other menus.

## 3.1.0 (2026-11-10)

- Claude in the shell menus (the terminal button's arrow, the + menus, File > Open shell), in a group of its own:
  - Claude Code, Anthropic's command-line agent, in a terminal tab when it's installed (native installer or npm). It
    starts in your user folder with the same environment as Switchboard's shells, AWS_PROFILE included. If it isn't
    installed, "Install Claude Code ..." runs Anthropic's installer in a tab, after asking.
  - Claude (claude.ai): the Claude website in a tab, signed in with your own account and remembered in a private
    browser profile. Choosing it again switches to the open tab. Sign-in pop-ups (Google, Microsoft, Apple) open as
    pop-ups; other links open in your normal browser. It closes without asking and isn't counted as an open shell
    when Switchboard exits.

## 3.0.2 (2026-11-10)

- WSL distributions installed or removed while Switchboard is running now show up in the shell menus (the terminal
  button's arrow, the + menus, File > Open shell): the list is checked again each time a menu opens, and an open menu
  updates itself if it changed.
- When a shell or SSH session has ended, Esc closes its tab, as Enter starts it again (the message says so).

## 3.0.1 (2026-11-10)

- Fixed: "Keep me signed in" on the toolbar could still be cut short ("Keep me s..."), especially with a wider app
  font. The extra room added in 2.18.6 was taken away again when the text was drawn; checkboxes now draw their text in
  all the room they have, and the toolbar's is sized from its text in the current font whenever that font changes.
- The AWS CLI's help examples (about 4,000 small files) are left out of the bundle; help pages work without them.
- The log no longer grows without limit: when app.log passes 10 MB it becomes app.1.log (replacing the previous one)
  and a new app.log starts, so logs take at most about 20 MB.

## 3.0.0 (2026-11-10)

- Microsoft sign-in is built in, and is now the only Microsoft sign-in: Switchboard's own sign-in window, on
  Microsoft's WebView2 engine (kept up to date by Windows). aws-azure-login, Node.js and Puppeteer's Chromium are no
  longer used or bundled, along with the login-hint shim they needed; the "built-in sign-in (preview)" setting is gone.
  The release is roughly 450 MB smaller, with most of its files gone, and sign-in no longer runs a 2022 browser engine.
- Profiles are unchanged: their settings in ~/.aws/config keep the names aws-azure-login uses, so a separately
  installed aws-azure-login can still use them. aws-azure-login's old sign-in browser profile (~/.aws/chromium) is no
  longer used and can be deleted.
- Still bundled: the Session Manager plugin, the AWS CLI (SSO sign-in, and aws commands in Switchboard's shells) and
  Microsoft ConPTY. Settings > About lists them, plus the WebView2 version Microsoft sign-in uses.
- collect-tools.ps1 no longer collects Node.js, aws-azure-login or Chromium, and removes their old folders from tools\;
  update-tools.ps1 no longer checks them; the GitHub build no longer installs them, and checks they're not in the
  release.

## 2.21.2 (2026-11-10)

- The AWS servers tab's tooltips show each server's instance ID and region, under its name.

## 2.21.1 (2026-11-10)

- Edit profile: a button next to Add and Remove in Settings > AWS profile, and in the AWS menu, opening the selected
  profile's sign-in settings (it replaces the separate Sign-in settings section).
- Fixed: the profile list and its buttons no longer make Settings > AWS profile scroll sideways. The list now spans
  the page, with Edit, Add and Remove underneath it.

## 2.21.0 (2026-11-10)

- Profile setup is now entirely in the app, with no terminal windows. Add profile asks for a name and sign-in type,
  then shows that type's settings form; AWS > Profile sign-in settings, Settings > AWS profile > Sign-in settings and
  the "not set up yet" prompt open the same forms for an existing profile.
- Microsoft profiles: tenant ID, app ID URI, account, AWS region, session length, default role and "stay signed in",
  written to ~/.aws/config under the same names aws-azure-login uses, so both sign-ins can use the profile. A new
  profile is filled in from an existing Microsoft profile on the PC. Check sign-in tries the settings in the built-in
  sign-in window (no keys saved) and lists the AWS roles the account has, to pick the default from.
- SSO profiles: start URL, SSO region, account ID, role (permission set) and AWS region, in the standard form the AWS
  CLI and SDKs read. Sign-in still uses "aws sso login".
- Only the profile's own settings change in ~/.aws/config; everything else in the file is kept as it was.

## 2.20.0 (2026-11-10)

- Built-in Microsoft sign-in (preview), in Settings > AWS profile: signs in with Switchboard's own sign-in window,
  using Microsoft's WebView2 browser engine (kept up to date by Windows), instead of aws-azure-login and its 2022
  Chromium. It reads the same profile settings in ~/.aws/config (tenant, app ID, account, default role, duration,
  region) and writes the same AWS keys to ~/.aws/credentials, so the rest of Switchboard works unchanged and you can
  switch back at any time. Its sign-in window has a private profile ("stay signed in" is remembered there for
  background renewals), doesn't use the Windows account, and catches Microsoft's hand-off to AWS before anything
  loads, so it can't go on to the AWS console. Several AWS roles: the profile's default, otherwise you choose. Each
  step is in the log. aws-azure-login stays the default for now; SSO profiles are unaffected.

## 2.19.0 (2026-11-09)

- An installer: releases now include SwitchboardRM-Setup-<version>.exe (signed, like the app) alongside the zip. It
  offers "Install for me only" (no admin rights; %LocalAppData%\Programs) or "Install for all users" (admin; Program
  Files), adds Start menu and optional desktop shortcuts and an uninstaller, upgrades an installed version in place
  (closing Switchboard first), and installs silently with /VERYSILENT /ALLUSERS or /CURRENTUSER. Uninstalling keeps
  your settings. The app itself is unchanged.

## 2.18.6 (2026-11-09)

- Fixed: Ctrl+Alt+Left / Ctrl+Alt+Right didn't switch tabs while a remote desktop had the keyboard. The Remote Desktop
  control reads the keyboard outside Switchboard's own message handling, so these keys are now taken by a low-level
  keyboard hook that sees them first (kept ahead of any hook the RDP control adds). It only acts while Switchboard is
  the active window and not in a terminal, swallows only that arrow, and leaves every other key alone (plain
  Ctrl+arrow still moves by word in the remote session).
- The toolbar's "Keep me signed in" checkbox is 100 px wider.

## 2.18.5 (2026-11-09)

- SwitchboardRM.exe is now code-signed (SHA-256, timestamped) with an organisational code-signing certificate, so
  Windows shows a known publisher on the organisation's PCs. Release builds of main are signed automatically; no
  changes to the app itself.

## 2.18.4 (2026-11-09)

- Fixed properly: sign-in going on to the AWS console in the sign-in window instead of completing (2.18.3 made it
  worse, especially when the Microsoft session was remembered). The cause was a race in aws-azure-login's window
  mode: it starts the browser already loading the sign-in page and only then turns on the interception that catches
  Microsoft's hand-off to AWS, so a quick sign-in could finish first. The sign-in window now opens on a small local
  page, aws-azure-login turns its interception on, and only then does the window go to the Microsoft sign-in page.

## 2.18.3 (2026-11-09)

- Fixed: the first sign-in sometimes opened the AWS console in the small sign-in window instead of finishing. When
  Chromium started slowly (a new or changed sign-in profile), aws-azure-login watched the wrong browser tab for the
  sign-in hand-off. Switchboard's sign-in shim now waits for the sign-in window and makes aws-azure-login watch that
  one; the log notes when it had to.
- Fixed: the account hint (azure_default_username) wasn't added to interactive sign-ins, only background ones; it's
  now added to both. The shim is loaded for every sign-in, with or without a configured account.

## 2.18.2 (2026-11-09)

- Release of 2.18.1's fixes with the new build process: every push to main is a full build with the helper tools
  bundled and checked (including Puppeteer's Chromium and ConPTY), and the release for a new version is published
  automatically. No changes to the app itself since 2.18.1.

## 2.18.1 (2026-11-09)

- Fixed: a release build could sign in with Microsoft Edge, which then went straight on to the AWS console in the
  sign-in window. Its bundled aws-azure-login had arrived without Puppeteer's Chromium, and Switchboard fell back to
  Edge. Sign-in now only ever uses Puppeteer's own Chromium: no Edge, no tools\chromium, and PUPPETEER_EXECUTABLE_PATH
  is cleared for sign-in so nothing on the PC can change that. If that Chromium is missing, sign-in stops with a
  message saying so.
- collect-tools.ps1 stops with an error if aws-azure-login has no complete Puppeteer Chromium, lists that Chromium in
  the notices, and no longer has -IncludeChromium (an old tools\chromium is removed). The GitHub build makes sure
  Puppeteer's Chromium download isn't skipped, downloads it explicitly if it's missing, and fails rather than publish
  a release without it.

## 2.18.0 (2026-11-09)

- Windows sign-in windows (WAM) now appear for commands in Switchboard's terminals, such as Connect-MgGraph and
  Connect-AzAccount, keeping single sign-on, device-based Conditional Access and token protection. Terminals use
  Microsoft's ConPTY (conpty.dll and OpenConsole.exe from the Windows Terminal project) from tools\conpty, and give each
  terminal's hidden console window to Switchboard's window, which is what WAM needs to show itself. Without
  tools\conpty, terminals use Windows' built-in pseudo-console as before. Settings > About says which is in use.
- collect-tools.ps1 gathers Microsoft ConPTY into tools\conpty (from NuGet, or an installed Windows Terminal), with its
  MIT licence in the notices; release builds include it.
- Removed: Help > Check for tool updates / Update helper tools and the matching Settings > About buttons, and the
  copies of update-tools.ps1 and collect-tools.ps1 inside the app. Release builds bundle the tools, so users don't
  need them installed or updated themselves; the scripts stay in the project for maintainers.

## 2.17.2 (2026-11-05)

- Fixed: when Puppeteer's own Chromium was missing or incomplete, sign-in still failed ("Failed to launch the browser
  process"). The fallback browser (tools\chromium or Microsoft Edge) was passed in a setting aws-azure-login never
  reads; it's now passed as PUPPETEER_EXECUTABLE_PATH, which Puppeteer uses. The same check now covers an installed
  (not bundled) aws-azure-login. The log says which browser sign-in uses when it isn't Puppeteer's own.

## 2.17.1 (2026-11-05)

- Fixed: sign-in failed with "Failed to launch the browser process" when Puppeteer's Chromium in the tools folder was
  incomplete (its folder there, but no chrome.exe). Switchboard now checks for chrome.exe itself and otherwise uses
  tools\chromium or Microsoft Edge. collect-tools.ps1 warns when it collects an incomplete Chromium.

## 2.17.0 (2026-11-05)

- Saved connections have a Description: a field in the Add/Edit and Connect dialogs, and a Description column on the
  Saved tab (sortable, searched, shown in full in the row's tooltip). It's added to an existing column layout once.
- Imports bring descriptions along where the other tool has them: RDCMan's comment and mRemoteNG's description.

## 2.16.0 (2026-11-05)

- Update the helper tools from inside Switchboard: Help > Check for tool updates (report only) and Help > Update
  helper tools (also on Settings > About). update-tools.ps1 runs in a tab, so its progress can be watched: it updates
  Node.js, aws-azure-login, the Session Manager plugin and the AWS CLI on this PC (winget and npm), then refreshes
  the tools folder. Not while AWS tabs are open (their tunnels use the plugin being replaced).
- update-tools.ps1 and collect-tools.ps1 are built into Switchboard: if either is missing from its folder, it's written
  back before running (an edited copy is left as it is).

## 2.15.1 (2026-11-05)

- Fixed: Settings showed "Terminal _SSH" instead of "Terminal & SSH" (Windows drew the "&" as a keyboard-shortcut
  underline). Settings text now shows "&" as written.

## 2.15.0 (2026-11-04)

- Nothing outlives Switchboard: every tunnel, ssh, shell and sign-in helper it starts is tied to it (a Windows job
  object), so they all end when Switchboard does, including when it crashes or is killed from Task Manager. AWS
  sessions behind those tunnels no longer stay open until Session Manager's idle timeout.
- Clean-up after a crash: if the last run didn't close cleanly, Switchboard removes the AWS keys it left behind when
  it next starts (with "Sign out of AWS when Switchboard closes" on), before anything else.

## 2.14.2 (2026-11-04)

- Fixed: after sleep or unlocking, parts of the window sometimes stayed blank until hovered. Switchboard now redraws
  all its windows (and their title bars) itself after waking, unlocking or a display change, and again a few
  seconds later once the display has settled.

## 2.14.1 (2026-11-04)

- Fixed: the taskbar sometimes showed the generic app icon instead of Switchboard's, especially after unlocking the
  PC. The icon is now also set as the window class's icon (what the taskbar falls back to when the app is busy),
  and re-sent after unlocking, waking, display changes and display-scaling changes.

## 2.14.0 (2026-11-03)

- Terminal colour schemes, in Settings > Appearance > Terminal colours: Match app (the default), Dracula, Campbell,
  One Half Dark, One Half Light, Solarized Dark, Solarized Light, Nord, Gruvbox Dark and Tokyo Night. A scheme sets
  the terminal's background, text, cursor, selection and 16 console colours, for every program; open terminals
  change straight away. A preview shows the chosen scheme.
- "Also colour PowerShell to match" (on by default): new PowerShell tabs start with the scheme's own colours for the
  prompt, dir listings, tables, errors, progress and syntax, without editing your profile. It's passed in directly,
  so execution policy doesn't block it (Windows PowerShell 5.1 gets the parts it supports), and a prompt from your
  profile is kept.

## 2.13.1 (2026-11-03)

- Fixed: clicking the docked terminals' expand arrow sometimes expanded the panel and immediately collapsed it
  again (the click reached both the arrow and the strip). Each click now acts once.

## 2.13.0 (2026-11-03)

- Collapsing the docked terminals now leaves their header strip at the bottom ("Docked terminals (2)") with an up
  arrow, instead of the panel disappearing. Click the arrow or the strip (or press Ctrl+`) to expand it again; the
  terminals keep running while collapsed. The panel only goes away completely when nothing is docked.

## 2.12.0 (2026-11-03)

- Fonts folder: .ttf, .otf and .ttc files in a "fonts" folder next to SwitchboardRM.exe are loaded when Switchboard
  starts, for Switchboard only (nothing is installed in Windows). They appear in Settings > Appearance as
  "(fonts folder)" and can be the app font or the terminal font; terminals are given the font files directly.
  Weights come from the file names (Regular, Bold, SemiBold, Italic ...). Publishing copies the project's fonts\
  folder into output\fonts\.

## 2.11.0 (2026-11-03)

- Connect to any computer without saving it first: "Remote Desktop to a computer ..." at the top of the + menu on
  the main tabs, and Server > Connect to a computer. Enter the computer (and optionally a user and password) and
  connect, by Remote Desktop or SSH. Nothing is saved unless "Add to saved connections" is ticked; a password typed
  for a one-off connection is only kept in memory for that tab.

## 2.10.1 (2026-11-03)

- Fixed: the + after the last tab (on the main tabs and in the docked panel) did nothing and didn't highlight.
  Clicks in the empty part of the tab strip now reach it.

## 2.10.0 (2026-11-03)

- Settings > Terminal & SSH > Open new terminals docked: new shells and SSH sessions open in the docked panel
  instead of a tab of their own. Move back to a tab still works on any of them.

## 2.9.0 (2026-11-03)

- Docked terminals: right-click a shell or SSH tab and choose Dock to bottom to put it in a panel under the tabs,
  so it's visible alongside a remote desktop (which resizes to make room rather than being covered). It carries on
  running when moved.
- The panel is shared by every tab, has its own tab strip for several docked terminals (with a + for a new shell
  straight into it), and a header with Move back to a tab, Hide and Close (which asks first).
- Drag the bar between the panel and the tabs to resize it; double-click the bar for a third of the window. The
  height is remembered.
- Ctrl+` (or View > Docked terminals) shows and hides the panel; hidden terminals keep running. Inside a docked
  terminal, Ctrl+Tab and Ctrl+Shift+Tab move between the docked terminals and Ctrl+Shift+W closes that one.

## 2.8.1 (2026-11-02)

- Fixed: Ctrl+Alt+Left / Ctrl+Alt+Right didn't switch tabs from inside a Remote Desktop session. The keys are now
  caught by Switchboard before they reach the session (and aren't sent to the remote computer); holding them down
  no longer races through the tabs.

## 2.8.0 (2026-11-02)

- Keyboard tab switching: Ctrl+Alt+Right / Ctrl+Alt+Left for the next / previous tab work everywhere, including
  inside a Remote Desktop session; Ctrl+Tab / Ctrl+Shift+Tab do the same in the main window and terminal tabs.
  Both wrap around at the ends.
- Ctrl+Shift+W closes the current tab, after asking (remote sessions: disconnect; shells: anything running stops).
  Not available from inside a Remote Desktop session; switch tabs first, or use the × or middle-click.
- Ctrl+Shift+T opens a new shell, also from inside a terminal tab (where Ctrl+T and Ctrl+W stay with the shell).
- View menu: Next tab, Previous tab, Close tab, with their keys.

## 2.7.0 (2026-11-02)

- Local shells in tabs: Command Prompt, Windows PowerShell, and PowerShell 7, Git Bash and WSL distributions when
  installed. Open one with the terminal button on the toolbar (the arrow picks which), File > New shell (Ctrl+T),
  or the + after the last tab. They have a terminal icon on their tab and work like the SSH terminal (copy, paste,
  fonts, theme); Enter restarts one that has ended.
- Each shell starts in your user folder with AWS_PROFILE set to the profile in use and the bundled AWS CLI,
  Session Manager plugin and Node.js on its PATH.
- Settings > SSH is now Terminal & SSH, with the default shell. Closing Switchboard counts open shells too.

## 2.6.1 (2026-11-02)

- Sign in and Sign out on the toolbar have icons, like the server buttons: a person (in the accent colour) and a
  power symbol.

## 2.6.0 (2026-11-02)

Customisation, in Settings > Appearance. Everything applies straight away, to every window.

- Theme: Light, Dark, or Match Windows (follows Windows' light/dark setting, even while open).
- Accent colour: Purple (the default, unchanged), Blue, Teal, Green, Amber, Red, Pink, Graphite, the Windows
  accent colour (follows it when it changes), or any custom colour. The hover, text and highlight shades are worked
  out from it, keeping text readable (at least 4.5:1 contrast) and using dark text on light accents.
- App font (Segoe UI by default, or another installed UI font) and server list text size.
- SSH terminal font (Cascadia Mono by default, or another installed monospace font) and text size.
- Reset appearance puts everything back to the defaults.

## 2.5.0 (2026-11-02)

- Sign out button on the toolbar, next to Sign in: signs out of AWS now (removes the profile's temporary keys;
  open tabs keep running). Enabled while you're signed in. AWS > Sign out still does the same.

## 2.4.1 (2026-10-27)

- Release packaging: collect-tools.ps1 now also gathers the bundled tools' licences, so a release can be
  redistributed: each tool's licence files go in its folder (or a LICENSE-NOTE.txt where the install has none),
  aws-azure-login gets a THIRD-PARTY-NOTICES.txt listing every package with its licence text, and
  tools\THIRD-PARTY-NOTICES.txt summarises all bundled tools with versions, licences and sources.
- README: step-by-step installation, either from a release download or by installing the helper tools yourself
  (Session Manager plugin, Node.js and aws-azure-login, AWS CLI, OpenSSH), first-time sign-in setup, and how to
  build, release and update a bundle.

## 2.4.0 (2026-10-27)

- Nothing organisation-specific is built into the app any more: no built-in Entra tenant ID, default profile name
  or company name. The Microsoft sign-in setup window shows the tenant ID and app ID URI of an existing profile on
  the PC (read from ~/.aws/config at the time), or says to ask your administrator.
- No default AWS profile: Switchboard uses the last profile you picked, or the first one it finds; with none,
  Sign in opens Add profile.
- Builds record source paths as \src\SwitchboardRM, not the folder they were built in.

## 2.3.1 (2026-10-27)

- Microsoft sign-in asks Entra for the profile's own account: the profile's azure_default_username (from
  ~/.aws/config) is added to the sign-in page as login_hint, so Entra shouldn't silently use the account signed in
  to Windows when that's a different one (e.g. a separate admin account). Applies to Sign in and the background
  renewal. Done by a small script loaded ahead of aws-azure-login, which itself is unchanged; the log notes whether
  the hint was applied. Profiles without azure_default_username sign in as before.

## 2.3.0 (2026-10-27)

- No background sign-in while Windows is locked or asleep: the sign-in checks and automatic renewal pause, and a
  renewal already running when you lock the PC is stopped, so nothing tries to sign in (or sends authenticator
  prompts) while you're away. Checking resumes 30-60 seconds after you unlock or the PC wakes. Open RDP and SSH
  tabs aren't affected.

## 2.2.0 (2026-10-23)

- Remove AWS profiles: "Remove profile ..." in Settings > AWS profile (for the selected profile) and in the AWS
  menu (for the one in use). It deletes the profile's sections from ~/.aws/config and ~/.aws/credentials,
  saving a *.switchboard-backup copy of each file first. Not allowed for the profile in use while AWS tabs are open.
- Fixed: in Settings > AWS profile, the profile buttons were taller than the profile list and sat lower; they
  now match its height and line up with it.

## 2.1.0 (2026-10-23)

- Add AWS profiles from the app: "Add profile ..." at the bottom of the toolbar's profile list, in Settings >
  AWS profile and in the AWS menu. Pick Microsoft sign-in (aws-azure-login) or AWS IAM Identity Center (SSO);
  the matching setup window opens and the new profile is selected. Existing profiles aren't changed.
- The profile lists are now pick-only, so typing can no longer swap the profile in use by accident.
- Closing Switchboard with AWS sessions open shows a small card while the sessions end and you're signed out,
  and always waits for AWS to end the sessions (it could exit too early when sign-out on close was off).
- Fixed: after signing out (on close or AWS > Sign out), Sign in said the profile "isn't set up for Microsoft
  sign-in". Profiles are now read from ~/.aws/config and ~/.aws/credentials directly, and signing out removes
  only the keys, leaving the profile in place.

## 2.0.0 (2026-10-23)

- New name: **Switchboard Remote Manager** (Switchboard RM), since it now does far more than AWS Remote Desktop.
  The program is SwitchboardRM.exe and its data lives under SwitchboardRM. On first start it copies your 1.x
  settings, saved connections and saved passwords across, leaving the old ones in place.
- Signs out of AWS when Switchboard closes (removes the profile's temporary keys, or "aws sso logout" for SSO
  profiles), after ending open sessions. Setting in Settings > AWS profile; AWS > Sign out does it any time.
- With "Keep me signed in" off, starting Switchboard no longer opens the sign-in by itself.
- Import connections from RDCMan (.rdg), Remote Desktop (.rdp) files, mRemoteNG (confCons.xml) and PuTTY saved
  sessions (File or Server > Import connections). Addresses, ports, users, names and groups come across;
  passwords don't. Connections that are already saved are skipped.
- Saved connections can have a Group, shown as a column on the Saved tab and editable in the Add/Edit dialog.

## 1.2.0 (2026-10-23)

- SSH terminals in tabs, alongside Remote Desktop: Linux servers connect with SSH by default (through the
  Session Manager tunnel to port 22, so no open inbound ports), saved connections can be SSH, and
  Server > Connect with SSH / Remote Desktop picks either for any AWS server. Uses Windows' own OpenSSH client
  in an embedded terminal (xterm.js in WebView2), so your ~/.ssh keys, the SSH agent and known_hosts all work.
  Settings > SSH sets the user name for AWS servers and an optional key file.

## 1.1.0 (2026-10-23)

- Saved RDP connections to any computer, alongside the AWS servers: add, edit and remove them from the toolbar,
  the Server menu or the right-click menu. They connect directly, show whether the RDP port answers, and are
  kept in their own connections.json file.
- The server list has two tabs, AWS servers and Saved RDP, each with its own columns (Ctrl+1 / Ctrl+2).
- "Keep me signed in to AWS" (Settings and the AWS menu) turns the background sign-in checks and renewal off
  when you don't need them; the launcher then signs in only when you connect or change a server.

## 1.0.0 (2026-10-22)

First versioned release.

- Lists EC2 instances across chosen regions, with name, type, OS, region, IP, instance ID and live status.
- Opens each server in its own tab through a hidden Session Manager tunnel; the remote desktop resizes with the window.
- Start, stop and reboot servers from the toolbar, the Server menu or the right-click menu, with live status updates.
- Microsoft sign-in through aws-azure-login, with a sign-in status heartbeat and automatic background renewal.
- Signs in automatically when you connect or change a server while signed out.
- RDP passwords saved in Windows Credential Manager.
- Movable and hideable list columns, "Windows only" and "Hide offline" filters, collapsible server list.
- Light and dark themes with a purple accent; settings window; splash screen.
- Ships as a single self-contained .exe with its helper tools (Node.js, aws-azure-login, Session Manager plugin, AWS CLI) in tools\.
