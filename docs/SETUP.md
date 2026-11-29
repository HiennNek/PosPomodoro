# Setup guide

## 1. Prerequisites

- Windows 10 2004 (19041) or newer, x64.
- .NET 8 SDK. If it is installed user-locally at
  `%LOCALAPPDATA%\Microsoft\dotnet`, the scripts add it to `PATH` automatically.
- Administrator rights for installing the service.
- A webcam and the Windows camera privacy setting **Let desktop apps access your
  camera** enabled.

Check the SDK:

```powershell
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
dotnet --info
```

## 2. Build

```powershell
scripts\build.ps1
```

The first build restores Windows App SDK 1.8, ONNX Runtime DirectML and the
Windows SDK build tools. Expect a few minutes and several hundred MB in the
NuGet cache.

Run the tests:

```powershell
scripts\test.ps1
```

If `dotnet test` is blocked by Smart App Control (`0x800711C7`), the script
automatically uses the in-process runner. You can call it directly:

```powershell
scripts\test-inproc.ps1
```

## 3. Add a pose model

The agent expects a MoveNet SinglePose ONNX file:

```
src\PosturePomodoro.Agent\Assets\model\movenet.onnx
```

Expected input: float32 `[1,192,192,3]`, values `0..255`.
Expected output: `[1,1,17,3]` ordered `y, x, confidence`.

Use a local file:

```powershell
scripts\fetch-model.ps1 -Source C:\models\movenet.onnx
```

Or a direct URL:

```powershell
scripts\fetch-model.ps1 -Url https://your-mirror.example/movenet.onnx
```

At runtime you can override the path with the `POSTUREPOMODORO_MODEL`
environment variable. Without a model the timer and break enforcement still
work; posture checks report a missing model in Settings.

## 4. Run from source

Stop any installed Guardian service first, because both instances use the same
per-user pipe name:

```powershell
# elevated, only if installed
Stop-Service PosturePomodoroGuardian
```

Then:

```powershell
scripts\dev.ps1
```

The script builds Debug, runs the Guardian as a console process with data in
`%LOCALAPPDATA%\PosturePomodoroDev`, and launches the agent. Press Ctrl+C to
stop both.

## 5. Install as a service

Run `scripts\publish.ps1`, then double-click
`artifacts\installer\PosturePomodoro.Setup.exe`. The setup executable is a single
self-contained file that embeds the published app, requests UAC elevation and
installs with the first-run setup wizard enabled.

What the installer does:

- Stops and removes a previous service instance.
- Extracts the embedded Agent and Guardian to `C:\Program Files\PosturePomodoro`.
- Creates `PosturePomodoroGuardian` with `start= auto`, `obj= LocalSystem`,
  restart-on-failure and a restrictive service SDDL.
- Hardens `C:\ProgramData\PosturePomodoro` to SYSTEM and Administrators only.
- Adds outbound and inbound block rules for both executables.
- Stores a copy of the uninstaller and registers an uninstall entry.
- On a fresh install, writes `%LOCALAPPDATA%\PosturePomodoro\setup-required.json`.
- Starts the service.

On upgrades the installer keeps `settings.bin` and skips the wizard.

The Guardian waits for an active console session and launches the agent there.
The agent starts silently, so look for its icon in the notification area. Windows
11 places new icons in the overflow area: click the `^` chevron and drag the
Posture Pomodoro icon onto the taskbar to keep it visible. Double-clicking the
**Posture Pomodoro** Start Menu shortcut (or the agent `.exe`) at any time opens
the settings window, even when the app is already running.

## 6. First run

A fresh install opens the **first-run setup wizard** automatically. It is a
six-step slideshow with **Quay lại / Tiếp tục**, a progress bar and a summary at
the end:

1. **Chào mừng** — overview of the setup.
2. **Nhịp làm việc** — 45/5 default, 25/5, 50/10, 90/20 or custom durations,
   automatic run on startup (on by default) and automatic start of the next focus
   block.
3. **Tư thế ngồi** — camera posture checks and the 10-second calibration. The
   live camera preview opens automatically and has no off switch.
4. **Khởi động** — start with Windows and where the tray icon lives.
5. **Mật khẩu** — an optional Argon2id password and its one-time recovery code.
6. **Hoàn tất** — a summary of the choices and **Hoàn tất thiết lập**.

