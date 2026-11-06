// File: AssemblyInfo.cs
// Runs this suite's test classes one at a time. Most of them share one real database and hard-delete
// their fixture rows on cleanup; run in parallel, those deletes deadlock with each other on the
// registry tables, and about one run in five failed on a test whose assertions had all passed. The
// application never hard-deletes these rows, so this is a property of the fixtures, not of the product.

using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
