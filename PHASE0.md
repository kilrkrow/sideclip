# Sideclip Phase 0 â€” expire proof

Native WPF (`net8.0-windows`) debug window. No picker, no tray, no Win+V, no Windows clipboard-history steal. Secrets are never written to disk.

## Launch

`D:\_dev\Sideclip\bin\Debug\net8.0-windows\Sideclip.exe`

The always-on-top window lists: age, secret yes/no, a preview, and clipboard-owner exe. Secret previews are only `secret (Ns)` / `â€¢â€¢â€¢` â€” never the payload.

Default TTL is 12 seconds (`ClipHistoryStore.DefaultTtlSeconds`).

## How classification works

A clip is a **secret** if either:

1. **Owner process** is 1Password. Sideclip uses `GetClipboardOwner` â†’ `GetWindowThreadProcessId` â†’ `OpenProcess` (`PROCESS_QUERY_LIMITED_INFORMATION`) â†’ `QueryFullProcessImageName`, then matches names such as `1Password.exe` / `1Password for Windows`. If that chain fails, owner is `unknown` and only the heuristic applies.

A copy from the **1Password browser plugin** is owned by `firefox.exe` / `chrome.exe` / `msedge.exe`, not `1Password.exe`. If 1Password is running and the owner is a browser, Sideclip still treats it as 1Password-sourced, then tags it unless it is an obvious URL, path, email, UUID, or a long paragraph. A normal Firefox URL stays non-secret.
2. **Heuristic:** no spaces/newlines, length 8â€“64, mixed character classes (at least 3 of upper/lower/digit/symbol) **or** high Shannon entropy, **and** not a URL, Windows path (`C:\` / UNC), email, UUID/hex token, or sentence-like / camel-case English token.

## Verify (three cases)

Do these with the Phase 0 window visible.

### 1. URL stays

Copy a normal URL, e.g. `https://example.com/foo`.

- Row appears with **Secret = no** and a short preview of the URL.
- After 12+ seconds the row is still there.
- The live clipboard still holds the URL.

A Windows path (`D:\_dev\Sideclip`) or an English sentence should also stay and stay **Secret = no**.

### 2. Fake password is tagged and expires

Copy exactly: `Xk9$mP2qL#vN4wR8`

- Row appears with **Secret = yes** and preview `secret (12s)` counting down. The password itself must not appear in the UI.
- Leave the clipboard alone.
- At ~12 seconds: that one row disappears, and the live clipboard is cleared (because it still held that exact payload).
- Other history rows are not dumped.

### 3. Copy something else before 12s â€” new clip survives

Copy the fake password again, then within a few seconds copy a URL (or any non-secret).

- Two rows: secret (counting down) and the new non-secret on top.
- When the secret TTL fires: only the secret row is wiped. The new live clipboard is left alone. The URL row stays.

## Build

From `D:\_dev\Sideclip`:

```
dotnet build
```
