using AppAutomation.TUnit;
using Microsoft.Testing.Platform.Builder;
using TUnit.Engine.Framework;

namespace SampleApp.UiTests.FlaUI;

internal static class FailureMediaRegistration
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args) =>
        FlaUiMediaTestHost.RegisterTUnit(builder, args, TestingPlatformBuilderHook.AddExtensions);
}
