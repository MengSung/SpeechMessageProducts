# Implementation Plan

1. Confirm task branch and existing worktree changes, including the nine retained schema copies.
2. Permit no-op source plans during batch source aggregation without weakening apply validation.
3. Add focused synthetic regression coverage for mixed no-op and remaining-operation sources.
4. Run the regression suite through `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1`.
5. Run offline batch preflight on all nine source manifests using the saved current snapshot.
6. Run online SDK batch plan and read-only Published verification. Export metadata again and compare hashes. Do not apply when no operations remain.
7. Update the lane report and deployment queue with the current order and next verifiable action.
8. Run project documentation, file encoding, progress-page, and full solution gates before committing.
