#nullable enable
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Content.IntegrationTests.Fixtures;
using Content.Server._RedStar.Beekeeping.Components;
using Content.Server._RedStar.Beekeeping.Data;
using Content.Server._RedStar.Beekeeping.NPC;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Visuals;
using Content.Server._RedStar.Beekeeping.Systems;
using Content.Shared.Tools.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._RedStar.Beekeeping;

/// <summary>
/// A swarm picks a vent it can see and an exit vent in the same pipe network; a welded vent does not count.
/// </summary>
[TestOf(typeof(BeeSwarmSystem))]
public sealed class SwarmVentTest : GameTest
{
    private static readonly ProtoId<HTNCompoundPrototype> ErrandCompound = "BeeErrandCompound";

    private BeeErrandTargetOperator GetTargetOperator()
    {
        var task = Server.ResolveDependency<IPrototypeManager>().Index(ErrandCompound);
        return (BeeErrandTargetOperator) ((HTNPrimitiveTask) task.Branches[0].Tasks[0]).Operator;
    }

    private static Dictionary<string, object> PlanLeg(BeeErrandTargetOperator target, NPCBlackboard blackboard)
    {
        blackboard.ReadOnly = true;
        var plan = target.Plan(blackboard, CancellationToken.None).GetAwaiter().GetResult();
        blackboard.ReadOnly = false;
        Assert.That(plan.Valid, Is.True);
        Assert.That(plan.Effects, Is.Not.Null);
        return plan.Effects!;
    }

    private static HTNOperatorStatus ExecuteLeg(BeeErrandTargetOperator target, NPCBlackboard blackboard,
        Dictionary<string, object> effects)
    {
        // Apply the planned effects as HTNSystem does when starting the selected task.
        foreach (var (key, value) in effects)
            blackboard.SetValue(key, value);

        target.Startup(blackboard);
        var status = target.Update(blackboard, 0f);
        target.TaskShutdown(blackboard, status);
        return status;
    }

    private (EntityUid Hive, EntityUid Entry, EntityUid Exit, EntityUid Bridge) SpawnVentLine(TestMapData map)
    {
        var grid = map.Grid.Owner;
        var mapSys = Server.System<SharedMapSystem>();
        var plating = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
        for (var x = 0; x <= 6; x++)
        {
            for (var y = 0; y <= 1; y++)
                mapSys.SetTile(grid, map.Grid.Comp, new Vector2i(x, y), plating);
        }

        EntityCoordinates At(float x, float y) => new(grid, new Vector2(x + 0.5f, y + 0.5f));
        var hive = Server.EntMan.SpawnAttachedTo("Beehive", At(0, 0));
        var entry = Server.EntMan.SpawnAttachedTo("GasVentPump", At(2, 1));
        var exit = Server.EntMan.SpawnAttachedTo("GasVentPump", At(5, 1));
        Server.EntMan.SpawnAttachedTo("GasPipeFourway", At(2, 0));
        var bridge = Server.EntMan.SpawnAttachedTo("GasPipeFourway", At(3, 0));
        Server.EntMan.SpawnAttachedTo("GasPipeFourway", At(4, 0));
        Server.EntMan.SpawnAttachedTo("GasPipeFourway", At(5, 0));
        return (hive, entry, exit, bridge);
    }

    [Test]
    public async Task DiscardedPlansLeaveSwarmRouteQueenAndFacingUnchanged()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var errands = server.System<BeeErrandSystem>();

        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var hive = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            var position = entities.GetComponent<TransformComponent>(hive);
            var fallback = new EntityCoordinates(map.Grid.Owner, position.LocalPosition + new Vector2(2, 0));
            var entry = entities.SpawnAttachedTo("GasVentPump", fallback);
            var exit = entities.SpawnAttachedTo("GasVentPump", map.GridCoords);
            var swarm = errands.Release(hive, position, "BeeSwarm", null, (entry, exit), fallback)!.Value;
            var errand = entities.GetComponent<BeeErrandComponent>(swarm);
            var swarmComp = entities.GetComponent<BeeSwarmComponent>(swarm);
            var queen = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            var queenComp = entities.GetComponent<BeeQueenComponent>(queen);
            var containers = server.System<SharedContainerSystem>();
            Assert.That(containers.Insert(queen, containers.EnsureContainer<ContainerSlot>(swarm, swarmComp.Container)));
            Assert.That(queenComp.DiesAt, Is.Null, "a queen with a route is protected");

