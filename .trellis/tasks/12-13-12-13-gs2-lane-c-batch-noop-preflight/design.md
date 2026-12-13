# Technical Design

`SchemaChangeOrderBatch.Create` validates each source plan with `SchemaAddOnlyScope.RequireOnlyAdditions`. That validator defaults to requiring at least one operation, which is correct for apply but incorrectly excludes already-satisfied sources from the batch manifest. Call it with `requireOperations: false` during source aggregation. Preserve the existing apply-time strict validation so an empty plan cannot masquerade as a write.

Add a test with one source already satisfied in a synthetic Published snapshot and a second source still requiring additions. Assert both source hashes remain in the manifest, operations belong only to the remaining source, and the complete plan can be recomputed.

For the live read-only confirmation, use the approved nine schema files against the current complete goodshepherd20 snapshot. Run batch plan, verify with the matching published snapshot, then export metadata once more. Compare exact SHA-256 values. Do not apply an empty plan.

External model review remains unavailable by explicit user direction and is recorded as incomplete.
