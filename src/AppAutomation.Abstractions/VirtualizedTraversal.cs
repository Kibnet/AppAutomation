namespace AppAutomation.Abstractions;

// All distances are fractions of the scroll extent, not pixels or row numbers.
internal readonly record struct VirtualizedPosition(double Offset, double View)
{
    internal double End => Offset + View;
    internal void Validate()
    {
        if (!double.IsFinite(Offset) || !double.IsFinite(View) || Offset < 0 || View is <= 0 or > 1 || End > 1.000001)
            throw new InvalidOperationException("The scroll viewer did not expose a valid viewport.");
    }
}

internal readonly record struct VirtualizedHit(VirtualizedPosition Position, double Top, double Bottom)
{
    // Match the same occurrence across overlapping viewports. A recycled peer is not an identity.
    internal bool Overlaps(VirtualizedHit other) =>
        Math.Min(Bottom, other.Bottom) > Math.Max(Top, other.Top);
}

internal readonly record struct VirtualizedFrame<T>(VirtualizedPosition Position, T? Element, VirtualizedHit Hit)
    where T : class;

internal static class VirtualizedTraversal
{
    internal static UiControlResolutionException Duplicate(string id) =>
        new(UiControlResolutionFailure.Ambiguous, $"Multiple occurrences of '{id}' in the same viewport.");

    internal static T One<T>(IEnumerable<T> elements, string kind, string id)
    {
        using var e = elements.GetEnumerator();
        if (!e.MoveNext())
            throw new InvalidOperationException($"The virtualized search {kind} '{id}' was not found.");
        var element = e.Current;
        if (e.MoveNext())
            throw new UiControlResolutionException(UiControlResolutionFailure.Ambiguous,
                $"Ambiguous {kind} '{id}' in virtualized search.");
        return element;
    }

    internal static T Find<T>(UiControlDefinition definition, Func<VirtualizedFrame<T>> read,
        Action<double> move) where T : class
    {
        var lookup = definition.Lookup!;
        var description = $"'{definition.LocatorValue}' in '{definition.VirtualizedSearch!.ScrollId}'";
        var frame = Read();
        if (lookup.ObserveOnly)
        {
            if (frame.Element is null)
                throw new UiControlResolutionException(UiControlResolutionFailure.NotFound,
                    $"Virtualized target {description} was not found in the current viewport.");
            lookup.Confirm(frame.Hit);
            return frame.Element;
        }
        if (lookup.Hit is { } known)
        {
            if (frame.Element is null || frame.Position != known.Position || !frame.Hit.Overlaps(known))
                throw new InvalidOperationException($"Virtualized target {description} changed during the operation.");
            lookup.Confirm(frame.Hit);
            return frame.Element;
        }

        // A hit in the caller's initial viewport is evidence, even when scrolling back to
        // the start causes that container to be recycled before we see it a second time.
        VirtualizedHit? found = frame.Element is null ? null : frame.Hit;
        if (frame.Position.Offset > 0)
            frame = MoveTo(0);

        while (true)
        {
            if (frame.Element is not null)
            {
                if (found is { } existing && !frame.Hit.Overlaps(existing))
                    throw new UiControlResolutionException(UiControlResolutionFailure.Ambiguous,
                        $"Multiple occurrences of {description} in different viewports.");
                if (found is null || Margin(frame.Hit) > Margin(found.Value))
                    found = frame.Hit;
            }

            else if (found is { } prior && prior.Top >= frame.Position.Offset && prior.Bottom <= frame.Position.End)
                throw new InvalidOperationException($"Virtualized target {description} disappeared during traversal.");

            var position = frame.Position;
            if (position.End >= 1 - 1e-8)
                break;
            var next = MoveTo(Math.Min(position.Offset + position.View / 2, 1 - position.View));
            if (next.Position.Offset <= position.Offset || next.Position.Offset >= position.End)
                throw new InvalidOperationException($"No continuous scroll progress while looking for {description}.");
            frame = next;
        }

        if (found is not { } target)
            throw new UiControlResolutionException(UiControlResolutionFailure.NotFound,
                $"No exact AutomationId {description} after a complete traversal.");
        if (frame.Position != target.Position)
            frame = MoveTo(target.Position.Offset);
        if (frame.Element is null || !frame.Hit.Overlaps(target))
            throw new InvalidOperationException($"Could not revalidate virtualized target {description}.");
        lookup.Confirm(frame.Hit);
        return frame.Element;

        VirtualizedFrame<T> Read()
        {
            _ = lookup.Budget.Remaining;
            var result = read();
            result.Position.Validate();
            _ = lookup.Budget.Remaining;
            return result;
        }

        VirtualizedFrame<T> MoveTo(double offset)
        {
            _ = lookup.Budget.Remaining;
            move(offset);
            var result = Read();
            if (Math.Abs(result.Position.View - frame.Position.View) > 1e-6
                || offset == 0 && result.Position.Offset != 0)
                throw new InvalidOperationException($"The scroll range changed or could not be reached for {description}.");
            return result;
        }

        static double Margin(VirtualizedHit hit) =>
            Math.Min(hit.Top - hit.Position.Offset, hit.Position.End - hit.Bottom);
    }
}
