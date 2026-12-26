using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.UI;
using Content.Shared.Containers.ItemSlots;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._RedStar.Beekeeping;

public sealed class ApiaryAnalyzerUiTest : InteractionTest
{
    [Test]
    public async Task ScanRefreshesChangedFrameAndStopsOnDrop()
    {
        await SpawnTarget("Beehive");
        var hive = STarget!.Value;
        EntityUid frame = default;
        await Server.WaitAssertion(() =>
        {
            frame = SEntMan.SpawnNextToOrDrop("BeeFrame", hive);
            var component = SEntMan.GetComponent<BeehiveComponent>(hive);
            Assert.That(Server.System<ItemSlotsSystem>().TryInsert(hive, component.FrameSlots[0], frame, null));
        });

        await InteractUsing("ApiaryAnalyzer");
        await RunSeconds(2);
        var scanner = HandSys.GetActiveItem((SPlayer, Hands))!.Value;
        var key = ApiaryAnalyzerUiKey.Key;
        var clientScanner = ToClient(FromServer(scanner));
        ApiaryAnalyzerState? initial = null;
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.IsUiOpen(scanner, key), Is.True);
            Assert.That(SUiSys.TryGetUiState<ApiaryAnalyzerState>(scanner, key, out initial), Is.True);
            Assert.That(initial!.Frames, Has.Count.EqualTo(1));
        });

        await RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.TryGetUiState<ApiaryAnalyzerState>(scanner, key, out var unchanged), Is.True);
            Assert.That(unchanged, Is.SameAs(initial), "an unchanged snapshot should not be replaced");
            SEntMan.GetComponent<BeeFrameComponent>(frame).Combs = 1;
        });

        await RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.TryGetUiState<ApiaryAnalyzerState>(scanner, key, out var changed), Is.True);
            Assert.That(changed, Is.Not.SameAs(initial));
            Assert.That(changed!.Frames[0].Combs, Is.EqualTo(1));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<ApiaryAnalyzerState>(clientScanner, key, out var received), Is.True);
            Assert.That(received!.Frames[0].Combs, Is.EqualTo(1));
        });

        await Drop();
        await RunSeconds(2);
        await Server.WaitAssertion(() => Assert.That(SUiSys.IsUiOpen(scanner, key), Is.False));
    }
}
