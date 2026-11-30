using AppAutomation.Abstractions;
using TUnit.Assertions;

namespace DotnetDebug.AppAutomation.Authoring.Pages;

[UiControl("SortGrid", UiControlType.Grid, "SortGrid", FallbackToName = false)]
[UiControl("SortRows", UiControlType.Label, "SortRows")]
[UiControl("SortCriteria", UiControlType.Label, "SortCriteria")]
[UiControl("SortRequests", UiControlType.Label, "SortRequests")]
[UiControl("SortLayoutWrites", UiControlType.Label, "SortLayoutWrites")]
[UiControl("SortStatus", UiControlType.Label, "SortStatus")]
[UiControl("SortNextPage", UiControlType.Button, "SortNextPage")]
[UiControl("SortReopen", UiControlType.Button, "SortReopen")]
[UiControl("SortReleaseReply", UiControlType.Button, "SortReleaseReply")]
public sealed partial class GridSortSamplePage(IUiControlResolver resolver) : UiPage(resolver)
{
    public async Task VerifyDescendingReplay(string initial, int expectedClicks)
    {
        var before = SortRequests.Text;
        await Assert.That(SortRows.Text).IsEqualTo(initial == "Descending" ? "updated,older-3" : "older-1,older-2");

        this.SortGridByColumn(static page => page.SortGrid, "UpdatedAt", GridSortDirection.Descending);
        await Assert.That(SortRows.Text).IsEqualTo("updated,older-3");
        await Assert.That(SortRequests.Text)
            .IsEqualTo($"requests={expectedClicks + 1}; headers={expectedClicks}; offset=0; UpdatedAt/Descending; Active | lab");
        if (expectedClicks == 0) await Assert.That(SortRequests.Text).IsEqualTo(before);
        await Assert.That(SortLayoutWrites.Text).IsEqualTo(expectedClicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Assert.That(SortCriteria.Text).IsEqualTo("Active | lab");

        this.ClickButton(static page => page.SortNextPage);
        this.WaitUntilTextEquals(static page => page.SortRows, "updated,older-3,older-2,older-1");
        await Assert.That(SortRows.Text).IsEqualTo("updated,older-3,older-2,older-1");
        this.ClickButton(static page => page.SortReopen);
        this.WaitUntilTextEquals(static page => page.SortRows, "updated,older-3");
        await Assert.That(SortRows.Text).IsEqualTo("updated,older-3");
        await Assert.That(SortLayoutWrites.Text).IsEqualTo(expectedClicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Assert.That(SortCriteria.Text).IsEqualTo("Active | lab");
    }
}
