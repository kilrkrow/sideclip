# Security review (ipc) — qwen3.8:27b

# Sideclip IPC Security Review

## Scope

Named-pipe server (`Cli/Ipc.cs`), CLI client (`Cli/CommandLine.cs`), console attach (`Cli/ConsoleAttach.cs`), app wiring (`App.xaml.cs`), PowerShell wrapper (`plugin/skills/sideclip/scripts/sideclip.ps1`), and Chocolatey install/uninstall scripts.

---

## Findings

### 1. Pipe ACL correctly restricts to the invoking user — but the ACL is the *only* gate

**File:** `Cli/Ipc.cs:130-151`
**Severity:** Info (positive) / Medium (residual)

```csharp
var user = WindowsIdentity.GetCurrent().User;
security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
```

The pipe `Sideclip.cmd` (line 22) is created via `NamedPipeServerStreamAcl.Create` with an explicit DACL granting `FullControl` to the current user only. No `Everyone`, no `Authenticated Users`, no `LocalService`. A second local user **cannot** connect, read, or write. This is the correct baseline.

Residual concern: there is no secondary authentication (no token, no HMAC, no per-connection nonce). If a future refactor accidentally drops the `PipeSecurity` argument or passes `null`, the pipe falls back to the default DACL (which on Windows grants `Authenticated Users` read/write). A unit test or code-review gate that asserts the DACL contains exactly one ACE would prevent regression.

---

### 2. `--pick` returns clipboard text over the pipe and to stdout

**File:** `Cli/Ipc.cs:118-128`, `App.xaml.cs:255-265`, `Cli/CommandLine.cs:126`
**Severity:** Medium

The full data path for a text pick is:

1. `ResultFromEntry` calls `entry.TryGetNonSecretText()` (App.xaml.cs:264).
2. The string is serialised into `IpcResponse.Text` and written to the pipe (Ipc.cs:109).
3. The CLI deserialises and prints it to **stdout** (CommandLine.cs:126).

The `TryGetNonSecretText()` call is the sole secret-filter. Two risks:

* **Trust in a single method.** If `TryGetNonSecretText()` has a bug (e.g., returns the raw text when `IsSecret == true` but `TtlEnabled == false`, cf. App.xaml.cs:140-141 where `isSecret` is force-cleared when TTL is off), the secret is written to the pipe *and* the terminal scrollback. There is no second check at the IPC boundary.
* **Terminal / log exposure.** Even for non-secret clips, the text lands in the calling shell's history, any `tee`/redirect, or CI log. This is by design, but the help text (CommandLine.cs:140) does not warn that the output is the *raw clipboard content*.

**Recommendation:** Add an explicit `if (entry.IsSecret) return new PickResult { Kind = "cancel" }` guard inside `ResultFromEntry` (App.xaml.cs:255) so the IPC layer never serialises a secret regardless of `TryGetNonSecretText`'s behaviour. Add a `--no-text` flag or a `SECRETS` env-var opt-out for scripting contexts.

---

### 3. Image pick writes a fixed-name file to `%TEMP%` that is never deleted

**File:** `App.xaml.cs:257-261`
**Severity:** Medium

```csharp
var path = Path.Combine(Path.GetTempPath(), "sideclip-pick.png");
File.WriteAllBytes(path, entry.ImagePng);
```

* **Fixed filename.** Two concurrent picks (possible if the pipe is re-entered after `Dispose` race, finding 7) overwrite each other.
* **No cleanup.** The PNG persists in `%TEMP%` indefinitely. Any same-user process (browser, IDE, malware) can read it.
* **Symlink / junction race (TOCTOU).** An attacker with same-user write access to `%TEMP%` could pre-create a junction to a sensitive directory. `File.WriteAllBytes` opens with `FileShare.None`, so a *file* collision throws, but a *directory* junction would cause the write to land in the target directory. On Windows this requires `SeCreateSymbolicLinkPrivilege` or Developer Mode, so the practical risk is low, but the pattern is fragile.

