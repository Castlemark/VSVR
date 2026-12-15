# Workflow

- Use this repository's `main` branch as the default for development, commits, and pushes. Create or push a feature branch only when the human explicitly requests one. The legacy `D:/Coding/VulkanStory` checkout is reference material.
- In a normal chat, each turn covers three phases, implementation, review and validation. Review should be performed by a subagents to avoid your own bias; for unattended runs, follow the stop rule below and keep both phases within the same response. In an implementation phase, edit code only: no builds, tests, packages or game runs.
- A validation phase runs one planned batch (build, package, checks) once and reports the result. If it fails, diagnose from the logs and fix it in the same turn with a new implementation phase, then repeat review and validation again. Repeat this cycle until validation passes. A turn can't be considered ended until validation passes.
- **Game validation:** Use only the user's normal Vintage Story installation and existing profile for all game runs, including headset and automated checks. Never create or use an isolated installation or profile, including a copied client or alternate `--dataPath`. If a tool requires either, skip it and report the blocked check.
- Never deploy to, open, focus or close the user's game unless the user asks. Get approval before changing saves or settings. Use **disposable world save** for representative renderer checks, not development superflat.
- **Deployable builds:** Run the [full build workflow](docs/bootstrap-and-installation.md#repeatable-windows-test-builds) for every new candidate, including local headset tests. Use the shader pack produced by that run. If the full build fails, stop before deployment.
- For approved Windows test installs and removals, use the [scripted build swap](docs/bootstrap-and-installation.md#repeatable-windows-test-builds) rather than copying individual DLLs. If a script refuses a modified payload, stop before launch and report the paths.
- Leave the user's audio settings alone: do not inspect them, change them, or ask the user to mute the game.
- Tests are deferred until the renderer, SDL and provider integration is finished.

## Artifact retention

- Keep only the baseline and current run's artifacts by default. When current becomes the baseline, delete the superseded baseline's artifacts.
- Keep experiment artifacts while the experiment is active. When it ends, delete all of its artifacts unless the experiment becomes the baseline.
- When an experiment ends, remove its temporary diagnostic code, hooks, and switches.

## Learnings

- **Unattended stop rule:** Use a finite backlog, save results and remaining work after each batch, and post interim updates as commentary. If a build fails with a known fix, for example, record the error, fix it in an implementation phase, and run a fresh validation batch without sending a final reply. End the response only when the agreed backlog is finished, the user asks you to stop, or a specific blocker prevents all remaining work. Before ending, check whether you can name a safe, authorized next action; if you can and the user hasn't asked you to stop, do it instead of listing it as "next."

# Architecture

- Read `docs/ROADMAP.md`, `docs/architecture.md` and `docs/bootstrap-and-installation.md` before implementing.
- Build against the official, unmodified game assemblies and never ship them. No Optimum launcher, transplant/delta pipeline or modified game assemblies.
- Keep game internals and Harmony out of the renderer, SDL and provider code. Bootstrap code must not initialize graphics under the OS loader lock.
- Extra state lives in VulkanStory objects, not injected members, unsealed game types or added virtual slots.
- Migrated renderer, shader, SDL and provider code stays close to the original; no optional algorithm or resource-layout refactors.
- Keep attribution and licenses of migrated code. A rename doesn't change a file's license.
- Vendor SDKs come only from the `sdk/` submodules (Streamline runtimes via `scripts/fetch-streamline-release.ps1`); nothing builds from outside the repo.

# Docs

- `docs/ROADMAP.md` lists only the current release, features, known defects and deferred work. No rules, verification backlogs, evidence logs or progress diaries.
- The user tests deployed builds. Record the defects they report; don't track verification gaps.
- No per-session or dated record files in `docs/`. Raw run output stays in the ignored `artifacts/` folder.
- Before saying a doc is updated, re-read the whole file and fix everything stale. Don't state hardware or vendor requirements without checking the code.

## Agent skills

### Issue tracker

For specs, tickets, and wayfinding, use the local Markdown tracker. See [Issue tracker](docs/agents/issue-tracker.md).

### Triage labels

For triage, use the five canonical status strings. See [Triage labels](docs/agents/triage-labels.md).

### Domain docs

For design and codebase exploration, consult the single-context glossary and relevant ADRs. See [Domain docs](docs/agents/domain.md).
