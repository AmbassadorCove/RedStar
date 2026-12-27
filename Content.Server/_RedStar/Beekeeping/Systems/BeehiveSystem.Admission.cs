using Content.Server._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Data;
using Content.Shared.Containers.ItemSlots;
using Robust.Shared.Containers;

namespace Content.Server._RedStar.Beekeeping.Systems;

/// <summary>
/// Map limits are checked when starting a colony. They do not evict residents.
/// </summary>
public sealed partial class BeehiveSystem
{
    [SubscribeLocalEvent]
    private void OnHiveInsertAttempt(Entity<BeehiveComponent> hive, ref ItemSlotInsertAttemptEvent args)
    {
        if (args.Cancelled || args.Slot.ID != hive.Comp.QueenSlot || !HasComp<BeeQueenComponent>(args.Item) ||
            CanAcceptQueen(hive))
            return;

        args.Cancelled = true;
        if (args.User is { } user)
            _popup.PopupEntity(Loc.GetString("beekeeping-queen-hive-limit"), hive, user);
    }

    /// <summary>
    /// A colony with living bees can replace its queen even when the map cannot admit new colonies.
    /// </summary>
    public bool CanAcceptQueen(Entity<BeehiveComponent> hive)
    {
        return !hive.Comp.Broken && (hive.Comp.Bees + hive.Comp.OutBees > 0 ||
            CanFoundActiveColony(Transform(hive).MapUid, hive));
    }

    public bool CanFoundActiveColony(EntityUid? map, EntityUid? excludedHive = null)
    {
        var active = 0;
        var query = AllEntityQuery<BeehiveComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var hive, out var xform))
        {
            if (uid != excludedHive && xform.MapUid == map && CountsForAdmission(uid, hive) && GetQueen((uid, hive)) != null)
                active++;
        }

        return active < _cfg.GetCVar(BeekeepingCVars.ActiveHiveLimit);
    }

    public bool CanFoundWildColony(EntityUid? map)
        => CountWildHives(map) < _cfg.GetCVar(BeekeepingCVars.WildHiveLimit);

    public int CountWildHives(EntityUid? map)
        => CountWildHivesOnMap(map, meatOnly: false);

    public bool CanReserveMeatColony(EntityUid? map, EntityUid? excludedSwarm = null)
    {
        var count = CountWildHivesOnMap(map, meatOnly: true);
        var swarms = AllEntityQuery<BeeSwarmComponent, TransformComponent>();
        while (swarms.MoveNext(out var uid, out var swarm, out var xform))
        {
            // A carrier with no queen has finished landing or can no longer found a colony.
            if (uid != excludedSwarm && xform.MapUid == map && !swarm.Scatter && swarm.Diet == BeehiveDiet.Meat &&
                !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) &&
                _container.TryGetContainer(uid, swarm.Container, out var slot) &&
                slot is ContainerSlot { ContainedEntity: { } })
            {
                count++;
            }
        }

        return count < _cfg.GetCVar(BeekeepingCVars.MeatHiveLimit);
    }

    private int CountWildHivesOnMap(EntityUid? map, bool meatOnly)
    {
        var count = 0;
        var query = AllEntityQuery<BeehiveComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var hive, out var xform))
        {
            if (xform.MapUid == map && hive.Wild && (!meatOnly || hive.Diet == BeehiveDiet.Meat) &&
                CountsForAdmission(uid, hive))
                count++;
        }

        return count;
    }

    private bool CountsForAdmission(EntityUid uid, BeehiveComponent hive)
        => !hive.Broken && !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);
}
