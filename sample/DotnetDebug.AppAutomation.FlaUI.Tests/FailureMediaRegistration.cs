using AppAutomation.TUnit;
using Microsoft.Testing.Platform.Builder;
using TUnit.Engine.Framework;

namespace DotnetDebug.AppAutomation.FlaUI.Tests;

internal static class FailureMediaRegistration
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args) =>
        FlaUiMediaTestHost.RegisterTUnit(builder, args, TestingPlatformBuilderHook.AddExtensions);
}