**Recommendation:** Use `Path.GetRandomFileName()` for the filename, open with `FileOptions.DeleteOnClose` (or delete in a `finally`), and validate the resolved path is still under `%TEMP%` after creation.

---

### 4. Exception messages are echoed back over the pipe

**File:** `Cli/Ipc.cs:89, 106`
**Severity:** Low

```csharp
writer.WriteLine(JsonSerializer.Serialize(new IpcResponse { Ok = false, Error = ex.Message }, JsonOpts));
```

`ex.Message` can contain absolute file paths, internal type names, or (in the case of a `PathTooLongException` or `UnauthorizedAccessException`) details about the user's filesystem. Because the pipe is same-user-only the blast radius is small, but it still aids a same-user attacker in fingerprinting the installation layout.

**Recommendation:** Return a generic `"internal error"` string and log the full exception to the Windows Event Log or a per-user log file.

---

### 5. No upper bound on the request line length

**File:** `Cli/Ipc.cs:75`
**Severity:** Low

```csharp
var line = reader.ReadLine();
```

`StreamReader.ReadLine` will allocate an unbounded string. A same-user process can send a multi-gigabyte "line" and exhaust the server's memory. Because the pipe is same-user-only this is a self-DoS, but it can also crash the tray app, killing the clipboard watcher and all in-flight picks.

**Recommendation:** Read into a fixed-size buffer (e.g., 4 KiB) and reject anything longer, or use `reader.ReadBlock` with a cap.

---

### 6. Mutex is in the `Local\` (per-session) namespace with no explicit DACL

**File:** `Cli/Ipc.cs:23`, `App.xaml.cs:54`
**Severity:** Low

```csharp
public const string MutexName = @"Local\Sideclip.single";
_single = new Mutex(true, IpcServer.MutexName, out var created);
```

