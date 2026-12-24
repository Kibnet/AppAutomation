using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed partial class RecorderOverlay
{
    private StackPanel CreateMethodExecutionControls(RecorderSession runner, Guid id, StackPanel actions)
    {
        var blocked = runner.RunBlockedReason(id);
        var active = runner.MethodRunStep == id;
        var hint = new TextBlock
        {
            Text = active && runner.MethodRunStatus != null ? runner.MethodRunStatus
                : blocked ?? $"Run in {runner.MethodWindowName}. Actions inside the method won’t be recorded.",
            TextWrapping = TextWrapping.Wrap, Foreground = GetBrush("RecorderMuted")
        };
        AutomationProperties.SetAutomationId(hint, $"RecorderRunStatus_{id:N}");
        var details = new StackPanel { Spacing = 4, Children = { hint } };
        bool CanLaunch() => _activeStepEditDraft is null && _dragStepId is null && _methodPicker is null
            && runner.RunBlockedReason(id) is null;
        var run = CreateActionButton("▶ Run", id, async (_, _) =>
        {
            if (!CanLaunch()) return;

            if (runner.RunWarning(id) is not { } warning)
            {
                await runner.RunMethodAsync(id);
                return;
            }

            hint.Text = warning;
            if (details.Children.Count == 1)
            {
                var confirm = CreateActionButton($"Confirm run in {runner.MethodWindowName}", id,
                    async (_, _) =>
                    {
                        if (CanLaunch() && runner.RunWarning(id) == warning)
                            await runner.RunMethodAsync(id, confirmed: true);
                    });
                AutomationProperties.SetAutomationId(confirm, $"RecorderConfirmMethod_{id:N}");
                details.Children.Add(confirm);
            }
        }, blocked is null && _activeStepEditDraft is null,
            blocked ?? $"Run only this method in {runner.MethodWindowName}. Its actions won’t be recorded.");
        AutomationProperties.SetName(run, "Run method");
        AutomationProperties.SetAutomationId(run, $"RecorderRunMethod_{id:N}");
        actions.Children.Add(run);

        if (active && runner.MethodCapturePaused)
        {
            var resume = runner.AwaitingMethodResume;
            var action = CreateActionButton(resume ? "Resume recording" : "Cancel", id, (_, _) =>
            {
                if (resume) runner.ResumeAfterMethod();
                else runner.CancelMethodRun();
            });
            AutomationProperties.SetAutomationId(action, $"Recorder{(resume ? "Resume" : "Cancel")}Method_{id:N}");
            details.Children.Add(action);
        }
        return details;
    }
}
