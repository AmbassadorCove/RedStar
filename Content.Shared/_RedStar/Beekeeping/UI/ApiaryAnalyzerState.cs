using System.Linq;
using Content.Shared._RedStar.Beekeeping.Data;
using Content.Shared._RedStar.Beekeeping.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._RedStar.Beekeeping.UI;

/// <summary>
/// What the apiary analyzer shows. A hive fills the colony part, a queen or a bee only the traits and its own lines.
/// No timers: admins read those in View Variables.
/// </summary>
[Serializable, NetSerializable]
public sealed class ApiaryAnalyzerState : BoundUserInterfaceState
{
    public NetEntity Target;
    public ApiaryScanKind Kind;

    /// <summary>
    /// The traits of the queen (or of the hive's queen) or of the bee.
    /// </summary>
    public List<ProtoId<BeeTraitPrototype>> Traits = new();

    /// <summary>
    /// Traits nobody has seen at work yet: only how many. They are not in <see cref="Traits"/> or <see cref="Totals"/>.
    /// </summary>
    public int HiddenTraits;

    public BeeTraitTotals Totals = new();

    /// <summary>
    /// A queen is known: the scanned one or the one in the hive.
    /// </summary>
    public bool HasQueen;

    public int UsedSlots;
    public int Instability;
    public BeehiveDiet Diet;

    /// <summary>
    /// A meat hive: pieces of meat that would fall out if it were broken now, the most it gives, the bites on the dead
    /// that add one more piece, the chance of each kind and what the hive holds.
    /// </summary>
    public int MeatDrops;
    public int MeatMax;
    public int MeatBase;
    public int MeatPerDrop;
    public List<ApiaryMeatChance> MeatChances = new();
    public List<ApiaryReagentData> Chemicals = new();
    public int Slots;
    public float Payload;
    public float PayloadCap;

    /// <summary>
    /// A scanned queen: what a syringe of each reagent does to her and how far along she is.
    /// </summary>
    public ApiaryQueenFeeding? Feeding;

    #region Hive

    public bool Wild;
    /// <summary>
    /// Total occupied places, including the queen and bees temporarily away.
    /// </summary>
    public int ColonySize;
    public int Workers;
    public int OutBees;
    public int MaxBees;
    public float Nectar;
    public float MaxNectar;
    public ApiaryNectarUse NectarUse;

    /// <summary>
    /// Whether the colony is growing: there is a queen, the hive works, workers are at home, there is room for more
    /// bees and nectar is in stock or on its way.
    /// </summary>
    public bool BroodGoing;

    /// <summary>
    /// Workers flying to the trays and back right now.
    /// </summary>
    public int Foraging;
    public int Combs;
    public int MaxCombs;
    public float Health;
    public float MaxHealth;
    public bool HasEgg;

    /// <summary>
    /// The egg will turn into a swarm unless the jelly is collected.
    /// </summary>
    public bool SwarmComing;
    public List<ApiaryFrameData> Frames = new();
    public List<ApiaryTrayData> Trays = new();

    #endregion

    #region Bee

    public int Charges;

    /// <summary>
    /// The scout's own hive still stands, so it has somewhere to bring its trays.
    /// </summary>
    public bool HiveKnown;

    public int Memory;
    public int MemoryLimit;

    #endregion

    /// <summary>
    /// Compares the complete snapshot, including values within its ordered lists.
    /// </summary>
    public bool HasSameData(ApiaryAnalyzerState other)
        => Target == other.Target &&
           Kind == other.Kind &&
           Traits.SequenceEqual(other.Traits) &&
           HiddenTraits == other.HiddenTraits &&
           Totals.Equals(other.Totals) &&
           HasQueen == other.HasQueen &&
           UsedSlots == other.UsedSlots &&
           Instability == other.Instability &&
           Diet == other.Diet &&
           MeatDrops == other.MeatDrops &&
           MeatMax == other.MeatMax &&
           MeatBase == other.MeatBase &&
           MeatPerDrop == other.MeatPerDrop &&
           MeatChances.SequenceEqual(other.MeatChances) &&
           Chemicals.SequenceEqual(other.Chemicals) &&
           Slots == other.Slots &&
           Payload.Equals(other.Payload) &&
           PayloadCap.Equals(other.PayloadCap) &&
           Feeding == other.Feeding &&
           Wild == other.Wild &&
           ColonySize == other.ColonySize &&
           Workers == other.Workers &&
           OutBees == other.OutBees &&
           MaxBees == other.MaxBees &&
           Nectar.Equals(other.Nectar) &&
           MaxNectar.Equals(other.MaxNectar) &&
           NectarUse == other.NectarUse &&
           BroodGoing == other.BroodGoing &&
           Foraging == other.Foraging &&
           Combs == other.Combs &&
           MaxCombs == other.MaxCombs &&
           Health.Equals(other.Health) &&
           MaxHealth.Equals(other.MaxHealth) &&
           HasEgg == other.HasEgg &&
           SwarmComing == other.SwarmComing &&
           Frames.SequenceEqual(other.Frames) &&
           Trays.SequenceEqual(other.Trays) &&
           Charges == other.Charges &&
           HiveKnown == other.HiveKnown &&
           Memory == other.Memory &&
           MemoryLimit == other.MemoryLimit;
}
