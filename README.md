# Posture Pomodoro

A local-only Windows study timer that watches your sitting posture and enforces
real breaks. Two processes cooperate:

- **Guardian** — a Windows service running as `LocalSystem`. It owns the
  authoritative Pomodoro timer, settings, password hash and break policy. It
  relaunches the agent within about a second if it exits.
- **Agent** — a WinUI 3 tray application in your session. It shows the tray
  menu, runs the camera and on-device pose model, and paints a full-screen break
  overlay on every monitor.

There is no cloud service, no account and no telemetry. Camera frames are
processed in memory and never written to disk.

## Features

- Pomodoro presets 45/5 (default), 25/5, 50/10, 90/20 and custom durations; a long break every
  four focus sessions. The timer runs automatically by default (on by default,
  can be turned off); automatic start of the next focus block is optional.
- Breaks cannot be stopped, only ended with a password or by dragging a slider
  to the end and waiting 10 seconds when no password is set.
- Full-screen, always-on-top break overlay on all monitors. It re-asserts its
  position and z-order every second. If no overlay is seen for two minutes, the
  Guardian asks the agent to lock the workstation.
- Posture monitoring at 3–5 fps while you are present and 1 fps when the chair
  is empty or the session is locked. A calibrated baseline is bundled so checks
  work immediately; a 10-second calibration replaces it with a personal one.
  Warnings fire after 10 seconds of continuous slouching, shoulder
  tilt, head tilt or sitting too close, with a cooldown. Calibration always shows
  a live camera preview (no option to disable); frames stay in memory.
- Optional password: Argon2id hash with salt, stored only in ProgramData with
  admin-only ACLs. Attempt throttling with growing delays and a one-time
  recovery code.
- Settings are DPAPI-encrypted and HMAC-protected. Editing the file is detected
  and the Guardian starts from defaults.
- Named-pipe IPC restricted to the active user's SID and LocalSystem. Firewall
  rules block outbound network access for both executables.
- Self-contained x64 build: no .NET runtime installation required.

## Requirements

- Windows 10 2004 (build 19041) or newer, x64.
- .NET 8 SDK to build. The repository was developed with the SDK installed
  user-locally; `scripts\*.ps1` prepend
  `%LOCALAPPDATA%\Microsoft\dotnet` to `PATH` if it exists.
- A webcam for posture checks. Pose inference uses DirectML when available and
  falls back to CPU.
- Administrator rights to install or remove the Windows service.

## Build and test

```powershell
scripts\build.ps1
scripts\test.ps1
```

`test.ps1` runs `dotnet test`. If Smart App Control blocks the unsigned test
host (error `0x800711C7`), it falls back to an in-process runner
(`scripts\test-inproc.ps1`) that loads the same test assemblies from memory. All
56 tests pass with either path: 48 Core tests, 2 agent tests and 6 Guardian policy tests.

To build the distributable setup executable, run `scripts\publish.ps1`. It
publishes the Agent and Guardian, then packs them into the single-file
`artifacts\installer\PosturePomodoro.Setup.exe`.

## Pose model

The repository does not ship a model binary. Place a MoveNet SinglePose ONNX
model at:

```
src\PosturePomodoro.Agent\Assets\model\movenet.onnx
```

or point `POSTUREPOMODORO_MODEL` at an absolute path. The expected tensor layout
is float32 input `[1,192,192,3]` with pixel values `0..255` and output
`[1,1,17,3]` ordered `y, x, confidence` (the standard TensorFlow Hub MoveNet
export). The loader also accepts NCHW input and int input tensors, but does not
rescale normalized inputs.

```powershell
scripts\fetch-model.ps1 -Source C:\models\movenet.onnx
# or
scripts\fetch-model.ps1 -Url https://your-mirror.example/movenet.onnx
```

Without a model the app still runs the timer and break enforcement; the posture
pipeline reports that the model is missing.

## Run from source

```powershell
scripts\dev.ps1
```

This builds the solution, starts the Guardian as a console process with data in
`%LOCALAPPDATA%\PosturePomodoroDev`, and starts the agent. Stop an installed
Guardian service first: both processes use the same per-user pipe name.

## Install

Build the setup executable, then run it:

```powershell
scripts\publish.ps1
artifacts\installer\PosturePomodoro.Setup.exe
```

`PosturePomodoro.Setup.exe` is a single self-contained executable with the app
embedded. It requests UAC elevation, installs everything and opens the first-run
setup wizard. No PowerShell or batch files are needed to install or uninstall.

The installer copies the self-contained build to
`C:\Program Files\PosturePomodoro`, creates the `PosturePomodoroGuardian`
service with restart-on-failure and a service ACL that denies standard users the
right to stop or delete it, hardens `C:\ProgramData\PosturePomodoro`, adds
outbound and inbound firewall blocks for both executables, and registers an
uninstall entry. The Guardian launches the agent in the active user session.
On upgrades it keeps existing settings and does not re-open the wizard.

To remove it, use **Settings → Apps → Posture Pomodoro → Uninstall**, or run:

```powershell
artifacts\installer\PosturePomodoro.Setup.exe --uninstall
```

Uninstall removes everything: the installed files, the service, firewall rules,
Start Menu shortcut, uninstall entry, `C:\ProgramData\PosturePomodoro` (settings,
password, logs) and `%LOCALAPPDATA%\PosturePomodoro` (logs and posture baseline).
`--remove-data` is still accepted as a compatibility alias. Reinstalling after a
clean uninstall runs the first-run wizard again.

