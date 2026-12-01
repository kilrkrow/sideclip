# Security review (secrets) — qwen3.8:27b

# Sideclip Secrets-Surface Security Review

## Scope

Secrets on disk, TTL lifecycle, 1Password heuristic, history-JSON ACLs, UI leak paths, and classifier false negatives. Files reviewed: `SecretClassifier.cs`, `ClipboardWatcher.cs`, `ClipboardOwnerResolver.cs`, `ClipHistoryStore.cs`, `ClipEntry.cs`, `PersistedClip.cs`, `SettingsManager.cs`, `AppSettings.cs`.

---

## Findings

### 1. Disabling TTL writes all in-memory secrets to disk in plaintext

**Rating: High**
**File:** `ClipHistoryStore.cs:57-68`

```csharp
if (!enabled)
{
    foreach (var timer in _timers)
        timer.Stop();
    _timers.Clear();
    foreach (var e in _entries)
    {
        if (e.IsSecret)
            e.ClearSecretFlag();   // ← IsSecret flips to false
    }
    PersistNonSecrets();           // ← writes every entry (now "non-secret") to history.json
    return;
}
```

`ClearSecretFlag()` (ClipEntry.cs:14-17) sets `IsSecret = false`. The subsequent `PersistNonSecrets()` (line 217-275) iterates `_entries`, skips only entries where `e.IsSecret` is true (line 229-230), and serialises the remaining text into `history.json` via `File.WriteAllText` (line 257-259). Because every secret has just been re-flagged as non-secret, **all previously captured secrets are written to `%LOCALAPPDATA%\Sideclip\history.json` in plaintext JSON**.

The user's intent in disabling TTL is "keep secrets in memory longer," not "dump them to disk." The fix is to either (a) wipe the payload and remove the entry when TTL is disabled, or (b) skip `PersistNonSecrets()` for entries that were previously secret.

---

### 2. 1Password browser-extension copies bypass secret detection for passphrases

**Rating: High**
**Files:** `ClipboardWatcher.cs:114-117`, `SecretClassifier.cs:24-28`, `ClipboardOwnerResolver.cs:123-124`

When 1Password copies via a browser extension (Chrome, Firefox, Edge), the clipboard owner is the browser process (`chrome.exe`, `firefox.exe`), not `1Password.exe`. `IsOnePasswordSource` (ClipboardOwnerResolver.cs:123-124) returns **false**. The code then falls through to:

```csharp
var secret = fromOnePassword || SecretClassifier.LooksLikePassword(text);
```

`LooksLikePassword` rejects **any** string containing whitespace (SecretClassifier.cs:24-28):

```csharp
foreach (var c in text)
{
    if (char.IsWhiteSpace(c))
        return false;   // ← passphrases like "correct horse battery staple" exit here
}
```

A 1Password passphrase copied through the browser extension is therefore **not** flagged as a secret, is persisted to `history.json`, and appears in the picker. The purpose-built `LooksLikePasswordManagerPayload` method (SecretClassifier.cs:208-228), which explicitly handles passphrases with spaces, is **never called** anywhere in the provided code. It is dead code.

**Fix:** Wire `LooksLikePasswordManagerPayload` into the 1Password path, or broaden the owner check to detect browser-extension clipboard writes (e.g., check for `1Password-BrowserSupport` in the process list when the owner is a known browser).

---

### 3. No explicit ACL on history.json or the Sideclip data directory

**Rating: Medium**
**Files:** `ClipHistoryStore.cs:257-259`, `SettingsManager.cs:15-20`

`File.WriteAllText` (ClipHistoryStore.cs:257) and `File.WriteAllBytes` for images (line 243) use the default NTFS ACL inherited from `%LOCALAPPDATA%`. On a shared or multi-user Windows machine, any local user with `Read` on the parent folder (or a service running under a different SID) can read `history.json` and the `images/` directory. No call to `File.SetAccessControl` or `SecurityDescriptor` is made anywhere.

While `%LOCALAPPDATA%` is typically user-restricted, the absence of an explicit ACL means the security posture depends entirely on the parent folder's inherited permissions, which an admin or malware can alter.

**Fix:** After creating the directory, apply an explicit `CommonAccessRule` granting only the current user `FullControl` and denying `Everyone` read.

---

### 4. Classifier false negative: hyphenated / underscored tokens with ≤ 2 char classes

**Rating: Medium**
**File:** `SecretClassifier.cs:111-124`

```csharp
if (text.Contains('-') || text.Contains('_'))
{
    if (CountClasses(text) <= 2)
    {
        var wordish = 0;
        foreach (var c in text)
        {
            if (char.IsLetter(c) || c is '-' or '_')
                wordish++;
        }
        if (wordish >= text.Length * 0.85)
            return true;   // ← classified as "sentence-like", NOT a secret
    }
}
```

Tokens such as `my-api-key-123`, `prod_db_pass_99`, `sk-abc123def456` (lowercase + digits = 2 classes, ≥ 85 % wordish) are classified as sentence-like and **excluded** from secret detection. These are common API-key and credential formats.

---

### 5. Classifier false negative: hex-only tokens and short secrets

**Rating: Medium**
**File:** `SecretClassifier.cs:30, 33, 78-91`

Two independent exclusions compound:

- **Length gate** (line 30): `text.Length is < 8 or > 64` → any secret shorter than 8 characters is never flagged. Many legacy passwords, PINs, and short API keys are 6-7 characters.
- **Hex-token exclusion** (line 33, 78-91): `IsHexToken` allows `-`, `{`, `}` as separators and requires ≥ 8 hex digits. A 32-character hex API key (`a1b2c3d4e5f6…`) is explicitly excluded from secret detection.

