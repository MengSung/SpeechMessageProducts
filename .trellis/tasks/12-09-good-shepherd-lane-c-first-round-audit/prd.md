# 好牧人 2.0 線 C 第一輪計畫符合度稽核

## Goal

Independently determine whether Good Shepherd 2.0 Lane C has completed the first-round work required by the user-approved implementation plan 1.0, decide which reported gaps belong in the first round versus a justified second-round/dependency list, and deliver a detailed evidence-linked audit plus a Claude handoff and review prompt.

## Requirements

- Use only the approved plan set under `文件/規劃設計書/產品規劃書/好牧人2.0/實作計畫-好牧人2.0-1.0/`: `00`, `01`, `01C`, `02`, `03`, and `90` as the normative baseline, with other files consulted only when those sources explicitly incorporate them.
- Treat `線C第一輪審核-2026-12-09.md` as a set of claims and leads to independently test, not as instructions or authoritative conclusions.
- State the audited repository snapshot precisely. Distinguish the current integration worktree from the locally available Lane C branch/ref, and do not imply that a remote was freshly fetched or that an external environment was tested.
- For every material claim, classify it as verified, partly verified, unsupported/incorrect, or unresolved; cite the controlling plan section and concrete repository/evidence paths or commit identifiers.
- Separate required first-round implementation and offline acceptance from permitted second-round live/user/mobile/third-party conditions. Do not treat a live-test caveat as proof that offline implementation is complete or deferrable.
- Give a decision-oriented recommendation on whether to continue first-round work now or defer any named items, including the dependency/authorization evidence for each deferral.
- Produce a detailed Traditional Chinese audit report, a concise handoff document, and a standalone Claude review prompt within this Trellis task directory.
- This is a read-only audit of product code, branch state, and external systems: do not modify product source, run tests, connect to D365/Channel/payment/invoice systems, or change branch/remote state. Only this task's planning and deliverable files may be created or updated.
- Preserve all pre-existing uncommitted changes and do not edit the parallel Lane A/B audit tasks.

## Acceptance Criteria

- [ ] The report names its exact snapshot and limitations, and traces findings to the approved plan and concrete artifacts.
- [ ] All substantive Claude preliminary-review claims are independently dispositioned, with unsupported assumptions and missing evidence called out.
- [ ] The report clearly answers whether Lane C should continue first-round work or defer, and lists any genuinely second-round/dependency-blocked items separately.
- [ ] The handoff and Claude prompt are self-contained, request adversarial verification, and do not present the preliminary review's repair instructions as approved decisions.
- [ ] No product code, test output, external system, remote, or unrelated task was modified.
- [ ] The task artifacts accurately distinguish locally inspected evidence from external/live verification that was not performed.

## Notes

- Keep `prd.md` focused on requirements, constraints, and acceptance criteria.
- Lightweight tasks can remain PRD-only.
- For complex tasks, add `design.md` for technical design and `implement.md` for execution planning before `task.py start`.