The installer stores a copy of itself in `C:\ProgramData\PosturePomodoro\Setup`
so the uninstall entry keeps working. Because a running executable cannot delete
itself, that copy is renamed and deleted on the next reboot; a reinstall before
then replaces it without being affected by the pending deletion.

## First run

A fresh install writes a marker to
`%LOCALAPPDATA%\PosturePomodoro\setup-required.json` and starts the Guardian. The
Guardian launches the agent in your session and the **first-run setup wizard**
opens automatically. It is a six-step slideshow with **Quay lại / Tiếp tục** and a
progress bar:

1. **Chào mừng** — what the wizard will configure.
2. **Nhịp làm việc** — 45/25/50/90 or custom focus and break durations, automatic
   run on startup (on by default) and automatic start of the next focus block.
3. **Tư thế ngồi** — camera posture checks and the 10-second calibration. The
   live preview opens automatically and cannot be turned off.
4. **Khởi động** — start with Windows and where to find the tray icon.
5. **Mật khẩu** — optional Argon2id password and its one-time recovery code.
6. **Hoàn tất** — a summary of the choices and **Hoàn tất thiết lập** to save.

**Hoàn tất thiết lập** saves everything through the Guardian and clears the
marker. The wizard can be re-opened by launching the app again while the marker
is present; afterwards, use **Settings** from the tray (or the Start Menu
shortcut) for changes. The tray icon may sit in the Windows 11 overflow area —
click `^` and drag it out to pin it.

## CI

`.github/workflows/build.yml` is **manual only** (`workflow_dispatch`). In GitHub
Actions, open **Actions → Manual build → Run workflow** to restore, build, run
the tests, publish/upload self-contained artifacts and create or update a GitHub
Release with the single-file installer, a zip of the publish output and SHA-256
checksums. The release tag defaults to `v1.0.0-<run number>` and can be set with
the `releaseTag` input; `createRelease` can disable it. It never runs on push or
pull request. The MoveNet model and calibrated posture baseline are committed,
so CI installers support the camera. Code signing remains a local step.

## Repository layout

```
src/PosturePomodoro.Core        settings, timer engine, posture math, security, IPC
src/PosturePomodoro.Guardian    Windows service, pipe server, watchdog, session launch
src/PosturePomodoro.Agent       WinUI 3 tray app, camera, ONNX, overlay, settings UI
tests/PosturePomodoro.Core.Tests  xUnit tests for timer, posture, security, settings, IPC
tests/PosturePomodoro.Guardian.Tests xUnit tests for Guardian break/password policy
tools/TestRunner                in-process test runner for restricted machines
src/PosturePomodoro.Installer   single-file PosturePomodoro.Setup.exe (install/uninstall)
tools/PackPayload               packs the published Agent/Guardian into the setup payload
scripts/                        developer build, test, publish, sign, model helpers
.github/workflows/build.yml     manual-only CI build and artifact upload
docs/                           security and setup notes
```

## Signing

Run `scripts\sign.ps1` after `scripts\publish.ps1`. Without parameters it creates a
local self-signed code-signing certificate, trusts it for the current user, and
signs the built binaries plus `artifacts\installer\PosturePomodoro.Setup.exe`. A
local self-signed certificate produces a **valid signature**, but Smart App
Control still refuses to launch the binaries because it requires a publisher with
an established reputation. For SAC-enabled machines, buy an Authenticode
certificate (an EV certificate gives the best reputation) and run:

```powershell
scripts\sign.ps1 -CertificateThumbprint <thumbprint>
```

The certificate must be in `Cert:\CurrentUser\My` or `Cert:\LocalMachine\My`.
Remove the local test certificate with `scripts\remove-signing-cert.ps1`.

## Credits

Created by **Hien** and **Minh**.

Project home: https://github.com/HiennNek/PosPomodoro

## Known limitations

- **Not production-ready yet.** Distribution uses a single-file
  `PosturePomodoro.Setup.exe` signed with a local self-signed certificate, not a
  trusted Authenticode/EV-signed MSI/MSIX with a known publisher. Use it on your
  own machine only until you sign with a real certificate and run a full QA pass.
- **Code signing is required for distribution.** Windows Smart App Control and
  enterprise code-integrity policies block unsigned executables and test hosts.
  Sign the published `.exe` files (and package them as MSI/MSIX) before
  deploying to managed machines. The development machine used for this build has
  Smart App Control enabled, which is why the in-process test runner exists.
- **Do not start the Guardian by hand as administrator.** WinUI 3 cannot load its
  XAML in an elevated process, so an elevated Guardian cannot show the tray icon.
  Install the service instead: it runs as `LocalSystem` and launches the agent as
  the logged-in user. `scripts\dev.ps1` also works, but run it from a normal
  (non-elevated) PowerShell window.
- The Windows App SDK PRI (`PosturePomodoro.Agent.pri`) must sit next to
  `PosturePomodoro.Agent.exe`. `scripts\publish.ps1` copies it automatically; if
  you copy files by hand, include the `.pri`.
- The service and its data can always be bypassed by a local administrator.
  The password and ACLs protect against a standard user, not against an admin
  who can stop the service or edit ProgramData.
- The camera must be allowed for desktop apps in Windows privacy settings.
- Posture checks require camera access for desktop apps; the MoveNet model and a
  calibrated baseline are bundled, but recalibration is recommended for each user.
- Break overlays are enforced by re-asserting z-order and relaunching the agent.
  A determined user can still log out or switch users; the Guardian handles the
  active console session only.