Both are defensible design choices to reduce false positives, but they create a predictable blind spot that an attacker (or a careless user) can exploit to store a credential in the clipboard and have it persisted.

---

### 6. `LooksLikePasswordManagerPayload` is dead code

**Rating: Medium**
**File:** `SecretClassifier.cs:208-228`

This method is designed to handle 1Password payloads (including passphrases with spaces, per its doc comment at line 204-206). It is **never invoked** in any of the provided source files. The only 1Password-specific logic is the owner-exe-name check in `ClipboardWatcher.cs:114-116`, which misses the browser-extension path (see Finding 2). The method's existence suggests the intended wiring was never completed.

---

### 7. Secret text passed in full through `ClipCaptured` event

**Rating: Low**
**File:** `ClipboardWatcher.cs:124`

```csharp
ClipCaptured?.Invoke(text, secret, owner2);
```

The full plaintext (including secrets) is passed as the first argument to every subscriber of `ClipCaptured`. The `ClipHistoryStore.Add` handler stores it as `char[]`, but any other subscriber (a debug logger, a telemetry hook, a future plugin) receives the raw `string`. .NET strings are immutable and cannot be wiped; they persist in the GC heap and in any crash-dump / minidump.

**Mitigation:** Consider passing a `ReadOnlySpan<char>` or a token/handle instead of the raw string, or document the event contract as "do not log or retain the first argument."

---

### 8. Original `string` not wiped after `char[]` conversion

**Rating: Low**
**File:** `ClipEntry.cs:30`

```csharp
_payload = string.IsNullOrEmpty(text) ? null : text.ToCharArray();
```

The `text` parameter (a `string` from `Clipboard.GetText()`) remains in the managed heap. `ToCharArray()` copies the characters, but the original `string` object is not (and cannot be) zeroed. It will be collected by the GC eventually, but until then it is readable via reflection, crash dumps, or a debugger. This is inherent to .NET's immutable string model and is a known limitation, but it means the "secrets live only in a char[]" guarantee (ClipEntry.cs:6-7) is only partially true.

---

### 9. `PayloadEquals` is not constant-time

**Rating: Low**
**File:** `ClipEntry.cs:42-55`

The comparison short-circuits on the first mismatched character. In the context of clipboard matching (not authentication) this is not exploitable, but if this method were ever reused in a security-sensitive comparison (e.g., verifying a token), the timing side-channel would be a concern.

---

### 10. Secrets accumulate unbounded in memory when TTL is disabled

**Rating: Low**
**Files:** `ClipHistoryStore.cs:104-108`, `ClipHistoryStore.cs:200-209`

When TTL is disabled, `Add` (line 104-108) does not start a timer for secrets. The `Trim` method (line 200-209) explicitly skips secrets (`if (last.IsSecret) break;`). A user who disables TTL and copies many secrets will accumulate them in memory with no upper bound, increasing the window for a memory-dump attack.

---

### 11. `SetTextSuppressing` re-exposes secret on the system clipboard

**Rating: Info**
**File:** `ClipboardWatcher.cs:127-141`

Pasting a secret from Sideclip calls `System.Windows.Clipboard.SetText(text)` (line 135), placing the secret on the system clipboard where any process can read it. The 800 ms suppression window (line 131) only prevents Sideclip from re-capturing it. This is inherent to the paste-back design and matches Windows clipboard semantics, but it means the "secret is only in Sideclip's memory" invariant is broken for the duration the user leaves the clipboard unattended.

---

### 12. Broad process enumeration in `IsOnePasswordRunning`

**Rating: Info**
**File:** `ClipboardOwnerResolver.cs:88-116`

`Process.GetProcesses()` enumerates every process on the system. The method is defined but **never called** in the provided code (the active path uses `IsOnePasswordSource` with owner/foreground only). If it were wired up, it would expose the full process list to any code path that calls it and would be a broader API surface than necessary.

---

## Summary Table

| # | Finding | Rating |
|---|---------|--------|
| 1 | TTL-disable path writes secrets to `history.json` | **High** |
| 2 | 1Password browser-extension passphrases not flagged | **High** |
| 3 | No explicit ACL on data directory / history.json | Medium |
| 4 | Hyphenated/underscored tokens with ≤ 2 classes pass as "sentence" | Medium |
| 5 | Hex tokens and < 8-char secrets excluded | Medium |
| 6 | `LooksLikePasswordManagerPayload` is dead code | Medium |
| 7 | Full secret text in `ClipCaptured` event args | Low |
| 8 | Original `string` not wiped after `char[]` copy | Low |
| 9 | `PayloadEquals` not constant-time | Low |
| 10 | Unbounded secret accumulation when TTL off | Low |
| 11 | Paste-back re-exposes secret on system clipboard | Info |
| 12 | `IsOnePasswordRunning` broad enumeration (unused) | Info |

---

**Residual risk:** Even with all findings remediated, the fundamental design of reading arbitrary clipboard content into a managed-heap `string` before converting to a wipeable `char[]` means a window of plaintext exposure in the GC heap, crash dumps, and any debugger attach is unavoidable in .NET; the practical risk is bounded by the 12-second default TTL and the single-user `%LOCALAPPDATA%` location, but it cannot be reduced to zero without a native-memory or DPAPI-encrypted-at-rest redesign.
