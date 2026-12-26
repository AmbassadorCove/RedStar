using Content.Server._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Data;

namespace Content.Server._RedStar.Beekeeping.Systems;

/// <summary>
/// Owns population and scout transitions. Visual flights represent bees still at home.
/// Only bee items and defenders take a reserve outside the hive.
/// </summary>
public sealed partial class BeehiveSystem
{
    internal void InitializeColony(Entity<BeehiveComponent> hive, int bees)
    {
        hive.Comp.Bees = bees;
        hive.Comp.ScoutState = BeeScoutState.Home;
        hive.Comp.ScoutFirstTripNow = true;
    }

    private void TryReplaceScout(BeehiveComponent hive)
    {
        if (hive.ScoutState != BeeScoutState.Lost || hive.OutsideScout != null || Timing.CurTime < hive.ScoutReplaceAt ||
            hive.Bees < Math.Max(1, hive.ScoutReplaceMinBees))
            return;

        hive.ScoutState = BeeScoutState.Home;
        _errands.TrimForagers(hive);
    }

    /// <summary>
    /// Removes a worker if possible, otherwise the last scout at home.
    /// </summary>
    public bool RemoveHomeBee(Entity<BeehiveComponent> hive)
    {
        var comp = hive.Comp;
        if (comp.Bees <= 0)
            return false;

        var scoutLeft = WorkersAtHome(comp) == 0 && comp.ScoutState == BeeScoutState.Home;
        comp.Bees--;
        if (scoutLeft)
        {
            RecallScout(comp);
            LoseScout(comp, TimeSpan.Zero);
        }

        _errands.TrimForagers(comp);
        return true;
    }

    internal void ClearHomeBees(BeehiveComponent hive)
    {
        hive.Bees = 0;
        if (hive.ScoutState == BeeScoutState.Home)
            LoseScout(hive, TimeSpan.Zero);

        RecallScout(hive);
        _errands.TrimForagers(hive, all: true);
    }

    internal bool TryTakeBeeItem(Entity<BeehiveComponent> hive, Entity<BeeItemComponent> bee)
    {
        if (bee.Comp.CountedOutside || TerminatingOrDeleted(hive) || TakeBeeBlocker(hive.Comp, bee.Comp.Role) != null ||
            !TryMoveBeeOutside(hive.Comp, bee, bee.Comp.Role == BeeRole.Scout, angry: false))
            return false;

        bee.Comp.SourceHive = hive;
        bee.Comp.CountedOutside = true;
        return true;
    }

    internal bool TryReleaseDefender(Entity<BeehiveComponent> hive, Entity<BeehiveAngryBeeComponent> bee, bool scout)
    {
        if (bee.Comp.Counted || !TryMoveBeeOutside(hive.Comp, bee, scout, angry: true))
            return false;

        bee.Comp.Hive = hive;
        bee.Comp.Scout = scout;
        bee.Comp.Counted = true;
        return true;
    }

    private bool TryMoveBeeOutside(BeehiveComponent hive, EntityUid bee, bool scout, bool angry)
    {
        if (scout ? ScoutsAtHome(hive) == 0 || hive.OutsideScout != null : WorkersAtHome(hive) == 0)
            return false;

        hive.Bees--;
        hive.OutBees++;
        if (angry)
            hive.AngryOut++;

        if (scout)
        {
            hive.ScoutState = BeeScoutState.Outside;
            hive.OutsideScout = bee;
            RecallScout(hive);
        }

        _errands.TrimForagers(hive);
        return true;
    }

    internal void EndDefender(Entity<BeehiveAngryBeeComponent> bee, bool returned)
    {
        if (!bee.Comp.Counted)
            return;

        bee.Comp.Counted = false;
        if (bee.Comp.Hive is not { } home || TerminatingOrDeleted(home) ||
            !TryComp<BeehiveComponent>(home, out var hive))
            return;

        SettleOutsideBee((home, hive), bee, bee.Comp.Scout, angry: true,
            returned && !EntityManager.IsQueuedForDeletion(bee), hive.ScoutReplaceDelay);
        UpdateAmbience((home, hive));
    }

    private void SettleOutsideBee(Entity<BeehiveComponent> hive, EntityUid bee, bool scout, bool angry,
        bool returned, TimeSpan scoutReplaceDelay)
    {
        var comp = hive.Comp;
        // An ordinary item cannot settle a defender's reserve, or vice versa.
        if (angry ? comp.AngryOut <= 0 || comp.OutBees < comp.AngryOut : comp.OutBees <= comp.AngryOut)
        {
            Log.Warning($"{ToPrettyString(hive)} has no matching outside reserve for {ToPrettyString(bee)}.");
            return;
        }

        comp.OutBees--;
        if (angry)
            comp.AngryOut--;

        var ownsScout = scout && comp.OutsideScout == bee;
        if (ownsScout)
        {
            comp.OutsideScout = null;
            if (returned)
                comp.ScoutState = BeeScoutState.Home;
            else
                LoseScout(comp, scoutReplaceDelay);
        }

        if (returned && (!scout || ownsScout))
            comp.Bees++;
    }

    private void LoseScout(BeehiveComponent hive, TimeSpan delay)
    {
        hive.ScoutState = BeeScoutState.Lost;
        hive.ScoutReplaceAt = Timing.CurTime + delay;
    }

    internal void TrackScoutFlight(BeehiveComponent hive, EntityUid flyer)
    {
        hive.ScoutFlyer = flyer;
    }

    internal bool CompleteScoutFlight(BeehiveComponent hive, EntityUid flyer)
    {
        if (hive.ScoutFlyer != flyer)
            return false;

        hive.ScoutFlyer = null;
        return true;
    }

    internal void LoseScoutFlight(Entity<BeehiveComponent> hive, EntityUid flyer)
    {
        if (!CompleteScoutFlight(hive.Comp, flyer) || ScoutsAtHome(hive.Comp) == 0)
            return;

        hive.Comp.Bees--;
        LoseScout(hive.Comp, hive.Comp.ScoutReplaceDelay);
        _errands.TrimForagers(hive.Comp);
    }

    /// <summary>
    /// Recalls the visual flight without withdrawing its scout from the population.
    /// </summary>
    public void RecallScout(BeehiveComponent hive)
    {
        if (hive.ScoutFlyer is not { } flyer)
            return;

        CompleteScoutFlight(hive, flyer);
        if (!TerminatingOrDeleted(flyer))
            QueueDel(flyer);
    }

    internal bool ScoutFlying(BeehiveComponent hive)
    {
        if (hive.ScoutFlyer is not { } flyer)
            return false;

        if (!TerminatingOrDeleted(flyer))
            return true;

        CompleteScoutFlight(hive, flyer);
        return false;
    }
}
