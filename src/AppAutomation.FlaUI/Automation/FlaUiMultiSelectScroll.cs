using System.Runtime.InteropServices;
using AppAutomation.FlaUI.Input;
using FlaUI.Core.Definitions;

namespace AppAutomation.FlaUI.Automation;

internal sealed class FlaUiMultiSelectScroll(
    Func<double> readPosition, double minimum, double maximum, double tolerance, double step,
    double pixelsPerUnit, Action<double> setPosition, Action<ScrollAmount>? scroll = null, Action? check = null)
{
    internal const int RealizationAttempts = 4;
    internal const int RealizationDelayMs = 50;
    internal const int MaxScrollSteps = 512;
    private const double FastTraversalScale = 0.8 / 0.5;

    private bool _canSetPosition = true;
    private bool _useAbsoluteSteps = step > 0;
    private bool _useSmallIncrements = true;
    private string? _operation;
    private double? _requested, _read;
    private Exception? _providerError;

    internal double Minimum => minimum;
    internal double Maximum => maximum;
    internal double InitialTraversalIncrement => pixelsPerUnit > 0 ? step * FastTraversalScale : step;
    internal bool UsesRangeValue => scroll is null;

    internal double ReadPosition()
    {
        check?.Invoke();
        var position = readPosition();
        _read = position;
        return double.IsFinite(position) && position >= minimum - tolerance && position <= maximum + tolerance
            ? position
            : throw new InvalidOperationException("Multi-select scrollbar did not report a valid position.");
    }

    internal bool At(double first, double second) => Math.Abs(first - second) <= tolerance;
    internal bool IsAt(double position) => At(ReadPosition(), position);
    internal double? GetExpectedShift(double from, double to) =>
        pixelsPerUnit > 0 ? Math.Abs(to - from) * pixelsPerUnit : null;

    internal bool TryStep(double from, bool forward, out double position, double? increment = null, bool isProbe = false)
    {
        if (_useAbsoluteSteps)
        {
            var distance = increment ?? step;
            var boundary = forward ? maximum : minimum;
            // Avoid a final fractional-pixel step that could leave the same realized rows.
            var target = pixelsPerUnit > 0 && Math.Abs(boundary - from) <= distance * 1.1
                ? boundary : Math.Clamp(from + (forward ? distance : -distance), minimum, maximum);
            if (TrySetPosition(target, isProbe) && WaitForPosition(p => Past(p, from, forward), out position))
                return true;
            if (scroll is not null)
                _useAbsoluteSteps = false;
        }

        position = from;
        if (scroll is null)
            return false;

        if (_useSmallIncrements)
        {
            var amount = forward ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement;
            if (TryScroll(() => scroll(amount), amount.ToString()) && WaitForPosition(p => Past(p, from, forward), out position))
                return true;
            _useSmallIncrements = false;
        }

        var page = forward ? ScrollAmount.LargeIncrement : ScrollAmount.LargeDecrement;
        return TryScroll(() => scroll(page), page.ToString()) && WaitForPosition(p => Past(p, from, forward), out position);
    }

    internal bool TryShorterStep(double from, double attempted, bool forward, out double position)
    {
        position = from;
        // Retry the original increment before spending the remaining attempts on smaller steps.
        var distance = Math.Abs(attempted - from);
        var shorter = distance > step + tolerance && step > 0
            ? step : distance / 2;
        return TrySetPosition(from + (forward ? shorter : -shorter))
            && WaitForPosition(p => Past(p, from, forward) && Past(attempted, p, forward), out position);
    }

    internal void MoveTo(double target, ref int remainingSteps)
    {
        if (IsAt(target) || TrySetPosition(target) && WaitForPosition(p => At(p, target), out _))
            return;
        if (Follow(target, ref remainingSteps))
            return;

        // Quantized providers can miss a target when approaching it from the bottom.
        // Replaying the forward path is a fallback, with one budget shared by all changes.
        if ((TrySetPosition(minimum) && WaitForPosition(p => At(p, minimum), out _)
             || Follow(minimum, ref remainingSteps)) && Follow(target, ref remainingSteps))
            return;

        throw new InvalidOperationException("Multi-select items could not return to an observed viewport.");
    }

    internal InvalidOperationException TraversalFailure(int stepNumber, double boundary, double from,
        string? reason = null, Exception? exception = null, bool attempted = true)
    {
        var mode = UsesRangeValue ? "RangeValue" : "ScrollPattern";
        exception ??= attempted ? _providerError : null;
        reason ??= exception is null ? "no scroll progress" : "UIA scroll operation failed";
        var operation = attempted ? _operation ?? "<none>" : "<none>";
        var requested = attempted && _requested is { } target ? FormattableString.Invariant($"{target:R}") : "<none>";
        var read = attempted ? _read : from;
        var observed = read is { } position ? FormattableString.Invariant($"{position:R}") : "<unread>";
        return new InvalidOperationException(
            FormattableString.Invariant($"Popup item traversal failed: {reason}; mode={mode}; step={stepNumber}; boundary={boundary:R}; from={from:R}; requested={requested}; read={observed}; operation={operation}."),
            exception);
    }

    internal static bool IsProviderFailure(Exception exception) =>
        (exception is COMException or System.NotSupportedException
            or global::FlaUI.Core.Exceptions.NotSupportedException or NotImplementedException
            or InvalidOperationException or ArgumentException)
        && !DesktopPointer.IsTerminalFailure(exception);

    private bool Follow(double target, ref int remainingSteps)
    {
        var position = ReadPosition();
        var forward = position < target;
        while (!At(position, target))
        {
            if (remainingSteps <= 0 || Past(position, target, forward))
                return false;
            remainingSteps--;
            if (!TryStep(position, forward, out position))
                return false;
        }

        return true;
    }

    private bool Past(double position, double reference, bool forward) =>
        (forward ? position - reference : reference - position) > tolerance;

    private bool TrySetPosition(double position, bool isProbe = false)
    {
        if (!_canSetPosition)
            return false;

        var success = TryScroll(() => setPosition(position), UsesRangeValue ? "SetValue" : "SetScrollPercent", position);
        // A failed reopen probe must not block recovery with a shorter step.
        if (!success && !isProbe)
            _canSetPosition = false;
        return success;
    }

    private bool WaitForPosition(Func<double, bool> isReady, out double position)
    {
        for (var attempt = 0; attempt < RealizationAttempts; attempt++)
        {
            if (attempt > 0)
                Thread.Sleep(RealizationDelayMs);
            position = ReadPosition();
            if (isReady(position))
                return true;
        }

        position = default;
        return false;
    }

    private bool TryScroll(Action action, string operation, double? requested = null)
    {
        check?.Invoke();
        _operation = operation;
        _requested = requested;
        _read = null;
        _providerError = null;
        try
        {
            action();
            return true;
        }
        catch (Exception exception) when (IsProviderFailure(exception))
        {
            _providerError = exception;
            return false;
        }
    }
}
