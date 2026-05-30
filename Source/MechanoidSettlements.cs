using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.BaseGen;
using Verse;
using Verse.AI.Group;
using UnityEngine;

namespace MechanoidSettlements
{
    // ═══════════════════════════════════════════════════════════════════
    //  MOD INIT
    // ═══════════════════════════════════════════════════════════════════

    [StaticConstructorOnStartup]
    public static class MechanoidSettlementsMod
    {
        static MechanoidSettlementsMod()
        {
            new Harmony("shipovskijkorp.MechanoidSettlements").PatchAll();
            MechanoidWorldgenVisibilityUtility.MakeFactionVisibleInWorldgen();
            Log.Message("[MechanoidSettlements] Mechanoid Collective is initializing territorial protocols...");
        }
    }



    // ═══════════════════════════════════════════════════════════════════
    //  WORLDGEN VISIBILITY — make the mech faction appear in the vanilla faction picker
    // ═══════════════════════════════════════════════════════════════════

    public static class MechanoidWorldgenVisibilityUtility
    {
        public static void MakeFactionVisibleInWorldgen()
        {
            try
            {
                FactionDef def = DefDatabase<FactionDef>.GetNamedSilentFail("MechanoidSettlers");
                if (def == null)
                    return;

                def.canMakeRandomly = true;
                def.categoryTag = "Outlander";
                def.humanlikeFaction = true;
                def.requiredCountAtGameStart = 0;
                def.maxCountAtGameStart = Mathf.Max(def.maxCountAtGameStart, 1);
                def.settlementGenerationWeight = Mathf.Max(def.settlementGenerationWeight, 1f);

                // Some RimWorld builds/modded UIs check optional visibility flags. Set them when present,
                // but do it reflectively so this stays compatible if the field does not exist.
                SetFieldIfExists(def, "hidden", false);
                SetFieldIfExists(def, "isPlayer", false);

                // Humanlike-style factions must have backstory categories or the faction picker can reject them.
                FieldInfo backstoryCategoriesField = AccessTools.Field(typeof(FactionDef), "backstoryCategories");
                if (backstoryCategoriesField != null)
                {
                    object existing = backstoryCategoriesField.GetValue(def);
                    if (existing == null)
                    {
                        backstoryCategoriesField.SetValue(def, new List<string> { "Outlander" });
                    }
                    else if (existing is List<string> categories && categories.Count == 0)
                    {
                        categories.Add("Outlander");
                    }
                }

                // Humanlike-style factions may expect a basic member kind while being generated.
                // Use a mech pawn kind so the visible faction still remains mechanically mechanoid.
                FieldInfo basicMemberKindField = AccessTools.Field(typeof(FactionDef), "basicMemberKind");
                if (basicMemberKindField != null && basicMemberKindField.GetValue(def) == null)
                {
                    PawnKindDef basicMech = DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Lancer")
                        ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Pikeman")
                        ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Mech_Scyther");
                    if (basicMech != null)
                        basicMemberKindField.SetValue(def, basicMech);
                }

                Log.Message("[MechanoidSettlements] Mechanoid faction configured for worldgen faction picker visibility.");
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Failed to configure faction visibility: " + ex);
            }
        }

        private static void SetFieldIfExists(object target, string fieldName, object value)
        {
            FieldInfo field = AccessTools.Field(target.GetType(), fieldName);
            if (field != null)
                field.SetValue(target, value);
        }
    }


    // ═══════════════════════════════════════════════════════════════════
    //  FACTION CREATION FALLBACK — normal worldgen may omit nonstandard factions
    // ═══════════════════════════════════════════════════════════════════

    public static class MechanoidFactionUtility
    {
        public static Faction EnsureFactionExists(object preferredLayer = null)
        {
            FactionDef def = MechanoidSettlementsDefs.MechanoidSettlersFaction;
            Faction faction = Find.FactionManager?.FirstFactionOfDef(def);
            if (faction != null)
                return faction;

            try
            {
                if (TryAddFactionToManager(def, preferredLayer))
                {
                    faction = Find.FactionManager?.FirstFactionOfDef(def);
                    if (faction != null)
                    {
                        Log.Message("[MechanoidSettlements] Mechanoid Collective faction was missing from worldgen and has been added by fallback.");
                        return faction;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Failed to add missing faction through FactionGenerator: " + ex);
            }

            return Find.FactionManager?.FirstFactionOfDef(def);
        }

        private static bool TryAddFactionToManager(FactionDef def, object preferredLayer)
        {
            object layer = preferredLayer ?? FindAnyPlanetLayer();

            foreach (string methodName in new[] { "AddFactionToManager", "CreateFactionAndAddToManager" })
            {
                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(typeof(FactionGenerator)).Where(m => m.Name == methodName))
                {
                    ParameterInfo[] parms = method.GetParameters();
                    if (parms.Length == 2 && parms[1].ParameterType == typeof(FactionDef) && layer != null && parms[0].ParameterType.IsInstanceOfType(layer))
                    {
                        method.Invoke(null, new object[] { layer, def });
                        return true;
                    }

                    if (parms.Length == 1 && parms[0].ParameterType == typeof(FactionDef))
                    {
                        method.Invoke(null, new object[] { def });
                        return true;
                    }
                }
            }

            return false;
        }

        private static object FindAnyPlanetLayer()
        {
            Type planetLayerType = AccessTools.TypeByName("RimWorld.Planet.PlanetLayer");
            if (planetLayerType == null || Find.World == null)
                return null;

            object layer = FindPlanetLayerInObject(Find.World, planetLayerType);
            if (layer != null)
                return layer;

            if (Find.WorldGrid != null)
            {
                layer = FindPlanetLayerInObject(Find.WorldGrid, planetLayerType);
                if (layer != null)
                    return layer;
            }

            return null;
        }

        private static object FindPlanetLayerInObject(object source, Type planetLayerType)
        {
            if (source == null)
                return null;

            Type sourceType = source.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            foreach (FieldInfo field in sourceType.GetFields(flags))
            {
                object value = null;
                try { value = field.GetValue(source); } catch { }
                object layer = ExtractPlanetLayer(value, planetLayerType);
                if (layer != null)
                    return layer;
            }

            foreach (PropertyInfo prop in sourceType.GetProperties(flags))
            {
                if (prop.GetIndexParameters().Length != 0)
                    continue;

                object value = null;
                try { value = prop.GetValue(source, null); } catch { }
                object layer = ExtractPlanetLayer(value, planetLayerType);
                if (layer != null)
                    return layer;
            }

            return null;
        }

        private static object ExtractPlanetLayer(object value, Type planetLayerType)
        {
            if (value == null)
                return null;

            if (planetLayerType.IsInstanceOfType(value))
                return value;

            if (value is IEnumerable enumerable && !(value is string))
            {
                foreach (object entry in enumerable)
                {
                    if (entry != null && planetLayerType.IsInstanceOfType(entry))
                        return entry;
                }
            }

            return null;
        }
    }

    [HarmonyPatch]
    public static class WorldGenStep_Factions_MechanoidSettlersFallbackPatch
    {
        public static MethodBase TargetMethod()
        {
            Type type = AccessTools.TypeByName("RimWorld.Planet.WorldGenStep_Factions");
            return type == null ? null : AccessTools.Method(type, "GenerateFresh");
        }

