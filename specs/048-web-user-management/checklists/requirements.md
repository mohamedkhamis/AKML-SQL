# Specification Quality Checklist: Team Mode — Users, Roles and Saved Queries for the Web Edition

**Purpose**: Validate specification completeness and quality before proceeding to planning
**Created**: 2026-11-25
**Feature**: [spec.md](../spec.md)

## Content Quality

- [x] No implementation details (languages, frameworks, APIs)
- [x] Focused on user value and business needs
- [x] Written for non-technical stakeholders
- [x] All mandatory sections completed

## Requirement Completeness

- [x] No [NEEDS CLARIFICATION] markers remain
- [x] Requirements are testable and unambiguous
- [x] Success criteria are measurable
- [x] Success criteria are technology-agnostic (no implementation details)
- [x] All acceptance scenarios are defined
- [x] Edge cases are identified
- [x] Scope is clearly bounded
- [x] Dependencies and assumptions identified

## Feature Readiness

- [x] All functional requirements have clear acceptance criteria
- [x] User scenarios cover primary flows
- [x] Feature meets measurable outcomes defined in Success Criteria
- [x] No implementation details leak into specification

## Notes

- Final implementation validation (2026-12-01): T175–T188 are recorded in `../baseline.md`; all 16 original
  checklist markers are preserved. Full regression/corpus/theme/build gates pass after the documented browser
  repairs. Installed Team: 27 passed; actual IIS/service: 14 passed, 2 credential/grant opt-in skips; capture tours:
  5 passed. The local upgrade preserves pairings, endpoint and 5,106 original history rows. V24 awaits a second
  physical LAN computer and SC-012 awaits ten participants. SSMS startup/version/menu are observed; deeper native
  checks were explicitly skipped by the owner after reporting Connect closed. Firefox cannot launch; other
  environment/VM opt-ins are explicit. The subsequent three tab measurements pass; the baseline retains the
  8.355-second large-file New setup latency separately from the subsecond kept-view switching samples.
- The owner chose the spec's shared-folder rule: any of the six administrator permissions can manage every
  shared folder. As-built authorization notes and tests record that choice. Later explicit Git delivery consent
  supersedes the original leave-uncommitted instruction; no merge is authorized.
- All 12 scope, security and UX questions were answered by the owner before the spec was written (spec › Clarifications, session 2026-11-25), so no [NEEDS CLARIFICATION] markers were needed.
- Product terms that are part of the user-facing vocabulary are kept on purpose: "AKML server", "engine", "SQL Server", "PostgreSQL", "SQL login", "Windows authentication", ".sql file". They name what users already see, not how the feature is built.
- Defaults chosen without asking (session times, lockout, password minimum, audit retention, version and recycle limits, team size) are listed under Assumptions and in the FRs; `/speckit.clarify` can revisit any of them.
- `/speckit.clarify` (2026-11-25) settled five more points, and the spec was re-checked after each one, with every item still passing: a separate "run procedures" class, read-only administrator view of private libraries, encrypted scheduled backups (FR-006a–d), a separate Administration area (FR-006e), and sign-in only for signed-out visitors.
- `/speckit.analyze` (2026-11-25) found 21 issues; all were fixed the same day at the owner's request.
  - **Constitution:** C1 was resolved by amending the constitution to 1.1.0, which scopes the "no network listener"
    rule to the named pipe and sets conditions for the WebSocket bridge.
  - **Spec:** amendment A2 fixes the grace period at 30 seconds. A1 (FR-026) stands.
  - **Turned-off Team mode:** it now acts as the owner (G1).
  - **Never-reached browser:** the page manifest carries `teamMode`, so such a browser still sees only the sign-in
    page (I1).
  - **Remaining findings:** they became task, contract, data-model and quickstart additions. Spec items still pass.
- A second `/speckit.analyze` (2026-11-25) found 7 more issues, and all were fixed.
  - **Support tool (H1):** its changes are applied by the running engine within 5 s, including the 30-second grace.
    Only `restore` restarts the service.
  - **Turn-on and turn-off replies (M1):** they never wait for the grace.
  - **Constitution (M3):** patched to 1.1.1, so its text names `/akmlsql` as an unauthenticated read-only page.
  - **Docs and installer (M2, L1):** the docs and the installer keep the manifest's `teamMode`.
  - **Wording (L2, L3):** contract wording fixes.
- Validation pass 1: every item passed. FR-026 (server-side enforcement) and FR-017 (sign-in only over the existing encrypted network connection) are security requirements stated as outcomes, not designs.