            var appearance = server.System<SharedAppearanceSystem>();
            appearance.SetData(swarm, BeeForagerVisuals.FacingRight, false);
            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, swarm);
            var target = GetTargetOperator();
            entities.GetComponent<WeldableComponent>(entry).IsWelded = true;

            for (var i = 0; i < 2; i++)
            {
                var effects = PlanLeg(target, blackboard);
                Assert.That(effects[target.TargetKey], Is.EqualTo(fallback));
                target.PlanShutdown(blackboard);
            }

            Assert.Multiple(() =>
            {
                Assert.That(errand.VentEntry, Is.EqualTo(entry));
                Assert.That(errand.VentExit, Is.EqualTo(exit));
                Assert.That(swarmComp.Searching, Is.False);
                Assert.That(queenComp.DiesAt, Is.Null);
                Assert.That(appearance.TryGetData<bool>(swarm, BeeForagerVisuals.FacingRight, out var facesRight), Is.True);
                Assert.That(facesRight, Is.False);
            });

            var accepted = PlanLeg(target, blackboard);
            Assert.That(ExecuteLeg(target, blackboard, accepted), Is.EqualTo(HTNOperatorStatus.Finished));
            Assert.That(errand.VentEntry, Is.Null);
            Assert.That(errand.VentExit, Is.Null);
            Assert.That(swarmComp.Searching, Is.True);
            Assert.That(queenComp.DiesAt, Is.GreaterThan(server.Timing.CurTime));
            Assert.That(appearance.TryGetData<bool>(swarm, BeeForagerVisuals.FacingRight, out var facesRight), Is.True);
            Assert.That(facesRight, Is.True);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task WeldingTheVentAfterMovementStartsPreventsTheDive(bool returning)
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var errands = server.System<BeeErrandSystem>();
        (EntityUid Hive, EntityUid Entry, EntityUid Exit, EntityUid Bridge) line = default;
        await server.WaitPost(() => line = SpawnVentLine(map));
        await RunTicksSync(20);

        EntityUid bee = default;
        await server.WaitPost(() =>
        {
            var entities = server.EntMan;
            bee = errands.Release(line.Hive, entities.GetComponent<TransformComponent>(line.Hive),
                "BeePollinator", null, (line.Entry, line.Exit))!.Value;
            server.System<NPCSystem>().SleepNPC(bee);
        });

        if (returning)
        {
            // Complete the outward transit and visit a null target, which sends the bee home.
            await server.WaitPost(() => errands.StartAct(bee));
            await RunSeconds(1);
            await server.WaitAssertion(() => Assert.That(errands.UpdateAct(bee), Is.EqualTo(HTNOperatorStatus.Continuing)));
            await RunSeconds(3);
            await server.WaitAssertion(() => Assert.That(errands.UpdateAct(bee), Is.EqualTo(HTNOperatorStatus.Continuing)));
            await RunSeconds(1);
            await server.WaitAssertion(() =>
            {
                Assert.That(errands.UpdateAct(bee), Is.EqualTo(HTNOperatorStatus.Finished));
                errands.StartAct(bee);
                Assert.That(server.EntMan.GetComponent<BeeErrandComponent>(bee).Stage, Is.EqualTo(BeeErrandStage.Back));
            });
        }

        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var errand = entities.GetComponent<BeeErrandComponent>(bee);
            var target = GetTargetOperator();
            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, bee);
            var effects = PlanLeg(target, blackboard);
            var vent = returning ? line.Exit : line.Entry;
            Assert.That(effects[target.TargetKey], Is.EqualTo(entities.GetComponent<TransformComponent>(vent).Coordinates));
            Assert.That(ExecuteLeg(target, blackboard, effects), Is.EqualTo(HTNOperatorStatus.Finished));

            entities.GetComponent<WeldableComponent>(vent).IsWelded = true;
            errands.StartAct(bee);
            Assert.That(errand.Act, Is.EqualTo(BeeErrandAct.None));
            Assert.That(errand.VentEntry, Is.Null);
            Assert.That(errand.VentExit, Is.Null);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task BrokenPipeIsDetectedBeforeMovementOrAtExit(bool inTransit)
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var errands = server.System<BeeErrandSystem>();
        (EntityUid Hive, EntityUid Entry, EntityUid Exit, EntityUid Bridge) line = default;
        await server.WaitPost(() => line = SpawnVentLine(map));
        await RunTicksSync(20);

        EntityUid bee = default;
        var target = GetTargetOperator();
        var blackboard = new NPCBlackboard();
        Dictionary<string, object> original = default!;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            Assert.That(server.System<BeeVentSystem>().Connected(line.Entry, line.Exit), Is.True);
            bee = errands.Release(line.Hive, entities.GetComponent<TransformComponent>(line.Hive),
                "BeePollinator", null, (line.Entry, line.Exit))!.Value;
            // Advance the operator and its action explicitly, without another automatic HTN plan.
            server.System<NPCSystem>().SleepNPC(bee);
            blackboard.SetValue(NPCBlackboard.Owner, bee);
            original = PlanLeg(target, blackboard);

            if (inTransit)
            {
                Assert.That(ExecuteLeg(target, blackboard, original), Is.EqualTo(HTNOperatorStatus.Finished));
                errands.StartAct(bee);
                var errand = entities.GetComponent<BeeErrandComponent>(bee);
                Assert.That(errand.Act, Is.EqualTo(BeeErrandAct.Pipe));
            }
        });

        if (inTransit)
        {
            await RunSeconds(1);
            await server.WaitAssertion(() =>
            {
                Assert.That(errands.UpdateAct(bee), Is.EqualTo(HTNOperatorStatus.Continuing));
                Assert.That(server.EntMan.GetComponent<BeeErrandComponent>(bee).ActStep, Is.EqualTo(1));
            });
        }

        await server.WaitPost(() => server.EntMan.DeleteEntity(line.Bridge));
        await RunSeconds(inTransit ? 3 : 1);

        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            Assert.That(server.System<BeeVentSystem>().Connected(line.Entry, line.Exit), Is.False);
            var errand = entities.GetComponent<BeeErrandComponent>(bee);
            if (inTransit)
            {
                Assert.That(errands.UpdateAct(bee), Is.EqualTo(HTNOperatorStatus.Failed));
                Assert.That(entities.IsQueuedForDeletion(bee), Is.True);
                Assert.That(errand.PipedOut, Is.False);
                return;
            }

            Assert.That(ExecuteLeg(target, blackboard, original), Is.EqualTo(HTNOperatorStatus.Failed));
            Assert.That(errand.VentEntry, Is.Null);
            Assert.That(errand.VentExit, Is.Null);
            var fallback = PlanLeg(target, blackboard);
            Assert.That(ExecuteLeg(target, blackboard, fallback), Is.EqualTo(HTNOperatorStatus.Finished));
        });
    }

    [Test]
    public async Task VentRouteAndWelding()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        EntityUid hive = default;
        EntityUid entry = default;
        EntityUid exit = default;
        await server.WaitPost(() => (hive, entry, exit, _) = SpawnVentLine(map));
        await RunTicksSync(20);

        await server.WaitAssertion(() =>
        {
            var hiveXform = server.EntMan.GetComponent<TransformComponent>(hive);
            var grid = hiveXform.GridUid!.Value;
            var origin = server.System<SharedTransformSystem>().GetMapCoordinates(hive, hiveXform);
            var route = server.System<BeeSwarmSystem>().FindSwarmVentRoute(hive, grid, origin, 12f);
            Assert.That(route, Is.Not.Null);
            Assert.That(new[] { entry, exit }, Does.Contain(route!.Value.Entry));
            Assert.That(new[] { entry, exit }, Does.Contain(route.Value.Exit));
            Assert.That(route.Value.Entry, Is.Not.EqualTo(route.Value.Exit));

            var vents = server.System<BeeVentSystem>();
            var routes = new List<(EntityUid Entry, EntityUid Exit, MapCoordinates Position)>();
            vents.HuntRoutes(hive, origin, 12f, 12f, routes);
            Assert.That(routes, Has.Count.EqualTo(2));
            foreach (var path in routes)
                Assert.That(vents.Connected(path.Entry, path.Exit), Is.True);

            // Welding one end shuts the route.
            server.EntMan.GetComponent<WeldableComponent>(exit).IsWelded = true;
            Assert.That(vents.Connected(entry, exit), Is.False);
            vents.HuntRoutes(hive, origin, 12f, 12f, routes);
            Assert.That(routes, Is.Empty);
            Assert.That(server.System<BeeSwarmSystem>().FindSwarmVentRoute(hive, grid, origin, 12f), Is.Null);
        });
    }

    /// <summary>
    /// A meat swarm comes out of the quietest vent of the network: not the one with a creature beside it.
    /// </summary>
    [Test]
    public async Task QuietExitAvoidsCreatures()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var hiveSystem = server.System<BeehiveSystem>();
        EntityUid entry = default;
        EntityUid crowded = default;
        EntityUid quiet = default;

        await server.WaitPost(() =>
        {
            var grid = map.Grid.Owner;
            var mapSys = server.System<SharedMapSystem>();
            var plating = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            for (var x = 0; x <= 9; x++)
            {
                for (var y = 0; y <= 2; y++)
                    mapSys.SetTile(grid, map.Grid.Comp, new Vector2i(x, y), plating);
            }

            EntityCoordinates At(float x, float y) => new(grid, new Vector2(x + 0.5f, y + 0.5f));

            entry = server.EntMan.SpawnEntity("GasVentPump", At(1, 1));
            crowded = server.EntMan.SpawnEntity("GasVentPump", At(4, 1));
            quiet = server.EntMan.SpawnEntity("GasVentPump", At(8, 1));
            for (var x = 1; x <= 8; x++)
                server.EntMan.SpawnEntity("GasPipeFourway", At(x, 0));

            // Someone standing next to the middle vent.
            server.EntMan.SpawnEntity("MobHuman", At(4, 2));
        });
        await RunTicksSync(20);

        await server.WaitAssertion(() =>
        {
            for (var i = 0; i < 10; i++)
                Assert.That(server.System<BeeSwarmSystem>().QuietestExit(entry, 2f), Is.EqualTo(quiet));
        });
    }

    /// <summary>
    /// A swarm only comes out of a vent that has a place to nest near it: a locker or crate in clear sight.
    /// </summary>
    [Test]
    public async Task ExitsNeedANestNearby()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        EntityUid entry = default;
        EntityUid bare = default;
        EntityUid withCloset = default;

        await server.WaitPost(() =>
        {
            var grid = map.Grid.Owner;
            var mapSys = server.System<SharedMapSystem>();
            var plating = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            for (var x = 0; x <= 20; x++)
            {
                for (var y = 0; y <= 2; y++)
                {
                    mapSys.SetTile(grid, map.Grid.Comp, new Vector2i(x, y), plating);
                }
            }

            EntityCoordinates At(float x, float y) => new(grid, new Vector2(x + 0.5f, y + 0.5f));

            entry = server.EntMan.SpawnEntity("GasVentPump", At(1, 1));
            bare = server.EntMan.SpawnEntity("GasVentPump", At(8, 1));
            withCloset = server.EntMan.SpawnEntity("GasVentPump", At(18, 1));
            for (var x = 1; x <= 18; x++)
            {
                server.EntMan.SpawnEntity("GasPipeFourway", At(x, 0));
            }

            server.EntMan.SpawnEntity("ClosetMaintenance", At(18, 2));
        });
        await RunTicksSync(20);

        await server.WaitAssertion(() =>
        {
            var grid = server.EntMan.GetComponent<TransformComponent>(entry).GridUid!.Value;
            var exits = server.System<BeeSwarmSystem>().NestExits(entry, 5f, grid);
            Assert.That(exits, Is.EquivalentTo(new[] { withCloset }), "only the vent beside the closet");
            Assert.That(exits, Does.Not.Contain(bare));
        });
    }
}
