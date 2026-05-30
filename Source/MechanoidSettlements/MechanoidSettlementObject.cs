using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using UnityEngine;

namespace MechanoidSettlements
{
    /// <summary>
    /// Tier levels for mechanoid settlements.
    /// </summary>
    public enum MechanoidSettlementTier
    {
        Outpost,
        Hive,
        CommandNexus
    }

    /// <summary>
    /// World object representing a mechanoid settlement on the world map.
    /// Handles growth, raid generation, and destruction logic.
    /// </summary>
    public class MechanoidSettlementObject : WorldObject
    {
        // Days since this settlement was established
        private int ticksAlive = 0;

        // Accumulated threat level - increases over time, decreases when raids launch
        private float threatLevel = 1.0f;

        // Current defense strength (HP equivalent for world-map attacks)
        private float currentDefenseHP;

        private WorldObjectComp_MechanoidSettlement SettlementComp =>
            GetComponent<WorldObjectComp_MechanoidSettlement>();

        public MechanoidSettlementTier CurrentTier => SettlementComp?.settlementTier ?? MechanoidSettlementTier.Outpost;

        public float ThreatLevel => threatLevel;

        public override void PostAdd()
        {
            base.PostAdd();
            var comp = SettlementComp;
            if (comp != null)
                currentDefenseHP = comp.Props.baseDefenseStrength;

            Log.Message($"[MechanoidSettlements] Settlement spawned at tile {Tile}, tier: {CurrentTier}");
        }

        public override void Tick()
        {
            base.Tick();
            ticksAlive++;

            // Update threat level periodically (every in-game hour)
            if (ticksAlive % 2500 == 0)
            {
                UpdateThreatLevel();
                TryGrowSettlement();
                TryGenerateRaid();
            }
        }

        private void UpdateThreatLevel()
        {
            // Threat grows slowly over time
            threatLevel = Mathf.Min(threatLevel + 0.01f, 5.0f);
        }

        private void TryGrowSettlement()
        {
            var comp = SettlementComp;
            if (comp == null || comp.Props.growthDaysToNextTier < 0) return;
            if (comp.Props.nextTierDef.NullOrEmpty()) return;

            float daysAlive = ticksAlive / 60000f;
            if (daysAlive >= comp.Props.growthDaysToNextTier)
            {
                GrowToNextTier(comp.Props.nextTierDef);
            }
        }

        private void GrowToNextTier(string nextDefName)
        {
            var nextDef = DefDatabase<WorldObjectDef>.GetNamedSilentFail(nextDefName);
            if (nextDef == null)
            {
                Log.Warning($"[MechanoidSettlements] Could not find next tier def: {nextDefName}");
                return;
            }

            int tile = Tile;
            Faction faction = Faction;

            // Fire the grows incident for narrative letter
            Find.Storyteller.incidentQueue.Add(
                IncidentDefOf.MechanoidSettlement_SettlementGrows,
                Find.TickManager.TicksGame + 1,
                new IncidentParms { target = Find.World }
            );

            // Remove current settlement and spawn upgraded one
            Find.WorldObjects.Remove(this);
            var newSettlement = (MechanoidSettlementObject)WorldObjectMaker.MakeWorldObject(nextDef);
            newSettlement.Tile = tile;
            newSettlement.SetFaction(faction);
            Find.WorldObjects.Add(newSettlement);

            Log.Message($"[MechanoidSettlements] Settlement at tile {tile} upgraded to {nextDefName}");
        }

