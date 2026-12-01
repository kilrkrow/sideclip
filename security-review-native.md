# Security review (native) — qwen3.8:27b

# Sideclip – Native Surface Security Review

## Scope

`InputSender.cs`, `NativeMethods.cs`, `HotkeyListener.cs`, `HotkeyParser.cs`, `ScreenshotPathTyper.cs`, `ScreenshotFiles.cs`, `PickerWindow.xaml.cs`, `TrayService.cs`.

---

## Findings

### 1. SendInput lands in the wrong window (race + ignored failure)

**Rating: Medium**
**Files:** `InputSender.cs:62-85`, `PickerWindow.xaml.cs:310-322`, `PickerWindow.xaml.cs:324-331`

`Commit()` calls `Close()` → `OnClosed()` → `FocusWindow(_restore)`, then immediately calls `_commit(sel, paste)` which eventually invokes `CtrlV()` or `TypeText()`. Two problems compound:

* `SetForegroundWindow` can fail (returns `false`) when the target window belongs to a different desktop, is in a different integrity level, or the OS foreground-lock is held. `FocusWindow` returns the bool, but `OnClosed` at `PickerWindow.xaml.cs:329` **discards it**. The subsequent `SendInput` then types/pastes into whatever window *actually* has focus—potentially a terminal, a browser address bar, or a password field.
* Even when `SetForegroundWindow` succeeds, there is no re-verification between the focus call and the `SendInput` call. The 40 ms `Thread.Sleep` at `InputSender.cs:13,51` is a heuristic, not a guarantee. A window-activation event from another process in that window can redirect the keystrokes.

**Impact:** Clipboard content (or a file path) is injected into an unintended application. If the user had a terminal or a web form focused, the payload lands there.

**Recommendation:** After `FocusWindow`, re-query `GetForegroundWindow()` and compare to the intended `hwnd`. If they differ, abort the `SendInput` and surface an error. Wrap the focus-then-type sequence in a single `AttachThreadInput` scope so the foreground lock is held for the entire operation.

---

### 2. `dwExtraInfo` is zero on every synthetic keystroke

**Rating: Medium**
**File:** `InputSender.cs:98`

```csharp
dwExtraInfo = IntPtr.Zero
```

Microsoft's `SendInput` documentation states that `dwExtraInfo` should carry a value that identifies the injecting source (e.g. `GetMessageExtraInfo()` or a process-specific tag). Setting it to `0` makes Sideclip's synthetic input **indistinguishable from system-generated input** in the eyes of:

* EDR / input-filtering drivers that whitelist by `dwExtraInfo`.
* Applications that reject synthetic input (some banking plugins, RDP gateways, anti-cheat).
* Windows' own UIPI checks in edge cases.

This is a deliberate choice, but it removes the only per-source audit trail for injected keystrokes.

**Recommendation:** Set `dwExtraInfo` to a stable, per-process value (e.g. `new IntPtr(GetCurrentProcessId())`) so security tooling can attribute the input to Sideclip.

---

### 3. `AttachThreadInput` without `try/finally` – thread-attach leak

**Rating: Medium**
**File:** `InputSender.cs:72-82`

```csharp
if (fgTid != 0 && fgTid != cur)
    NativeMethods.AttachThreadInput(cur, fgTid, true);   // line 73
if (toTid != 0 && toTid != cur && toTid != fgTid)
    NativeMethods.AttachThreadInput(cur, toTid, true);   // line 75

var ok = NativeMethods.SetForegroundWindow(hwnd);         // line 77

// detach …
```

If `SetForegroundWindow` (or any call in between) throws a `SEHException` / `AccessViolationException`, the detach calls at lines 79-82 are **skipped**. The Sideclip thread remains attached to the foreign thread(s). Consequences:

* The two threads share the foreground-window lock indefinitely.
* If the foreign process exits, the attachment becomes a dangling reference that can cause `ERROR_ACCESS_DENIED` on subsequent `SetForegroundWindow` calls.
* In a multi-threaded WPF app, the attached thread may block on the foreign thread's message pump.

**Recommendation:** Wrap the attach → set-foreground → detach block in `try/finally` so the detach always executes.

---

### 4. Path typer: incomplete quoting + no focus verification

**Rating: Low**
**File:** `ScreenshotPathTyper.cs:29-33`

```csharp
if (typed.Contains(' ', StringComparison.Ordinal) && !typed.StartsWith('"'))
    typed = "\"" + typed + "\"";
```

* A file name containing an embedded double-quote (legal on NTFS, e.g. `C:\Users\foo\Pictures\Screenshots\he"llo.png`) produces `"C:\…\he"llo.png"`—malformed quoting that can confuse the target application (shell, terminal, file dialog).
* The path is typed via `SendInput` into whatever window has focus (see Finding 1). There is no check that the focused window is the one the user intended.

**Recommendation:** Use proper escaping (double the internal quotes) or, better, place the path on the clipboard and send `Ctrl+V` instead of typing character-by-character. Verify the foreground window before sending.

