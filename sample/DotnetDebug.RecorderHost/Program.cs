using AppAutomation.FlaUI;
using AppAutomation.FlaUI.Session;
using AppAutomation.TUnit;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests;
using DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

return await LiveScenario.CreateHost().RunAsync(args);

// This adapter is not a test suite. Inheriting TUnit tests would start an unrelated session.
#pragma warning disable TUnit0030
internal sealed class LiveScenario : MainWindowScenariosBase<BorrowedSession>
#pragma warning restore TUnit0030
{
    public static RecorderMethodHost<LiveScenario> CreateHost() =>
        new RecorderMethodHost<LiveScenario>(typeof(MainWindowScenariosBase<>),
            (scenario, desktop, invoke) => scenario.WithBorrowedPageAsync(
                new BorrowedSession(), MainWindowFlaUiPageFactory.Create(desktop), invoke))
            .Allow(typeof(MainWindowScenariosBase<>), nameof(CalculateExample));

    protected override BorrowedSession LaunchSession() => throw new NotSupportedException();
    protected override MainWindowPage CreatePage(BorrowedSession session) => throw new NotSupportedException();
}

internal sealed class BorrowedSession : IUiTestSession
{
    public void Dispose() { } // Only the method host owns the UIA connection.
}
