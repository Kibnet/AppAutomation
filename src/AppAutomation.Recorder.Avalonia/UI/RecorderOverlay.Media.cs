using Avalonia.Controls;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed partial class RecorderOverlay
{
    private StackPanel? _mediaPanel;
    private Button? _mediaScreenshotButton;
    private Button? _mediaVideoButton;
    private Button? _mediaOpenFolderButton;
    private TextBlock? _mediaStatus;

    private void InitializeMediaControls()
    {
        _mediaPanel = this.FindControl<StackPanel>("RecorderMediaPanel");
        _mediaScreenshotButton = this.FindControl<Button>("MediaScreenshotButton");
        _mediaVideoButton = this.FindControl<Button>("MediaVideoButton");
        _mediaOpenFolderButton = this.FindControl<Button>("MediaOpenFolderButton");
        _mediaStatus = this.FindControl<TextBlock>("MediaStatusText");

        if (_mediaScreenshotButton is not null)
            _mediaScreenshotButton.Click += async (_, _) =>
            {
                if (_session is RecorderSession recorder)
                    await recorder.CaptureMediaScreenshotAsync();
            };
        if (_mediaVideoButton is not null)
            _mediaVideoButton.Click += async (_, _) =>
            {
                if (_session is RecorderSession recorder)
                    await recorder.ToggleMediaVideoAsync();
            };
        if (_mediaOpenFolderButton is not null)
            _mediaOpenFolderButton.Click += (_, _) => (_session as RecorderSession)?.OpenMediaFolder();
    }

    private void RefreshMediaControls()
    {
        var recorder = _session as RecorderSession;
        if (_mediaPanel is not null)
            _mediaPanel.IsVisible = recorder?.IsMediaSupported == true;
        if (_mediaScreenshotButton is not null)
            _mediaScreenshotButton.IsEnabled = recorder?.CanCaptureScreenshot == true;
        if (_mediaVideoButton is not null)
        {
            _mediaVideoButton.IsEnabled = recorder?.CanToggleMediaVideo == true;
            _mediaVideoButton.Content = recorder?.IsMediaVideoRecording == true ? "Stop video" : "Record video";
        }
        if (_mediaOpenFolderButton is not null)
            _mediaOpenFolderButton.IsEnabled = recorder?.MediaDirectory is not null;
        if (_mediaStatus is not null)
        {
            _mediaStatus.Text = recorder?.MediaStatus;
            _mediaStatus.IsVisible = !string.IsNullOrEmpty(recorder?.MediaStatus);
        }
    }
}