---

### 5. `ReleaseModifiers` is a global side-effect

**Rating: Low**
**File:** `InputSender.cs:27-46`

`TypeText` and `CtrlV` both call `ReleaseModifiers()` first, which sends `keyup` for **all** Ctrl / Shift / Win variants. If the user is holding Shift for an unrelated purpose (e.g. selecting text in another window), Sideclip silently releases it. This is a UX issue more than a security one, but in a multi-window workflow it can corrupt the user's selection state.

**Recommendation:** Only release the specific modifiers that Sideclip pressed, or skip the release if Sideclip did not press them.

---

### 6. Hotkey registration: no guard against system-reserved combos

**Rating: Low**
**Files:** `HotkeyListener.cs:51-63`, `HotkeyParser.cs:8-38`

`RegisterHotKey` will fail for most system-reserved combos (Win+L, Win+D, Win+V when clipboard history is on), and the error is surfaced. However, `HotkeyParser.TryParse` will happily parse and return a valid `(mods, vk)` pair for e.g. `Win+V`, `Win+L`, `Win+R`. The only protection is the OS rejecting the registration. If the user has disabled Windows clipboard history, Sideclip **will** successfully grab Win+V, silently removing the OS clipboard picker.

This is user-initiated, but the UI should explicitly warn when the chosen hotkey shadows a well-known system shortcut.

**Recommendation:** Maintain a small deny-list of system hotkeys and show a confirmation dialog before registering them.

---

### 7. Picker correctly excludes secrets from display

**Rating: Info (positive)**
**File:** `PickerWindow.xaml.cs:24,74,102,134`

The constructor filters `!e.IsSecret` (line 24), and every display path (`Matches`, `BuildRow`, `ShowPreview`) calls `TryGetNonSecretText()`. The 8 192-char truncation at line 135-136 prevents memory-pressure DoS from a single huge entry. No secret payload is rendered in the picker UI.

---

### 8. Screenshot folder: fixed path, no traversal

**Rating: Info (positive)**
**Files:** `ScreenshotPathTyper.cs:8-9`, `ScreenshotFiles.cs:15-16,28`

The folder is `MyPictures\Screenshots`—a per-user, OS-provided path. `EnumerateFiles` uses `SearchOption.TopDirectoryOnly` (line 28), so no subdirectory traversal. Hidden files are filtered (line 30). No user-supplied path component enters the enumeration.

---

### 9. `OpenProcess` / `QueryFullProcessImageName` declared but unused in visible code

**Rating: Info**
**File:** `NativeMethods.cs:10,72-80`

`ProcessQueryLimitedInformation` (0x1000) is the minimum access right—appropriate if used. No handle is opened in the reviewed surface. If a future caller opens a process handle, ensure `CloseHandle` is called in a `finally` block.

---

### 10. No cross-user IPC, no named pipes, no world-writable resources

**Rating: Info (positive)**

The reviewed surface contains no named pipes, mailslots, COM servers, or shared-memory sections. The hotkey window is a per-session `HwndSource`. The clipboard is per-session on Windows. The screenshots folder is under the user's profile. No cross-user or cross-session attack surface is present.

---

### 11. JSON serialisation is safe

**Rating: Info (positive)**
**File:** `ScreenshotFiles.cs:9-13,47-63`

`System.Text.Json` is used for **serialisation only** (no `Deserialize` of untrusted input). `JsonSerializerOptions` are minimal. No `JsonSerializer.Deserialize` calls are present in the reviewed surface, so there is no deserialisation-gadget risk.

---

## Summary Table

| # | Finding | Rating |
|---|---------|--------|
| 1 | SendInput to wrong window (race + ignored `SetForegroundWindow` failure) | **Medium** |
| 2 | `dwExtraInfo = 0` on all synthetic input | **Medium** |
| 3 | `AttachThreadInput` leak on exception (no `try/finally`) | **Medium** |
| 4 | Path typer: incomplete quote escaping, no focus check | Low |
| 5 | `ReleaseModifiers` global side-effect | Low |
| 6 | No UI guard against system-reserved hotkeys (Win+V, etc.) | Low |
| 7 | Picker excludes secrets from display | Info ✓ |
| 8 | Screenshot folder: fixed path, no traversal | Info ✓ |
| 9 | `OpenProcess` declared, unused in surface | Info |
| 10 | No cross-user IPC / pipes / shared memory | Info ✓ |
| 11 | JSON: serialisation-only, no unsafe deserialisation | Info ✓ |

---

**Residual risk:** Even with the three Medium findings remediated, `SendInput` is inherently a global, session-wide mechanism; a sufficiently privileged or kernel-level adversary (or a buggy driver) can still redirect or replay synthetic keystrokes, so Sideclip should treat any `SendInput`-delivered content as untrusted by the receiving application and avoid routing secret material through the path-typer or `Ctrl+V` path.