Press **Hoàn tất thiết lập** to save through the Guardian and clear the marker.
If you skip it, launching the app again re-opens the wizard. Afterwards, use
**Settings** from the tray or the Start Menu shortcut for changes. The first
focus block starts automatically when the Guardian starts (unless you turned the
option off); otherwise start one from the tray.

During a break, the overlay covers every monitor. Without a password, drag the
slider all the way to the right and wait 10 seconds to end the break early.
With a password, enter it and press **End break**.

## 7. Password recovery

If the password is lost:

1. Open **Settings → Use recovery code**.
2. Enter the recovery code and a new password twice.
3. Save the new recovery code shown once.

If both the password and recovery code are lost, an administrator can stop the
service and delete `C:\ProgramData\PosturePomodoro\settings.bin` (and
`settings.key`), which resets the app to defaults. This is why the design treats
local administrators as trusted.

## 8. Uninstall

Use **Settings → Apps → Posture Pomodoro → Uninstall**, or run:

```powershell
artifacts\installer\PosturePomodoro.Setup.exe --uninstall
```

This stops and deletes the service, removes firewall rules, the uninstall entry,
`C:\Program Files\PosturePomodoro`, `C:\ProgramData\PosturePomodoro` (settings and
password) and `%LOCALAPPDATA%\PosturePomodoro` (logs and posture baseline).
`--remove-data` is accepted as a compatibility alias but does the same thing.
Reinstalling afterwards starts the first-run wizard again.

## Troubleshooting

### The tray icon never appears

- Check the service: `Get-Service PosturePomodoroGuardian`.
- Check the Guardian log:
  `C:\ProgramData\PosturePomodoro\logs\guardian.log`.
- Check the agent log:
  `%LOCALAPPDATA%\PosturePomodoro\logs\agent.log`.
- If the agent log ends with `XamlParseException: XAML parsing failed`, either
  `PosturePomodoro.Agent.pri` is missing next to `PosturePomodoro.Agent.exe`, or
  the agent was started elevated. Re-run `scripts\publish.ps1` (it copies the
  PRI) and never start the Guardian "as administrator"; install the service so
  it launches the agent in your own session.
- Confirm the agent path exists:
  `C:\Program Files\PosturePomodoro\Agent\PosturePomodoro.Agent.exe`.
- The Guardian launches the agent only when `AutoStart` is true and an active
  console session exists.
- The icon may be in the notification-area overflow; click the `^` chevron.

### Settings window says "Guardian offline"

- The pipe is per active user SID. If you switched users, wait a couple of
  seconds for the Guardian to recreate the pipe.
- Confirm the service is running and the agent log shows a connection.

### Camera does not start

- Enable **Settings → Privacy & security → Camera → Let desktop apps access your
  camera**.
- Close other apps that hold the camera exclusively; the agent first tries
  shared mode and then exclusive mode.
- The agent logs the camera name and the failure reason.

### Posture checks report a missing model

Run `scripts\fetch-model.ps1`, rebuild/publish, and restart the agent. Confirm
`Assets\model\movenet.onnx` is next to `PosturePomodoro.Agent.exe` in the
published output.

### DirectML warnings in the log

The agent falls back to CPU automatically. CPU inference at 3–5 fps is fine for
MoveNet Lightning; performance depends on the CPU.

### `dotnet test` fails with `0x800711C7`

Smart App Control or an enterprise code-integrity policy blocked the unsigned
test host. Use `scripts\test-inproc.ps1`. For production, sign the binaries.

### Service fails to start with error 1053

Run the Guardian from a console to see the exception:

```powershell
& "C:\Program Files\PosturePomodoro\Guardian\PosturePomodoro.Guardian.exe"
```

Common causes are a missing self-contained runtime file or a corrupt settings
file. Corrupt settings are preserved and replaced with defaults automatically;
the log records the path.

### Break overlay does not cover a monitor

The overlay enumerates monitors when the break starts. If a monitor is added or
the layout changes mid-break, the overlay keeps the original bounds. End the
break or wait for the next one. The fallback lock still protects the break if no
overlay heartbeat is seen for two minutes.
