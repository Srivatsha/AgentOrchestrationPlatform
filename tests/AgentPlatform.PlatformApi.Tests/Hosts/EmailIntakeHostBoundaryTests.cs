// File: EmailIntakeHostBoundaryTests.cs
// Architecture proofs for email intake in the Platform API host (build-email-intake; control EI-C03): the host's whole assembly reference closure contains no mail library
// (MailKit, MimeKit), no MailKit adapter and no Runner infrastructure (where the Graph client and the Broker credential source live), so the Platform API can never
// connect to a mail server or lease a mailbox credential: Test and Discover are job rows the Runner runs, and the dispatcher only writes the platform database.

namespace AgentPlatform.PlatformApi.Tests.Hosts;

using System.Reflection;
using Xunit;

/// <summary>EI-C03.</summary>
public sealed class EmailIntakeHostBoundaryTests
{
    /// <summary>EI-C03: walk every assembly the Platform API host references (transitively, AgentPlatform.* only) and refuse the mail stacks and the Runner.</summary>
    [Fact]
    public void PlatformApiArchitectureTests_NoMailLibraryOrMailEgress()
    {
        var forbidden = new[] { "MailKit", "MimeKit", "AgentPlatform.EmailIntake.MailKit", "AgentPlatform.AgentRunner.Infrastructure" };
        var root = typeof(AgentPlatform.PlatformApi.InProcess.InProcessIntakeRunStarter).Assembly;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<Assembly>();
        queue.Enqueue(root);
        var offenders = new List<string>();
        while (queue.Count > 0)
        {
            var assembly = queue.Dequeue();
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name is null || !seen.Add(reference.Name))
                {
                    continue;
                }

                if (forbidden.Contains(reference.Name))
                {
                    offenders.Add(assembly.GetName().Name + " -> " + reference.Name);
                    continue;
                }

                if (reference.Name.StartsWith("AgentPlatform.", StringComparison.Ordinal))
                {
                    queue.Enqueue(Assembly.Load(reference));
                }
            }
        }

        Assert.Contains("AgentPlatform.EmailIntake.Infrastructure", seen);
        Assert.Empty(offenders);
    }
}
