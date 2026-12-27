using Content.Server._RedStar.Beekeeping.Components;
using Content.Server._RedStar.Beekeeping.Data;
using Content.Server._RedStar.Beekeeping.Events;
using Content.Server.NPC.HTN;
using Content.Shared._RedStar.Beekeeping.Components;
using Content.Shared._RedStar.Beekeeping.Data;
using Content.Shared._RedStar.Beekeeping.Systems;
using Content.Shared._RedStar.Beekeeping.Visuals;
using Content.Shared.Audio;
using Content.Shared.Damage.Systems;
using Content.Shared.Item;
using Content.Shared.Mobs;
using Robust.Shared.Containers;
using Robust.Shared.Spawners;

namespace Content.Server._RedStar.Beekeeping.Systems;

/// <summary>
/// Caught by hand, hurt, killed or lost on the way: what the colony makes of it.
/// </summary>
public sealed partial class BeeErrandSystem
{
    /// <summary>
    /// A bee in the air is picked up like any small creature: a worker on its way to a flower, or a bee flying home. Not
    /// while it is inside a flower, a vent or the hive, and not the scout on its trip or a bee on any other errand.
    /// </summary>
    [SubscribeLocalEvent]
    private void OnPickupAttempt(Entity<BeeErrandComponent> ent, ref GettingPickedUpAttemptEvent args)
    {
        if (ent.Comp.Ended || EntityManager.IsQueuedForDeletion(ent.Owner) || ent.Comp.Act != BeeErrandAct.None ||
            ent.Comp.Kind is not (BeeErrandKind.Forage or BeeErrandKind.Return) ||
            ent.Comp.Kind == BeeErrandKind.Forage && !CanCatchForager(ent.Comp.Hive))
        {
            args.Cancel();
        }
    }

    private bool CanCatchForager(EntityUid hive)
    {
        return !TerminatingOrDeleted(hive) && TryComp<BeehiveComponent>(hive, out var comp) &&
               _hive.TakeBeeBlocker(comp, BeeRole.Pollinator) == null;
    }

    /// <summary>
    /// Held or packed away, a bee leaves its errand, keeps still and buzzes quietly.
    /// </summary>
    [SubscribeLocalEvent]
    private void OnBeeContained(Entity<BeeItemComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        if (TryComp<BeeErrandComponent>(ent, out var errand))
            Catch(ent, (ent, errand), args.Container.Owner);

        _npc.SleepNPC(ent);
        SetHeldSound(ent, true);
    }

    /// <summary>
    /// Let go, a bee flies home by itself.
    /// </summary>
    [SubscribeLocalEvent]
    private void OnBeeLetGo(Entity<BeeItemComponent> ent, ref EntGotRemovedFromContainerMessage args)
    {
        if (TerminatingOrDeleted(ent) || _container.IsEntityInContainer(ent))
            return;

        SetHeldSound(ent, false);
        FlyHome(ent);
    }

    /// <summary>
    /// A free bee taken out of a hive flies back into it; one with no hive to go to flies about until its time is up.
    /// </summary>
    public void FlyHome(Entity<BeeItemComponent> bee)
    {
        if (bee.Comp.CountedOutside && bee.Comp.SourceHive is { } hive && !TerminatingOrDeleted(hive))
        {
            SendHome(bee, hive);
            return;
        }

        if (TryComp<HTNComponent>(bee, out var htn))
            _npc.WakeNPC(bee, htn);
    }

