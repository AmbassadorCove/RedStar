#nullable enable
using System.Collections.Generic;
using Content.IntegrationTests.Fixtures;
using Content.Server._RedStar.Beekeeping.Components;
using Content.Server._RedStar.Beekeeping.Data;
using Content.Server._RedStar.Beekeeping.Events;
using Content.Server._RedStar.Beekeeping.Systems;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Data;
using Content.Shared._RedStar.Beekeeping.Events;
using Content.Shared.DoAfter;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Spawners;
using Content.Shared.Atmos;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.CCVar;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._RedStar.Beekeeping;

/// <summary>
/// A visible forager is an NPC on an errand: it flies to the tray by itself, visits it and comes home, and the colony
/// keeps its bee. A forager that is killed on the way is a bee the colony loses. Caught by hand it is the same bee,
/// counted outside its hive, and let go it flies back in.
/// </summary>
[TestOf(typeof(BeeErrandSystem))]
public sealed class BeeErrandTest : GameTest
{
    private EntityUid _hive;
    private EntityUid _tray;
    private bool? _previousPathfinding;

    [TearDown]
    public async Task RestorePathfinding()
    {
        if (_previousPathfinding is not { } previous)
            return;

        _previousPathfinding = null;
        var server = Server;
        await server.WaitPost(() => server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.PathfindingEnabled, previous));
    }

    private async Task Build(TestMapData map)
    {
        var server = Server;
        await server.WaitPost(() =>
        {
            var config = server.ResolveDependency<IConfigurationManager>();
            _previousPathfinding = config.GetCVar(CCVars.PathfindingEnabled);
            config.SetCVar(CCVars.PathfindingEnabled, true);

            // Breathable air: bees do not fly into vacuum.
            var air = new GasMixture(Atmospherics.CellVolume)
            {
                Temperature = Atmospherics.T20C,
            };
            air.AdjustMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
            air.AdjustMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            server.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, air);

            var mapSystem = server.System<SharedMapSystem>();
            for (var x = 0; x <= 5; x++)
            {
                for (var y = -1; y <= 1; y++)
                {
                    mapSystem.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            _hive = server.EntMan.SpawnEntity("Beehive", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            _tray = server.EntMan.SpawnEntity("HydroponicsTrayEmpty", new EntityCoordinates(map.Grid, 5.5f, 0.5f));
            server.EntMan.GetComponent<BeehiveComponent>(_hive).Bees = 5;
        });
        await RunTicksSync(10);
    }

    [Test]
    public async Task ScoutPrefersTheNearestUnknownLivingTray()
    {
        var map = await Pair.CreateTestMap();
        await Build(map);
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var near = entities.SpawnEntity("HydroponicsTrayEmpty", new EntityCoordinates(map.Grid, 2.5f, 1.5f));
            var trays = Server.System<PlantTraySystem>();
            foreach (var tray in new[] { near, _tray })
            {
                var coords = entities.GetComponent<TransformComponent>(tray).Coordinates;
                trays.PlantingPlantInTray(tray, entities.SpawnEntity("WheatPlants", coords));
            }

            var scout = Server.System<BeeScoutSystem>();
            var hive = new Entity<BeehiveComponent>(_hive, entities.GetComponent<BeehiveComponent>(_hive));
            var found = new List<EntityUid>();
            scout.FindNewTrays(hive, 1, found);
            Assert.That(found, Is.EqualTo(new[] { near }));
            scout.AddSource(hive, near, Server.Timing.CurTime);
            scout.FindNewTrays(hive, 1, found);
            Assert.That(found, Is.EqualTo(new[] { _tray }));
            scout.FindNewTrays(hive, 0, found);
            Assert.That(found, Is.Empty);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task VisitsUseTargetAirAndDoNotDependOnObservers(bool watched)
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            if (watched)
            {
                var observer = entities.SpawnAttachedTo("MobHuman", position.Coordinates);
                Server.PlayerMan.SetAttachedEntity(Pair.Player!, observer);
            }

            var errands = Server.System<BeeErrandSystem>();
            Assert.That(errands.SomeoneWatching(position.Coordinates), Is.EqualTo(watched));
            var plant = entities.SpawnAttachedTo("WheatPlants", entities.GetComponent<TransformComponent>(_tray).Coordinates);
            Server.System<PlantTraySystem>().PlantingPlantInTray(_tray, plant);
            entities.GetComponent<PlantHolderComponent>(plant).Age = 100;
            var atmosphere = Server.System<AtmosphereSystem>();
            var air = atmosphere.GetTileMixture(_tray)!;
            var hiveAir = atmosphere.GetTileMixture(_hive)!;
            Assert.That(air, Is.Not.SameAs(hiveAir));
            foreach (var mixture in new[] { air, hiveAir })
            {
                mixture.Temperature = Atmospherics.T20C;
                mixture.SetMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
                mixture.SetMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
            }

            var scouts = Server.System<BeeScoutSystem>();
            hive.NextScoutTrip = Server.Timing.CurTime;
            scouts.UpdateScouting((_hive, hive));
            Assert.That(hive.KnownSources, Has.Count.EqualTo(1), "discovery is immediate with or without a viewer");

            air.Temperature = 900;
            var hives = Server.System<BeehiveSystem>();
            Assert.That(hives.AirFor((_hive, hive), _hive), Is.EqualTo(BeehivePauseReason.None));
            Assert.That(hives.AirFor((_hive, hive), _tray), Is.Not.EqualTo(BeehivePauseReason.None));
            hive.VisitBudget = 1;
            var source = hive.KnownSources[0];
            source.NextVisit = Server.Timing.CurTime;
            scouts.UpdateVisits((_hive, hive), 0);
            Assert.That(hive.Nectar, Is.Zero);
            Assert.That(hive.PendingForagers, Is.Empty);

            air.Temperature = Atmospherics.T20C;
            source.NextVisit = Server.Timing.CurTime;
            scouts.UpdateVisits((_hive, hive), 0);
            Assert.That(hive.Nectar, Is.EqualTo(hive.NectarPerVisit));

            var flyer = errands.TrySpawnForager((_hive, hive), position, _tray);
            Assert.That(flyer, Is.Not.Null);
            air.Temperature = 900;
            errands.StartAct(flyer!.Value);
            var errand = entities.GetComponent<BeeErrandComponent>(flyer.Value);
            Assert.That(errand.Stage, Is.EqualTo(BeeErrandStage.Back));
            Assert.That(errand.Act, Is.EqualTo(BeeErrandAct.None));
            Assert.That(hive.Nectar, Is.EqualTo(hive.NectarPerVisit));
        });
    }

    [Test]
    public async Task ForagerFliesThereAndHome()
    {
        var map = await Pair.CreateTestMap();
        await Build(map);
        var server = Server;
        EntityUid bee = default;

        await server.WaitPost(() =>
        {
            var hive = new Entity<BeehiveComponent>(_hive, server.EntMan.GetComponent<BeehiveComponent>(_hive));
            bee = server.System<BeeErrandSystem>().TrySpawnForager(hive, server.EntMan.GetComponent<TransformComponent>(_hive), _tray)
                  ?? EntityUid.Invalid;
            Assert.That(bee.IsValid(), "the forager flew out");
        });

        // It gets near the tray by itself.
        var reached = false;
        for (var i = 0; i < 60 && !reached; i++)
        {
            await RunTicksSync(15);
            await server.WaitPost(() =>
            {
                if (server.EntMan.Deleted(bee))
                    return;

                var xforms = server.System<SharedTransformSystem>();
                reached = (xforms.GetWorldPosition(bee) - xforms.GetWorldPosition(_tray)).Length() < 1.5f;
            });
        }

        Assert.That(reached, "the forager reached the tray");

        await RunSeconds(20);
        await server.WaitAssertion(() =>
        {
            Assert.That(server.EntMan.Deleted(bee), "the forager came home");
            Assert.That(server.EntMan.GetComponent<BeehiveComponent>(_hive).Bees, Is.EqualTo(5), "the colony kept its bee");
        });
    }

    [Test]
    public async Task KilledForagerIsLost()
    {
        var map = await Pair.CreateTestMap();
        await Build(map);
        var server = Server;

        await server.WaitAssertion(() =>
        {
            var hive = new Entity<BeehiveComponent>(_hive, server.EntMan.GetComponent<BeehiveComponent>(_hive));
            var bee = server.System<BeeErrandSystem>().TrySpawnForager(hive, server.EntMan.GetComponent<TransformComponent>(_hive), _tray);
            Assert.That(bee, Is.Not.Null);
            server.EntMan.DeleteEntity(bee!.Value);
            Assert.That(hive.Comp.Bees, Is.EqualTo(4), "the colony lost the bee");
        });
    }

    [Test]
    public async Task CatchingCannotBypassTheOutsideLimit()
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            hive.MaxOutBees = 1;
            var errands = Server.System<BeeErrandSystem>();
            var first = errands.TrySpawnForager((_hive, hive), position, _tray);
            var second = errands.TrySpawnForager((_hive, hive), position, _tray);
            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.Not.Null);
            var hands = Server.System<SharedHandsSystem>();
            var user = entities.SpawnAttachedTo("MobHuman", position.Coordinates);
            Assert.That(hands.TryPickupAnyHand(user, first!.Value), Is.True);
            Assert.That(hands.TryPickupAnyHand(user, second!.Value), Is.False);
            Assert.That(hive.OutBees, Is.EqualTo(1));
            Assert.That(hive.Bees, Is.EqualTo(4));

            var item = entities.GetComponent<BeeItemComponent>(first.Value);
            var hives = Server.System<BeehiveSystem>();
            Assert.That(hives.TryReturnBee((_hive, hive), (first.Value, item), null), Is.True);
            Assert.That(hives.TryReturnBee((_hive, hive), (first.Value, item), null), Is.False);
            Assert.That(hive.OutBees, Is.Zero);
            Assert.That(hive.Bees, Is.EqualTo(5));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task OnlyLosingTheScoutCostsABee(bool recall)
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            Assert.That(Server.System<BeeErrandSystem>().TrySpawnScout((_hive, hive), position, [_tray]), Is.True);
            var flyer = hive.ScoutFlyer!.Value;
            if (recall)
                Server.System<BeehiveSystem>().RecallScout(hive);
            else
                entities.DeleteEntity(flyer);
        });
        await RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var hive = Server.EntMan.GetComponent<BeehiveComponent>(_hive);
            Assert.That(hive.ScoutFlyer, Is.Null);
            Assert.That(hive.Bees, Is.EqualTo(recall ? 5 : 4));
            Assert.That(hive.ScoutState, Is.EqualTo(recall ? BeeScoutState.Home : BeeScoutState.Lost));
        });
    }

    [Test]
    public async Task RecallAfterScoutDeathDoesNotCancelTheLoss()
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            Assert.That(Server.System<BeeErrandSystem>().TrySpawnScout((_hive, hive), position, [_tray]), Is.True);

            Server.System<MobStateSystem>().ChangeMobState(hive.ScoutFlyer!.Value, MobState.Dead);
            Server.System<BeehiveSystem>().RecallScout(hive);
        });

        await RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var hive = Server.EntMan.GetComponent<BeehiveComponent>(_hive);
            Assert.That(hive.ScoutFlyer, Is.Null);
            Assert.That(hive.Bees, Is.EqualTo(4));
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Lost));
        });
    }

    [Test]
    public async Task ReplacingExpiredScoutCancelsSurplusForager()
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            hive.Bees = 3;
            var scout = TakeScout(position.Coordinates);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Outside));
            Assert.That(hive.OutBees, Is.EqualTo(1));
            Assert.That(hive.Bees, Is.EqualTo(2));

            var errands = Server.System<BeeErrandSystem>();
            Assert.That(errands.TrySpawnForager((_hive, hive), position, _tray), Is.Not.Null);
            Assert.That(errands.TrySpawnForager((_hive, hive), position, _tray), Is.Not.Null);

            var expiry = new TimedDespawnEvent();
            entities.EventBus.RaiseLocalEvent(scout, ref expiry);
            entities.DeleteEntity(scout);
            Assert.That(hive.OutBees, Is.Zero);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Home));
            Assert.That(hive.Foragers, Has.Count.EqualTo(1));
        });

        await RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var hive = Server.EntMan.GetComponent<BeehiveComponent>(_hive);
            Assert.That(hive.Bees, Is.EqualTo(2), "the trimmed representation did not cost a worker");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ClosingGuardReserveKeepsTheBorrowedScout(bool returnGuard)
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            var scout = TakeScout(position.Coordinates);

            Server.System<DamageableSystem>().TryChangeDamage(_hive, new DamageSpecifier { DamageDict = { ["Blunt"] = 5 } });
            var guards = entities.EntityQueryEnumerator<BeehiveAngryBeeComponent>();
            Assert.That(guards.MoveNext(out var guard, out var defender), Is.True);
            Assert.That(defender?.Scout, Is.False);
            Assert.That(hive.OutBees, Is.EqualTo(2));
            Assert.That(hive.AngryOut, Is.EqualTo(1));
            Assert.That(hive.OutsideScout, Is.EqualTo(scout));
            Assert.That(hive.Bees, Is.EqualTo(3));

            if (!returnGuard)
                Server.System<MobStateSystem>().ChangeMobState(guard, MobState.Dead);

            var home = new BeeErrandHomeEvent(_hive);
            entities.EventBus.RaiseLocalEvent(guard, ref home);
            entities.EventBus.RaiseLocalEvent(guard, ref home);
            entities.DeleteEntity(guard);
            Assert.That(hive.Bees, Is.EqualTo(returnGuard ? 4 : 3));
            Assert.That(hive.OutBees, Is.EqualTo(1));
            Assert.That(hive.AngryOut, Is.Zero);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Outside));
            Assert.That(hive.OutsideScout, Is.EqualTo(scout));

            var hives = Server.System<BeehiveSystem>();
            var item = entities.GetComponent<BeeItemComponent>(scout);
            Assert.That(hives.TryReturnBee((_hive, hive), (scout, item), null), Is.True);
            Assert.That(hives.TryReturnBee((_hive, hive), (scout, item), null), Is.False);
            Assert.That(hive.OutBees, Is.Zero);
            Assert.That(hive.OutsideScout, Is.Null);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Home));
        });

        await RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var hive = Server.EntMan.GetComponent<BeehiveComponent>(_hive);
            Assert.That(hive.OutBees, Is.Zero, "item deletion cannot settle the reserve a second time");
            Assert.That(hive.Bees, Is.EqualTo(returnGuard ? 5 : 4));
        });
    }

    [Test]
    public async Task DeadHeldScoutCannotReturn()
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            var scout = TakeScout(position.Coordinates);
            var item = entities.GetComponent<BeeItemComponent>(scout);

            Server.System<MobStateSystem>().ChangeMobState(scout, MobState.Dead);
            Assert.That(Server.System<BeehiveSystem>().TryReturnBee((_hive, hive), (scout, item), null), Is.False);
            Assert.That(hive.OutBees, Is.Zero);
            Assert.That(hive.Bees, Is.EqualTo(4));
            Assert.That(hive.OutsideScout, Is.Null);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Lost));
            Assert.That(hive.ScoutReplaceAt, Is.EqualTo(Server.Timing.CurTime + hive.ScoutReplaceDelay));
        });

        await RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var hive = Server.EntMan.GetComponent<BeehiveComponent>(_hive);
            Assert.That(hive.OutBees, Is.Zero);
            Assert.That(hive.Bees, Is.EqualTo(4));
        });
    }

    [Test]
    public async Task MovingQueenAndDeletingSourceHiveDoesNotTransferScoutReserve()
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var oldHive = entities.GetComponent<BeehiveComponent>(_hive);
            var coords = entities.GetComponent<TransformComponent>(_hive).Coordinates;
            var queen = entities.SpawnAttachedTo("BeeQueen", coords);
            var slots = Server.System<ItemSlotsSystem>();
            Assert.That(slots.TryInsert(_hive, oldHive.QueenSlot, queen, null));
            var scout = TakeScout(coords);
            var item = entities.GetComponent<BeeItemComponent>(scout);

            var destination = entities.SpawnAttachedTo("Beehive", coords);
            var newHive = entities.GetComponent<BeehiveComponent>(destination);
            Assert.That(slots.TryEject(_hive, oldHive.QueenSlot, null, out _));
            Assert.That(slots.TryInsert(destination, newHive.QueenSlot, queen, null));
            var hives = Server.System<BeehiveSystem>();
            var newBees = newHive.Bees;
            Assert.That(hives.TryReturnBee((destination, newHive), (scout, item), null), Is.False);
            Assert.That(oldHive.OutBees, Is.EqualTo(1));
            Assert.That(oldHive.OutsideScout, Is.EqualTo(scout));

            entities.DeleteEntity(_hive);
            entities.DeleteEntity(scout);
            Assert.That(newHive.OutBees, Is.Zero);
            Assert.That(newHive.OutsideScout, Is.Null);
            Assert.That(newHive.Bees, Is.EqualTo(newBees));
        });
    }

    private EntityUid TakeScout(EntityCoordinates coordinates)
    {
        var entities = Server.EntMan;
        var user = entities.SpawnAttachedTo("MobHuman", coordinates);
        var take = new BeeTakeDoAfterEvent(BeeRole.Scout);
        var args = new DoAfterArgs(entities, user, TimeSpan.Zero, take, _hive);
        take.DoAfter = new Content.Shared.DoAfter.DoAfter(0, args, Server.Timing.CurTime);
        entities.EventBus.RaiseLocalEvent(_hive, take);
        var scout = Server.System<SharedHandsSystem>().GetActiveItem(user);
        Assert.That(scout, Is.Not.Null);
        return scout!.Value;
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task VisualFlightTimeoutDoesNotReduceTheColony(bool scout)
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            var errands = Server.System<BeeErrandSystem>();

            EntityUid? flyer;
            if (scout)
            {
                Assert.That(errands.TrySpawnScout((_hive, hive), position, [_tray]), Is.True);
                flyer = hive.ScoutFlyer;
            }
            else
            {
                flyer = errands.TrySpawnForager((_hive, hive), position, _tray);
            }

            Assert.That(flyer, Is.Not.Null);
            var expired = new TimedDespawnEvent();
            entities.EventBus.RaiseLocalEvent(flyer!.Value, ref expired);
            entities.DeleteEntity(flyer.Value);
            Assert.That(hive.Bees, Is.EqualTo(5));
            Assert.That(hive.OutBees, Is.Zero);
            Assert.That(hive.ScoutState, Is.EqualTo(BeeScoutState.Home));
            Assert.That(hive.ScoutFlyer, Is.Null);
            Assert.That(hive.Foragers, Is.Empty);
        });
    }

    [Test]
    public async Task WithdrawingLastWorkerCancelsItsFlightWithoutLosingScout()
    {
        await Build(await Pair.CreateTestMap());
        await Server.WaitAssertion(() =>
        {
            var entities = Server.EntMan;
            var hive = entities.GetComponent<BeehiveComponent>(_hive);
            var position = entities.GetComponent<TransformComponent>(_hive);
            var errands = Server.System<BeeErrandSystem>();
            hive.Bees = 2;
            Assert.That(errands.TrySpawnForager((_hive, hive), position, _tray), Is.Not.Null);
            Assert.That(errands.TrySpawnForager((_hive, hive), position, _tray), Is.Null);
            Assert.That(Server.System<BeehiveSystem>().RemoveHomeBee((_hive, hive)), Is.True);
            Assert.That(hive.Foragers, Is.Empty);
        });
        await RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var comp = Server.EntMan.GetComponent<BeehiveComponent>(_hive);
            Assert.That(comp.Bees, Is.EqualTo(1));
            Assert.That(comp.ScoutState, Is.EqualTo(BeeScoutState.Home));
        });
    }

    [Test]
    public async Task CaughtForagerStaysTheSameBee()
    {
        var map = await Pair.CreateTestMap();
        await Build(map);
        var server = Server;
        var hands = server.System<SharedHandsSystem>();
        EntityUid bee = default;
        EntityUid user = default;

        await server.WaitAssertion(() =>
        {
            var hive = new Entity<BeehiveComponent>(_hive, server.EntMan.GetComponent<BeehiveComponent>(_hive));
            bee = server.System<BeeErrandSystem>().TrySpawnForager(hive, server.EntMan.GetComponent<TransformComponent>(_hive), _tray)
                  ?? EntityUid.Invalid;
            Assert.That(bee.IsValid(), "the forager flew out");
            Assert.That(server.EntMan.GetComponent<BeeItemComponent>(bee).SourceHive, Is.EqualTo(_hive),
                "a bee in the air already knows its hive, so the analyzer can read it");

            user = server.EntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            Assert.That(hands.TryPickupAnyHand(user, bee, checkActionBlocker: false), "the forager was caught");

            var item = server.EntMan.GetComponent<BeeItemComponent>(bee);
            Assert.Multiple(() =>
            {
                Assert.That(server.EntMan.HasComponent<BeeErrandComponent>(bee), Is.False,
                    "the caught bee left its errand");
                Assert.That(item.CountedOutside, "it is counted outside its hive");
                Assert.That(item.SourceHive, Is.EqualTo(_hive));
                Assert.That(hive.Comp.Bees, Is.EqualTo(4));
                Assert.That(hive.Comp.OutBees, Is.EqualTo(1));
            });

            Assert.That(hands.TryDrop(user, bee, checkActionBlocker: false), "the bee was let go");
        });

        await RunSeconds(20);
        await server.WaitAssertion(() =>
        {
            var hive = server.EntMan.GetComponent<BeehiveComponent>(_hive);
            Assert.Multiple(() =>
            {
                Assert.That(server.EntMan.Deleted(bee), "the bee flew back into its hive");
                Assert.That(hive.Bees, Is.EqualTo(5));
                Assert.That(hive.OutBees, Is.Zero);
            });
        });
    }
}
