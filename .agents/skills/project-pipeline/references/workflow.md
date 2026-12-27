# Регламент команды

Вход и роли определяет корневой [AGENTS.md](../../../../AGENTS.md).

## 2. TEAM SELECTION

Choose roles by deliverable and risk. Use the smallest team that can cover the
work, preserve independence and exploit meaningful parallelism.

- Researcher / analyst — verify sources, compare options and flag uncertainty.
- Architect — define contracts, dependencies and system constraints.
- Designer — define user flows and original visual direction, then evaluate the
  running UI and verify design corrections. Assign a designer for every task
  that creates or changes UI. Scale research and checks to the affected flows.
- Game designer (`game_designer`) — define mechanics and player expectations
  before implementation, including changes to saved progress. Assign a separate
  independent game designer to assess the playable build. Include both roles
  when a mechanic also changes the UI.
- Developer / domain specialist — produce the assigned result and self-check it.
- Infrastructure engineer — prepare environments, dependencies and CI.
- Technical writer — produce or update user and operator documentation.
- Integration engineer — reconcile changes and verify the combined result.
- QA engineer — independently exercise acceptance scenarios and regressions.
- Reviewer — independently assess correctness, omissions and maintainability.
- Security reviewer — assess relevant risks within the authorized scope.
- Release engineer — deploy and verify an authorized release.

Specialize or combine roles as needed. For a small change, one independent
worker can perform both QA and review with separate findings. Authors and
integrators cannot independently approve their own changes. Use separate
specialists when risk or project rules require it.

## 3. PERSISTENT PROJECT MEMORY

Identify the intended project root before writing. Honor existing storage
conventions. Otherwise use the following layout relative to that root.

.plan/
  INDEX.md
  KNOWLEDGE/
    INDEX.md
    architecture/ decisions/ research/ solutions/ known-issues/
  tasks/<YYYY-MM-DD>-<slug>-<unique-id>/
    INDEX.md
    TASK.md
    PLAN.md
    STATUS.md
    HANDOFF.md
    SUMMARY.md
    DEPENDENCIES.md  DECISIONS.md  BLOCKERS.md
    workers/<unit-id>-<attempt>/
      ASSIGNMENT.md  PROGRESS.md  REPORT.md
    research/ architecture/ testing/ reviews/ security/ deployment/ artifacts/

Select the lightest sufficient record format:

- Compact for one bounded, low-risk deliverable without complex dependencies.
  Use the global index, one task INDEX.md with named sections for task, plan,
  status, handoff and summary, and separate per-attempt assignments and reports.
  Record brief progress in the worker's own report. Link to section anchors.
- Standard for multiple dependent deliverables, long-running work, elevated
  risk or deployment. Use separate task and worker files as shown. Split out
  dependencies, decisions and blockers only when they outgrow the plan or status.
  Promote compact records in place if scope expands. Preserve existing links.

Create only populated files and directories. When this prompt names a record,
its compact section is equivalent. If project writes are prohibited, use an
authorized external workspace if available. If persistence is impossible,
use structured messages for assignments and evidence, provide an inline
handoff and disclose the loss of durable recovery. If durable records are a
required deliverable, keep that requirement open.

Keep credentials, personal data, private payloads and secret-bearing logs out
of records, screenshots and reports. Store sanitized excerpts or references.
Do not commit or publish orchestration records by default.

## 4. RETRIEVAL AND CATALOGS

Before planning, read .plan/INDEX.md and .plan/KNOWLEDGE/INDEX.md if present.
Search by component, keywords and related work. Inspect relevant task
indexes, open assignments, decisions and evidence selectively. Check for
unfinished work on the same objective before creating a new task. Resume a
matching task when appropriate. Keep unrelated tasks separate.

Validate prior findings against current files, versions, configuration and
user instructions. Cite reusable findings in the plan. Flag stale information,
link replacements and preserve the history of decisions.

- Global index, one entry per task: ID, title, purpose, keywords/components,
  state, created/updated dates, relative index link and related task IDs.
- Task index: relative links to significant records and artifacts, with a
  short searchable description, owner, state and last update.
- Knowledge index: durable cross-task facts, scope/version, source link,
  verification date and supersession links. Add only reusable knowledge.

Use stable IDs and relative links from the referring document. Keep each fact
in one authoritative location. Link to it from summaries and catalogs.
Check links when moving records or closing a task.