    /// <summary>
    /// The bee leaves its errand without being lost. A worker caught on its way is counted outside its hive, like one
    /// taken out.
    /// </summary>
    private void Catch(Entity<BeeItemComponent> bee, Entity<BeeErrandComponent> errand, EntityUid holder)
    {
        // A forced insertion can skip the pickup attempt. Only an active forager can
        // become a new item reserve; a returning item already has one.
        if (errand.Comp.Ended || EntityManager.IsQueuedForDeletion(bee) ||
            errand.Comp.Kind is not (BeeErrandKind.Forage or BeeErrandKind.Return))
        {
            if (errand.Comp.Kind == BeeErrandKind.Scout &&
                TryComp<BeehiveComponent>(errand.Comp.Hive, out var owner))
                _hive.CompleteScoutFlight(owner, bee);

            End(errand);
            return;
        }

        if (errand.Comp.Kind == BeeErrandKind.Forage)
        {
            var hiveUid = errand.Comp.Hive;
            if (TerminatingOrDeleted(hiveUid) || !TryComp<BeehiveComponent>(hiveUid, out var comp) ||
                !comp.Foragers.Remove(bee) || !_hive.TryTakeBeeItem((hiveUid, comp), bee))
            {
                End(errand);
                return;
            }

            _popup.PopupEntity(Loc.GetString("beekeeping-forager-caught"), holder, holder);
        }

        errand.Comp.Ended = true;
        Hide(bee, false);
        SetSize(bee, BeeFlightSize.Full);
        RemComp<BeeErrandComponent>(bee);
    }

    private void SetHeldSound(Entity<BeeItemComponent> bee, bool held)
    {
        if (!TryComp<AmbientSoundComponent>(bee, out var ambient))
            return;

        bee.Comp.FreeSound ??= ambient.Sound;
        var sound = held ? bee.Comp.HeldSound : bee.Comp.FreeSound;
        if (ambient.Sound != sound)
            _ambient.SetSound(bee, sound, ambient);
    }

    /// <summary>
    /// Someone hurt a forager or the scout: the colony may send angry bees after them (the angry hive decides).
    /// </summary>
    [SubscribeLocalEvent]
    private void OnDamaged(Entity<BeeErrandComponent> ent, ref DamageDealtEvent args)
    {
        if (ent.Comp.Kind is not (BeeErrandKind.Forage or BeeErrandKind.Scout) ||
            args.Origin is not { } attacker ||
            !args.Damage.AnyPositive() ||
            TerminatingOrDeleted(ent.Comp.Hive))
        {
            return;
        }

        var ev = new BeeErrandAttackedEvent(ent, ent.Comp.Hive, attacker);
        RaiseLocalEvent(ref ev);
    }

    /// <summary>
    /// A killed bee is gone at once; it never makes it home.
    /// </summary>
    [SubscribeLocalEvent]
    private void OnMobStateChanged(Entity<BeeErrandComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Dead)
            return;

        QueueDel(ent);
        // Settle immediately so a recall or a trim in the same tick cannot undo the loss.
        LoseErrand(ent);
    }

    [SubscribeLocalEvent]
    private void OnVisualFlightExpired(Entity<BeeErrandComponent> ent, ref TimedDespawnEvent args)
    {
        if (ent.Comp.Ended || ent.Comp.Kind is not (BeeErrandKind.Forage or BeeErrandKind.Scout))
            return;

        // A visual trip that could not finish does not undo the colony's simulated work or cost a bee.
        if (ent.Comp.Kind == BeeErrandKind.Scout && TryComp<BeehiveComponent>(ent.Comp.Hive, out var hive))
            _hive.CompleteScoutFlight(hive, ent);

        End(ent);
    }

    [SubscribeLocalEvent]
    private void OnTerminating(Entity<BeeErrandComponent> ent, ref EntityTerminatingEvent args)
    {
        LoseErrand(ent);
    }

    private void LoseErrand(Entity<BeeErrandComponent> ent)
    {
        if (ent.Comp.Ended || TerminatingOrDeleted(ent.Comp.Hive) || !TryComp<BeehiveComponent>(ent.Comp.Hive, out var hive))
            return;

        ent.Comp.Ended = true;
        if (ent.Comp.Kind is BeeErrandKind.Forage or BeeErrandKind.Hunt)
        {
            if (hive.Foragers.Remove(ent) && SharedBeehiveSystem.WorkersAtHome(hive) > 0)
                _hive.RemoveHomeBee((ent.Comp.Hive, hive));
        }
        else if (ent.Comp.Kind == BeeErrandKind.Scout)
        {
            _hive.LoseScoutFlight((ent.Comp.Hive, hive), ent);
        }

        var ev = new BeeErrandLostEvent(ent, ent.Comp.Hive, ent.Comp.Kind);
        RaiseLocalEvent(ref ev);
    }
}
