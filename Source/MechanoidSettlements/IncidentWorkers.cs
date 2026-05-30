using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MechanoidSettlements
{
    /// <summary>
    /// Spawns a new mechanoid outpost on the world map.
    /// Fires when conditions are met (threat points, no existing nearby settlement).
    /// </summary>
    public class IncidentWorker_SpawnMechanoidSettlement : IncidentWorker
    {
        private const int MinDistanceFromPlayer = 5;
        private const int MaxDistanceFromPlayer = 35;
        private const int MinDistanceBetweenSettlements = 8;

        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!base.CanFireNowSub(parms)) return false;

            // Need at least one player colony
            if (!Find.WorldObjects.Settlements.Any(s => s.Faction == Faction.OfPlayer))
                return false;

            // Find a valid spawn tile
            return TryFindSettlementTile(out _);
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (!TryFindSettlementTile(out int tile))
            {
                Log.Warning("[MechanoidSettlements] Could not find valid tile for mechanoid settlement.");
                return false;
            }

            // Get or create mechanoid settlement faction
            Faction mechanoidFaction = GetOrCreateMechanoidFaction();
            if (mechanoidFaction == null)
            {
                Log.Warning("[MechanoidSettlements] Could not find or create mechanoid faction.");
                return false;
            }

            var outpostDef = DefDatabase<WorldObjectDef>.GetNamedSilentFail("MechanoidSettlement_Outpost");
            if (outpostDef == null)
            {
                Log.Error("[MechanoidSettlements] MechanoidSettlement_Outpost def not found!");
                return false;
            }

            var settlement = (MechanoidSettlementObject)WorldObjectMaker.MakeWorldObject(outpostDef);
            settlement.Tile = tile;
            settlement.SetFaction(mechanoidFaction);
            Find.WorldObjects.Add(settlement);

            // Send letter
            SendStandardLetter(parms, settlement);

            return true;
        }

        private bool TryFindSettlementTile(out int tile)
        {
            tile = -1;
            var playerSettlements = Find.WorldObjects.Settlements
                .Where(s => s.Faction == Faction.OfPlayer)
                .ToList();

            if (!playerSettlements.Any()) return false;

            var existingMechSettlements = Find.WorldObjects.AllWorldObjects
                .OfType<MechanoidSettlementObject>()
                .ToList();

            // Try random tiles near player colonies
            for (int attempt = 0; attempt < 100; attempt++)
            {
                var nearPlayer = playerSettlements.RandomElement();
                int candidateTile = Find.WorldGrid.FindTileByFeatures(
                    nearPlayer.Tile,
                    MinDistanceFromPlayer,
                    MaxDistanceFromPlayer,
                    (t) => IsValidSettlementTile(t, existingMechSettlements)
                );

                if (candidateTile >= 0)
                {
                    tile = candidateTile;
                    return true;
                }
            }

            return false;
        }

        private bool IsValidSettlementTile(int tile, List<MechanoidSettlementObject> existing)
        {
            var tileData = Find.WorldGrid[tile];
            if (tileData.WaterCovered) return false;
            if (Find.WorldObjects.AnyWorldObjectAt(tile)) return false;

            // Not too close to other mechanoid settlements
            foreach (var settlement in existing)
            {
                if (Find.WorldGrid.TraversalDistanceBetween(tile, settlement.Tile) < MinDistanceBetweenSettlements)
                    return false;
            }

            return true;
        }

        private Faction GetOrCreateMechanoidFaction()
        {
            var factionDef = DefDatabase<FactionDef>.GetNamedSilentFail("MechanoidSettlement_Faction");
            if (factionDef == null) return null;

            var existing = Find.FactionManager.AllFactions
                .FirstOrDefault(f => f.def == factionDef);

            if (existing != null) return existing;

            // Create faction if it doesn't exist
            Faction newFaction = FactionGenerator.NewGeneratedFaction(new FactionGeneratorParms(factionDef));
            Find.FactionManager.Add(newFaction);
            return newFaction;
        }
    }

    /// <summary>
    /// Fires a letter when an existing mechanoid settlement upgrades to a higher tier.
    /// The actual upgrade logic is in MechanoidSettlementObject.TryGrowSettlement().
    /// </summary>
    public class IncidentWorker_MechanoidSettlementGrows : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms) => true;

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            // Letter is sent, actual settlement object handles the tier upgrade
            SendStandardLetter(parms, null);
            return true;
        }
    }

    /// <summary>
    /// Launches a raid from a mechanoid settlement toward the player colony.
    /// </summary>
    public class IncidentWorker_MechanoidSettlementRaid : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!base.CanFireNowSub(parms)) return false;
            if (parms.target == null) return false;

            // Need a valid map target
            var map = parms.target as Map;
            return map != null;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (parms.target == null) return false;
            var map = parms.target as Map;
            if (map == null) return false;

            // Set mechanoid faction
            var factionDef = DefDatabase<FactionDef>.GetNamedSilentFail("MechanoidSettlement_Faction");
            if (factionDef != null)
            {
                parms.faction = Find.FactionManager.AllFactions
                    .FirstOrDefault(f => f.def == factionDef)
                    ?? parms.faction;
            }

            if (parms.faction == null) return false;

            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;

            // Use vanilla raid incident execution
            var raidIncident = DefDatabase<IncidentDef>.GetNamed("RaidMechanoids", false)
                            ?? DefDatabase<IncidentDef>.GetNamed("Raid");

            if (raidIncident?.Worker == null) return false;

            // Send letter before executing
            SendStandardLetter(parms, map.Parent);

            return raidIncident.Worker.TryExecute(parms);
        }
    }
}
