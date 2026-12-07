using System.Diagnostics;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Build.Tests;

public sealed class ReleaseWorkflowTests
{
    [Test]
    public async Task PublishPackagesWorkflow_KeepsReleasePublishedAsCanonicalTrigger()
    {
        var workflow = ReadPublishPackagesWorkflow();
        var triggerBlock = ExtractBetween(workflow, "on:", "jobs:");

        using (Assert.Multiple())
        {
            await Assert.That(triggerBlock).Contains("release:");
            await Assert.That(triggerBlock).Contains("types:");
            await Assert.That(triggerBlock).Contains("- published");
            await Assert.That(triggerBlock).DoesNotContain("  push:");
        }
    }

    [Test]
    public async Task PublishPackagesWorkflow_ManualRecovery_CreatesMissingRelease()
    {
        var workflow = ReadPublishPackagesWorkflow();

        using (Assert.Multiple())
        {
            await Assert.That(workflow).Contains("Resolve GitHub release target");
            await Assert.That(workflow).Contains("/releases/tags/");
            await Assert.That(workflow).Contains("Invoke-WebRequest -Method Post");
            await Assert.That(workflow).Contains("generate_release_notes = $true");
            await Assert.That(workflow).Contains("Failed to create GitHub release for tag");
        }
    }

    [Test]
    public async Task PublishPackagesWorkflow_AttachesAssets_OnReleaseAndManualPublish()
    {
        var workflow = ReadPublishPackagesWorkflow();
        var delivery = workflow[workflow.IndexOf("\n  github-delivery:", StringComparison.Ordinal)..];

        using (Assert.Multiple())
        {
            await Assert.That(workflow).Contains("Attach NuGet packages to GitHub release");
            await Assert.That(delivery).Contains("if: needs.plan.outputs.mode == 'publish'");
            await Assert.That(delivery).Contains("needs: [plan, pack, nuget]");
            await Assert.That(workflow).Contains("gh release upload");
            await Assert.That(workflow).Contains("--clobber");
            await Assert.That(workflow).DoesNotContain("softprops/action-gh-release");
        }
    }

    [Test]
    public async Task TrustedPublishing_IsIsolatedFromBuildAndGitHubDelivery()
    {
        var workflow = ReadPublishPackagesWorkflow();
        var nuget = ExtractBetween(workflow, "\n  nuget:", "\n  github-delivery:");
        var rest = workflow.Replace(nuget, "", StringComparison.Ordinal);
        using (Assert.Multiple())
        {
            await Assert.That(rest).DoesNotContain("id-token: write");
            await Assert.That(nuget).Contains("id-token: write");
            await Assert.That(nuget).Contains("environment: nuget");
            await Assert.That(nuget).DoesNotContain("contents: write");
            await Assert.That(nuget).DoesNotContain("packages: write");
            await Assert.That(nuget).DoesNotContain("checkout");
            await Assert.That(nuget).Contains("uses: NuGet/login@");
            await Assert.That(nuget).Contains("user: Kibnet");
            await Assert.That(nuget).Contains("steps.login.outputs.NUGET_API_KEY");
            await Assert.That(nuget).Contains("https://api.nuget.org/v3/index.json");
            await Assert.That(nuget).DoesNotContain("inputs.nuget_source");
            await Assert.That(nuget).Contains("--no-symbols");
            await Assert.That(nuget).Contains("*.snupkg");
            await Assert.That(workflow).DoesNotContain("secrets.NUGET_API_KEY");
        }
    }

