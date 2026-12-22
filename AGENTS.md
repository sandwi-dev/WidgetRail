# Repository agent guidance

## Keep goals aligned with the full request

For multi-step goals, read the current plan in the working checkout and
reconcile it with the user's instructions at the start, after a handoff or
context reset, and before declaring completion. Include later additions,
corrections, constraints, and agreed user journeys. A short goal description,
an older commit, or a progress summary can omit requirements. Follow the
latest user decisions and preserve everything else still in scope.

Keep one authoritative checklist in the plan. Give each outcome, investigation,
and acceptance check a stable ID. When scope changes, update the checklist and
the active objective where supported. If the objective cannot be edited, record
the amendment in the plan and carry it forward. Separate requested outcomes
from proposals and explicitly optional work. Respect pauses and keep planning,
implementation, deployment, signing, and publication within their authorization.

- Record what would demonstrate success from the user's starting point.
  For example, test importing a collection into an empty library before
  treating playback of preloaded files as evidence for the library workflow.
- Update each affected row as work proceeds. Use Open, Partial, Verified,
  Blocked, Rejected approach, or Deferred by user. Check off only verified
  requirements. Split compound rows when evidence covers only part of them.
- Record the relevant build, test or interaction, expected and observed result,
  and remaining gap. Distinguish source review, fixtures, live services and
  native interaction. Track built, installed, and verified on the target
  profile separately. Reopen affected checks after regressions or changes.
- Investigations need findings, evidence, limitations and a decision.
  Rejecting an approach leaves the requested outcome open. Try viable
  alternatives. For a blocker, record attempts and the precise missing input
  or dependency, then continue independent work. Only the user can defer or
  remove a requested outcome.

Before marking a goal complete or telling the user it is done, reconcile every
in-scope row against the evidence, including requirements in tables and later
messages. Exercise the combined user journey on the intended build. Passing
suites, a working prototype, or a successful deployment cannot override missing
acceptance checks. If required work remains, keep the goal open, report the
specific gaps and continue authorized work unless paused or genuinely blocked.
Never use a summary to override the checklist.

## Run targeted mutation tests when feasible

For bug fixes and changes to important behavior, run mutation tests whenever
feasible. Start with a passing test on the intended build. For a regression,
also run the same scenario against the previous implementation or temporarily
revert only the fix in an isolated copy. Verify it fails for the reported reason.

Introduce small, realistic faults one at a time, such as removing a guard,
changing a boundary or accepting a stale result. Use existing tooling or a
temporary source edit. A build failure, unrelated timeout or interrupted run
does not count as detecting a fault. Investigate surviving mutations, strengthen
tests for meaningful gaps, then rerun the unmodified build and the mutations.

Keep experiments isolated from user data, running installations and concurrent
edits. Never ship a mutation. Record the baseline, faults tried, results and
remaining gaps. Distinguish an injected failure from a live reproduction.
If mutation testing is impractical, explain the specific constraint and run
the strongest available alternative.

## Explain each reported issue in the final response

Treat the final response as the user's first look at the work. For every issue
the user reported, explain in plain language what caused the visible symptom,
which component was responsible, what changed and why that resolves it. Include
these explanations even if they appeared in progress updates or the plan.

Tie verification to the original symptom. Say what was exercised, what was
observed and what remains unverified. Distinguish a fix in source from one
tested or installed on the user's profile. If the cause is uncertain or the
issue remains open, say so and give the evidence and specific remaining gap.

For multiple issues, use a short section or table row per symptom. Group shared
causes only when the connection to each symptom is clear. Keep the detail
proportional to the problem. A list of changes, test totals or a deployment
summary alone is insufficient.

## Design widgets and extend presentation capabilities

Design for WidgetRail's controller-first experience, including keyboard and
mouse use, readable hierarchy, obvious focus, short navigation paths, useful
loading/error/empty states, and compact pinned layouts where applicable.

Prefer existing SDK components and supported WRSS where they fit the intended
experience. They are a starting point, not a ceiling: do not compromise a
worthwhile design merely because a comparable component or style is missing.
Inspect the current implementation before declaring a gap. Distinguish what
works today from what requires implementation, and propose a scoped extension
with its owner, complexity, and behavior-validation needs.

Reusable controls, styling capabilities, and generic presentation mechanics
belong in the SDK, WRSS, protocol, or host as appropriate. Keep domain content,
policy, and user intent in the widget. Avoid widget-local workarounds for
generic focus, scrolling, modal, or accessibility behavior. Evaluate shared
extensions against real consumers using the ownership and preservation rules
below; do not force an abstraction when the evidence argues against it.

When applying Impeccable or other general design skills, translate their design
principles into WidgetRail's native presentation model. Web/CSS examples and
browser-only checks do not establish WRSS support or native correctness. Use
native visual and interaction evidence for the affected widget surfaces.

