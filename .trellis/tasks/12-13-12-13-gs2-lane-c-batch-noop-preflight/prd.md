# 修正變更單合批零操作來源預檢並續接線 C 第一輪

## Goal

查明九張變更單 fresh batch plan InvalidDataException；保留零操作來源追溯，驗證 D365 零差異與不寫入；更新線 C 回執並續行第一輪。外部模型仍暫停。

## Requirements

- Preserve every prepared goodshepherd20 change-order source in batch plans, including sources whose current plan has zero remaining operations.
- Keep apply strict by rejecting zero-operation apply requests. The compatibility change applies to source planning only.
- Use a fresh, read-only goodshepherd20 metadata export for the current batch verification. Do not send D365 writes during diagnosis.
- Record the exact original fault category and stack location without exposing fault message contents or secrets.
- Keep external-model analysis and review marked incomplete while provider quota is unavailable.

## Acceptance Criteria

- [x] A regression test demonstrates that a no-op source remains in the plan manifest while another source's additions remain attributable.
- [x] Targeted Release batch tests pass.
- [x] Nine-source offline and SDK batch planning preserve all nine sources and produce zero operations against the verified snapshot.
- [x] Read-only Published verification and after-export hashes match, proving the batch requires no apply.
- [ ] Full solution quality gates and final commit pass.

## Notes

- Keep `prd.md` focused on requirements, constraints, and acceptance criteria.
- Lightweight tasks can remain PRD-only.
- For complex tasks, add `design.md` for technical design and `implement.md` for execution planning before `task.py start`.
