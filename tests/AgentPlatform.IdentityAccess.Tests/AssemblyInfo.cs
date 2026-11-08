// File: AssemblyInfo.cs
// Serializes this assembly's own test classes (xUnit runs distinct test classes in parallel by
// default) - necessary given every Integration/ test class opens multiple real connections to the
// shared .\SRI/the test database instance, and this chunk is being built concurrently with sibling
// Tier 4 chunks' own test suites against the same shared database (same, already-diagnosed class of
// SqlException-under-concurrent-load flake build-approvals-hitl's own AssemblyInfo.cs documents, and
// build-projects-service's own AssemblyInfo.cs already reused). This does not, and cannot, control
// the OTHER processes' load - only this assembly's own self-inflicted contention. It also matters
// more here than usual: LastAdminGuardIntegrationTests exercises real SQL Server row-level locking,
// and running those tests concurrently with each other (never mind other assemblies) would be
// testing lock contention noise, not this chunk's own guard logic.

using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