    [Test]
    [Arguments("release", "", "", "", "publish")]
    [Arguments("workflow_dispatch", "false", "https://api.nuget.org/v3/index.json", "2.0.0", "validate")]
    [Arguments("workflow_dispatch", "true", "", "2.0.0", "publish")]
    [Arguments("workflow_dispatch", "verify", "", "", "verify")]
    [Arguments("workflow_dispatch", "true", "https://example.org/index.json", "2.0.0", "error")]
    [Arguments("workflow_dispatch", "verify", "https://example.org/index.json", "", "error")]
    [Arguments("workflow_dispatch", "true", "", "", "error")]
    [Arguments("workflow_dispatch", "unexpected", "", "2.0.0", "error")]
    public async Task Plan_SelectsOnlyTheRequestedMode(string trigger, string publish, string source, string version, string expected)
    {
        var plan = ExtractBetween(ReadPublishPackagesWorkflow(), "\n  plan:", "\n  pack:");
        var body = plan.Split("        run: |\n", StringSplitOptions.None)[1];
        var output = Path.GetTempFileName();
        try
        {
            var start = new ProcessStartInfo("pwsh") { UseShellExecute = false, RedirectStandardError = true };
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", body })
                start.ArgumentList.Add(argument);
            start.Environment["GITHUB_OUTPUT"] = output;
            start.Environment["EVENT"] = trigger;
            start.Environment["PUBLISH"] = publish;
            start.Environment["SOURCE"] = source;
            start.Environment["VERSION"] = version;
            using var process = Process.Start(start)!;
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var result = (await File.ReadAllTextAsync(output)).Trim();
            await Assert.That(process.ExitCode == 0).IsEqualTo(expected != "error").Because(error);
            await Assert.That(result).IsEqualTo(expected == "error" ? "" : $"mode={expected}");
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Test]
    public async Task Verification_OnlyExchangesTheToken()
    {
        var workflow = ReadPublishPackagesWorkflow();
        var pack = ExtractBetween(workflow, "\n  pack:", "\n  nuget:");
        var nuget = ExtractBetween(workflow, "\n  nuget:", "\n  github-delivery:");
        var delivery = workflow[workflow.IndexOf("\n  github-delivery:", StringComparison.Ordinal)..];
        using (Assert.Multiple())
        {
            await Assert.That(pack).Contains("if: needs.plan.outputs.mode != 'verify'");
            await Assert.That(nuget).Contains("needs.plan.outputs.mode == 'verify' && needs.pack.result == 'skipped'");
            await Assert.That(nuget).Contains("needs.plan.outputs.mode == 'publish' && needs.pack.result == 'success'");
            await Assert.That(nuget).Contains("name: Push packages and symbols\n        if: needs.plan.outputs.mode == 'publish'");
            await Assert.That(nuget).Contains("artifact-ids: ${{ needs.pack.outputs.packages-id }}");
            await Assert.That(nuget[..nuget.IndexOf("uses: actions/download-artifact", StringComparison.Ordinal)]).Contains("$env:PACKAGES_ID -notmatch '^[1-9][0-9]*$'");
            await Assert.That(delivery).Contains("if: needs.plan.outputs.mode == 'publish'");
            await Assert.That(delivery).Contains("artifact-ids: ${{ needs.pack.outputs.skill-id }}");
            await Assert.That(delivery[..delivery.IndexOf("uses: actions/download-artifact", StringComparison.Ordinal)]).Contains("$env:SKILL_ID -notmatch '^[1-9][0-9]*$'");
        }
    }

    private static string ReadPublishPackagesWorkflow()
    {
        var repoRoot = GetRepoRoot();
        var workflowPath = Path.Combine(repoRoot, ".github", "workflows", "publish-packages.yml");
        return File.ReadAllText(workflowPath).ReplaceLineEndings("\n");
    }

    private static string ExtractBetween(string text, string startMarker, string endMarker)
    {
        var startIndex = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (startIndex < 0)
        {
            throw new InvalidOperationException($"Start marker '{startMarker}' was not found.");
        }

        var endIndex = text.IndexOf(endMarker, startIndex, StringComparison.Ordinal);
        if (endIndex < 0)
        {
            throw new InvalidOperationException($"End marker '{endMarker}' was not found.");
        }

        return text[startIndex..endIndex];
    }

    private static string GetRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AppAutomation.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate AppAutomation.sln.");
    }
}
