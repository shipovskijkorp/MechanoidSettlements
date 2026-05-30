using System;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MechanoidSettlements
{
    /// <summary>
    /// Properties for the mechanoid settlement world object component.
    /// Defined per WorldObjectDef in XML.
    /// </summary>
    public class WorldObjectCompProperties_MechanoidSettlement : WorldObjectCompProperties
    {
        public MechanoidSettlementTier settlementTier = MechanoidSettlementTier.Outpost;
        public float baseDefenseStrength = 200f;
        public float raidPointMultiplier = 1.0f;
        public float growthDaysToNextTier = 15f; // -1 = never grows
        public string nextTierDef = "";

        public WorldObjectCompProperties_MechanoidSettlement()
        {
            compClass = typeof(WorldObjectComp_MechanoidSettlement);
        }
    }

    /// <summary>
    /// Runtime component attached to mechanoid settlement world objects.
    /// </summary>
    public class WorldObjectComp_MechanoidSettlement : WorldObjectComp
    {
        public MechanoidSettlementTier settlementTier => Props.settlementTier;

        public WorldObjectCompProperties_MechanoidSettlement Props =>
            (WorldObjectCompProperties_MechanoidSettlement)props;
    }
}