        private void TryGenerateRaid()
        {
            // Only raid if there is a player colony in range
            var playerSettlements = Find.WorldObjects.Settlements
                .Where(s => s.Faction == Faction.OfPlayer)
                .ToList();

            if (!playerSettlements.Any()) return;

            // Random chance based on threat level and proximity
            float raidChance = 0.02f * threatLevel;
            if (Rand.Value > raidChance) return;

            // Find closest player colony
            var closest = playerSettlements
                .OrderBy(s => Find.WorldGrid.TraversalDistanceBetween(Tile, s.Tile))
                .First();

            int distance = Find.WorldGrid.TraversalDistanceBetween(Tile, closest.Tile);
            if (distance > 40) return; // Too far to raid

            var comp = SettlementComp;
            float raidPoints = StorytellerUtility.DefaultThreatPointsNow(Find.World)
                * (comp?.Props.raidPointMultiplier ?? 1.0f)
                * threatLevel;

            IncidentParms parms = new IncidentParms
            {
                target = closest.Map ?? Find.AnyPlayerHomeMap,
                points = raidPoints,
                faction = Faction,
                raidStrategy = RaidStrategyDefOf.ImmediateAttack,
                raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn
            };

            if (parms.target == null) return;

            var incidentDef = DefDatabase<IncidentDef>.GetNamedSilentFail("MechanoidSettlement_RaidFromSettlement");
            if (incidentDef != null)
            {
                Find.Storyteller.incidentQueue.Add(incidentDef, Find.TickManager.TicksGame + Rand.Range(500, 2000), parms);
                // Reduce threat after launching raid
                threatLevel = Mathf.Max(1.0f, threatLevel - 0.5f);
            }
        }

        /// <summary>
        /// Called when the settlement is attacked and destroyed by the player.
        /// </summary>
        public void OnSettlementDestroyed()
        {
            // Reward: scatter loot on defeat map or send caravan loot
            SpawnDefeatLoot();

            // Reduce overall mechanoid threat for a period
            var tracker = Find.World.GetComponent<MechanoidSettlementTracker>();
            tracker?.OnSettlementDestroyed(CurrentTier);

            Messages.Message(
                "MechanoidSettlement_Destroyed".Translate(CurrentTier.ToString()),
                MessageTypeDefOf.PositiveEvent
            );

            Find.WorldObjects.Remove(this);
        }

        private void SpawnDefeatLoot()
        {
            // Loot varies by tier
            var map = Find.AnyPlayerHomeMap;
            if (map == null) return;

            IntVec3 dropSpot = DropCellFinder.TradeDropSpot(map);
            var tier = CurrentTier;

            List<Thing> loot = new List<Thing>();

            // Steel and components for all tiers
            loot.Add(ThingMaker.MakeThing(ThingDefOf.Steel));
            loot.Last().stackCount = tier == MechanoidSettlementTier.Outpost ? 50 :
                                     tier == MechanoidSettlementTier.Hive ? 150 : 400;

            loot.Add(ThingMaker.MakeThing(ThingDefOf.ComponentIndustrial));
            loot.Last().stackCount = tier == MechanoidSettlementTier.Outpost ? 5 :
                                     tier == MechanoidSettlementTier.Hive ? 15 : 40;

            if (tier >= MechanoidSettlementTier.Hive)
            {
                loot.Add(ThingMaker.MakeThing(ThingDefOf.ComponentSpacer));
                loot.Last().stackCount = tier == MechanoidSettlementTier.Hive ? 3 : 12;
            }

            // Drop loot as pods
            DropPodUtility.DropThingsNear(dropSpot, map, loot, 110, canRoofPunch: true);
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var g in base.GetGizmos())
                yield return g;

            // Show threat level info gizmo
            yield return new Command_Action
            {
                defaultLabel = "MS_ThreatLevel".Translate(),
                defaultDesc = "MS_ThreatLevelDesc".Translate(threatLevel.ToString("F1"), CurrentTier.ToString()),
                icon = ContentFinder<Texture2D>.Get("UI/Commands/Attack", true),
                action = () => { /* info only */ }
            };
        }

        public override string GetInspectString()
        {
            return base.GetInspectString() + "\n" +
                "MS_ThreatLevel".Translate() + ": " + threatLevel.ToString("F1") + "\n" +
                "MS_Tier".Translate() + ": " + CurrentTier.ToString();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref ticksAlive, "ticksAlive", 0);
            Scribe_Values.Look(ref threatLevel, "threatLevel", 1.0f);
            Scribe_Values.Look(ref currentDefenseHP, "currentDefenseHP", 200f);
        }
    }
}