In a multi-user Terminal-Server session all users share the `Local\` namespace. A second user can *open* the mutex and observe that it is held, but cannot release it or interfere with the pipe (which has its own ACL). The practical impact is negligible, but it does mean the "is Sideclip running?" signal is visible cross-user within the session.

**Recommendation:** Acceptable as-is. If you want strict per-user isolation, create the mutex with a `MutexSecurity` DACL scoped to the current SID (mirroring the pipe ACL pattern).

---

### 7. `Dispose` does not interrupt an in-flight `Handle` call

**File:** `Cli/Ipc.cs:153-166`, `App.xaml.cs:270`
**Severity:** Low

`Dispose` calls `_cts.Cancel()` then tries to connect to the pipe to unblock `WaitForConnection`. However, if a client is already inside `Handle` (e.g., a `pick` command waiting for the user to select an entry), the cancellation token is never checked inside `Handle` or `RunPick`. The `pick` flow blocks on `Dispatcher.BeginInvoke` + user interaction and will complete even after `OnExit` has started tearing down the watcher, history, and tray.

**Recommendation:** Pass `_cts.Token` into `RunPick` / `PickFromCli` and observe it in the `TaskCompletionSource` wait.

---

### 8. Chocolatey installer writes agent-skill files to the *elevated* user's profile

**File:** `pack/chocolatey/sideclip/tools/chocolateyinstall.ps1:43-52`
**Severity:** Medium

```powershell
$skillDest = Join-Path $env:USERPROFILE $rel
```

Chocolatey installers run as **Administrator** (or the invoking admin). `$env:USERPROFILE` resolves to `C:\Users\Administrator`, not the target user's profile. The skill (which contains a PowerShell script that launches `Sideclip.exe` and prints clipboard content) is therefore installed to the wrong home directory. The intended user never gets the skill, and the admin profile accumulates a script that can exfiltrate clipboard text to stdout.

**Recommendation:** Use `[Environment]::GetFolderPath('UserProfile')` for the *calling* user, or accept a `-TargetUser` parameter. Alternatively, install the skill to a machine-wide location (`$env:ProgramData\sideclip\skills\`) and let each user's agent config point there.

---

### 9. PowerShell wrapper resolves `Sideclip.exe` from hardcoded relative paths

**File:** `plugin/skills/sideclip/scripts/sideclip.ps1:60-74`
**Severity:** Low

```powershell
$candidates = @(
    (Join-Path $PSScriptRoot '..\..\..\..\bin\Debug\net8.0-windows\Sideclip.exe'),
    ...
)
```

If an attacker (or a build artifact) places a malicious `Sideclip.exe` in any of those directories, the wrapper will execute it with the user's privileges. The paths are relative to the script's own location, so the attacker needs write access to the repo checkout. This is a supply-chain / local-integrity concern rather than a remote one.

**Recommendation:** Prefer `Get-Command sideclip` (already first in the search) and drop the hardcoded fallbacks, or verify the resolved EXE's Authenticode signature before launching.

---

### 10. JSON deserialization is safe (no polymorphic types)

**File:** `Cli/Ipc.cs:25-29, 82-91, 212-216`
**Severity:** Info (positive)

`IpcRequest` contains a single `string Cmd` property. `JsonSerializerOptions` sets only `PropertyNamingPolicy` and `PropertyNameCaseInsensitive`. There is no `JsonPolymorphicAttribute`, no `TypeDiscriminator`, no `JsonDerivedTypeAttribute`, and no `JsonSerializerContext` with open types. The deserialization surface is a flat string—no gadget-chain risk.

---

### 11. `SendInput` paste targets the foreground window unconditionally

**File:** `App.xaml.cs:236-240`
**Severity:** Low (by design)

```csharp
Thread.Sleep(40);
InputSender.CtrlV();
```

The Ctrl+V keystroke goes to whatever window is in the foreground at that instant. If the user's focus has shifted (e.g., a notification popped, a window stole focus), the clipboard text is pasted into the wrong application. This is inherent to the "paste into active window" UX and is not an IPC vulnerability, but it is worth documenting in the help text.

---

### 12. Pipe name is not user-scoped

**File:** `Cli/Ipc.cs:22`
**Severity:** Info

`"Sideclip.cmd"` is a fixed string. In the per-session pipe namespace this is fine (each session gets its own). If the code were ever changed to use the global namespace (`\\.\pipe\Sideclip.cmd`), the ACL would still protect it, but the name collision across sessions would break the second user's instance. No action needed today.

---

## Summary Table

| # | Finding | File:Line | Severity |
|---|---------|-----------|----------|
| 1 | Pipe ACL is the sole auth gate; no secondary token | Ipc.cs:130-151 | Info / Med |
| 2 | `--pick` text path relies on single `TryGetNonSecretText` filter; stdout exposure | Ipc.cs:118, App.xaml.cs:264, CommandLine.cs:126 | **Medium** |
| 3 | Image pick: fixed temp filename, no cleanup, junction race | App.xaml.cs:257-261 | **Medium** |
| 4 | `ex.Message` echoed over pipe | Ipc.cs:89,106 | Low |
| 5 | Unbounded `ReadLine` on pipe input | Ipc.cs:75 | Low |
| 6 | Mutex visible cross-user in session | Ipc.cs:23, App.xaml.cs:54 | Low |
| 7 | `Dispose` doesn't cancel in-flight `pick` | Ipc.cs:153-166 | Low |
| 8 | Chocolatey installs skill to admin profile | chocolateyinstall.ps1:43-52 | **Medium** |
| 9 | PS wrapper resolves EXE from hardcoded paths | sideclip.ps1:60-74 | Low |
| 10 | JSON deserialization is flat / safe | Ipc.cs:25-29 | Info |
| 11 | Ctrl+V to foreground window | App.xaml.cs:236-240 | Low |
| 12 | Fixed pipe name (per-session OK) | Ipc.cs:22 | Info |

---

## Residual Risk

Even with the pipe ACL correctly scoped to the invoking user, the `--pick` flow still transmits raw clipboard text through a plaintext pipe and into the terminal scrollback, and the image-pick path leaves a same-user-readable PNG in `%TEMP%` indefinitely—so a compromised or curious same-user process (browser extension, IDE plugin, malware) can harvest clipboard content without any cross-user privilege boundary being crossed.
