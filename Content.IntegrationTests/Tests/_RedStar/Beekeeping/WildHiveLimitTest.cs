#nullable enable
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._RedStar.Beekeeping.Components;
using Content.Server._RedStar.Beekeeping.Systems;
using Content.Shared._RedStar.Beekeeping;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Storage.Components;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._RedStar.Beekeeping;

[TestOf(typeof(BeeSwarmSystem))]
public sealed class WildHiveLimitTest : GameTest
{
    [Test]
    public async Task MovingAColonyAndLoweringTheLimitStillAllowsItsQueenToReturn()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        await OverrideCVar(Side.Server, BeekeepingCVars.ActiveHiveLimit, 2);
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var source = maps.CreateMap();
            var slots = server.System<ItemSlotsSystem>();
            var old = new EntityCoordinates(source, 0, 0);
            var moved = entities.SpawnAttachedTo("Beehive", old);
            var movedComp = entities.GetComponent<BeehiveComponent>(moved);
            var queen = entities.SpawnAttachedTo("BeeQueen", old);
            Assert.That(slots.TryInsert(moved, movedComp.QueenSlot, queen, null));

            var resident = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            var residentComp = entities.GetComponent<BeehiveComponent>(resident);
            var residentQueen = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            Assert.That(slots.TryInsert(resident, residentComp.QueenSlot, residentQueen, null));

            server.System<SharedTransformSystem>().SetCoordinates(moved, map.GridCoords);
            server.CfgMan.SetCVar(BeekeepingCVars.ActiveHiveLimit, 1);
            Assert.That(movedComp.Bees, Is.GreaterThan(0));
            Assert.That(slots.GetItemOrNull(resident, residentComp.QueenSlot), Is.EqualTo(residentQueen));
            Assert.That(slots.TryEject(moved, movedComp.QueenSlot, null, out _));
            Assert.That(slots.TryInsert(moved, movedComp.QueenSlot, queen, null), Is.True);

