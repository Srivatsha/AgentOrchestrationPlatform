// File: AssemblyInfo.cs
// Serializes this assembly's own test classes (xUnit runs distinct test classes in parallel by
// default) - real, necessary defense given every Integration/ test class opens multiple real
// connections to the shared .\SRI/the test database instance, and this build is running
// concurrently with five sibling Tier 2 chunks' own test suites against the same shared database
// (see build-credential-broker's own ledger entry for the identical, already-diagnosed class of
// SqlException-under-concurrent-load flake this defends against). This does not, and cannot,
// control the OTHER processes' load - only this assembly's own self-inflicted contention.

using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