During design review, use realistic content to explain what each major section
helps the user learn or do. Compare adjacent sections with the same game or item
in both. Inspect what stands out before reading the heading, then activate an
item and check where it leads. If the sections communicate the same information
and lead to the same task, revisit the design or combine them. Judge references
by the experience the user liked as well as by their visual treatment.

Include transitions in visual verification, not only settled screenshots. Check
page/detail switching, loading, pagination, return, and interrupted transitions
for blank frames, flashing, geometry jumps, and lost scroll/focus. In chat-like
lists, prepending older data must preserve the visible content and reading
position; replacing the entire items source and restoring afterward is not
equivalent to a smooth transition. Record unverified transition behavior.

## Review widget and framework ownership

When investigating, implementing, or reviewing widget behavior, check whether
the widget is compensating for a missing SDK abstraction or host behavior.
Apply this check to affected code without waiting for a separate audit request.

Before adding manual plumbing, inspect the current SDK, protocol, host, and
representative consumers. Prefer an existing supported API; extend it when a
reusable contract is missing. Widget authors should supply domain data, policy,
and user intent. The framework should own generic presentation mechanics and
their lifecycle where it has the necessary authority.

Look especially for:

- Author-managed focus/reveal counters, return-focus flags, input-event
  correlation, and reconstruction of navigation or modal history.
- UI-tree traversal or rewriting to recover control semantics, parsing visible
  labels or style classes to determine behavior, and reliance on component child
  ordering or generated IDs.
- Repeated resource generations, cancellation wiring, loading/error/busy flags,
  polling loops, and page/pinned-layout demand coordination.
- Repeated collection identity/publication logic, suggestion-source routing,
  text splitting around protocol limits, disclosure state, notification delivery,
  and optimistic-command bookkeeping already handled elsewhere.

These are investigation signals, not blanket bans. Preserve domain revisions,
provider ordering, account boundaries, duplicate-item occurrence identity,
external side-effect reconciliation, and authorization checks. Cancellation
alone does not prove that a late result or external mutation is harmless.
Do not move provider-specific semantics into the host merely to reduce code.

Report material findings with a concrete source location, the failure mode or
maintenance risk, the proposed owner (widget, SDK, protocol, or host), and whether
the issue is reproduced or inferred from source. Distinguish an existing API
that needs adoption from a genuine framework gap. For proposed shared additions,
estimate complexity and cite a relevant framework precedent when useful.
Do not claim a source audit establishes runtime correctness or performance.

Resolve in-scope issues as part of authorized work. Record broader architectural
work in the applicable plan rather than silently expanding the task into a
framework rewrite or stopping for unnecessary confirmation.

## Preserve behavior and reassess proposed abstractions

Treat audit findings and implementation plans as hypotheses, not obligations to
refactor. Existing functionality and proven safeguards take priority over fewer
lines of widget code or completing every planned item.

Before migrating a representative consumer, establish its behavior and relevant
failure cases. Compare the proposed change with the existing implementation for
correctness, authoring complexity, lifecycle ownership, performance, and ease of
debugging. Passing tests alone does not justify a more brittle abstraction.

If implementation evidence contradicts the audit, or a proposal needs extra
special cases, hidden coupling, or weaker guarantees to fit real consumers, stop
that change. Retain the working implementation and remove only the unsuccessful
experiment's own edits, preserving unrelated and concurrent work. Do not force
the migration, weaken tests, or remove safeguards to make the plan appear done.

Record the corrected assessment and evidence in the plan, marking the proposal
rejected, narrowed, or deferred as appropriate. Explain the decision to the user
and continue independent authorized work. A justified decision to retain the
existing design is a valid audit outcome. Do not ship a known regression or claim
unverified behavior is preserved.

## Check every consumer of a shared change

For each SDK, protocol, or host fix, perform a repository-wide applicability
check alongside implementation. Inspect shipping widgets in `samples` and
`src/FirstPartyWidgets`, plus templates, SDK examples, and relevant tests.
Verify actual entry points: legacy fixtures are not production consumers.

Maintain a compact consumer matrix in the implementation plan or review:
affected and migrated, already compliant, not applicable, or deferred with a
specific reason. Search for equivalent manual patterns as well as direct API
calls; a consumer may need the fix precisely because it bypasses the API.

Reuse one shared mechanism where semantics match, preserving lazy realization,
bounded memory, stale-action rejection, scope isolation, and existing public
compatibility. Remove superseded widget plumbing after equivalent behavior is
covered. Do not force unrelated domain workflows into a generic abstraction.

Run proportional behavior-focused checks for affected consumers. Focus and
navigation changes require native interaction evidence; collection/lifecycle
changes need relevant delayed-result, teardown, identity, and performance checks.
Report deferred consumers and unverified behavior explicitly. A separate full
audit of every widget is not a prerequisite for each bounded shared fix.
