using Content.IntegrationTests.Fixtures;
using Content.Server._RedStar.Beekeeping.Components;
using Content.Server._RedStar.Beekeeping.Data;
using Content.Server._RedStar.Beekeeping.Systems;
using Content.Server.Atmos.EntitySystems;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Data;
using Content.Shared.Atmos;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Spawners;

namespace Content.IntegrationTests.Tests._RedStar.Beekeeping;

public sealed class BeePauseTest : GameTest
{
    [Test]
    public async Task ResumingPreservesColonyTimeAndSourceMemory()
    {
        var map = await Pair.CreateTestMap();
        var maps = Server.System<SharedMapSystem>();
        await Server.WaitPost(() =>
        {
            var mixture = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
            mixture.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
            mixture.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            Server.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, mixture);
        });
        await RunTicksSync(20);

        BeehiveComponent hive = default!;
        BeehiveSource source = default!;
        MeatBeehiveComponent meat = default!;
        TimeSpan started = default;
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var uid = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            hive = entities.GetComponent<BeehiveComponent>(uid);
            var slots = Server.System<ItemSlotsSystem>();
            foreach (var slot in hive.FrameSlots)
                Assert.That(slots.TryInsert(uid, slot, entities.SpawnAttachedTo("BeeFrame", map.GridCoords), null));
            Assert.That(slots.TryInsert(uid, hive.QueenSlot, entities.SpawnAttachedTo("BeeQueen", map.GridCoords), null));
            var air = Server.System<AtmosphereSystem>().GetTileMixture(uid)!;
            air.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
            air.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            air.Temperature = Atmospherics.T20C;

            started = Server.Timing.CurTime;
            hive.Bees = 4;
            hive.Nectar = hive.MaxNectar;
            hive.ScoutState = BeeScoutState.Lost;
            hive.ScoutReplaceAt = started + TimeSpan.FromSeconds(4);
            hive.NextLay = started + TimeSpan.FromSeconds(4);
            hive.HasEgg = true;
            hive.EggDiesAt = started + TimeSpan.FromSeconds(8);
            source = new BeehiveSource(uid, started) { NextVisit = started + TimeSpan.FromSeconds(4), BiteWindowStart = started };
            hive.KnownSources.Add(source);
            hive.PendingForagers.Add((uid, started + TimeSpan.FromSeconds(4)));
            hive.RestingWorkers.Add(started + TimeSpan.FromSeconds(4));

