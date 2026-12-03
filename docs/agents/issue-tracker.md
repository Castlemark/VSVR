# Issue tracker: Local Markdown

- Publish each spec at `.scratch/<feature-slug>/spec.md`.
- Publish one implementation ticket per file at `.scratch/<feature-slug>/issues/<NN>-<slug>.md`, numbered from `01` in dependency order. List prerequisite tickets under `Blocked by:`.
- Read a ticket at its referenced path. Record triage in its `Status:` line using the [triage labels](triage-labels.md). Append discussion under `## Comments`.

## Wayfinding

- Use `.scratch/<effort>/map.md` for the map and numbered files under its `issues/` directory for children. Each child records its `Type:` and `Blocked by:`.
- Select the lowest-numbered open, unclaimed child whose blockers are resolved. Set `Status: claimed` before starting.
- Append the result under `## Answer`, set `Status: resolved`, and add a short summary and link to the map's Decisions-so-far. These statuses are for wayfinding, not implementation-ticket triage.
