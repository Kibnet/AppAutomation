using AppAutomation.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Abstractions.Tests;

public sealed class GridSortOperationTests
{
    [Test]
    public async Task AlreadyRequestedOrderWaitsForItsPageWithoutAClick()
    {
        var pending = State(1, GridSortDirection.Descending) with
        {
            AppliedRequestVersion = 0, PageState = GridSortPageState.Pending
        };
        var ready = State(1, GridSortDirection.Descending);
        var reads = new Queue<GridSortStatus>([pending, pending, ready]);
        var clicks = 0;
        GridSortOperation.Ensure("UpdatedAt", GridSortDirection.Descending, Budget(), reads.Dequeue, _ => clicks++);
        await Assert.That(clicks).IsEqualTo(0);
        await Assert.That(reads.Count).IsEqualTo(0);
    }

    [Test]
    public async Task StopsAfterOneClickWhenTheFilterRevisionChanges()
    {
        var current = State(1, GridSortDirection.Ascending);
        var clicks = 0;
        await Assert.That(() => GridSortOperation.Ensure("UpdatedAt", GridSortDirection.Descending, Budget(), () => current, _ =>
        {
            clicks++;
            current = State(2, GridSortDirection.Descending) with { CriteriaVersion = 1 };
        })).Throws<InvalidOperationException>();
        await Assert.That(clicks).IsEqualTo(1);
    }

    [Test]
    public async Task RejectsRestorationAndAnUnconfirmedPageInsteadOfClickingAgain()
    {
        var current = State(1, GridSortDirection.Ascending);
        var clicks = 0;
        await Assert.That(() => GridSortOperation.Ensure("UpdatedAt", GridSortDirection.Descending, Budget(), () => current, _ =>
        {
            clicks++;
            current = State(2, GridSortDirection.Descending) with { ActivatedColumnKey = null };
        })).Throws<InvalidOperationException>();
        await Assert.That(clicks).IsEqualTo(1);
        await Assert.That(() => (State(3, GridSortDirection.Descending) with { AppliedRequestVersion = 2 }).ToAutomationValue())
            .Throws<ArgumentException>();
    }

    private static GridSortStatus State(long version, GridSortDirection direction) =>
        new(version, 0, version, version, GridSortPageState.Ready, "UpdatedAt", direction, "UpdatedAt");

    private static UiOperationTimeoutBudget Budget() => UiOperationTimeoutBudget.Start(2000, "grid sort contract");
}