        public static void Postfix()
        {
            MechanoidFactionUtility.EnsureFactionExists();
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  SAFETY PATCHES — prevent vanilla goodwill/inspect crashes for this faction
    // ═══════════════════════════════════════════════════════════════════

    public static class MechanoidSettlementInspectUtility
    {
        public static bool IsMechanoidSettlersFaction(Faction faction)
        {
            return faction?.def?.defName == "MechanoidSettlers";
        }

        public static bool IsMechanoidSettlersGoodwillContext(object worker, Faction other)
        {
            if (IsMechanoidSettlersFaction(other))
                return true;

            if (worker == null)
                return false;

            for (Type type = worker.GetType(); type != null; type = type.BaseType)
            {
                FieldInfo field = type.GetField("faction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field != null && IsMechanoidSettlersFaction(field.GetValue(worker) as Faction))
                    return true;
            }

            return false;
        }

        public static string BuildInspectString(Settlement settlement)
        {
            List<string> lines = new List<string>();

            if (settlement?.Faction != null)
                lines.Add("Faction: " + settlement.Faction.Name);

            if (settlement?.def != null)
            {
                string tier = settlement.def.defName switch
                {
                    "MechanoidScoutOutpost" => MechanoidSettlementTier.Outpost.ToString(),
                    "MechanoidHiveCluster" => MechanoidSettlementTier.HiveCluster.ToString(),
                    "MechanoidFortressCore" => MechanoidSettlementTier.FortressCore.ToString(),
                    _ => "Mechanoid settlement"
                };

                lines.Add("Tier: " + tier);

                if (!string.IsNullOrWhiteSpace(settlement.def.description))
                    lines.Add(settlement.def.description);
            }

            return string.Join("\n", lines.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }

    [HarmonyPatch(typeof(Settlement), nameof(Settlement.GetInspectString))]
    public static class Settlement_GetInspectString_MechanoidSettlersPatch
    {
        public static bool Prefix(Settlement __instance, ref string __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(__instance?.Faction))
                return true;

            __result = MechanoidSettlementInspectUtility.BuildInspectString(__instance);
            return false;
        }
    }

    [HarmonyPatch]
    public static class MapGenerator_GenerateMap_MechanoidSettlementContentPatch
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            return AccessTools.GetDeclaredMethods(typeof(MapGenerator))
                .Where(method => method.Name == "GenerateMap" && method.ReturnType == typeof(Map));
        }

        public static void Postfix(Map __result)
        {
            if (__result == null || !MechanoidSettlementBaseGenerator.IsMechanoidSettlementMap(__result))
                return;

            MapComponent_MechanoidSettlementContent comp = __result.GetComponent<MapComponent_MechanoidSettlementContent>();
            if (comp != null && comp.Generated)
                return;

            Log.Message("[MechanoidSettlements] Mechanoid settlement map detected; injecting base content immediately.");
            if (MechanoidSettlementBaseGenerator.TryGenerate(__result))
            {
                comp?.MarkGenerated();
                return;
            }

            // Fallback for edge cases where another generator temporarily locks map data during GenerateMap postfix.
            LongEventHandler.ExecuteWhenFinished(delegate
            {
                MapComponent_MechanoidSettlementContent delayedComp = __result.GetComponent<MapComponent_MechanoidSettlementContent>();
                if (delayedComp != null && delayedComp.Generated)
                    return;

                if (MechanoidSettlementBaseGenerator.TryGenerate(__result))
                    delayedComp?.MarkGenerated();
            });
        }
    }

    [HarmonyPatch]
    public static class SymbolResolver_MannedMortar_MechanoidSettlersPatch
    {
        public static MethodBase TargetMethod()
        {
            Type type = AccessTools.TypeByName("RimWorld.BaseGen.SymbolResolver_MannedMortar");
            return type == null ? null : AccessTools.Method(type, "Resolve");
        }

        public static bool Prefix(ResolveParams rp)
        {
            if (MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(rp.faction))
                return false;

            return true;
        }
    }

    [HarmonyPatch]
    public static class Settlement_ShouldRemoveMapNow_MechanoidSettlersPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(Settlement), "ShouldRemoveMapNow");
        }

        public static bool Prefix(Settlement __instance, ref bool __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(__instance?.Faction))
                return true;

            if (__instance.HasMap && __instance.Map != null)
            {
                bool hasLivingDefenders = __instance.Map.mapPawns.AllPawnsSpawned
                    .Any(pawn => pawn?.Faction == __instance.Faction && !pawn.Dead && !pawn.Downed);

                if (hasLivingDefenders)
                {
                    __result = false;
                    return false;
                }
            }