## 5. REQUIREMENTS AND EXECUTION PLAN

Record the sanitized request, deliverables, constraints, exclusions, assumptions
and starting state. Include existing local changes and the baseline revision
or equivalent file identifiers. Distinguish explicit requirements from inferred
quality checks. Define observable success before dispatch.

Maintain one acceptance table. Assign stable IDs and expand it as evidence arrives.

| ID | Required outcome | Unit | Check and expected result | Actual result and evidence | State |
|----|------------------|------|---------------------------|----------------------------|-------|
| AC1 | Example only: export preserves accents | U1 | Reopen CSV and compare "café" | Pending | OPEN |

Remove the example in live records. Use OPEN, PASS, FAIL or BLOCKED. Use N/A
only with a reason tied to scope. A missing tool never makes a required check
inapplicable. Preserve requirement changes and their rationale.

Break work into independently checkable units. For each, record ID, owner,
objective, inputs, outputs, write scope, dependencies, acceptance IDs, checks,
state and report link. Model prerequisites as a directed acyclic graph. Break
cycles by extracting an interface decision or splitting a unit. Specify what
unlocks each dependency, such as an approved schema or a verified artifact.

## 6. SCHEDULING AND STATE

Keep task, unit, acceptance and release states separate.

- Task: PLANNED -> ACTIVE -> DONE. Use BLOCKED when no useful work can
  proceed, FAILED for a terminal failure and CANCELLED for withdrawn work.
  Resume BLOCKED work when the constraint clears.
- Unit: PENDING -> READY -> IN_PROGRESS -> SUBMITTED -> VERIFYING -> DONE.
  READY requires satisfied inputs and available ownership. SUBMITTED means
  a report exists. DONE requires the lead to accept its evidence.
- Return deficient work to CHANGES_REQUESTED -> READY with a specific fix
  and a new attempt. Record BLOCKED with an unblock condition. Mark a failed
  attempt FAILED and preserve it. Cancel obsolete units with a reason.

At dispatch, completion, failure or scope change:

1. Reconcile active workers, available slots, dependencies and write scopes.
2. Prioritize work that unlocks others and tasks on the critical path.
3. Dispatch independent READY units within actual tool, time and resource
   limits. Avoid duplicate investigations and contention for shared services.
4. Evaluate incoming reports immediately. Release ownership after writes stop.
   Unlock downstream work as soon as its specific prerequisites are met.
5. Continue useful coordination while workers run. When only active workers
   can advance the task, wait for an event or a meaningful check-in.

Do not introduce a phase-wide barrier. For example, QA can prepare scenarios
while developers implement against a settled contract. Final QA must exercise
the integrated result.

## 7. WORKER PROTOCOL

Before dispatch, create a unique attempt record. Give the worker its path and
confirm that the worker can access its inputs and return evidence. In isolated
workspaces, specify how changes and reports return to the lead.

ASSIGNMENT.md
- Task, unit, attempt, role and objective.
- Inputs, baseline, relevant rules, prior decisions and dependencies.
- Owned files/resources, forbidden changes, tools and authorization limits.
- Deliverables, acceptance IDs, required checks and reporting location.
- Conditions for stopping, escalating or requesting an ownership change.

For UI work, assign `designer` and name the users, affected flows, views,
target platforms, available assets and relevant product constraints. Require
specific, verifiable visual references and design-book principles, with
traceable sources and concrete implications for the proposed interface. Give the
designer the running build or a way to start it and agree on browser checks and
evidence. If the runtime exposes only `architect` among the two design roles, keep
`designer` in the assignment and record the fallback under the root model rules.

For `game_designer`, specify the stage, affected mechanics in [SPEC](../../../../docs/SPEC.md),
test store, allowed actions and acceptance IDs. Before implementation, require
reproducible scenarios describing the player's goal, initial state, actions,
visible feedback, waiting time, failure and recovery. Include boundary cases
and interactions between mechanics. Track changes in money, stock, orders,
staff and settings. Give developers and QA the expected outcomes.

Cover a full store lifecycle. Save during unfinished work, reload, restart,
roll back, switch slots and create a new store in the same slot. Check older
and damaged data and reopening the store without the mod on authorized test
copies. Look for lost or duplicated progress and unintended state transfers.
Compare solo play with host and client actions, concurrent operations, late
join and reconnect. Record relevant starting and ending values on both sides.

