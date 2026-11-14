// File: AssemblyInfo.cs
// Turns off parallel test execution for this project. The platform Meter and ActivitySource are process-wide statics, and every test
// attaches its own listeners, so tests that ran in parallel would see each other's measurements and spans.

using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
