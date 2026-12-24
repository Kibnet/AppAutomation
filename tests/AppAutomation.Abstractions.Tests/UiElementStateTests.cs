using AppAutomation.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Abstractions.Tests;

public sealed class UiElementStateTests
{
    [Test]
    public async Task CellPublicationRequiresNonemptyTechnicalKeyParts()
    {
        var cell = UiStateFact.Cell("Table", GridRowSelector.ByCell("Code", ""), "Volume", true, 1);
        await Assert.That(() => Packet(1, cell)).Throws<InvalidOperationException>();
    }

    private static readonly UiControlDefinition Button = new("Save", UiControlType.Button, "Save")
    {
        StateSource = new("Owner", null, ["Save"]),
        ExistenceTargetType = typeof(IButtonControl)
    };

    private static UiStateRequest Request(bool exists = false) =>
        new(null, null, UiOperationTimeoutBudget.Start(5000, "element state"), false) { IsExistence = exists };

    private static readonly UiStateFact Hidden = UiStateFact.Visible("Save", false, UiControlType.Button);

    private static string Packet(long revision, params UiStateFact[] facts) =>
        new UiStateSnapshot("Owner", "one", revision, true, facts).ToElementValue();

    private static UiStateObservation Observe(UiStateRequest request, string payload,
        Func<string>? owner = null, Func<string>? reread = null, bool present = false)
    {
        var first = true;
        return request.Observe<string>(Button, "window",
            (_, id, _, _) => id == "Owner" ? owner?.Invoke() ?? id : present ? id : null,
            _ =>
            {
                if (!first && reread is not null) return reread();
                first = false;
                return payload;
            }, _ => true);
    }

    [Test]
    public async Task PublicationUsesTheWholeKeyWithoutExposingFieldValues()
    {
        var key = GridRowSelector.ByCell("Zone", "sensitive zone").AndCell("Code", "sensitive code");
        var payload = Packet(1, UiStateFact.Cell("Table", key, "Volume", true, 1));
        await Assert.That(payload.Contains("sensitive", StringComparison.Ordinal)).IsFalse();
        await Assert.That(() => UiStateSnapshot.Parse(payload)).Throws<InvalidOperationException>();
        var definition = new UiControlDefinition("Table", UiControlType.Grid, "Table")
        {
            StateSource = new("Owner", null, ["Table"]),
            StateGrid = GridAutomationDefinition.ByAutomationIds("Table", "Table", "Table")
                .WithColumns(GridColumnDefinition.Auto("Code"), GridColumnDefinition.Auto("Zone"), GridColumnDefinition.Auto("Volume"))
                .IdentifyRowsBy("Zone", "Code")
        };
        bool? Read(string zone)
        {
            var selector = GridRowSelector.ByCell("Code", "sensitive code").AndCell("Zone", zone);
            var request = new UiStateRequest("Volume", selector, UiOperationTimeoutBudget.Start(5000, "read-only"), null);
            return request.Observe(definition, "window", static (_, id, _, _) => id, _ => payload, static _ => true).Value;
        }
        await Assert.That(Read("sensitive zone")).IsEqualTo(true);
        await Assert.That(Read("other")).IsNull();
    }

    [Test]
    public async Task ChangedOrStalePublisherCannotProveHiddenOrAbsent()
    {
        foreach (var exists in new[] { false, true })
        {
            var fact = exists ? UiStateFact.Absent("Save", UiControlType.Button) : Hidden;
            var state = Packet(2, fact);
            var reads = 0;
            await Assert.That(Observe(Request(exists), state, owner: () => (++reads).ToString()).Value).IsNull();
            await Assert.That(Observe(Request(exists), state, reread: () => Packet(3)).Value).IsNull();
            await Assert.That(Observe(Request(exists), Packet(1)).Value).IsNull();
            await Assert.That(() => Observe(Request(exists), Packet(1, fact, fact)))
                .Throws<InvalidOperationException>().WithMessageContaining("duplicate");
            await Assert.That(() => Observe(Request(exists), state, present: true))
                .Throws<InvalidOperationException>().WithMessageContaining("conflicts");
            var request = Request(exists);
            await Assert.That(Observe(request, Packet(2)).Value).IsNull();
            await Assert.That(Observe(request, Packet(1, fact)).Value).IsNull();
            await Assert.That(() => Observe(request, state))
                .Throws<InvalidOperationException>().WithMessageContaining("revision");
            await Assert.That(Observe(request, Packet(3, fact)).Value).IsEqualTo(false);
        }
    }
}
