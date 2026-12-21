using AppAutomation.FlaUI.Input;
using FlaUI.Core.AutomationElements;

namespace AppAutomation.FlaUI.Extensions;

public static class TextBoxExtensions
{
    public static void EnterText(this TextBox textBox, string value, int timeoutMs = 5000)
    {
        if (!textBox.WaitUntilEnabled(timeoutMs))
        {
            throw new TimeoutException($"TextBox [{textBox.AutomationId}] is not enabled.");
        }

        BorrowedWindowScope.Send(textBox, () => textBox.Text = string.Empty);
        BorrowedWindowScope.Send(textBox, () => textBox.Text = value);
    }
}
