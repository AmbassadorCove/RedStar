using System.Numerics;
using Content.Server._RedStar.Beekeeping.Components;
using Content.Server._RedStar.Beekeeping.Data;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Data;
using Content.Shared._RedStar.Beekeeping.Systems;
using Content.Shared.Physics;
using Content.Shared.Storage.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Server._RedStar.Beekeeping.Systems;

/// <summary>
/// Discovers plant sources on the colony's schedule. A visible scout can represent a discovery.
/// The sources part checks availability and schedules visits.
/// </summary>
public sealed partial class BeeScoutSystem : EntitySystem
{
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private BeeErrandSystem _errands = default!;
    [Dependency] private MeatBeehiveSystem _meat = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private BeehiveSystem _hive = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly List<EntityUid> _found = [];
    private readonly List<(EntityUid Tray, MapCoordinates Position, float Distance)> _candidates = [];

    /// <summary>
    /// A scout discovers sources at intervals while counted at home. Visible trips follow that schedule.
    /// </summary>
    public void UpdateScouting(Entity<BeehiveComponent> hive)
    {
        var comp = hive.Comp;
        var now = _timing.CurTime;

        // A meat colony has no scout: its workers find their own targets.
        if (comp.Diet == BeehiveDiet.Meat)
        {
            _hive.RecallScout(comp);
            comp.NextScoutTrip = TimeSpan.Zero;
            return;
        }

        if (SharedBeehiveSystem.ScoutsAtHome(comp) <= 0)
        {
            comp.NextScoutTrip = TimeSpan.Zero;
            _hive.RecallScout(comp);
            return;
        }

        if (comp.NextScoutTrip == TimeSpan.Zero)
        {
            comp.NextScoutTrip = comp.ScoutFirstTripNow
                ? now + comp.FirstScoutDelay
                : now + RandomTrip(comp, _hive.GetHiveTotals(hive).ScoutPause);
            comp.ScoutFirstTripNow = false;
            return;
        }

        if (now < comp.NextScoutTrip)
            return;

        var totals = _hive.GetHiveTotals(hive);
        ScoutTrip(hive, totals);
        comp.NextScoutTrip = now + RandomTrip(comp, totals.ScoutPause);
    }

    private TimeSpan RandomTrip(BeehiveComponent comp, float pause)
    {
        var min = comp.ScoutTripMin.TotalSeconds;
        var max = Math.Max(min, comp.ScoutTripMax.TotalSeconds);
        return TimeSpan.FromSeconds((min + _random.NextDouble() * (max - min)) * pause);
    }

    private void ScoutTrip(Entity<BeehiveComponent> hive, BeeTraitTotals totals)
    {
        var finds = Math.Clamp(hive.Comp.ScoutFinds + totals.ScoutFinds, 1, 5);
        FindNewTrays(hive, finds, _found);
        if (_found.Count == 0)
            return;

        // Discovery is a colony action. Nearby observers may see the trip represented by an NPC.
        Learn(hive, _found);
        var xform = Transform(hive);
        if (_errands.SomeoneWatching(xform.Coordinates) && _hive.AirFor(hive, _found[0]) == BeehivePauseReason.None)
            _errands.TrySpawnScout(hive, xform, _found);
    }

