# Ghostman – Agent Rules

Follow the working agreement in `CLAUDE.md` (git rules, workflow, architecture structure, and stack notes).

## Graphify & Documentation Workflow
- **Utilize graphify for all future implementations**: consult `graphify-out/GRAPH_REPORT.md`, `graphify-out/graph.json`, or the `graphify` CLI (`C:\Users\akash.kelkar\.local\bin\graphify.exe`) before planning or editing code to understand dependencies and impacted modules.
- **After every implementation**:
  1. **Update the documentation**: update whichever docs apply (`docs/plans/remaining-requirements.md`, relevant ADRs in `docs/adr/`, `README.md`, `handover.md`, `qa/CHARTER.md`).
  2. **Update graphify**: run `graphify update` so `graphify-out/` stays current with your changes.
