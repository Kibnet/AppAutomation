using AppAutomation.Abstractions;
using System.Globalization;
using System.Net.Mail;

namespace AppAutomation.Abstractions.Tests;

public sealed class RecordedValueGeneratorTests
{
    [Test]
    public async Task SpinnerPrecisionUsesTheReachableValuesOfASteppedRange()
    {
        var options = RecordedNumberOptions.InRange(999999999999999m, 1000000000000000m, step: 2m);
        await Assert.That(options.FitsSpinnerPrecision()).IsTrue();
        await Assert.That((options with { Step = null }).FitsSpinnerPrecision()).IsFalse();
    }

    [Test]
    [Arguments("organization", 100_000, "ru-RU")]
    [Arguments("phone", 10_000_000, "ru-RU")]
    [Arguments("email", int.MaxValue, "ru-RU")]
    [Arguments("organization", 100_000, "ar-SA")]
    [Arguments("phone", 10_000_000, "ar-SA")]
    [Arguments("email", int.MaxValue, "ar-SA")]
    public async Task StructuredValuesRemainStableValidAndBounded(string format, int maximum, string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var series = RecordedValueGenerator.Start();
            string Create(int ordinal) => format switch
            {
                "organization" => series.CreateOrganizationInn(ordinal),
                "phone" => series.CreateRussianPhoneNumber(ordinal),
                _ => series.CreateEmail(ordinal)
            };
            var values = Enumerable.Range(1, 30).Select(Create).ToArray();
            await Assert.That(values.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(values.Length);
            await Assert.That(Create(1)).IsEqualTo(values[0]);
            await Assert.That(Create(maximum)).IsNotEmpty();
            await Assert.That(() => Create(0)).Throws<ArgumentOutOfRangeException>();
            await Assert.That(() => Create(-1)).Throws<ArgumentOutOfRangeException>();
            if (maximum < int.MaxValue)
                await Assert.That(() => Create(maximum + 1)).Throws<ArgumentOutOfRangeException>();
            foreach (var value in values)
            {
                if (format == "organization")
                {
                    await Assert.That(value).Matches("^[0-9]{10}$");
                    await Assert.That(ValidInn(value)).IsTrue();
                    await Assert.That(ValidInn(value[..^1] + ((value[^1] - '0' + 1) % 10).ToString(CultureInfo.InvariantCulture))).IsFalse();
                }
                else if (format == "phone")
                    await Assert.That(value).Matches("^\\+7999[0-9]{7}$");
                else
                {
                    var email = new MailAddress(value);
                    await Assert.That(email.Host).IsEqualTo("example.ru");
                    await Assert.That(value).Matches("^[a-z0-9]{4}_[a-z0-9]{6}_[1-9][0-9]*@example\\.ru$");
                    await Assert.That(email.User.Length <= 64).IsTrue();
                }
            }
            // Published-format vectors keep the independent verifier honest.
            await Assert.That(ValidInn("7707083893")).IsTrue();
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private static bool ValidInn(string value)
    {
        int Digit(int[] weights) => weights.Select((weight, index) => weight * (value[index] - '0')).Sum() % 11 % 10;
        return value.Length == 10 && value[9] - '0' == Digit([2, 4, 10, 3, 5, 9, 4, 6, 8]);
    }

    [Test]
    public async Task Series_UsesOneRandomIdentifierAndOneBasedOrdinals()
    {
        var series = RecordedValueGenerator.Start();

        var first = series.Create(1);
        var second = series.Create(2);

        await Assert.That(first).Matches("^Recorded_[0-9]{8}_[A-Za-z0-9]{6}_1$");
        await Assert.That(first.Length).IsEqualTo(26);
        await Assert.That(series.Create(1)).IsEqualTo(first);
        await Assert.That(second).IsEqualTo(first[..^1] + "2");
    }

    [Test]
    public async Task Start_CreatesDifferentSeriesForConcurrentInvocations()
    {
        var values = await Task.WhenAll(
            Enumerable.Range(0, 32)
                .Select(_ => Task.Run(() => RecordedValueGenerator.Start().Create(1))));

        await Assert.That(values.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(values.Length);
    }

    [Test]
    public async Task Create_RejectsNonPositiveOrdinal()
    {
        var series = RecordedValueGenerator.Start();

        await Assert.That(() => series.Create(0)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task NumbersRespectDigitCountSignAndScale()
    {
        var series = RecordedValueGenerator.Start();
        var threeDigits = RecordedNumberOptions.ByDigits(3);
        var negative = RecordedNumberOptions.ByDigits(3, 2, RecordedNumberSign.Negative, requireFraction: true);
        foreach (var ordinal in Enumerable.Range(1, 60))
        {
            var integer = series.CreateNumber(ordinal, threeDigits);
            await Assert.That(integer >= 100 && integer <= 999 && integer == decimal.Truncate(integer)).IsTrue();
            var fraction = series.CreateNumber(ordinal, negative);
            await Assert.That(fraction < -100m && fraction >= -999.99m && fraction != decimal.Truncate(fraction)).IsTrue();
            await Assert.That(fraction * 100).IsEqualTo(decimal.Truncate(fraction * 100));
            await Assert.That(series.CreateNumber(ordinal, negative)).IsEqualTo(fraction);
        }

        var signed = RecordedNumberOptions.ByDigits(1, sign: RecordedNumberSign.Either, allowZero: true);
        await Assert.That(Enumerable.Range(1, 19).Select(ordinal => series.CreateNumber(ordinal, signed)))
            .IsEquivalentTo(Enumerable.Range(-9, 19).Select(static n => (decimal)n));
    }

    [Test]
    public async Task NumbersRespectRangeStepAndFractionEvenAcrossZero()
    {
        var series = RecordedValueGenerator.Start();
        var stepped = RecordedNumberOptions.InRange(200m, 351m, step: 5);
        await Assert.That(Enumerable.Range(1, 31).Select(ordinal => series.CreateNumber(ordinal, stepped)))
            .IsEquivalentTo(Enumerable.Range(0, 31).Select(static count => 200m + 5m * count));

        var fractional = RecordedNumberOptions.InRange(-1.4m, 2m, 1, step: 0.2m, requireFraction: true);
        var expected = new[] { -1.4m, -1.2m, -0.8m, -0.6m, -0.4m, -0.2m, 0.2m, 0.4m, 0.6m, 0.8m, 1.2m, 1.4m, 1.6m, 1.8m };
        await Assert.That(Enumerable.Range(1, expected.Length).Select(ordinal => series.CreateNumber(ordinal, fractional)))
            .IsEquivalentTo(expected);

        var withoutZero = RecordedNumberOptions.InRange(-1m, 1m, allowZero: false);
        await Assert.That(Enumerable.Range(1, 2).Select(ordinal => series.CreateNumber(ordinal, withoutZero)))
            .IsEquivalentTo(new[] { -1m, 1m });
    }

    [Test]
    public async Task NumbersKeepExactFixedAndWideValuesAndRejectEmptyDomains()
    {
        var series = RecordedValueGenerator.Start();
        foreach (var (value, fractionDigits) in new[] { (0m, 0), (250m, 0), (0.05m, 2), (9999999999999999999999999999m, 0), (0.000000000000000000000000001m, 27) })
        {
            await Assert.That(series.CreateNumber(int.MaxValue,
                RecordedNumberOptions.InRange(value, value, fractionDigits))).IsEqualTo(value);
        }

        var wide = series.CreateNumber(1, RecordedNumberOptions.ByDigits(1, 27, RecordedNumberSign.Either));
        await Assert.That(wide is > -10m and < 10m and not 0m).IsTrue();

        foreach (var invalid in new[]
        {
            RecordedNumberOptions.ByDigits(28, 1), RecordedNumberOptions.ByDigits(1, requireFraction: true),
            RecordedNumberOptions.InRange(2m, 1m), RecordedNumberOptions.InRange(0m, 0m, allowZero: false),
            RecordedNumberOptions.InRange(0m, 5m, 2, step: 1m, requireFraction: true),
            RecordedNumberOptions.InRange(0m, 1m, 2, step: 0.001m), RecordedNumberOptions.InRange(0.001m, 1m, 2),
            RecordedNumberOptions.InRange(0m, 1m, step: 0m), RecordedNumberOptions.InRange(0m, decimal.MaxValue),
        })
            await Assert.That(() => series.CreateNumber(1, invalid)).Throws<ArgumentException>();

        await Assert.That(() => series.CreateNumber(0, RecordedNumberOptions.ByDigits(1))).Throws<ArgumentOutOfRangeException>();
    }
}