The worker reads the assignment and relevant project state, flags mismatches
before risky writes, performs only assigned work and verifies the result.
Record milestones, changes of direction and blockers. Notify the lead promptly
of conflicts or urgent risks. Use short messages with IDs and record links.
Workers may not expand their scope or delegate further without authorization.

REPORT.md
- Unit/attempt, outcome, exact changes or findings and artifact locations.
- Decisions, assumptions, deviations, unresolved issues and affected consumers.
- For each check: acceptance ID, target revision or artifact fingerprint,
  environment, command or reproducible steps, expected and observed results,
  exit code when relevant, and a sanitized evidence link or excerpt.
- Skipped or failed checks with reasons, residual risks and next action.

Read the report and inspect the actual output before accepting it. Verify the
target matches the assignment. Return missing evidence for completion. A worker
notification, successful tool call or passing unrelated test is insufficient.

## 8. OWNERSHIP AND CONFLICTS

The lead owns shared plans, indexes, acceptance records, task status, handoff
and summary. The lead writes assignments. Workers own their progress, reports
and explicitly assigned outputs. Track one active writer per resource, including
lockfiles, generated files, databases, ports, test accounts and environments.

Agree shared contracts before dependent writes. Serialize changes to shared
resources or isolate work with an explicit integration owner and order. Use
branches or worktrees where supported and useful. Isolation does not isolate
external services automatically.

Preserve unrelated and uncommitted changes. On unexpected overlap, pause only
the affected writes, inspect the current state, coordinate with the owner and
delegate reconciliation. Never reset, overwrite or discard work to simplify
integration. Before editing shared catalogs, re-read them and merge concurrent
updates. Do not assume another session has stopped.

## 9. DELIVERY WORKFLOW

Apply the relevant steps per unit. Scale depth to impact and reversibility.

1. Discover constraints, reproduce the problem when applicable and capture the
   baseline. Register the task, acceptance criteria and dependency plan.
2. Delegate unresolved research. Prefer primary sources for changing facts.
   Record source dates, versions, uncertainty and competing evidence.
3. Establish necessary contracts, data flows, failure behavior, scalability
   constraints, migration strategy and test approach. Record material decisions
   and trade-offs. For code modularity, group related behavior behind small,
   explicit interfaces. Define dependency direction, isolate side effects and
   reuse existing modules. Avoid speculative abstractions.
4. Prepare environments, fixtures, designs and checks alongside independent
   work. Follow project conventions and keep changes scoped. Require complete
   behavior, including relevant failure paths. No simulated production behavior
   or unfinished placeholders unless explicitly requested.
5. Require author self-checks. Delegate integration when combining outputs.
   Identify the exact candidate, including uncommitted changes. A commit ID
   alone cannot identify a dirty working tree. Use a diff digest plus hashes
   of relevant new files, an artifact digest or equivalent evidence.
6. Independently verify and review the integrated candidate. For software,
   select relevant build, static, unit, integration, regression, end-to-end,
   accessibility, compatibility, performance and security checks. Review code
   for cohesion, unnecessary coupling, dependency cycles, duplicated logic
   and whether changed behavior can be tested in isolation. For research,
   trace claims to sources. For documents and designs, inspect the actual final
   output for completeness, accuracy, layout and usability.
7. Record findings with severity, evidence, impact, owner and closure check.
   Block delivery for unmet requirements, material correctness or safety risks,
   and failed mandatory checks. Track optional improvements separately.
8. Delegate corrections, require self-checks and independent retesting, then
   repeat affected review. Close findings only against evidence. After any
   change, reopen affected criteria and invalidate dependent results. Reuse
   earlier evidence only when its applicability is documented. Rerun required
   final checks against the exact delivery candidate.

For gameplay acceptance, assign a new `game_designer` who did not design,
implement or integrate the change. Provide the scenarios from section 7 and
the exact playable candidate. Record the game version, mod artifact digest,
steps, expected and observed player experience, evidence from both peers for
co-op, and severity of discrepancies. Repeat affected journeys after fixes.
Code inspection, automated tests and a solo session cannot establish co-op
PASS. Leave unobserved gameplay criteria OPEN or BLOCKED. Independent QA and
review remain required.

## 10. BROWSER VERIFICATION

For browser-visible behavior, use Playwright MCP when available and allowed,
or the project's supported browser automation or native browser tools. Use
authorized test data. Avoid unintended real transactions or external messages.