            return true;
        }
    }

    [HarmonyPatch]
    public static class GoodwillSituationWorker_SameIdeo_MechanoidSettlersPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(AccessTools.TypeByName("RimWorld.GoodwillSituationWorker_SameIdeo"), "GetNaturalGoodwillOffset");
        }

        public static bool Prefix(object __instance, Faction other, ref int __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersGoodwillContext(__instance, other))
                return true;

            __result = 0;
            return false;
        }

        public static Exception Finalizer(Exception __exception, ref int __result)
        {
            if (__exception is NullReferenceException)
            {
                __result = 0;
                return null;
            }

            return __exception;
        }
    }

    [HarmonyPatch]
    public static class GoodwillSituationWorker_MemeCompatibility_GetNaturalGoodwillOffsetPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(AccessTools.TypeByName("RimWorld.GoodwillSituationWorker_MemeCompatibility"), "GetNaturalGoodwillOffset");
        }

        public static bool Prefix(object __instance, Faction other, ref int __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersGoodwillContext(__instance, other))
                return true;

            __result = 0;
            return false;
        }

        public static Exception Finalizer(Exception __exception, ref int __result)
        {
            if (__exception is NullReferenceException)
            {
                __result = 0;
                return null;
            }

            return __exception;
        }
    }

    [HarmonyPatch]
    public static class GoodwillSituationWorker_MemeCompatibility_AppliesPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                AccessTools.TypeByName("RimWorld.GoodwillSituationWorker_MemeCompatibility"),
                "Applies",
                new Type[] { typeof(Faction), typeof(Faction) }
            );
        }

        public static bool Prefix(Faction a, Faction b, ref bool __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(a) &&
                !MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(b))
                return true;

            __result = false;
            return false;
        }

        public static Exception Finalizer(Exception __exception, ref bool __result)
        {
            if (__exception is NullReferenceException)
            {
                __result = false;
                return null;
            }

            return __exception;
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  WORLD COMPONENT — tracks all mechanoid settlements and expansion
    // ═══════════════════════════════════════════════════════════════════

    public class WorldComponent_MechanoidSettlements : WorldComponent
    {
        // How often (in-game days) the expansion logic ticks
        private const int ExpansionCheckIntervalDays = 15;
        private const int MaxSettlements = 8;
        private const int MinDistanceBetweenSettlements = 8; // tiles
        private const int MinDistanceFromPlayer = 5;

        private int ticksUntilNextExpansion;
        private List<MechanoidSettlement> settlements = new List<MechanoidSettlement>();

        public IEnumerable<MechanoidSettlement> Settlements => settlements;

        public void RegisterSettlement(MechanoidSettlement settlement)
        {
            if (settlement == null)
                return;

            if (settlements.Any(existing => existing.Tile == settlement.Tile))
                return;

            settlements.Add(settlement);
        }

        public void RegisterExistingWorldSettlements()
        {
            foreach (Settlement worldSettlement in Find.WorldObjects.Settlements)
            {
                if (worldSettlement?.Faction?.def?.defName != "MechanoidSettlers")
                    continue;

                if (settlements.Any(existing => existing.Tile == worldSettlement.Tile))
                    continue;

                var data = new MechanoidSettlement();
                data.Initialize(worldSettlement.Tile, MechanoidSettlementTier.Outpost);
                data.WorldObjectRef = worldSettlement;
                settlements.Add(data);
            }
        }

        public bool HasNearbyMechanoidSettlement(int playerTile, int radius)
        {
            if (playerTile < 0)
                return false;

            foreach (MechanoidSettlement settlement in settlements)
            {
                if (settlement == null || settlement.Tile < 0)
                    continue;

                if (Find.WorldGrid.TraversalDistanceBetween(playerTile, settlement.Tile) <= radius)
                    return true;
            }

            foreach (Settlement worldSettlement in Find.WorldObjects.Settlements)
            {
                if (worldSettlement?.Faction?.def?.defName != "MechanoidSettlers")
                    continue;

                if (Find.WorldGrid.TraversalDistanceBetween(playerTile, worldSettlement.Tile) <= radius)
                    return true;
            }

            return false;
        }

        public bool TrySpawnOutpostNearPlayerSettlement(int playerTile)
        {
            if (playerTile < 0)
                return false;

            Faction faction = MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null)
                return false;

            if (HasNearbyMechanoidSettlement(playerTile, 8))
                return true;

            List<int> candidates = TilesInRadius(playerTile, 8)
                .Where(tile => tile != playerTile)
                .Where(tile => Find.WorldGrid.TraversalDistanceBetween(playerTile, tile) >= 4)
                .Where(tile => IsUsableSettlementTile(tile, faction))
                .Where(tile => !IsTooCloseToAnyMechanoidSettlement(tile, 4))
                .InRandomOrder()
                .ToList();

            foreach (int tile in candidates)
            {
                var settlement = new MechanoidSettlement();
                settlement.Initialize(tile, MechanoidSettlementTier.Outpost);
                RegisterSettlement(settlement);
                settlement.SpawnWorldObject();
                Log.Message($"[MechanoidSettlements] Nearby Outpost spawned around player settlement at tile {tile}.");
                return true;
            }

            Log.Warning("[MechanoidSettlements] Could not find a valid tile within 8 tiles of player settlement for nearby mechanoid outpost.");
            return false;
        }

        private bool IsTooCloseToAnyMechanoidSettlement(int tile, int minDistance)
        {
            foreach (MechanoidSettlement settlement in settlements)
            {
                if (settlement == null || settlement.Tile < 0)
                    continue;

                if (Find.WorldGrid.TraversalDistanceBetween(tile, settlement.Tile) < minDistance)
                    return true;
            }

            foreach (Settlement worldSettlement in Find.WorldObjects.Settlements)
            {
                if (worldSettlement?.Faction?.def?.defName != "MechanoidSettlers")
                    continue;

                if (Find.WorldGrid.TraversalDistanceBetween(tile, worldSettlement.Tile) < minDistance)
                    return true;
            }

            return false;
        }

        private static List<int> TilesInRadius(int origin, int radius)
        {
            HashSet<int> visited = new HashSet<int>();
            Queue<int> open = new Queue<int>();
            List<int> result = new List<int>();

            visited.Add(origin);
            open.Enqueue(origin);

            while (open.Count > 0)
            {
                int tile = open.Dequeue();
                result.Add(tile);

                if (Find.WorldGrid.TraversalDistanceBetween(origin, tile) >= radius)
                    continue;

                List<int> neighbors = new List<int>();
                TryGetTileNeighbors(tile, neighbors);
                foreach (int neighbor in neighbors)
                {
                    if (visited.Add(neighbor))
                        open.Enqueue(neighbor);
                }
            }

            return result;
        }

        private static void TryGetTileNeighbors(int tile, List<int> outNeighbors)
        {
            MethodInfo method = AccessTools.Method(Find.WorldGrid.GetType(), "GetTileNeighbors", new[] { typeof(int), typeof(List<int>) });
            if (method == null)
                return;

            try
            {
                method.Invoke(Find.WorldGrid, new object[] { tile, outNeighbors });
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Failed to read world tile neighbors: " + ex.Message);
            }
        }

        private static bool IsUsableSettlementTile(int tile, Faction faction)
        {
            if (tile < 0)
                return false;

            try
            {
                MethodInfo method = AccessTools.Method(typeof(TileFinder), "IsValidTileForNewSettlement", new[] { typeof(int), typeof(Faction) });
                if (method != null)
                    return (bool)method.Invoke(null, new object[] { tile, faction });
            }
            catch { }

            foreach (Settlement settlement in Find.WorldObjects.Settlements)
            {
                if (settlement.Tile == tile)
                    return false;
            }

            return true;
        }

        public WorldComponent_MechanoidSettlements(World world) : base(world)
        {
            ticksUntilNextExpansion = ExpansionCheckIntervalDays * GenDate.TicksPerDay;
        }

        public override void WorldComponentTick()
        {
            base.WorldComponentTick();

            ticksUntilNextExpansion--;
            if (ticksUntilNextExpansion <= 0)
            {
                ticksUntilNextExpansion = ExpansionCheckIntervalDays * GenDate.TicksPerDay;
                TryExpand();
            }
        }

        private void TryExpand()
        {
            if (settlements.Count >= MaxSettlements)
                return;

            // Probability scales with game progress
            float daysPassed = (float)GenDate.DaysPassed;
            float spawnChance = Mathf.Clamp01((daysPassed - 60f) / 300f) * 0.4f;

            if (Rand.Chance(spawnChance))
            {
                TrySpawnNewSettlement();
            }

            // Try to upgrade existing outposts
            foreach (var s in settlements.ToList())
            {
                s.TryUpgrade();
            }
        }

        private void TrySpawnNewSettlement()
        {
            int playerTile = Find.AnyPlayerHomeMap?.Tile ?? -1;
            if (playerTile < 0) return;

            // Find a valid tile
            int candidateTile = FindValidTile(playerTile);
            if (candidateTile < 0) return;

            var settlement = new MechanoidSettlement();
            settlement.Initialize(candidateTile, ChooseTierForNewSettlement());
            RegisterSettlement(settlement);
            settlement.SpawnWorldObject();

            Find.LetterStack.ReceiveLetter(
                "MS_SettlementFounded".Translate(),
                "MS_SettlementFoundedDesc".Translate(),
                LetterDefOf.ThreatSmall,
                new GlobalTargetInfo(candidateTile)
            );

            Log.Message($"[MechanoidSettlements] New outpost spawned at tile {candidateTile}");
        }

        private MechanoidSettlementTier ChooseTierForNewSettlement()
        {
            float points = MechanoidSettlementBaseGeneratorSafeThreatPoints();
            if (points >= 2800f && Rand.Chance(0.18f))
                return MechanoidSettlementTier.FortressCore;
            if (points >= 1200f && Rand.Chance(0.35f))
                return MechanoidSettlementTier.HiveCluster;
            return MechanoidSettlementTier.Outpost;
        }

        private float MechanoidSettlementBaseGeneratorSafeThreatPoints()
        {
            try
            {
                Map home = Find.Maps.Where(m => m.IsPlayerHome).OrderByDescending(m => StorytellerUtility.DefaultThreatPointsNow(m)).FirstOrDefault();
                return home == null ? 800f : StorytellerUtility.DefaultThreatPointsNow(home);
            }
            catch
            {
                return 800f;
            }
        }

        private int FindValidTile(int playerTile)
        {
            Faction faction = MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null)
                return -1;

            const int Attempts = 200;
            for (int i = 0; i < Attempts; i++)
            {
                int tile = TileFinder.RandomSettlementTileFor(faction);
                if (tile < 0) continue;

                // Minimum distance from player
                if (Find.WorldGrid.TraversalDistanceBetween(tile, playerTile) < MinDistanceFromPlayer)
                    continue;

                // Minimum distance between tracked mechanoid settlements
                bool tooClose = settlements.Any(s =>
                    Find.WorldGrid.TraversalDistanceBetween(tile, s.Tile) < MinDistanceBetweenSettlements);
                if (tooClose) continue;

                // Also avoid vanilla-generated settlements from the same faction.
                bool tooCloseToWorldObject = Find.WorldObjects.Settlements.Any(s =>
                    s?.Faction?.def?.defName == "MechanoidSettlers" &&
                    Find.WorldGrid.TraversalDistanceBetween(tile, s.Tile) < MinDistanceBetweenSettlements);
                if (tooCloseToWorldObject) continue;

                return tile;
            }
            return -1;
        }

        public void RemoveSettlement(MechanoidSettlement s)
        {
            settlements.Remove(s);
            Log.Message($"[MechanoidSettlements] Settlement at tile {s.Tile} destroyed.");
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref settlements, "settlements", LookMode.Deep);
            Scribe_Values.Look(ref ticksUntilNextExpansion, "ticksUntilNextExpansion", 0);
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  SETTLEMENT DATA
    // ═══════════════════════════════════════════════════════════════════

    public enum MechanoidSettlementTier
    {
        Outpost = 0,
        HiveCluster = 1,
        FortressCore = 2
    }

    public class MechanoidSettlement : IExposable
    {
        public int Tile;
        public MechanoidSettlementTier Tier;
        public int AgeTicks;
        public WorldObject WorldObjectRef;

        // Ticks required before upgrade attempt
        private static readonly int[] UpgradeThresholds = { 30, 90 }; // days

        public void Initialize(int tile, MechanoidSettlementTier tier)
        {
            Tile = tile;
            Tier = tier;
            AgeTicks = 0;
        }

        public void SpawnWorldObject()
        {
            var def = TierToWorldObjectDef();
            if (def == null) return;

            var faction = MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null)
            {
                Log.Warning("[MechanoidSettlements] Cannot spawn settlement world object because faction is still missing.");
                return;
            }

            var wo = (Settlement)WorldObjectMaker.MakeWorldObject(def);
            wo.Tile = Tile;
            wo.SetFaction(faction);
            Find.WorldObjects.Add(wo);
            WorldObjectRef = wo;
        }

        public void TryUpgrade()
        {
            if (Tier == MechanoidSettlementTier.FortressCore) return;

            AgeTicks += GenDate.TicksPerDay * 15; // add per-check interval
            int daysOld = AgeTicks / GenDate.TicksPerDay;
            int threshold = UpgradeThresholds[(int)Tier];

            if (daysOld >= threshold && Rand.Chance(0.3f))
            {
                Upgrade();
            }
        }

        private void Upgrade()
        {
            Tier++;
            // Remove old world object
            if (WorldObjectRef != null && !WorldObjectRef.Destroyed)
                WorldObjectRef.Destroy();

            // Spawn upgraded one
            SpawnWorldObject();

            Find.LetterStack.ReceiveLetter(
                "MS_SettlementUpgraded".Translate(),
                "MS_SettlementUpgradedDesc".Translate(Tier.ToString()),
                LetterDefOf.ThreatBig,
                new GlobalTargetInfo(Tile)
            );

            Log.Message($"[MechanoidSettlements] Settlement upgraded to {Tier} at tile {Tile}");
        }

        private WorldObjectDef TierToWorldObjectDef()
        {
            return Tier switch
            {
                MechanoidSettlementTier.Outpost      => MechanoidSettlementsDefs.OutpostDef,
                MechanoidSettlementTier.HiveCluster  => MechanoidSettlementsDefs.HiveClusterDef,
                MechanoidSettlementTier.FortressCore => MechanoidSettlementsDefs.FortressCoreDef,
                _ => null
            };
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref Tile, "tile", 0);
            Scribe_Values.Look(ref Tier, "tier", MechanoidSettlementTier.Outpost);
            Scribe_Values.Look(ref AgeTicks, "ageTicks", 0);
            Scribe_References.Look(ref WorldObjectRef, "worldObjectRef");
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  DEF SHORTCUTS — cached references to XML defs
    // ═══════════════════════════════════════════════════════════════════

    public static class MechanoidSettlementsDefs
    {
        private static FactionDef _mechFaction;
        public static FactionDef MechanoidSettlersFaction =>
            _mechFaction ??= DefDatabase<FactionDef>.GetNamed("MechanoidSettlers");

        private static WorldObjectDef _outpost;
        public static WorldObjectDef OutpostDef =>
            _outpost ??= DefDatabase<WorldObjectDef>.GetNamed("MechanoidScoutOutpost");

        private static WorldObjectDef _hive;
        public static WorldObjectDef HiveClusterDef =>
            _hive ??= DefDatabase<WorldObjectDef>.GetNamed("MechanoidHiveCluster");

        private static WorldObjectDef _fortress;
        public static WorldObjectDef FortressCoreDef =>
            _fortress ??= DefDatabase<WorldObjectDef>.GetNamed("MechanoidFortressCore");
    }


    // ═══════════════════════════════════════════════════════════════════
    //  CUSTOM WORLD OBJECT — safe inspect string for mechanoid settlements
    // ═══════════════════════════════════════════════════════════════════

    public class MechanoidSettlementSite : Settlement
    {
        public override string GetInspectString()
        {
            return MechanoidSettlementInspectUtility.BuildInspectString(this);
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  INCIDENT: FOUND NEW SETTLEMENT
    // ═══════════════════════════════════════════════════════════════════

    public class IncidentWorker_MechanoidFoundSettlement : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            return GenDate.DaysPassed >= 60 &&
                   Find.World.GetComponent<WorldComponent_MechanoidSettlements>() != null;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            var comp = Find.World.GetComponent<WorldComponent_MechanoidSettlements>();
            if (comp == null) return false;

            // The world component handles spawning; just trigger a manual one here
            // by directly calling the same logic
            int playerTile = Find.AnyPlayerHomeMap?.Tile ?? -1;
            if (playerTile < 0) return false;

            var faction = MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null) return false;

            int tile = TileFinder.RandomSettlementTileFor(faction);
            if (tile < 0) return false;

            var settlement = new MechanoidSettlement();
            settlement.Initialize(tile, MechanoidSettlementTier.Outpost);
            comp.RegisterSettlement(settlement);
            settlement.SpawnWorldObject();

            SendStandardLetter(parms, new GlobalTargetInfo(tile));
            return true;
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  INCIDENT: UPGRADE EXISTING SETTLEMENT
    // ═══════════════════════════════════════════════════════════════════

    public class IncidentWorker_MechanoidUpgradeSettlement : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            return GenDate.DaysPassed >= 120;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            var comp = Find.World.GetComponent<WorldComponent_MechanoidSettlements>();
            if (comp == null) return false;

            // Find an outpost or hive that can be upgraded
            var upgradable = comp.Settlements
                .Where(s => s.Tier < MechanoidSettlementTier.FortressCore)
                .RandomElementWithFallback(null);

            if (upgradable == null) return false;

            // Force an upgrade
            upgradable.TryUpgrade();
            SendStandardLetter(parms, new GlobalTargetInfo(upgradable.Tile));
            return true;
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  INCIDENT: RAID FROM SETTLEMENT
    // ═══════════════════════════════════════════════════════════════════

    public class IncidentWorker_MechanoidSettlementRaid : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            var comp = Find.World.GetComponent<WorldComponent_MechanoidSettlements>();
            return comp != null && comp.Settlements.Any() && GenDate.DaysPassed >= 90;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            var comp = Find.World.GetComponent<WorldComponent_MechanoidSettlements>();
            if (comp == null || !comp.Settlements.Any()) return false;

            Map map = parms.target as Map;
            if (map == null) return false;

            // Scale raid points by tier
            var nearestSettlement = comp.Settlements
                .OrderBy(s => Find.WorldGrid.TraversalDistanceBetween(s.Tile, map.Tile))
                .FirstOrDefault();

            if (nearestSettlement == null) return false;

            float tierMultiplier = nearestSettlement.Tier switch
            {
                MechanoidSettlementTier.Outpost      => 1.0f,
                MechanoidSettlementTier.HiveCluster  => 1.5f,
                MechanoidSettlementTier.FortressCore => 2.5f,
                _ => 1.0f
            };

            float colonyThreatPoints = Mathf.Max(400f, StorytellerUtility.DefaultThreatPointsNow(map));
            float requestedPoints = Mathf.Max(parms.points, colonyThreatPoints);
            float raidPoints = Mathf.Clamp(requestedPoints * tierMultiplier, 400f, colonyThreatPoints * 3.5f);

            IncidentParms raidParms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            raidParms.faction = MechanoidFactionUtility.EnsureFactionExists();
            if (raidParms.faction == null) return false;

            raidParms.points = raidPoints;
            raidParms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            raidParms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;

            if (!raidParms.faction.HostileTo(Faction.OfPlayer))
                return false;

            List<Pawn> pawns = PawnGroupMakerUtility.GeneratePawns(
                IncidentParmsUtility.GetDefaultPawnGroupMakerParms(PawnGroupKindDefOf.Combat, raidParms),
                warnOnZeroResults: false
            ).ToList();

            if (pawns.NullOrEmpty()) return false;

            // Arrive from the direction of the settlement
            IntVec3 spawnCenter;
            if (!RCellFinder.TryFindRandomPawnEntryCell(out spawnCenter, map, 0.35f))
                spawnCenter = CellFinder.RandomEdgeCell(map);

            foreach (var pawn in pawns)
            {
                IntVec3 loc = CellFinder.RandomClosewalkCellNear(spawnCenter, map, 4);
                GenSpawn.Spawn(pawn, loc, map);
            }

            LordMaker.MakeNewLord(raidParms.faction, new LordJob_AssaultColony(raidParms.faction), map, pawns);

            SendStandardLetter(parms, new GlobalTargetInfo(spawnCenter, map));
            return true;
        }
    }


    // ═══════════════════════════════════════════════════════════════════
    //  MAP CONTENT — builds a simple mechanoid base when the player enters it
    // ═══════════════════════════════════════════════════════════════════

    public class MapComponent_MechanoidSettlementContent : MapComponent
    {
        private bool generated;
        private int ticksSinceMapInit;

        public bool Generated => generated;

        public MapComponent_MechanoidSettlementContent(Map map) : base(map) { }

        public void MarkGenerated()
        {
            generated = true;
        }

        public override void MapComponentTick()
        {
            base.MapComponentTick();

            if (generated)
                return;

            ticksSinceMapInit++;
            if (ticksSinceMapInit < 5)
                return;

            if (!MechanoidSettlementBaseGenerator.IsMechanoidSettlementMap(map))
                return;

            if (MechanoidSettlementBaseGenerator.TryGenerate(map))
                generated = true;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref generated, "generated", false);
            Scribe_Values.Look(ref ticksSinceMapInit, "ticksSinceMapInit", 0);
        }
    }

    public static class MechanoidSettlementBaseGenerator
    {
        private static readonly HashSet<int> GeneratedMapIds = new HashSet<int>();

        private class BaseSettings
        {
            public int Width;
            public int Height;
            public int PawnMin;
            public int PawnMax;
            public int TurretCount;
            public int LootStacks;
            public int LootMultiplier;
        }

        public static bool IsMechanoidSettlementMap(Map map)
        {
            Settlement settlement = map?.Parent as Settlement;
            return settlement?.Faction?.def?.defName == "MechanoidSettlers";
        }

        public static bool TryGenerate(Map map)
        {
            if (map?.Parent == null)
                return false;

            if (!IsMechanoidSettlementMap(map))
                return false;

            if (GeneratedMapIds.Contains(map.uniqueID))
                return false;

            try
            {
                Generate(map);
                GeneratedMapIds.Add(map.uniqueID);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("[MechanoidSettlements] Failed to generate settlement interior: " + ex);
                return false;
            }
        }

        private static void Generate(Map map)
        {
            Settlement settlement = map.Parent as Settlement;
            Faction faction = settlement?.Faction ?? MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null)
            {
                Log.Warning("[MechanoidSettlements] Cannot generate settlement map content: faction not found.");
                return;
            }

            MechanoidSettlementTier tier = TierFromWorldObject(settlement);
            BaseSettings settings = SettingsForTier(tier);
            float playerPoints = GetPlayerThreatPoints(map);
            float strengthScale = Mathf.Clamp(playerPoints / 900f, 1f, 4.5f);
            int turretCount = Mathf.RoundToInt(settings.TurretCount * Mathf.Clamp(strengthScale, 1f, 2.8f));
            int pawnCount = Mathf.RoundToInt(Rand.RangeInclusive(settings.PawnMin, settings.PawnMax) * Mathf.Clamp(strengthScale, 1f, 2.4f));
            int lootMultiplier = Mathf.Clamp(Mathf.RoundToInt(settings.LootMultiplier * Mathf.Clamp(strengthScale, 0.75f, 1.8f)), 1, tier == MechanoidSettlementTier.FortressCore ? 4 : 2);
            int lootStacks = Mathf.Clamp(settings.LootStacks + Mathf.RoundToInt((strengthScale - 1f) * 1.5f), settings.LootStacks, settings.LootStacks + 4);

            IntVec3 center = FindSafeCenter(map);
            int width = Mathf.Min(map.Size.x - 24, Mathf.RoundToInt(settings.Width * Mathf.Clamp(1f + (strengthScale - 1f) * 0.12f, 1f, 1.35f)));
            int height = Mathf.Min(map.Size.z - 24, Mathf.RoundToInt(settings.Height * Mathf.Clamp(1f + (strengthScale - 1f) * 0.12f, 1f, 1.35f)));
            CellRect mainRect = CellRect.CenteredOn(center, width, height).ClipInsideMap(map);

            PrepareArea(map, mainRect);
            BuildMainCompound(map, faction, mainRect, tier);
            BuildInteriorRooms(map, faction, mainRect, tier);
            BuildOuterDefenses(map, faction, mainRect, tier);
            SpawnPowerAndTurrets(map, faction, mainRect, turretCount, tier);
            SpawnLoot(map, mainRect, lootStacks, lootMultiplier, tier);
            SpawnMechanoids(map, faction, center, tier, pawnCount, playerPoints);

            Log.Message($"[MechanoidSettlements] Generated {tier} interior at tile {map.Tile}. Threat points={playerPoints:F0}, scale={strengthScale:F2}, pawns={pawnCount}, turrets={turretCount}, lootMultiplier={lootMultiplier}.");
        }

        private static float GetPlayerThreatPoints(Map fallbackMap)
        {
            try
            {
                float best = 0f;
                foreach (Map map in Find.Maps)
                {
                    if (map == null || !map.IsPlayerHome)
                        continue;

                    best = Mathf.Max(best, StorytellerUtility.DefaultThreatPointsNow(map));
                }

                if (best > 0f)
                    return best;

                return Mathf.Max(500f, StorytellerUtility.DefaultThreatPointsNow(fallbackMap));
            }
            catch
            {
                return 900f;
            }
        }

        private static IntVec3 FindSafeCenter(Map map)
        {
            IntVec3 center = map.Center;
            if (center.InBounds(map))
                return center;

            if (CellFinder.TryFindRandomCell(map, c => c.Standable(map) && c.x > 30 && c.z > 30 && c.x < map.Size.x - 30 && c.z < map.Size.z - 30, out IntVec3 result))
                return result;

            return center;
        }

        private static MechanoidSettlementTier TierFromWorldObject(Settlement settlement)
        {
            switch (settlement?.def?.defName)
            {
                case "MechanoidHiveCluster":
                    return MechanoidSettlementTier.HiveCluster;
                case "MechanoidFortressCore":
                    return MechanoidSettlementTier.FortressCore;
                default:
                    return MechanoidSettlementTier.Outpost;
            }
        }

        private static BaseSettings SettingsForTier(MechanoidSettlementTier tier)
        {
            switch (tier)
            {
                case MechanoidSettlementTier.FortressCore:
                    return new BaseSettings
                    {
                        Width = 58,
                        Height = 48,
                        PawnMin = 22,
                        PawnMax = 34,
                        TurretCount = 14,
                        LootStacks = 10,
                        LootMultiplier = 2
                    };
                case MechanoidSettlementTier.HiveCluster:
                    return new BaseSettings
                    {
                        Width = 44,
                        Height = 36,
                        PawnMin = 14,
                        PawnMax = 24,
                        TurretCount = 9,
                        LootStacks = 7,
                        LootMultiplier = 1
                    };
                default:
                    return new BaseSettings
                    {
                        Width = 30,
                        Height = 24,
                        PawnMin = 7,
                        PawnMax = 12,
                        TurretCount = 5,
                        LootStacks = 4,
                        LootMultiplier = 1
                    };
            }
        }

        private static void PrepareArea(Map map, CellRect rect)
        {
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("Concrete") ?? DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile");

            foreach (IntVec3 cell in rect.Cells)
            {
                if (!cell.InBounds(map))
                    continue;

                List<Thing> things = cell.GetThingList(map).ToList();
                foreach (Thing thing in things)
                {
                    if (thing is Pawn)
                        continue;

                    if (thing.def.destroyable)
                        thing.Destroy(DestroyMode.Vanish);
                }

                if (floor != null)
                    map.terrainGrid.SetTerrain(cell, floor);
            }
        }

        private static void BuildMainCompound(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier)
        {
            ThingDef wallDef = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef doorDef = DefDatabase<ThingDef>.GetNamedSilentFail("Door");
            ThingDef stuff = DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") ?? ThingDefOf.Steel;

            IntVec3 southDoor = new IntVec3(rect.CenterCell.x, 0, rect.minZ);
            IntVec3 northDoor = new IntVec3(rect.CenterCell.x, 0, rect.maxZ);
            IntVec3 westDoor = new IntVec3(rect.minX, 0, rect.CenterCell.z);
            IntVec3 eastDoor = new IntVec3(rect.maxX, 0, rect.CenterCell.z);

            for (int layer = 0; layer < (tier == MechanoidSettlementTier.Outpost ? 1 : 2); layer++)
            {
                CellRect shell = new CellRect(rect.minX + layer, rect.minZ + layer, rect.Width - layer * 2, rect.Height - layer * 2);
                foreach (IntVec3 cell in shell.Cells)
                {
                    if (!cell.InBounds(map))
                        continue;

                    bool border = cell.x == shell.minX || cell.x == shell.maxX || cell.z == shell.minZ || cell.z == shell.maxZ;
                    if (!border)
                        continue;

                    bool door = layer == 0 && (cell == southDoor || cell == northDoor || cell == westDoor || cell == eastDoor);
                    SpawnBuilding(door ? doorDef : wallDef, cell, map, faction, stuff);
                }
            }
        }

        private static void BuildInteriorRooms(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier)
        {
            ThingDef stuff = DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") ?? ThingDefOf.Steel;
            CellRect coreRoom = CellRect.CenteredOn(rect.CenterCell, Mathf.Max(10, rect.Width / 3), Mathf.Max(8, rect.Height / 3)).ClipInsideMap(map);
            BuildInnerRoom(map, faction, coreRoom, stuff);

            CellRect lootRoom = CellRect.CenteredOn(new IntVec3(rect.maxX - 8, 0, rect.maxZ - 7), 9, 7).ClipInsideMap(map);
            BuildInnerRoom(map, faction, lootRoom, stuff);

            if (tier != MechanoidSettlementTier.Outpost)
            {
                CellRect powerRoom = CellRect.CenteredOn(new IntVec3(rect.minX + 8, 0, rect.maxZ - 7), 10, 8).ClipInsideMap(map);
                CellRect guardRoom = CellRect.CenteredOn(new IntVec3(rect.minX + 8, 0, rect.minZ + 7), 10, 8).ClipInsideMap(map);
                BuildInnerRoom(map, faction, powerRoom, stuff);
                BuildInnerRoom(map, faction, guardRoom, stuff);
            }

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                CellRect northBunker = CellRect.CenteredOn(new IntVec3(rect.CenterCell.x, 0, rect.maxZ - 8), 16, 7).ClipInsideMap(map);
                CellRect southBunker = CellRect.CenteredOn(new IntVec3(rect.CenterCell.x, 0, rect.minZ + 8), 16, 7).ClipInsideMap(map);
                BuildInnerRoom(map, faction, northBunker, stuff);
                BuildInnerRoom(map, faction, southBunker, stuff);
            }
        }

        private static void BuildInnerRoom(Map map, Faction faction, CellRect room, ThingDef stuff)
        {
            ThingDef wallDef = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef doorDef = DefDatabase<ThingDef>.GetNamedSilentFail("Door");
            IntVec3 doorSouth = new IntVec3(room.CenterCell.x, 0, room.minZ);
            IntVec3 doorNorth = new IntVec3(room.CenterCell.x, 0, room.maxZ);

            foreach (IntVec3 cell in room.Cells)
            {
                if (!cell.InBounds(map))
                    continue;

                bool border = cell.x == room.minX || cell.x == room.maxX || cell.z == room.minZ || cell.z == room.maxZ;
                if (!border)
                    continue;

                SpawnBuilding(cell == doorSouth || cell == doorNorth ? doorDef : wallDef, cell, map, faction, stuff);
            }
        }

        private static void BuildOuterDefenses(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier)
        {
            ThingDef barricade = DefDatabase<ThingDef>.GetNamedSilentFail("Barricade")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Sandbags");
            ThingDef spikeTrap = DefDatabase<ThingDef>.GetNamedSilentFail("TrapSpike");
            ThingDef stuff = ThingDefOf.Steel;

            List<IntVec3> bunkerCells = new List<IntVec3>();
            for (int x = rect.minX + 3; x <= rect.maxX - 3; x += 4)
            {
                bunkerCells.Add(new IntVec3(x, 0, rect.minZ + 2));
                bunkerCells.Add(new IntVec3(x, 0, rect.maxZ - 2));
            }
            for (int z = rect.minZ + 3; z <= rect.maxZ - 3; z += 4)
            {
                bunkerCells.Add(new IntVec3(rect.minX + 2, 0, z));
                bunkerCells.Add(new IntVec3(rect.maxX - 2, 0, z));
            }

            foreach (IntVec3 cell in bunkerCells)
            {
                if (cell.InBounds(map) && Rand.Chance(tier == MechanoidSettlementTier.Outpost ? 0.55f : 0.85f))
                    SpawnBuilding(barricade, cell, map, faction, stuff);
            }

            if (spikeTrap != null && tier != MechanoidSettlementTier.Outpost)
            {
                for (int i = 0; i < 18; i++)
                {
                    IntVec3 cell = rect.RandomCell;
                    if (cell.InBounds(map) && cell.Standable(map))
                        SpawnBuilding(spikeTrap, cell, map, faction, stuff);
                }
            }
        }

        private static void SpawnPowerAndTurrets(Map map, Faction faction, CellRect rect, int turretCount, MechanoidSettlementTier tier)
        {
            ThingDef conduit = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
            ThingDef battery = DefDatabase<ThingDef>.GetNamedSilentFail("Battery");
            ThingDef solar = DefDatabase<ThingDef>.GetNamedSilentFail("SolarGenerator");
            ThingDef chemfuelGenerator = DefDatabase<ThingDef>.GetNamedSilentFail("ChemfuelPoweredGenerator");
            ThingDef plasteel = DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") ?? ThingDefOf.Steel;

            IntVec3 center = rect.CenterCell;
            for (int x = rect.minX + 2; x <= rect.maxX - 2; x++)
            {
                SpawnBuilding(conduit, new IntVec3(x, 0, center.z), map, faction, null);
                if (tier != MechanoidSettlementTier.Outpost && x % 3 == 0)
                    SpawnBuilding(conduit, new IntVec3(x, 0, rect.minZ + 5), map, faction, null);
            }
            for (int z = rect.minZ + 2; z <= rect.maxZ - 2; z++)
            {
                SpawnBuilding(conduit, new IntVec3(center.x, 0, z), map, faction, null);
                if (tier != MechanoidSettlementTier.Outpost && z % 3 == 0)
                    SpawnBuilding(conduit, new IntVec3(rect.maxX - 6, 0, z), map, faction, null);
            }

            SpawnBuilding(battery, center + new IntVec3(-3, 0, -3), map, faction, null);
            SpawnBuilding(battery, center + new IntVec3(-5, 0, -3), map, faction, null);
            SpawnBuilding(solar, center + new IntVec3(3, 0, -3), map, faction, null);
            SpawnBuilding(chemfuelGenerator, center + new IntVec3(5, 0, -3), map, faction, null);

            List<ThingDef> turrets = TurretDefsForTier(tier);
            if (turrets.Count == 0 || turretCount <= 0)
                return;

            List<IntVec3> spots = TurretSpots(rect);
            for (int i = 0; i < turretCount && i < spots.Count; i++)
            {
                ThingDef turret = turrets[i % turrets.Count];
                SpawnBuilding(turret, spots[i], map, faction, turret.MadeFromStuff ? plasteel : null);
                SpawnBuilding(conduit, spots[i], map, faction, null);
                RingWithBarricades(map, faction, spots[i]);
            }
        }

        private static List<ThingDef> TurretDefsForTier(MechanoidSettlementTier tier)
        {
            List<string> names = new List<string>
            {
                "Turret_MiniTurret",
                "Turret_Autocannon",
                "Turret_Slug"
            };

            if (tier != MechanoidSettlementTier.Outpost)
            {
                names.AddRange(new[]
                {
                    "Turret_MechMiniBlaster",
                    "Turret_MechChargeBlaster",
                    "Turret_MechCluster",
                    "Turret_AutoMiniTurret"
                });
            }

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                names.AddRange(new[]
                {
                    "Turret_MechHeavyChargeBlaster",
                    "Turret_MechInferno",
                    "Turret_MechMortar"
                });
            }

            return names.Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name)).Where(def => def != null).Distinct().ToList();
        }

        private static List<IntVec3> TurretSpots(CellRect rect)
        {
            IntVec3 c = rect.CenterCell;
            List<IntVec3> spots = new List<IntVec3>
            {
                new IntVec3(rect.minX + 4, 0, rect.minZ + 4),
                new IntVec3(rect.maxX - 4, 0, rect.minZ + 4),
                new IntVec3(rect.minX + 4, 0, rect.maxZ - 4),
                new IntVec3(rect.maxX - 4, 0, rect.maxZ - 4),
                new IntVec3(c.x - 8, 0, c.z),
                new IntVec3(c.x + 8, 0, c.z),
                new IntVec3(c.x, 0, c.z - 8),
                new IntVec3(c.x, 0, c.z + 8),
                new IntVec3(rect.minX + 4, 0, c.z),
                new IntVec3(rect.maxX - 4, 0, c.z),
                new IntVec3(c.x, 0, rect.minZ + 4),
                new IntVec3(c.x, 0, rect.maxZ - 4),
                new IntVec3(c.x - 13, 0, c.z - 7),
                new IntVec3(c.x + 13, 0, c.z + 7),
                new IntVec3(c.x - 13, 0, c.z + 7),
                new IntVec3(c.x + 13, 0, c.z - 7)
            };

            return spots;
        }

        private static void RingWithBarricades(Map map, Faction faction, IntVec3 center)
        {
            ThingDef barricade = DefDatabase<ThingDef>.GetNamedSilentFail("Barricade")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Sandbags");
            if (barricade == null)
                return;

            foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, 2.2f, true))
            {
                if (!cell.InBounds(map) || !cell.Standable(map) || cell == center)
                    continue;

                if (Rand.Chance(0.45f))
                    SpawnBuilding(barricade, cell, map, faction, ThingDefOf.Steel);
            }
        }

        private static void SpawnLoot(Map map, CellRect rect, int stackCount, int multiplier, MechanoidSettlementTier tier)
        {
            List<string> names = new List<string>
            {
                "Steel",
                "Plasteel",
                "ComponentIndustrial"
            };

            if (tier >= MechanoidSettlementTier.HiveCluster)
            {
                names.AddRange(new[]
                {
                    "Uranium",
                    "Gold",
                    "ComponentSpacer",
                    "SubcoreBasic",
                    "SubcoreStandard"
                });
            }
            else
            {
                names.Add("ComponentSpacer");
            }

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                names.AddRange(new[]
                {
                    "SubcoreHigh"
                });

                if (Rand.Chance(0.12f))
                    names.Add("MechSerumHealer");
                if (Rand.Chance(0.04f))
                    names.Add("MechSerumResurrector");
            }

            List<ThingDef> lootDefs = names
                .Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name))
                .Where(def => def != null)
                .ToList();

            if (lootDefs.Count == 0)
                return;

            CellRect lootArea = CellRect.CenteredOn(new IntVec3(rect.maxX - 8, 0, rect.maxZ - 7), 8, 7).ClipInsideMap(map);
            List<IntVec3> cells = lootArea.Cells.Where(c => c.InBounds(map) && c.Standable(map)).ToList();
            if (cells.Count == 0)
                cells.Add(rect.CenterCell);

            for (int i = 0; i < stackCount; i++)
            {
                ThingDef def = lootDefs[Rand.RangeInclusive(0, lootDefs.Count - 1)];
                if (def.defName == "ComponentSpacer" && tier == MechanoidSettlementTier.Outpost && !Rand.Chance(0.35f))
                    def = DefDatabase<ThingDef>.GetNamedSilentFail("ComponentIndustrial") ?? def;

                Thing thing = ThingMaker.MakeThing(def);
                thing.stackCount = LootStackCount(def, multiplier, tier);
                GenPlace.TryPlaceThing(thing, cells[Rand.RangeInclusive(0, cells.Count - 1)], map, ThingPlaceMode.Near);
            }
        }

        private static int LootStackCount(ThingDef def, int multiplier, MechanoidSettlementTier tier)
        {
            int tierBoost = tier == MechanoidSettlementTier.FortressCore ? 2 : tier == MechanoidSettlementTier.HiveCluster ? 1 : 0;
            switch (def.defName)
            {
                case "Steel":
                    return Rand.RangeInclusive(120, 240) * multiplier;
                case "Plasteel":
                    return Rand.RangeInclusive(25, 60) * multiplier;
                case "Uranium":
                    return Rand.RangeInclusive(15, 40) * multiplier;
                case "Gold":
                    return Rand.RangeInclusive(6, 22) * multiplier;
                case "ComponentIndustrial":
                    return Rand.RangeInclusive(3, 7 + tierBoost) * multiplier;
                case "ComponentSpacer":
                    return Rand.RangeInclusive(1, 3 + tierBoost) * multiplier;
                case "SubcoreBasic":
                case "SubcoreStandard":
                case "SubcoreHigh":
                    return 1;
                default:
                    return 1;
            }
        }

        private static void SpawnMechanoids(Map map, Faction faction, IntVec3 center, MechanoidSettlementTier tier, int count, float playerPoints)
        {
            List<PawnKindDef> validKinds = PawnKindsForTier(tier, playerPoints);
            if (validKinds.Count == 0)
            {
                Log.Warning("[MechanoidSettlements] No valid mechanoid pawn kinds found for settlement defenders.");
                return;
            }

            List<Pawn> pawns = new List<Pawn>();
            List<PawnKindDef> bossKinds = BossPawnKindsForTier(tier, playerPoints);
            int bossCount = tier == MechanoidSettlementTier.FortressCore ? Mathf.Clamp(Mathf.RoundToInt(playerPoints / 2200f), 1, 3) :
                            tier == MechanoidSettlementTier.HiveCluster && playerPoints >= 1800f ? 1 : 0;

            for (int i = 0; i < bossCount && bossKinds.Count > 0; i++)
            {
                PawnKindDef kind = bossKinds[i % bossKinds.Count];
                SpawnPawnOfKind(kind, faction, map, center, pawns, count + 10);
            }

            for (int i = 0; i < count; i++)
            {
                PawnKindDef kind = validKinds[Rand.RangeInclusive(0, validKinds.Count - 1)];
                SpawnPawnOfKind(kind, faction, map, center, pawns, Mathf.Max(8, count));
            }

            if (pawns.Count > 0)
                LordMaker.MakeNewLord(faction, new LordJob_AssaultColony(faction), map, pawns);
        }

        private static void SpawnPawnOfKind(PawnKindDef kind, Faction faction, Map map, IntVec3 center, List<Pawn> pawns, int radius)
        {
            try
            {
                Pawn pawn = PawnGenerator.GeneratePawn(kind, faction);
                IntVec3 cell = FindSpawnCellNear(center, map, Mathf.Max(8, radius));
                GenSpawn.Spawn(pawn, cell, map);
                pawns.Add(pawn);
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Failed to spawn mechanoid " + kind?.defName + ": " + ex.Message);
            }
        }

        private static List<PawnKindDef> PawnKindsForTier(MechanoidSettlementTier tier, float playerPoints)
        {
            List<string> names = new List<string>
            {
                "Mech_Militor",
                "Mech_Scyther",
                "Mech_Lancer",
                "Mech_Pikeman",
                "Mech_Tesseron"
            };

            if (tier >= MechanoidSettlementTier.HiveCluster || playerPoints >= 1200f)
            {
                names.AddRange(new[]
                {
                    "Mech_CentipedeGunner",
                    "Mech_CentipedeBlaster",
                    "Mech_CentipedeBurner",
                    "Mech_Tunneler",
                    "Mech_Tesseron"
                });
            }

            if (tier >= MechanoidSettlementTier.FortressCore || playerPoints >= 2400f)
            {
                names.AddRange(new[]
                {
                    "Mech_Tunneler",
                    "Mech_CentipedeGunner",
                    "Mech_CentipedeBlaster",
                    "Mech_CentipedeBurner"
                });
            }

            return names
                .Select(name => DefDatabase<PawnKindDef>.GetNamedSilentFail(name))
                .Where(def => def != null)
                .Distinct()
                .ToList();
        }

        private static List<PawnKindDef> BossPawnKindsForTier(MechanoidSettlementTier tier, float playerPoints)
        {
            if (tier == MechanoidSettlementTier.Outpost && playerPoints < 2500f)
                return new List<PawnKindDef>();

            List<string> names = new List<string>();
            if (playerPoints >= 1800f || tier >= MechanoidSettlementTier.HiveCluster)
                names.Add("Mech_Diabolus");
            if (playerPoints >= 2600f || tier == MechanoidSettlementTier.FortressCore)
                names.Add("Mech_Warqueen");
            if (playerPoints >= 3600f || tier == MechanoidSettlementTier.FortressCore)
                names.Add("Mech_Apocriton");

            return names.Select(name => DefDatabase<PawnKindDef>.GetNamedSilentFail(name)).Where(def => def != null).Distinct().ToList();
        }

        private static IntVec3 FindSpawnCellNear(IntVec3 center, Map map, int radius)
        {
            if (CellFinder.TryFindRandomCellNear(center, map, radius, c => c.Standable(map) && !c.Fogged(map), out IntVec3 result))
                return result;

            if (CellFinder.TryFindRandomCell(map, c => c.Standable(map), out result))
                return result;

            return center;
        }

        private static void SpawnBuilding(ThingDef def, IntVec3 cell, Map map, Faction faction, ThingDef stuff)
        {
            if (def == null || !cell.InBounds(map))
                return;

            try
            {
                CellRect occupied = GenAdj.OccupiedRect(cell, Rot4.North, def.Size);
                foreach (IntVec3 c in occupied.Cells)
                {
                    if (!c.InBounds(map))
                        return;

                    List<Thing> things = c.GetThingList(map).ToList();
                    foreach (Thing existingThing in things)
                    {
                        if (existingThing is Pawn)
                            continue;

                        if (existingThing.def.destroyable)
                            existingThing.Destroy(DestroyMode.Vanish);
                    }
                }

                ThingDef finalStuff = stuff;
                if (def.MadeFromStuff && finalStuff == null)
                    finalStuff = ThingDefOf.Steel;

                Thing spawnedThing = ThingMaker.MakeThing(def, finalStuff);
                if (spawnedThing.def.CanHaveFaction && faction != null)
                    spawnedThing.SetFaction(faction);

                GenSpawn.Spawn(spawnedThing, cell, map);
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Failed to spawn building " + def.defName + " at " + cell + ": " + ex.Message);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    //  GAME COMPONENT — initializes mechanoid faction at game start
    // ═══════════════════════════════════════════════════════════════════

    public class GameComponent_MechanoidInit : GameComponent
    {
        private bool initialized = false;
        private List<int> processedPlayerSettlementTiles = new List<int>();
        private int ticksUntilNextPlayerSettlementCheck = 0;

        public GameComponent_MechanoidInit(Game game) : base() { }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            if (!initialized)
            {
                initialized = true;
                TryInitialSpawn();
            }
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();

            ticksUntilNextPlayerSettlementCheck--;
            if (ticksUntilNextPlayerSettlementCheck > 0)
                return;

            ticksUntilNextPlayerSettlementCheck = 2500;
            ProcessPlayerSettlementProximitySpawns(sendLetter: true);
        }

        private void TryInitialSpawn()
        {
            var faction = MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null)
            {
                Log.Warning("[MechanoidSettlements] Mechanoid Settlers faction not found.");
                return;
            }

            var comp = Find.World?.GetComponent<WorldComponent_MechanoidSettlements>();
            if (comp == null)
                return;

            comp.RegisterExistingWorldSettlements();
            ProcessPlayerSettlementProximitySpawns(sendLetter: true);
        }

        private int ProcessPlayerSettlementProximitySpawns(bool sendLetter)
        {
            var comp = Find.World?.GetComponent<WorldComponent_MechanoidSettlements>();
            if (comp == null)
                return 0;

            int spawned = 0;
            foreach (int playerTile in CurrentPlayerHomeTiles())
            {
                if (playerTile < 0)
                    continue;

                if (processedPlayerSettlementTiles.Contains(playerTile))
                    continue;

                bool alreadyHadNearby = comp.HasNearbyMechanoidSettlement(playerTile, 8);
                if (comp.TrySpawnOutpostNearPlayerSettlement(playerTile))
                {
                    processedPlayerSettlementTiles.Add(playerTile);
                    if (!alreadyHadNearby)
                        spawned++;
                }
            }

            if (sendLetter && spawned > 0)
            {
                Find.LetterStack.ReceiveLetter(
                    "MS_InitialSettlements".Translate(),
                    "MS_InitialSettlementsDesc".Translate(spawned),
                    LetterDefOf.ThreatSmall
                );
            }

            return spawned;
        }

        private IEnumerable<int> CurrentPlayerHomeTiles()
        {
            HashSet<int> tiles = new HashSet<int>();

            foreach (Map map in Find.Maps)
            {
                if (map != null && map.IsPlayerHome && map.Tile >= 0)
                    tiles.Add(map.Tile);
            }

            foreach (Settlement settlement in Find.WorldObjects.Settlements)
            {
                if (settlement?.Faction == Faction.OfPlayer && settlement.Tile >= 0)
                    tiles.Add(settlement.Tile);
            }

            return tiles;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref initialized, "initialized", false);
            Scribe_Collections.Look(ref processedPlayerSettlementTiles, "processedPlayerSettlementTiles", LookMode.Value);
            Scribe_Values.Look(ref ticksUntilNextPlayerSettlementCheck, "ticksUntilNextPlayerSettlementCheck", 0);

            if (Scribe.mode == LoadSaveMode.PostLoadInit && processedPlayerSettlementTiles == null)
                processedPlayerSettlementTiles = new List<int>();
        }
    }

}
