// File: QueueItemStatusTests.cs
// Unit coverage for the QueueItemStatus <-> ref.QueueItemStatusCodes.StatusId round-trip.

namespace AgentPlatform.QueuesService.Tests.Domain;

using AgentPlatform.QueuesService.Domain.Enums;

using Xunit;

public sealed class QueueItemStatusTests
{
    [Theory]
    [InlineData(QueueItemStatus.New, (byte)1)]
    [InlineData(QueueItemStatus.InProgress, (byte)2)]
    [InlineData(QueueItemStatus.Successful, (byte)3)]
    [InlineData(QueueItemStatus.Failed, (byte)4)]
    [InlineData(QueueItemStatus.Abandoned, (byte)5)]
    public void ToStatusId_RoundTripsToParseStatusId(QueueItemStatus status, byte expectedStatusId)
    {
        var statusId = status.ToStatusId();
        Assert.Equal(expectedStatusId, statusId);
        Assert.Equal(status, QueueItemStatusExtensions.ParseStatusId(statusId));
    }

    [Fact]
    public void ParseStatusId_UnknownValue_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => QueueItemStatusExtensions.ParseStatusId(99));
    }
}