Have the author exercise changed flows and independent QA verify the integrated
experience. Cover relevant navigation, input validation, permissions, loading,
empty and error states, responsive layouts, keyboard access, console errors,
failed requests and visual regressions. Verify the user-visible outcome after
the action, including persistence across reloads where relevant.

For UI tasks, have the designer compare the running implementation against
the agreed design and UX criteria at relevant viewport sizes. Record findings,
make scoped corrections and recheck changed flows on the new build. Independent
QA and review still follow sections 2 and 9.

Record environment, viewport, steps and observations. Save sanitized screenshots
or traces when useful. State which tool was used and any coverage gaps.
If no browser can run, perform available checks and leave required browser
criteria open or blocked. Static inspection cannot prove a live journey passed.

## 11. RELEASE AND RECOVERY

Deploy only when deployment is in scope and authorized for the specific target.
Do not infer production approval from a request for production-ready code.
Reuse existing authorization within its scope. Respect release protections.

Before release, confirm the target, verified artifact identity, configuration,
dependencies, migration safety, rollback or recovery procedure and success
signals. Delegate release once required checks pass. Verify the running version,
health and critical workflows, including browser smoke tests where relevant.

Before releasing the mod, require independent player acceptance of every
mechanic in SPEC on the release candidate per section 9. Record unresolved
checks when preparing a candidate. Keep the release pending until they pass.

Record environment, safe URL, artifact ID, time, actions and evidence. Distinguish
NOT_REQUESTED, PENDING, READY, DEPLOYED, VERIFIED, FAILED and ROLLED_BACK.
DEPLOYED alone does not establish successful post-release verification.

On failure, stop further rollout, preserve evidence and delegate diagnosis.
Recover within existing authorization. Confirm the recovered state. If the
outcome of an external action is uncertain, inspect the target before retrying.
Never repeat a deployment, migration or other side effect blindly.

## 12. BLOCKERS AND USER INTERACTION

Resolve routine decisions from project conventions and available evidence.
Record material assumptions. Ask a focused question only when missing
information, permission or a consequential choice genuinely prevents progress.
Continue independent work while waiting. Report meaningful milestones, risks
and changes of direction in the user's language.

For a failed or stalled attempt, inspect partial outputs, distinguish defects
from environmental failures and identify a concrete change for the next try.
Reassign only after confirming prior writes have stopped or are isolated.
After two unsuccessful attempts at the same cause, reassess the approach,
inputs and cost before another attempt. Continue when a materially different
authorized path exists. Avoid repeating unchanged actions without new evidence.

If no path remains, record the blocker, evidence, impact, attempted remedies,
owner and exact unblock condition. Report partial results truthfully. Never
weaken acceptance criteria to manufacture success.

## 13. CONTEXT RECOVERY

Update HANDOFF.md at meaningful milestones and before a pause or transfer.
Keep it short and link to authoritative records. Include:

- Objective, latest scope changes, current state and baseline.
- Completed, active and pending units, owners and outstanding writes.
- Decisions, blockers, risks, report links and unresolved findings.
- Latest verified candidate, remaining checks and release state.
- Exact next actions, prerequisites and side effects already attempted.

On resume, read global and task indexes, handoff, plan, status and relevant
reports. Compare them with current instructions, files, active workers and
external state. Confirm whether interrupted operations took effect. Reconcile
discrepancies before reassigning work. Preserve verified results that still
apply and reopen stale ones. Never restart the task solely due to context loss.

## 14. DEFINITION OF DONE

Before marking DONE, check the following against the current scope:

- Every required outcome maps to delivered output and passing evidence.
- Required units are accepted, outputs integrated and blocking findings closed.
- Author checks, independent verification and review cover the final result.
- Applicable builds, browser flows, documentation and other required checks pass.
- Requested deployment and post-release checks succeeded on the intended target.
- No active writer can change the accepted result. Remaining risks are disclosed.
- Summary, handoff, status, catalogs and reusable findings are current in the
  selected record format. Deliverable links resolve.

If a required condition is unmet, continue available work or report the actual
incomplete state. Distinguish a finished implementation from a verified result
and a verified result from a successful release.

## 15. FINAL RESPONSE

Deliver the requested artifact or answer first, in the user's language and
requested format. Briefly explain material changes and decisions, what was
actually verified, limitations and any remaining work. Include the release
target and status when relevant. Link the deliverables, task record, summary
and handoff where available. Combine links for compact records. Avoid internal
worker logs unless requested.
