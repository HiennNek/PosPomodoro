# Security design

Posture Pomodoro is designed for a shared or lightly managed Windows PC where the
goal is to make skipping breaks and disabling posture checks inconvenient, not
impossible for a local administrator.

## Trust boundaries

| Component | Runs as | Trust |
| --- | --- | --- |
| Guardian service | `LocalSystem`, session 0 | Authoritative. Owns timer, settings, password hash, recovery hash, lock policy. |
| Agent | Interactive user | Untrusted for policy. Receives `AppSettings` and timer snapshots; never receives the password hash. |
| Named pipe | Kernel object | Per-user channel. The pipe name includes the active user's SID. |
| ProgramData | SYSTEM + Administrators | DPAPI-encrypted settings, HMAC key, timer state, logs. |
| Camera frames | Agent memory | Never serialized, uploaded or logged. |

The Guardian does not trust timer commands from the agent. Every command is
validated against the authoritative engine and, where required, the password.

## IPC

- Pipe name: `PosturePomodoro.Guardian.v1.<user SID>`.
- ACL: full control for the user SID, `LocalSystem` and `BUILTIN\Administrators`;
  explicit deny for `NT AUTHORITY\NETWORK`.
- The server recreates the pipe when the active console user changes, so two
  logged-in users never share a channel.
- Messages are length-prefixed JSON with a 1 MiB cap and a strict positive-length
  check. Invalid framing closes the connection.
- The service only accepts commands it knows; unknown commands return a
  validation error.

The pipe is local-only. It does not listen on TCP, and firewall rules block
outbound and inbound traffic for both executables.

## Settings at rest

`settings.bin` layout:

```
"PPS1" | HMAC-SHA256 (32 bytes) | DPAPI(LocalMachine) ciphertext
```

- The HMAC key is a random 32-byte value stored separately in `settings.key`,
  itself protected with DPAPI `LocalMachine` and a distinct entropy value.
- `ProgramData\PosturePomodoro` has inheritance disabled and grants full control
  only to `SYSTEM` and `BUILTIN\Administrators`. Standard users cannot read the
  key, the ciphertext or the timer state.
- On a MAC or decryption failure the Guardian preserves the corrupt file as
  `settings.bin.corrupt-<timestamp>` and starts from safe defaults.
- Settings are normalized and clamped before use and before saving.

This detects tampering by a standard user. It does not defend against a local
administrator, who can read the DPAPI machine key material or replace the
service binary.

## Password and recovery

- Passwords are hashed with Argon2id (64 MiB, 3 iterations, parallelism 1,
  16-byte random salt, 32-byte hash). The encoded hash records its parameters so
  verification remains compatible if defaults change.
- Only the hash is stored. It never crosses the pipe.
- A one-time recovery code is generated when a password is set or changed. The
  normalized code is hashed with Argon2id and stored separately. The plaintext
  code is shown once in the settings dialog.
- Wrong password attempts increment a persisted counter. The delay is
  `5 * 2^(attempts-1)` seconds, capped at 300 seconds. Successful verification
  resets the counter.
- With a password set, the following require it: saving settings, changing or
  removing the password, and ending a break early.
- Without a password, ending a break early requires holding the overlay button
  for 10 seconds. Pressing the button sends `beginBreakSkip`; the Guardian records
  the start and rejects any `skipBreak` that arrives before ten seconds have
  elapsed. A modified agent cannot shorten the hold by claiming `holdSeconds`.
  A client can still initiate its own hold and wait ten seconds — the password
  is the only protection against a user who scripts the pipe.

Argon2 work happens inside the Guardian while holding its state lock. Attempts
are intentionally serialized to avoid a local denial of service via parallel
hashing.

## Break enforcement

1. The Guardian transitions to a break and broadcasts `breakStarted`.
2. The agent creates one borderless, always-on-top window per monitor, removes
   the system menu and resize frame, and focuses the primary overlay.
3. Every second the overlay re-asserts its bounds and topmost state. If another
   window owns the foreground, the overlay takes it back.
4. The agent heartbeats every second with `BreakOverlayActive`.
5. If the Guardian has not seen an active overlay for 120 seconds after a break
   started, and `LockOnOverlayFailure` is enabled, it broadcasts `lockNow`; the
   agent calls `LockWorkStation`.
6. The agent cannot close an overlay through the normal close path; the window
   cancels `Closing` unless the Guardian-driven skip or break end authorized it.
7. If the agent process exits, the Guardian relaunches it and the current break
   is recreated from the authoritative snapshot.

Closing the agent, killing it from Task Manager, or logging off does not end the
break in the Guardian. A local administrator can stop the service, which is the
documented boundary of the design.

## Startup and service hardening

- The service is `start= auto`, runs as `LocalSystem`, and is configured to
  restart after 1 s, 2 s and 5 s failures.
- The service SDDL grants standard interactive users query/start rights but not
  stop, pause or delete rights. Administrators retain full control.
- `AutoStart` in settings controls whether the Guardian relaunches the agent.
  Changing it requires the password when one is set.
- The installer adds a Programs and Features entry whose uninstall command
  requires elevation.

## Privacy

- Frames are copied from the camera into a byte buffer, resized into an ONNX
  tensor, and discarded. No image, embedding or landmark history is written to
  disk.
- The Windows built-in face detector is used only to find a face rectangle so
  the pose crop stays centered when sitting close or turning sideways. No face
  template or identity is created or stored. The live calibration preview is
  always shown during the 10-second calibration (there is no off switch); it
  renders frames from memory only and never writes them to disk.
- The only persisted posture artifact is `posture-baseline.json`. A calibrated
  default is bundled with the app so posture checks work immediately; each user's
  own calibration is then saved to their local app data and takes precedence.
  It contains only numbers — angles, ratios, median absolute deviations, sample
  count and a timestamp. No images, face embeddings, landmarks or identity data
  are stored.
- Logs contain lifecycle and error messages. They do not contain frames,
  passwords, hashes or recovery codes.
- There is no network client in either process.

## Distribution

Unsigned builds are blocked by Smart App Control and by many enterprise code
integrity policies. For deployment:

1. Sign `PosturePomodoro.Guardian.exe` and `PosturePomodoro.Agent.exe` (and the
   bundled DLLs where policy requires it) with an Authenticode certificate.
2. Package the published folders as an MSI or MSIX and sign the package.
3. Deploy the package and let the installer create the service with the SDDL and
   firewall rules described above.

The C# installer in `src\PosturePomodoro.Installer` is the reference
implementation of those steps; `scripts\publish.ps1` only builds it.