            var empty = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            var emptyComp = entities.GetComponent<BeehiveComponent>(empty);
            var founder = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            Assert.That(slots.TryInsert(empty, emptyComp.QueenSlot, founder, null), Is.False);
            entities.DeleteEntity(source);
        });
    }

    [Test]
    public async Task DeletedNestAndEndingSwarmReleaseTheirReservation()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var swarms = server.System<BeeSwarmSystem>();
        var entities = server.EntMan;
        var slots = server.System<ItemSlotsSystem>();
        var containers = server.System<SharedContainerSystem>();
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            var grid = map.Grid.Owner;
            maps.SetTile(grid, map.Grid.Comp, new Vector2i(1, 0), map.Tile.Tile);
            maps.SetTile(grid, map.Grid.Comp, new Vector2i(2, 0), map.Tile.Tile);
            var locker = entities.SpawnAttachedTo("ClosetMaintenance", new EntityCoordinates(grid, 2.5f, 0.5f));
            var first = Launch();
            Assert.That(first.Swarm.Comp.Storage, Is.EqualTo(locker));

            var origin = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            var position = server.System<SharedTransformSystem>().GetMapCoordinates(origin);
            Assert.That(swarms.PickNestStorage(origin, 6, grid, position), Is.Null);
            entities.QueueDeleteEntity(first.Swarm);
            Assert.That(swarms.PickNestStorage(origin, 6, grid, position), Is.EqualTo(locker));

            var second = Launch();
            Assert.That(second.Swarm.Comp.Storage, Is.EqualTo(locker));
            entities.DeleteEntity(locker);
            swarms.LandSwarm(second.Swarm);

            Assert.That(containers.TryGetContainingContainer(second.Queen, out var home));
            Assert.That(entities.HasComponent<BeehiveComponent>(home!.Owner));
            Assert.That(containers.IsEntityInContainer(home.Owner), Is.False);
        });

        (Entity<BeeSwarmComponent> Swarm, EntityUid Queen) Launch()
        {
            var hive = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            var comp = entities.GetComponent<BeehiveComponent>(hive);
            var queen = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            Assert.That(slots.TryInsert(hive, comp.QueenSlot, queen, null), Is.True);
            Assert.That(swarms.TryAbandon((hive, comp)), Is.True);
            Assert.That(containers.TryGetContainingContainer(queen, out var carrier));
            var uid = carrier!.Owner;
            return ((uid, entities.GetComponent<BeeSwarmComponent>(uid)), queen);
        }
    }

    [Test]
    public async Task SwarmLeavesTheNewHiveOutsideAnOccupiedLocker()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var swarms = server.System<BeeSwarmSystem>();
        var containers = server.System<SharedContainerSystem>();
        var slots = server.System<ItemSlotsSystem>();
        var storage = server.System<SharedEntityStorageSystem>();

        await server.WaitPost(() =>
        {
            var entities = server.EntMan;
            var grid = map.Grid.Owner;
            var maps = server.System<SharedMapSystem>();
            maps.SetTile(grid, map.Grid.Comp, new Vector2i(1, 0), map.Tile.Tile);
            maps.SetTile(grid, map.Grid.Comp, new Vector2i(2, 0), map.Tile.Tile);
            var locker = entities.SpawnAttachedTo("ClosetMaintenance", new EntityCoordinates(grid, 2.5f, 0.5f));
            var hive = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            var queen = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            var hiveComp = entities.GetComponent<BeehiveComponent>(hive);
            Assert.That(slots.TryInsert(hive, hiveComp.QueenSlot, queen, null), Is.True);
            Assert.That(swarms.TryAbandon((hive, hiveComp)), Is.True);
            Assert.That(containers.TryGetContainingContainer(queen, out var swarmContainer), Is.True);
            var swarmUid = swarmContainer!.Owner;
            var swarm = entities.GetComponent<BeeSwarmComponent>(swarmUid);
            Assert.That(swarm.Storage, Is.EqualTo(locker));

            var existingHive = entities.SpawnAttachedTo("WildBeehive", map.GridCoords);
            Assert.That(storage.Insert(existingHive, locker), Is.True);
            swarms.LandSwarm((swarmUid, swarm));

            Assert.That(entities.GetComponent<EntityStorageComponent>(locker).Contents.ContainedEntities,
                Is.EqualTo(new[] { existingHive }));
            Assert.That(containers.TryGetContainingContainer(queen, out var newHive), Is.True);
            Assert.That(entities.HasComponent<BeehiveComponent>(newHive!.Owner), Is.True);
            Assert.That(containers.IsEntityInContainer(newHive.Owner), Is.False);
        });
    }

    [Test]
    public async Task RejectedQueenDoesNotLeaveAnEmptyWildHive()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var swarms = server.System<BeeSwarmSystem>();
        var slots = server.System<ItemSlotsSystem>();
        var containers = server.System<SharedContainerSystem>();
        await OverrideCVar(Side.Server, BeekeepingCVars.ActiveHiveLimit, 1);
        await OverrideCVar(Side.Server, BeekeepingCVars.WildHiveLimit, 1);

        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var hive = entities.SpawnAttachedTo("Beehive", map.GridCoords);
            var hiveComp = entities.GetComponent<BeehiveComponent>(hive);
            var queen = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            Assert.That(slots.TryInsert(hive, hiveComp.QueenSlot, queen, null), Is.True);
            Assert.That(swarms.TryAbandon((hive, hiveComp)), Is.True);
            Assert.That(containers.TryGetContainingContainer(queen, out var carrier), Is.True);
            var swarm = carrier!.Owner;

            // The active slot opens when the queen leaves and is filled again before she lands.
            var replacement = entities.SpawnAttachedTo("BeeQueen", map.GridCoords);
            Assert.That(slots.TryInsert(hive, hiveComp.QueenSlot, replacement, null), Is.True);
            swarms.LandSwarm((swarm, entities.GetComponent<BeeSwarmComponent>(swarm)));

            Assert.That(server.System<BeehiveSystem>().CountWildHives(map.MapUid), Is.Zero);
            Assert.That(entities.EntityExists(queen), Is.True);
            Assert.That(containers.TryGetContainingContainer(queen, out _), Is.False);
        });
    }

    [Test]
    public async Task OnlyOneOfTwoAirborneSwarmsCanNestAtLimitOne()
    {
        var server = Server;
        var map = await Pair.CreateTestMap();
        var swarms = server.System<BeeSwarmSystem>();
        var slots = server.System<ItemSlotsSystem>();
        var containers = server.System<SharedContainerSystem>();
        await OverrideCVar(Side.Server, BeekeepingCVars.WildHiveLimit, 1);

        await server.WaitPost(() =>
        {
            var first = LaunchSwarm();
            var second = LaunchSwarm();
            Assert.That(server.System<BeehiveSystem>().CountWildHives(map.MapUid), Is.Zero);

            swarms.LandSwarm(first.Swarm);
            swarms.LandSwarm(second.Swarm);

            Assert.Multiple(() =>
            {
                Assert.That(server.System<BeehiveSystem>().CountWildHives(map.MapUid), Is.EqualTo(1));
                Assert.That(containers.TryGetContainingContainer(first.Queen, out _), Is.True);
                Assert.That(server.EntMan.EntityExists(second.Queen), Is.True);
                Assert.That(containers.TryGetContainingContainer(second.Queen, out _), Is.False);
            });
        });

        (Entity<BeeSwarmComponent> Swarm, EntityUid Queen) LaunchSwarm()
        {
            var hive = server.EntMan.SpawnAttachedTo("Beehive", map.GridCoords);
            var queen = server.EntMan.SpawnAttachedTo("BeeQueen", map.GridCoords);
            var hiveComp = server.EntMan.GetComponent<BeehiveComponent>(hive);
            Assert.That(slots.TryInsert(hive, hiveComp.QueenSlot, queen, null), Is.True);
            Assert.That(swarms.TryAbandon((hive, hiveComp)), Is.True);
            Assert.That(containers.TryGetContainingContainer(queen, out var container), Is.True);

            var swarm = container!.Owner;
            return (new Entity<BeeSwarmComponent>(swarm, server.EntMan.GetComponent<BeeSwarmComponent>(swarm)), queen);
        }
    }
}
