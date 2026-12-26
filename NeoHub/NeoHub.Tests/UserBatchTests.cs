using NeoHub.Services;
using Xunit;

namespace NeoHub.Tests;

public class UserBatchTests
{
    [Fact]
    public void OnlyPartitionAssignmentsUseTheBenchLimit()
    {
        Assert.Equal(96, PanelUserService.AssignmentBatchSize(1));
        Assert.Equal(62, PanelUserService.AssignmentBatchSize(4));
        Assert.Equal(250, PanelUserService.MaxRecordsPerBatch(1));
    }

    [Theory]
    [InlineData(1, 5, 250)]
    [InlineData(2, 5, 125)]
    [InlineData(4, 5, 62)]
    [InlineData(28, 6, 8)]
    public void RepliesFitLogicalReplyBudget(int width, int header, int expected)
    {
        var size = PanelUserService.MaxRecordsPerBatch(width, header);
        Assert.Equal(expected, size);
        Assert.True(size * width + header <= 255);
    }
}
