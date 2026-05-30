using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MechanoidSettlements
{
    /// <summary>
    /// Mod entry point. Registers Harmony patches and world component.
    /// </summary>
    public class MechanoidSettlementsMod : Mod
    {
        public static MechanoidSettlementsMod Instance;

        public MechanoidSettlementsMod(ModContentPack content) : base(content)
        {
            Instance = this;
            var harmony = new Harmony("MechanoidSettlements.Core");
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            Log.Message("[MechanoidSettlements] Mod loaded. Harmony patches applied.");
        }
    }

    // =========================================================
    // HARMONY PATCHES
    // =========================================================

    /// <summary>
    /// Patches World initialization to register our world component tracker.
    /// </summary>
    [HarmonyPatch(typeof(World), nameof(World.ExposeData))]
    public static class Patch_World_ExposeData
    {
        [HarmonyPostfix]
        public static void Postfix(World __instance)
        {
            // Ensure tracker exists on every save load
            if (__instance.GetComponent<MechanoidSettlementTracker>() == null)
            {
                __instance.components.Add(new MechanoidSettlementTracker(__instance));
            }
        }
    }

    /// <summary>
    /// Patches the storyteller incident evaluation to scale mechanoid settlement
    /// spawn chance by global threat modifier.
    /// </summary>
    [HarmonyPatch(typeof(StorytellerComp_OnOffCycle), "MtbDaysHuman", MethodType.Getter)]
    public static class Patch_StorytellerComp_MtbDays
    {
        [HarmonyPostfix]
        public static void Postfix(ref float __result, StorytellerComp_OnOffCycle __instance)
        {
            // Only scale mechanoid settlement spawn incidents
            if (__instance.props?.incident?.defName == "MechanoidSettlement_SpawnOutpost")
            {
                var tracker = Find.World?.GetComponent<MechanoidSettlementTracker>();
                if (tracker != null && tracker.IsSpawnOnCooldown)
                {
                    __result *= 10f; // Drastically reduce spawn chance during cooldown
                }
            }
        }
    }

    /// <summary>
    /// Hook into the world object attack system to handle mechanoid settlement destruction.
    /// </summary>
    [HarmonyPatch(typeof(Settlement), "Destroy")]
    public static class Patch_Settlement_Destroy
    {
        [HarmonyPrefix]
        public static void Prefix(Settlement __instance)
        {
            // Check if the WorldObject being destroyed is our mechanoid settlement
            if (__instance is MechanoidSettlementObject mechSettlement)
            {
                mechSettlement.OnSettlementDestroyed();
            }
        }
    }
}
