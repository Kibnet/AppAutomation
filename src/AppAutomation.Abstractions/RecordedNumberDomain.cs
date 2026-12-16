using System.Numerics;

namespace AppAutomation.Abstractions;

// Each progression is indexed after excluding zero or a periodic set of whole numbers.
// Neither counting nor selecting a value depends on how wide the user's range is.
internal sealed class RecordedNumberDomain(decimal scale, IReadOnlyList<RecordedNumberDomain.Progression> progressions)
{
    internal BigInteger Count { get; } = progressions.Aggregate(BigInteger.Zero, static (count, part) => count + part.Count);

    internal decimal At(BigInteger index)
    {
        foreach (var progression in progressions)
        {
            if (index < progression.Count) return (decimal)progression.At(index) / scale;
            index -= progression.Count;
        }
        throw new ArgumentOutOfRangeException(nameof(index));
    }

    internal static RecordedNumberDomain Create(RecordedNumberOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        const int maxDigits = 28;
        if (options.FractionDigits is < 0 or >= maxDigits)
            throw new ArgumentException("Choose between 0 and 27 decimal places.", nameof(options));
        if (options.RequireFraction && options.FractionDigits == 0)
            throw new ArgumentException("A nonzero fractional part requires at least one decimal place.", nameof(options));

        var scale = BigInteger.Pow(10, options.FractionDigits);
        var parts = new List<Progression>(3);
        if (options.IntegerDigits is { } digits)
        {
            if (digits < 1 || digits > maxDigits - options.FractionDigits)
                throw new ArgumentException("Choose at least one integer digit and no more than 28 digits in total.", nameof(options));
            if (!Enum.IsDefined(options.Sign) || options.Minimum is not null || options.Maximum is not null || options.Step is not null)
                throw new ArgumentException("Digit count cannot be combined with range bounds or a step.", nameof(options));

            var minimum = digits == 1 ? BigInteger.One : BigInteger.Pow(10, digits - 1) * scale;
            var maximum = BigInteger.Pow(10, digits) * scale - 1;
            if (options.Sign is RecordedNumberSign.Negative or RecordedNumberSign.Either)
                Add(-maximum, -minimum, BigInteger.One);
            if (digits == 1 && options.AllowZero && !options.RequireFraction)
                Add(BigInteger.Zero, BigInteger.Zero, BigInteger.One);
            if (options.Sign is RecordedNumberSign.Positive or RecordedNumberSign.Either)
                Add(minimum, maximum, BigInteger.One);
        }
        else
        {
            if (options.Minimum is not { } minimum || options.Maximum is not { } maximum || minimum > maximum)
                throw new ArgumentException("Specify inclusive bounds with the minimum no greater than the maximum.", nameof(options));
            if (options.Step is <= 0m)
                throw new ArgumentException("The step must be positive.", nameof(options));

            var exclusive = PowerOfTen(maxDigits - options.FractionDigits);
            Add(ToUnits(minimum), ToUnits(maximum), options.Step is { } step ? ToUnits(step) : BigInteger.One);

            BigInteger ToUnits(decimal value)
            {
                if (value <= -exclusive || value >= exclusive)
                    throw new ArgumentException("Bounds and step cannot exceed 28 digits including decimal places.", nameof(options));
                var units = value * (decimal)scale;
                if (units != decimal.Truncate(units))
                    throw new ArgumentException("Bounds and step must fit the selected number of decimal places.", nameof(options));
                return (BigInteger)units;
            }
        }

        var domain = new RecordedNumberDomain((decimal)scale, parts);
        return domain.Count > 0 ? domain : throw new ArgumentException("No numbers satisfy these settings.", nameof(options));

        void Add(BigInteger minimum, BigInteger maximum, BigInteger step) =>
            parts.Add(Progression.Create(minimum, maximum, step, scale, options.RequireFraction, options.AllowZero));
    }

    internal static decimal PowerOfTen(int digits) => (decimal)BigInteger.Pow(10, digits);

    internal readonly record struct Progression(
        BigInteger Start, BigInteger Step, BigInteger Count, BigInteger FirstExcluded, BigInteger ExclusionPeriod)
    {
        internal BigInteger At(BigInteger rank)
        {
            if (rank >= FirstExcluded)
            {
                var after = rank - FirstExcluded;
                rank += 1 + after / (ExclusionPeriod - 1);
            }
            return Start + rank * Step;
        }

        internal static Progression Create(BigInteger start, BigInteger end, BigInteger step, BigInteger scale,
            bool requireFraction, bool allowZero)
        {
            var count = (end - start) / step + 1;
            var first = count;
            var period = count;
            if (requireFraction)
            {
                // Excluded indices solve start + index * step == 0 (mod scale).
                var gcd = BigInteger.GreatestCommonDivisor(step, scale);
                if (start % gcd == 0)
                {
                    period = scale / gcd;
                    first = period.IsOne ? BigInteger.Zero : Mod(-start / gcd * Inverse(step / gcd, period), period);
                }
            }
            else if (!allowZero && start <= 0 && end >= 0 && start % step == 0)
            {
                first = -start / step;
            }

            var excluded = first < count ? 1 + (count - 1 - first) / period : BigInteger.Zero;
            return new(start, step, count - excluded, first, period);
        }

        private static BigInteger Inverse(BigInteger value, BigInteger modulus)
        {
            var (previous, current) = (modulus, value % modulus);
            var (previousCoefficient, coefficient) = (BigInteger.Zero, BigInteger.One);
            while (!current.IsZero)
            {
                var quotient = previous / current;
                (previous, current) = (current, previous - quotient * current);
                (previousCoefficient, coefficient) = (coefficient, previousCoefficient - quotient * coefficient);
            }
            return previousCoefficient;
        }

        private static BigInteger Mod(BigInteger value, BigInteger modulus)
        {
            var remainder = value % modulus;
            return remainder.Sign < 0 ? remainder + modulus : remainder;
        }
    }
}
