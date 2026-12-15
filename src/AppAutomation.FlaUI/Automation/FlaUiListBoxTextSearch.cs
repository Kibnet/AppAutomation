using AppAutomation.Abstractions;

namespace AppAutomation.FlaUI.Automation;

internal static class FlaUiListBoxTextSearch
{
    internal static bool Contains(Func<bool> matchesAtCurrentPosition,
        Func<FlaUiMultiSelectScroll?> resolveScroll, Action check)
    {
        if (Probe()) return true;
        if (resolveScroll() is not { } scroll) return false;

        var position = scroll.ReadPosition();
        var start = position;
        var remainingSteps = FlaUiMultiSelectScroll.MaxScrollSteps;
        return Scan(forward: true) || !scroll.At(start, scroll.Minimum) && Scan(forward: false);

        bool Probe()
        {
            check();
            var matches = matchesAtCurrentPosition();
            check();
            return matches;
        }

        bool Scan(bool forward)
        {
            var boundary = forward ? scroll.Maximum : scroll.Minimum;
            while (!scroll.At(position, boundary))
            {
                check();
                if (remainingSteps-- <= 0 || !scroll.TryStep(position, forward, out position))
                    throw new UiControlResolutionException(UiControlResolutionFailure.Detached,
                        "Could not read the full list scroll range in the current check.");
                if (Probe()) return true;
            }
            return false;
        }
    }
}