    /// <summary>
    /// Up to <paramref name="max"/> trays with a living plant within <see cref="BeehiveComponent.ScoutRange"/> that the
    /// hive does not know yet and could visit: on its grid, not inside anything and in a clear straight line. The nearest
    /// come first, so the scout's trip is short.
    /// </summary>
    public void FindNewTrays(Entity<BeehiveComponent> hive, int max, List<EntityUid> found)
    {
        found.Clear();
        if (max <= 0)
            return;

        var comp = hive.Comp;
        var xform = Transform(hive);
        if (xform.GridUid is not { } grid)
            return;

        var hiveMap = _transform.GetMapCoordinates(hive, xform);
        _foundTrays.Clear();
        _lookup.GetEntitiesInRange(hiveMap, comp.ScoutRange, _foundTrays);

        _candidates.Clear();
        foreach (var tray in _foundTrays)
        {
            var trayXform = Transform(tray);
            if (trayXform.GridUid != grid ||
                _container.IsEntityInContainer(tray) ||
                GetLivingPlant(tray.Comp) == null ||
                IsKnownActive(comp, tray) ||
                comp.SourceWhitelist != null && !_whitelist.IsValid(comp.SourceWhitelist, tray))
            {
                continue;
            }

            var trayMap = _transform.GetMapCoordinates(tray, trayXform);
            var distance = (trayMap.Position - hiveMap.Position).Length();
            if (distance <= comp.VisitRange)
                _candidates.Add((tray, trayMap, distance));
        }

        _foundTrays.Clear();
        // Raycast only until the nearest reachable trays fill this trip.
        _candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        for (var i = 0; i < _candidates.Count && found.Count < max; i++)
        {
            var candidate = _candidates[i];
            if (ClearFlightPath(hiveMap, candidate.Position, hive, candidate.Tray))
                found.Add(candidate.Tray);
        }
    }

    private static bool IsKnownActive(BeehiveComponent comp, EntityUid tray)
    {
        foreach (var known in comp.KnownSources)
        {
            if (known.Tray == tray && known.Active)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The hive learns the trays the scout found, those that still check out.
    /// </summary>
    private void Learn(Entity<BeehiveComponent> hive, List<EntityUid> found)
    {
        var comp = hive.Comp;
        var now = _timing.CurTime;
        var xform = Transform(hive);
        var hiveMap = _transform.GetMapCoordinates(hive, xform);

        foreach (var tray in found)
        {
            if (TerminatingOrDeleted(tray) || AddSource(hive, tray, now) is not { } source)
                continue;

            if (CheckSource(hive, xform, hiveMap, source, out _) == BeeSourceCheck.Inactive)
            {
                source.Active = false;
                source.NextVisit = now + comp.InactiveRecheck;
            }
        }
    }

    /// <summary>
    /// The locker, closet or crate the entity sits in, if any. Bees fly in and out of a hive there even with the door
    /// shut.
    /// </summary>
    public EntityUid? StorageOf(EntityUid? uid)
    {
        if (uid is not { } inside ||
            !_container.TryGetContainingContainer(inside, out var container) ||
            !HasComp<EntityStorageComponent>(container.Owner))
        {
            return null;
        }

        return container.Owner;
    }

    /// <summary>
    /// Whether a bee can fly straight from one point to the other: no wall, window or closed door between them.
    /// Open doors let it through. The two ends themselves (the hive, the tray, the bee) never block.
    /// </summary>
    public bool ClearFlightPath(MapCoordinates from, MapCoordinates to, EntityUid? ignoreA = null, EntityUid? ignoreB = null)
    {
        if (from.MapId != to.MapId)
            return false;

        var delta = to.Position - from.Position;
        var length = delta.Length();
        if (length < 0.01f)
            return true;

        return FreeFlight(from, delta / length, length, ignoreA, ignoreB) >= length;
    }

    /// <summary>
    /// How far a bee flies from <paramref name="from"/> along <paramref name="direction"/> before something solid
    /// stops it, up to <paramref name="maxLength"/>.
    /// </summary>
    public float FreeFlight(MapCoordinates from, Vector2 direction, float maxLength, EntityUid? ignoreA = null,
        EntityUid? ignoreB = null)
    {
        // A hive or tray inside a locker: the locker does not block its own bees.
        var shellA = StorageOf(ignoreA);
        var shellB = StorageOf(ignoreB);

        // Not the first hit the query returns: that is not always the nearest one.
        var ray = new CollisionRay(from.Position, direction, (int) CollisionGroup.FlyingMobMask);
        var free = maxLength;
        var ignored = (ignoreA, ignoreB, shellA, shellB);
        foreach (var hit in _physics.IntersectRayWithPredicate(from.MapId, ray, ignored,
                     static (uid, ignored) => uid == ignored.ignoreA || uid == ignored.ignoreB ||
                                             uid == ignored.shellA || uid == ignored.shellB,
                     maxLength, returnOnFirstHit: false))
        {
            free = Math.Min(free, hit.Distance);
        }

        return free;
    }
}
