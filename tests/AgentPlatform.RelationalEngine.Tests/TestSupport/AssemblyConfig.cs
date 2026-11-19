// File: AssemblyConfig.cs
// Assembly-level test configuration of the Relational engine tests. Parallel execution is disabled: the live tests share one local SQL Server (they capture the
// engine's statements, count its sessions and requests, and measure allocation), and the whole project runs in a few seconds, so serial execution costs nothing
// and removes an entire class of interference between tests.

using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
