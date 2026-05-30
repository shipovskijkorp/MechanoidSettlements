using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MechanoidSettlements
{
    /// <summary>
    /// World-level component that tracks the overall state of mechanoid settlements
    /// and coordinates global threat level changes.
    /// </summary>
    public class MechanoidSettlementTracker : WorldComponent
    {
        // Global threat multiplier — increases when settlements grow, decreases when destroyed
        public float globalThreatModifier = 1.0f;

        // Total settlements destroyed by player (for statistics/achievements)
        public int settlementsDestroyed = 0;

        // Cooldown ticks before a new settlement can spawn after one is destroyed
        private int spawnCooldownTicks = 0;

        private const int SpawnCooldownDaysAfterDestruction = 10;

        public MechanoidSettlementTracker(World world) : base(world) { }

        public override void WorldComponentTick()
        {
            base.WorldComponentTick();

            if (spawnCooldownTicks > 0)
                spawnCooldownTicks--;

            // Slowly increase global threat over time (every 3 days)
            if (Find.TickManager.TicksGame % (60000 * 3) == 0)
            {
                globalThreatModifier = Math.Min(globalThreatModifier + 0.05f, 3.0f);
            }
        }

        /// <summary>
        /// Called when the player destroys a mechanoid settlement.
        /// Applies global threat reduction based on tier.
        /// </summary>
        public void OnSettlementDestroyed(MechanoidSettlementTier tier)
        {
            settlementsDestroyed++;
            spawnCooldownTicks = (int)(60000 * SpawnCooldownDaysAfterDestruction);

            float reduction = tier switch
            {
                MechanoidSettlementTier.Outpost => 0.1f,
                MechanoidSettlementTier.Hive => 0.25f,
                MechanoidSettlementTier.CommandNexus => 0.6f,
                _ => 0.1f
            };

            globalThreatModifier = Math.Max(0.5f, globalThreatModifier - reduction);

            Log.Message($"[MechanoidSettlements] Settlement destroyed (tier: {tier}). " +
                        $"Global threat modifier: {globalThreatModifier:F2}. " +
                        $"Total destroyed: {settlementsDestroyed}");
        }

        public bool IsSpawnOnCooldown => spawnCooldownTicks > 0;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref globalThreatModifier, "globalThreatModifier", 1.0f);
            Scribe_Values.Look(ref settlementsDestroyed, "settlementsDestroyed", 0);
            Scribe_Values.Look(ref spawnCooldownTicks, "spawnCooldownTicks", 0);
        }
    }
}