            var meatHive = entities.SpawnAttachedTo("WildBeehive", map.GridCoords);
            var meatSystem = Server.System<MeatBeehiveSystem>();
            meatSystem.SetDiet((meatHive, entities.GetComponent<BeehiveComponent>(meatHive)), BeehiveDiet.Meat);
            meat = meatSystem.MeatOf(meatHive);
            meat.RageUntil = started + TimeSpan.FromSeconds(6);
            meat.Attackers[uid] = (started + TimeSpan.FromSeconds(6), 2);
            maps.SetPaused(map.MapUid, true);
        });

        await RunSeconds(12);
        await Server.WaitAssertion(() =>
        {
            Assert.That(hive.Bees, Is.EqualTo(4));
            Assert.That(hive.CombProgress, Is.Zero);
            Assert.That(hive.HasEgg, Is.True);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Lost));
            maps.SetPaused(map.MapUid, false);

            var resumed = Server.Timing.CurTime;
            Assert.Multiple(() =>
            {
                Assert.That(source.LastSeen, Is.EqualTo(resumed));
                Assert.That(source.BiteWindowStart, Is.EqualTo(resumed));
                Assert.That(source.NextVisit - resumed, Is.EqualTo(TimeSpan.FromSeconds(4)));
                Assert.That(hive.PendingForagers[0].At - resumed, Is.EqualTo(TimeSpan.FromSeconds(4)));
                Assert.That(hive.RestingWorkers[0] - resumed, Is.EqualTo(TimeSpan.FromSeconds(4)));
                Assert.That(hive.NextScoutTrip, Is.EqualTo(TimeSpan.Zero));
                Assert.That(hive.NextLay - resumed, Is.EqualTo(TimeSpan.FromSeconds(4)));
                Assert.That(hive.EggDiesAt - resumed, Is.EqualTo(TimeSpan.FromSeconds(8)));
                Assert.That(meat.RageUntil - resumed, Is.EqualTo(TimeSpan.FromSeconds(6)));
                Assert.That(meat.Attackers.Values, Is.EquivalentTo(new[] { (resumed + TimeSpan.FromSeconds(6), 2) }));
            });
        });

        await RunSeconds(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(hive.Bees, Is.EqualTo(4));
            Assert.That(hive.HasEgg, Is.True);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Lost));
        });

        await RunSeconds(3);
        await Server.WaitAssertion(() =>
        {
            Assert.That(hive.Bees, Is.EqualTo(5));
            Assert.That(hive.HasEgg, Is.True);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Home));
        });

        await RunSeconds(4);
        await Server.WaitAssertion(() =>
        {
            Assert.That(hive.HasEgg, Is.False);
            Assert.That(Server.EntMan.EntityQueryEnumerator<BeeSwarmComponent>().MoveNext(out _, out _), Is.True);
        });
    }

    [Test]
    public async Task QueenLifetimeAndFlightStepWaitForActiveTicks()
    {
        var map = await Pair.CreateTestMap();
        var maps = Server.System<SharedMapSystem>();
        var errands = Server.System<BeeErrandSystem>();
        EntityUid queen = default;
        EntityUid bee = default;
        BeeQueenComponent queenComp = default!;
        TimeSpan queenRemaining = default;
        TimeSpan flightRemaining = default;
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            queen = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            var holder = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            Assert.That(Server.System<SharedHandsSystem>().TryPickupAnyHand(holder, queen, checkActionBlocker: false));
            queenComp = entities.GetComponent<BeeQueenComponent>(queen);
            entities.GetComponent<TimedDespawnComponent>(queen).Lifetime = 2;
            queenRemaining = queenComp.DiesAt!.Value - Server.Timing.CurTime;

            bee = entities.SpawnAttachedTo("BeePollinator", map.GridCoords);
            errands.SendHome(bee, hive);
            Server.System<NPCSystem>().SleepNPC(bee);
            errands.StartAct(bee);
            var errand = entities.GetComponent<BeeErrandComponent>(bee);
            Assert.That(errand.Act, Is.EqualTo(BeeErrandAct.Enter));
            flightRemaining = errand.ActStepEnd - Server.Timing.CurTime;
            var solutions = Server.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(queen, queenComp.Solution, out var solution, out _), Is.True);
            Assert.That(solutions.TryAddReagent(solution!.Value, queenComp.Jelly, 1, out _), Is.True);
            maps.SetPaused(map.MapUid, true);
        });

        await RunSeconds(5);
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            Assert.That(entities.EntityExists(queen));
            Assert.That(queenComp.JellyProgress, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(entities.GetComponent<TimedDespawnComponent>(queen).Lifetime, Is.EqualTo(2));
            Assert.That(errands.UpdateAct(bee), Is.EqualTo(HTNOperatorStatus.Continuing));
            maps.SetPaused(map.MapUid, false);
            var now = Server.Timing.CurTime;
            Assert.That(queenComp.DiesAt!.Value - now, Is.EqualTo(queenRemaining));
            Assert.That(entities.GetComponent<BeeErrandComponent>(bee).ActStepEnd - now, Is.EqualTo(flightRemaining));
        });

        await RunSeconds(1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Server.EntMan.EntityExists(queen));
            Assert.That(queenComp.JellyProgress, Is.EqualTo(FixedPoint2.New(1)));
            Assert.That(errands.UpdateAct(bee), Is.EqualTo(HTNOperatorStatus.Finished));
            Assert.That(Server.EntMan.IsQueuedForDeletion(bee));
        });
        await RunSeconds(2);
        await Server.WaitAssertion(() => Assert.That(Server.EntMan.Deleted(queen)));
    }
}
