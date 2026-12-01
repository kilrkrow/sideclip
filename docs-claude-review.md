# Sideclip docs review (Claude)

## Verdict

**APPROVE** (after small fixes listed below)

## Files read

- README.md
- docs/CLI.md
- pack/chocolatey/README.md
- docs-ollama-summary.md
- scripts/install-agent-skill.ps1, scripts/sync-agent-skill.ps1 (plus `git diff`)
- scripts/publish-release.ps1 (output paths, zip contents, SHA256)
- pack/chocolatey/sideclip/tools/chocolateyinstall.ps1, chocolateyuninstall.ps1 (plus `git diff`)
- pack/chocolatey/sideclip/tools/VERIFICATION.txt
- pack/chocolatey/sideclip/sideclip.nuspec
- Cli/CommandLine.cs
- Settings/AppSettings.cs (default hotkeys)
- .agents/skills/sideclip/SKILL.md
- plugin/plugin.json, plugin/.codex-plugin/plugin.json
- .grok-plugin/marketplace.json
- Sideclip.csproj (Version 0.2.0, net8.0-windows)
- .gitignore

## Issues found

Blocking issues (fixed):

1. **README Chocolatey section overstated the listing.** It said the package "is on the community feed". Reworded: 0.2.0 has been submitted and is in moderation, and `choco install sideclip` works once it is approved.
2. **README skill-sync description didn't match the script.** The uncommitted `sync-agent-skill.ps1` now also copies to repo `.claude/skills/sideclip`, and it copies into `pack/chocolatey/sideclip/tools/skill/sideclip`, not into "the nupkg" directly. README now lists all three copy targets.
3. **README bullet "CLI (tray can be running)" was misleading.** It implied the tray is optional for every command. It now says `--shots`/`--newest` need no tray and `--picker`/`--pick` need the tray running, which matches `CommandLine.cs` (`Forward` exits 2 when IPC fails).

Non-blocking (left as-is, docs-only scope):

- `docs-ollama-summary.md` still says the Chocolatey README uses doubled backslashes. Added a header marking the file as agent scratch, not for git, and noting that the change was reverted.
- `scripts/sync-agent-skill.ps1` `.DESCRIPTION` doesn't list the new repo `.claude/skills/sideclip` target. `install-agent-skill.ps1` `.SYNOPSIS` still says "Grok and Codex" only.
- `.claude/` is not in `.gitignore`, so the first sync will create an untracked `.claude/skills/sideclip` copy. Decide whether to commit it (as a project-scope Claude skill) or ignore it.
- `sideclip.nuspec` description, tags, and `VERIFICATION.txt` mention only Grok/Codex and `~/.agents`. The install script now also copies to `~/.claude/skills/sideclip`. The 0.2.0 nupkg already in moderation was built before that change, so update both for the next package version, not 0.2.0.

Verified correct:
- Win+V wording, defaults `Ctrl+Shift+Win+V` / `Ctrl+Shift+Win+P`
- Version 0.2.0 everywhere
- Release URL and SHA256 `868E73FA…832C` (match chocolateyinstall.ps1 and VERIFICATION.txt)
- CLI flags, aliases, `--pick` JSON kinds, and exit code 2
- Zip includes `skills/sideclip`
- `dotnet publish` output path
- `plugin/.codex-plugin/plugin.json` exists
- Canonical skill path
- "no screenshot pixel ingest"
- Single backslashes in all PowerShell examples
- PHASE0.md and Assets/sideclip-256.png untouched

## Files edited

- README.md (three wording fixes above)
- docs-ollama-summary.md (not-for-git header)
- docs-claude-review.md (this file)

## Sign-off

I checked the README, CLI doc, and Chocolatey README against the CLI source, the canonical skill, the plugin manifests, the csproj, the nuspec, and the uncommitted skill-install scripts. They are accurate after three small README fixes. The Chocolatey section no longer claims the package is listed. The skill-sync targets match the script. The tray requirement is stated correctly for each CLI command. Version 0.2.0, the release SHA256, the Win+V guarantee, and the canonical-skill rule are correct throughout. Nothing was committed or pushed, and no C# was changed. The remaining items are metadata cleanups for the next package version and don't block these docs.
