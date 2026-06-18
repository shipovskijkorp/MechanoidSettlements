using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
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

    // ═══════════════════════════════════════════════════════════════════
    //  MOD SETTINGS
    // ═══════════════════════════════════════════════════════════════════

    public class MechanoidSettlementsSettings : ModSettings
    {
        /// <summary>Maximum number of settlement upgrades allowed per daily strategic tick.</summary>
        public int maxUpgradesPerCycle = 3;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref maxUpgradesPerCycle, "maxUpgradesPerCycle", 3);
        }
    }

    public class MechanoidSettlementsModMain : Mod
    {
        public static MechanoidSettlementsSettings Settings;

        public MechanoidSettlementsModMain(ModContentPack content) : base(content)
        {
            Settings = GetSettings<MechanoidSettlementsSettings>();
        }

        public override string SettingsCategory() => "Mechanoid Settlements";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(inRect);

            listing.Label("MS_SettingMaxUpgradesPerCycle".Translate() + ": " + Settings.maxUpgradesPerCycle);
            Settings.maxUpgradesPerCycle = (int)listing.Slider(Settings.maxUpgradesPerCycle, 1f, 20f);
            listing.Gap(4f);
            listing.Label("MS_SettingMaxUpgradesPerCycleDesc".Translate());

            listing.End();
            base.DoSettingsWindowContents(inRect);
        }
    }

    [StaticConstructorOnStartup]
    public static class MechanoidSettlementsMod
    {
        static MechanoidSettlementsMod()
        {
            try
            {
                new Harmony("shipovskijkorp.MechanoidSettlements").PatchAll();
            }
            catch (Exception ex)
            {
                Log.Error("[MechanoidSettlements] Harmony PatchAll failed, but mod initialization will continue: " + ex);
            }

            MechanoidWorldgenVisibilityUtility.MakeFactionVisibleInWorldgen();
            Log.Message("[MechanoidSettlements] Mechanoid Collective is initializing territorial protocols...");
        }
    }





    // ═══════════════════════════════════════════════════════════════════
    //  VANILLA-STYLE QUALITY + EGER ARMOR JUMP PACK SUPPORT
    // ═══════════════════════════════════════════════════════════════════

    public class CompProperties_EgerQuality : CompProperties
    {
        public CompProperties_EgerQuality()
        {
            compClass = typeof(CompQuality);
        }
    }

    public class CompProperties_EgerJumpPack : CompProperties
    {
        public int maxCharges = 5;
        public float range = 33.9f;
        public int uraniumPerCharge = 15;
        public int jumpDelayTicks = 48;
        public int jumpCooldownTicks = 300;

        public CompProperties_EgerJumpPack()
        {
            compClass = typeof(CompEgerJumpPack);
        }
    }

    public class CompEgerJumpPack : ThingComp
    {
        private int charges = -1;
        private int nextJumpTick = -1;
        private int queuedJumpTick = -1;
        private IntVec3 queuedJumpCell = IntVec3.Invalid;
        private IntVec3 queuedJumpOrigin = IntVec3.Invalid;

        private CompProperties_EgerJumpPack Props => (CompProperties_EgerJumpPack)props;
        private Apparel ParentApparel => parent as Apparel;
        private Pawn Wearer => ParentApparel?.Wearer;

        private int Charges
        {
            get
            {
                if (charges < 0)
                    charges = Props.maxCharges;
                return charges;
            }
            set => charges = Mathf.Clamp(value, 0, Props.maxCharges);
        }

        private bool JumpQueued => queuedJumpTick > 0;

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref charges, "egerJumpCharges", Props.maxCharges);
            Scribe_Values.Look(ref nextJumpTick, "egerJumpNextJumpTick", -1);
            Scribe_Values.Look(ref queuedJumpTick, "egerJumpQueuedTick", -1);
            Scribe_Values.Look(ref queuedJumpCell, "egerJumpQueuedCell", IntVec3.Invalid);
            Scribe_Values.Look(ref queuedJumpOrigin, "egerJumpQueuedOrigin", IntVec3.Invalid);
        }

        public override string CompInspectStringExtra()
        {
            string text = "Прыжковые заряды: " + Charges + " / " + Props.maxCharges + "\nПерезарядка: " + Props.uraniumPerCharge + " урана за заряд";
            int now = Find.TickManager?.TicksGame ?? 0;
            if (JumpQueued)
                text += "\nПрыжок выполняется через: " + Mathf.CeilToInt(Mathf.Max(0, queuedJumpTick - now) / 60f).ToString("0") + " сек.";
            else if (nextJumpTick > now)
                text += "\nКД прыжка: " + Mathf.CeilToInt((nextJumpTick - now) / 60f).ToString("0") + " сек.";
            return text;
        }

        public override void CompTick()
        {
            base.CompTick();
            Pawn pawn = Wearer;
            if (pawn == null || !JumpQueued)
                return;

            int now = Find.TickManager.TicksGame;
            if (now >= queuedJumpTick)
                ExecuteQueuedJump(pawn);
        }

        public override IEnumerable<Gizmo> CompGetWornGizmosExtra()
        {
            Pawn pawn = Wearer;
            if (pawn == null || pawn.Faction != Faction.OfPlayer)
                yield break;

            Command_Target jump = new Command_Target
            {
                defaultLabel = "Прыжок Егеря",
                defaultDesc = "Встроенный прыжковый ранец брони Егеря. После активации прыжок срабатывает через 0.8 секунды, затем уходит на 5-секундную перезарядку. Тратит один заряд.",
                targetingParams = new TargetingParameters
                {
                    canTargetLocations = true,
                    canTargetPawns = false,
                    canTargetBuildings = false,
                    validator = target => IsValidJumpTarget(pawn, target.Cell)
                },
                action = target => TryQueueJump(pawn, target.Cell)
            };

            int now = Find.TickManager.TicksGame;
            if (Charges <= 0)
                jump.Disable("Нет зарядов. Перезарядите броню ураном.");
            else if (JumpQueued)
                jump.Disable("Прыжок уже активирован.");
            else if (nextJumpTick > now)
                jump.Disable("Прыжковый ранец перезаряжается ещё " + Mathf.CeilToInt((nextJumpTick - now) / 60f).ToString("0") + " сек.");
            else if (pawn.Map == null || pawn.PositionHeld.Fogged(pawn.Map))
                jump.Disable("Нельзя прыгнуть сейчас.");

            yield return jump;

            Command_Action reload = new Command_Action
            {
                defaultLabel = "Зарядить броню ураном",
                defaultDesc = "Тратит уран из инвентаря пешки или из клетки под ней, чтобы восстановить один прыжковый заряд.",
                action = () => TryReloadOneCharge(pawn)
            };

            if (Charges >= Props.maxCharges)
                reload.Disable("Заряды уже полные.");
            else if (!HasReloadUranium(pawn))
                reload.Disable("Нужен уран в инвентаре пешки или под ногами.");

            yield return reload;
        }

        private bool IsValidJumpTarget(Pawn pawn, IntVec3 cell)
        {
            Map map = pawn.Map;
            if (map == null || !cell.IsValid || !cell.InBounds(map))
                return false;
            if (!cell.Standable(map) || cell.Fogged(map))
                return false;
            if (pawn.Position.DistanceTo(cell) > Props.range)
                return false;
            if (!GenSight.LineOfSight(pawn.Position, cell, map, skipFirstCell: true))
                return false;
            return true;
        }

        private void TryQueueJump(Pawn pawn, IntVec3 cell)
        {
            int now = Find.TickManager.TicksGame;
            if (Charges <= 0 || JumpQueued || nextJumpTick > now || !IsValidJumpTarget(pawn, cell))
                return;

            queuedJumpCell = cell;
            queuedJumpOrigin = pawn.Position;
            queuedJumpTick = now + Mathf.Max(1, Props.jumpDelayTicks);
            pawn.jobs?.StopAll();
            pawn.pather?.StopDead();
            Messages.Message("Прыжок Егеря активирован.", pawn, MessageTypeDefOf.NeutralEvent, false);
        }

        private void ExecuteQueuedJump(Pawn pawn)
        {
            IntVec3 target = queuedJumpCell;
            IntVec3 origin = queuedJumpOrigin.IsValid ? queuedJumpOrigin : pawn.Position;
            ClearQueuedJump();

            if (Charges <= 0 || pawn.Map == null || pawn.Dead || pawn.Destroyed)
                return;

            // If the pawn was moved by another order during the 0.8s wind-up, cancel safely.
            if (origin.IsValid && pawn.Position != origin)
                return;

            if (!IsValidJumpTarget(pawn, target))
                return;

            Map map = pawn.Map;
            try
            {
                pawn.jobs?.StopAll();
                pawn.pather?.StopDead();
                pawn.DeSpawn(DestroyMode.Vanish);
                GenSpawn.Spawn(pawn, target, map);
                Charges--;
                nextJumpTick = Find.TickManager.TicksGame + Mathf.Max(1, Props.jumpCooldownTicks);
                ThrowDustPuffCompat(origin.ToVector3Shifted(), map, 1.2f);
                ThrowDustPuffCompat(target.ToVector3Shifted(), map, 1.2f);
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Eger armor jump failed: " + ex.Message);
            }
        }

        private void ClearQueuedJump()
        {
            queuedJumpTick = -1;
            queuedJumpCell = IntVec3.Invalid;
            queuedJumpOrigin = IntVec3.Invalid;
        }

        private static void ThrowDustPuffCompat(Vector3 loc, Map map, float size)
        {
            if (map == null)
                return;

            try
            {
                Type makerType = typeof(Map).Assembly.GetType("Verse.FleckMaker")
                    ?? typeof(Map).Assembly.GetType("Verse.MoteMaker");
                if (makerType == null)
                    return;

                MethodInfo method = makerType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "ThrowDustPuff"
                        && m.GetParameters().Length == 3);

                if (method != null)
                    method.Invoke(null, new object[] { loc, map, size });
            }
            catch
            {
                // Cosmetic effect only. Never break the jump because a RimWorld version moved/removed dust motes.
            }
        }

        private Thing FindReloadUranium(Pawn pawn)
        {
            ThingDef uranium = DefDatabase<ThingDef>.GetNamedSilentFail("Uranium");
            if (uranium == null)
                return null;

            if (pawn.inventory?.innerContainer != null)
            {
                foreach (Thing thing in pawn.inventory.innerContainer)
                {
                    if (thing != null && thing.def == uranium && thing.stackCount >= Props.uraniumPerCharge)
                        return thing;
                }
            }

            Map map = pawn.Map;
            if (map != null && pawn.Position.InBounds(map))
            {
                List<Thing> things = pawn.Position.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing thing = things[i];
                    if (thing != null && thing.def == uranium && thing.stackCount >= Props.uraniumPerCharge)
                        return thing;
                }
            }

            return null;
        }

        private bool HasReloadUranium(Pawn pawn)
        {
            return FindReloadUranium(pawn) != null;
        }

        private void TryReloadOneCharge(Pawn pawn)
        {
            if (Charges >= Props.maxCharges)
                return;

            Thing uranium = FindReloadUranium(pawn);
            if (uranium == null)
            {
                Messages.Message("Нужен уран для перезарядки брони Егеря.", pawn, MessageTypeDefOf.RejectInput, false);
                return;
            }

            Thing consumed = uranium.SplitOff(Props.uraniumPerCharge);
            consumed.Destroy(DestroyMode.Vanish);
            Charges++;
            Messages.Message("Броня Егеря заряжена: " + Charges + " / " + Props.maxCharges + ".", pawn, MessageTypeDefOf.PositiveEvent, false);
        }
    }


    // ═══════════════════════════════════════════════════════════════════
    //  EGER SUIT FIRE IMMUNITY
    // ═══════════════════════════════════════════════════════════════════

    public static class EgerApparelUtility
    {
        public const string EgerSuitDefName = "MS_Apparel_EgerSuit";

        public static bool WearsEgerSuit(Pawn pawn)
        {
            if (pawn?.apparel?.WornApparel == null)
                return false;

            for (int i = 0; i < pawn.apparel.WornApparel.Count; i++)
            {
                Apparel apparel = pawn.apparel.WornApparel[i];
                if (apparel?.def?.defName == EgerSuitDefName)
                    return true;
            }

            return false;
        }
    }

    [HarmonyPatch]
    public static class Patch_FireUtility_TryAttachFire_EgerSuit
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            Type type = typeof(FireUtility);
            foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
            {
                if (method != null && (method.Name == "TryAttachFire" || method.Name == "AttachFire"))
                    yield return method;
            }
        }

        static bool Prefix(object __0)
        {
            Pawn pawn = __0 as Pawn;
            if (pawn != null && EgerApparelUtility.WearsEgerSuit(pawn))
                return false;

            return true;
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
                def.categoryTag = "Mechanoid";
                def.humanlikeFaction = false;
                def.requiredCountAtGameStart = 0;
                def.maxCountAtGameStart = Mathf.Max(def.maxCountAtGameStart, 1);
                def.settlementGenerationWeight = Mathf.Max(def.settlementGenerationWeight, 1f);

                // RimWorld 1.6 does not expose configurable-at-world-creation fields on FactionDef.
                // The picker fix below injects this def into the world-creation page lists directly.

                // Some RimWorld builds/modded UIs check optional visibility flags. Set them when present,
                // but do it reflectively so this stays compatible if the field does not exist.
                SetFieldIfExists(def, "hidden", false);
                SetFieldIfExists(def, "isPlayer", false);

                // Use a mech pawn kind as a safe basic member kind if this RimWorld build exposes that field.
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


        public static void InjectFactionIntoWorldgenPage(object page)
        {
            if (page == null)
                return;

            FactionDef def = DefDatabase<FactionDef>.GetNamedSilentFail("MechanoidSettlers");
            if (def == null)
                return;

            TryInjectFactionDefIntoObject(page, def, new HashSet<object>(), 0);
        }

        private static void TryInjectFactionDefIntoObject(object obj, FactionDef def, HashSet<object> seen, int depth)
        {
            if (obj == null || def == null || depth > 3)
                return;

            Type type = obj.GetType();
            if (type.IsPrimitive || type == typeof(string) || type.IsEnum)
                return;

            if (seen.Contains(obj))
                return;
            seen.Add(obj);

            if (obj is IList<FactionDef> factionList)
            {
                AddFactionDefIfMissing(factionList, def);
                return;
            }

            if (obj is IList rawList)
            {
                bool containsFactionDef = false;
                foreach (object entry in rawList)
                {
                    if (entry is FactionDef)
                    {
                        containsFactionDef = true;
                        break;
                    }
                }

                if (containsFactionDef)
                {
                    bool alreadyHas = false;
                    foreach (object entry in rawList)
                    {
                        if ((entry as FactionDef)?.defName == def.defName)
                        {
                            alreadyHas = true;
                            break;
                        }
                    }

                    if (!alreadyHas)
                        rawList.Add(def);
                    return;
                }

                if (TryInjectFactionDefWrapper(rawList, def))
                    return;
            }

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (FieldInfo field in type.GetFields(flags))
            {
                if (field.FieldType == typeof(List<FactionDef>) || typeof(IList<FactionDef>).IsAssignableFrom(field.FieldType))
                {
                    if (field.GetValue(obj) is IList<FactionDef> list)
                        AddFactionDefIfMissing(list, def);
                    continue;
                }

                object value;
                try
                {
                    value = field.GetValue(obj);
                }
                catch
                {
                    continue;
                }

                if (value == null)
                    continue;

                if (value is FactionDef[] factionArray)
                {
                    if (!factionArray.Any(f => f?.defName == def.defName))
                    {
                        FactionDef[] extended = factionArray.Concat(new[] { def }).ToArray();
                        field.SetValue(obj, extended);
                    }
                    continue;
                }

                if (ShouldRecurseInto(value))
                    TryInjectFactionDefIntoObject(value, def, seen, depth + 1);
            }
        }

        private static bool TryInjectFactionDefWrapper(IList rawList, FactionDef def)
        {
            if (rawList == null || def == null || rawList.Count == 0)
                return false;

            object sample = null;
            foreach (object entry in rawList)
            {
                if (entry != null)
                {
                    sample = entry;
                    break;
                }
            }

            if (sample == null)
                return false;

            Type entryType = sample.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            bool entryHasFactionDef = entryType.GetFields(flags).Any(f => f.FieldType == typeof(FactionDef)) ||
                                      entryType.GetProperties(flags).Any(p => p.CanRead && p.PropertyType == typeof(FactionDef));
            if (!entryHasFactionDef)
                return false;

            foreach (object entry in rawList)
            {
                if (EntryContainsFactionDef(entry, def))
                    return true;
            }

            object newEntry;
            try
            {
                ConstructorInfo ctor = entryType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                newEntry = ctor != null ? ctor.Invoke(null) : FormatterServices.GetUninitializedObject(entryType);
            }
            catch
            {
                return false;
            }

            bool setFaction = false;
            foreach (FieldInfo field in entryType.GetFields(flags))
            {
                try
                {
                    if (field.FieldType == typeof(FactionDef))
                    {
                        field.SetValue(newEntry, def);
                        setFaction = true;
                    }
                    else if (field.FieldType == typeof(int) && field.Name.ToLowerInvariant().Contains("count"))
                    {
                        field.SetValue(newEntry, 0);
                    }
                    else if (field.FieldType == typeof(float) && field.Name.ToLowerInvariant().Contains("weight"))
                    {
                        field.SetValue(newEntry, 1f);
                    }
                    else if (field.FieldType == typeof(bool) && (field.Name.ToLowerInvariant().Contains("allowed") || field.Name.ToLowerInvariant().Contains("visible")))
                    {
                        field.SetValue(newEntry, true);
                    }
                }
                catch
                {
                }
            }

            foreach (PropertyInfo prop in entryType.GetProperties(flags))
            {
                if (!prop.CanWrite)
                    continue;

                try
                {
                    if (prop.PropertyType == typeof(FactionDef))
                    {
                        prop.SetValue(newEntry, def, null);
                        setFaction = true;
                    }
                    else if (prop.PropertyType == typeof(int) && prop.Name.ToLowerInvariant().Contains("count"))
                    {
                        prop.SetValue(newEntry, 0, null);
                    }
                    else if (prop.PropertyType == typeof(float) && prop.Name.ToLowerInvariant().Contains("weight"))
                    {
                        prop.SetValue(newEntry, 1f, null);
                    }
                    else if (prop.PropertyType == typeof(bool) && (prop.Name.ToLowerInvariant().Contains("allowed") || prop.Name.ToLowerInvariant().Contains("visible")))
                    {
                        prop.SetValue(newEntry, true, null);
                    }
                }
                catch
                {
                }
            }

            if (!setFaction)
                return false;

            try
            {
                rawList.Add(newEntry);
                Log.Message("[MechanoidSettlements] Injected Mechanoid Collective into worldgen faction picker wrapper list: " + entryType.FullName);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool EntryContainsFactionDef(object entry, FactionDef def)
        {
            if (entry == null || def == null)
                return false;

            if (entry is FactionDef entryDef)
                return entryDef.defName == def.defName;

            Type entryType = entry.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            foreach (FieldInfo field in entryType.GetFields(flags))
            {
                try
                {
                    if (field.FieldType == typeof(FactionDef) && (field.GetValue(entry) as FactionDef)?.defName == def.defName)
                        return true;
                }
                catch
                {
                }
            }

            foreach (PropertyInfo prop in entryType.GetProperties(flags))
            {
                if (!prop.CanRead || prop.PropertyType != typeof(FactionDef))
                    continue;

                try
                {
                    if ((prop.GetValue(entry, null) as FactionDef)?.defName == def.defName)
                        return true;
                }
                catch
                {
                }
            }

            return false;
        }

        private static void AddFactionDefIfMissing(IList<FactionDef> list, FactionDef def)
        {
            if (list != null && def != null && !list.Any(f => f?.defName == def.defName))
                list.Add(def);
        }

        private static bool ShouldRecurseInto(object value)
        {
            if (value == null)
                return false;

            Type type = value.GetType();
            if (type.IsPrimitive || type == typeof(string) || type.IsEnum)
                return false;

            string fullName = type.FullName ?? string.Empty;
            string ns = type.Namespace ?? string.Empty;
            return ns.StartsWith("RimWorld") || ns.StartsWith("Verse") || fullName.Contains("World") || fullName.Contains("Faction");
        }

        private static void SetFieldIfExists(object target, string fieldName, object value)
        {
            SetMemberIfExists(target, fieldName, value);
        }

        private static void SetMemberIfExists(object target, string memberName, object value)
        {
            if (target == null || memberName.NullOrEmpty())
                return;

            Type type = target.GetType();
            FieldInfo field = AccessTools.Field(type, memberName);
            if (field != null)
            {
                field.SetValue(target, CoerceValue(value, field.FieldType));
                return;
            }

            PropertyInfo prop = AccessTools.Property(type, memberName);
            if (prop != null && prop.CanWrite)
                prop.SetValue(target, CoerceValue(value, prop.PropertyType), null);
        }

        private static object CoerceValue(object value, Type targetType)
        {
            if (value == null || targetType.IsInstanceOfType(value))
                return value;

            Type nullableType = Nullable.GetUnderlyingType(targetType);
            if (nullableType != null)
                targetType = nullableType;

            if (targetType.IsEnum)
                return Enum.ToObject(targetType, value);

            return Convert.ChangeType(value, targetType);
        }
    }


    // ═══════════════════════════════════════════════════════════════════
    //  WORLDGEN PICKER PATCH — force the faction into the Create World UI lists
    // ═══════════════════════════════════════════════════════════════════

    [HarmonyPatch]
    public static class PageCreateWorldParams_MechanoidFactionPickerPatch
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (string typeName in new[]
            {
                "RimWorld.Page_CreateWorldParams",
                "RimWorld.Page_CreateWorld"
            })
            {
                Type type = AccessTools.TypeByName(typeName);
                if (type == null)
                    continue;

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (MethodInfo method in type.GetMethods(flags))
                {
                    if (method.IsGenericMethodDefinition)
                        continue;

                    if (method.Name == "PreOpen" ||
                        method.Name == "PostOpen" ||
                        method.Name == "DoWindowContents" ||
                        method.Name == "SetInitialSizeAndPosition")
                    {
                        yield return method;
                    }
                }
            }
        }

        public static void Prefix(object __instance)
        {
            MechanoidWorldgenVisibilityUtility.InjectFactionIntoWorldgenPage(__instance);
        }

        public static void Postfix(object __instance)
        {
            MechanoidWorldgenVisibilityUtility.InjectFactionIntoWorldgenPage(__instance);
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
                MechanoidSettlementTier tier = MechanoidSettlementBaseGenerator.TierFromWorldObject(settlement);
                lines.Add("Tier: " + MechanoidSettlementBaseGenerator.TierLabel(tier));
                lines.Add("Threat level: x" + MechanoidSettlementBaseGenerator.TierThreatMultiplier(tier).ToString("0.00"));

                if (!string.IsNullOrWhiteSpace(settlement.def.description))
                    lines.Add(settlement.def.description);
            }

            return string.Join("\n", lines.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }



    public static class MechanoidSettlementDefeatGuard
    {
        private static readonly HashSet<int> ProtectedMapIds = new HashSet<int>();
        private static readonly HashSet<int> ProtectedTiles = new HashSet<int>();

        public static void ProtectMap(Map map)
        {
            if (map == null)
                return;

            if (map.uniqueID >= 0)
                ProtectedMapIds.Add(map.uniqueID);

            if (map.Tile >= 0)
                ProtectedTiles.Add(map.Tile);
        }

        public static void ProtectSettlement(Settlement settlement)
        {
            if (settlement == null)
                return;

            if (settlement.Tile >= 0)
                ProtectedTiles.Add(settlement.Tile);
        }

        public static bool IsMechanoidSettlementMap(Map map)
        {
            if (map?.Parent is Settlement settlement && MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(settlement.Faction))
                return true;

            return map != null && (ProtectedMapIds.Contains(map.uniqueID) || ProtectedTiles.Contains(map.Tile));
        }

        public static bool IsMechanoidSettlementParent(MapParent parent)
        {
            if (parent is Settlement settlement && MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(settlement.Faction))
                return true;

            return parent != null && ProtectedTiles.Contains(parent.Tile);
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

        public static void Prefix(object[] __args)
        {
            if (__args == null)
                return;

            foreach (object arg in __args)
            {
                if (arg is Settlement settlement && MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(settlement.Faction))
                    MechanoidSettlementDefeatGuard.ProtectSettlement(settlement);
                else if (arg is MapParent parent && MechanoidSettlementDefeatGuard.IsMechanoidSettlementParent(parent))
                    MechanoidSettlementDefeatGuard.ProtectSettlement(parent as Settlement);
            }
        }

        public static void Postfix(Map __result)
        {
            if (__result == null || !MechanoidSettlementBaseGenerator.IsMechanoidSettlementMap(__result))
                return;

            MechanoidSettlementDefeatGuard.ProtectMap(__result);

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

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static bool Prefix(Settlement __instance, ref bool __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(__instance?.Faction) && !MechanoidSettlementDefeatGuard.IsMechanoidSettlementParent(__instance))
                return true;

            MechanoidSettlementDefeatGuard.ProtectSettlement(__instance);

            // Never let vanilla auto-remove mechanoid settlement maps. Vanilla Settlement cleanup is
            // tuned for human bases and can mark our custom generated site as defeated immediately
            // after entry. Mechanoid sites should stay until mod code explicitly decides otherwise.
            __result = false;
            return false;
        }
    }


    [HarmonyPatch]
    public static class MapParent_CheckRemoveMapNow_MechanoidSettlersPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(MapParent), "CheckRemoveMapNow");
        }

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static bool Prefix(MapParent __instance)
        {
            if (MechanoidSettlementDefeatGuard.IsMechanoidSettlementParent(__instance))
                return false;

            return true;
        }
    }

    [HarmonyPatch]
    public static class SettlementDefeatedUtility_MechanoidSettlersPatch
    {
        public static bool Prepare()
        {
            Type type = AccessTools.TypeByName("RimWorld.SettlementDefeatedUtility");
            return type != null && type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Any(m => m.Name == "CheckDefeated");
        }

        public static IEnumerable<MethodBase> TargetMethods()
        {
            Type type = AccessTools.TypeByName("RimWorld.SettlementDefeatedUtility");
            if (type == null)
                yield break;

            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (method.Name == "CheckDefeated")
                    yield return method;
            }
        }

        public static bool Prefix(object[] __args)
        {
            if (__args == null)
                return true;

            foreach (object arg in __args)
            {
                if (arg is Settlement settlement && (MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(settlement.Faction) || MechanoidSettlementDefeatGuard.IsMechanoidSettlementParent(settlement)))
                    return false;

                if (arg is Map map && MechanoidSettlementDefeatGuard.IsMechanoidSettlementMap(map))
                    return false;

                if (arg is MapParent parent && MechanoidSettlementDefeatGuard.IsMechanoidSettlementParent(parent))
                    return false;
            }

            return true;
        }
    }

    [HarmonyPatch]
    public static class Settlement_Draw_MechanoidTierIconPatch
    {
        public class IconOverrideState
        {
            public FactionDef Def;
            public string OldSettlementTexturePath;
            public string OldFactionIconPath;

            public IconOverrideState(FactionDef def)
            {
                Def = def;
                OldSettlementTexturePath = def.settlementTexturePath;
                OldFactionIconPath = def.factionIconPath;
            }

            public void Restore()
            {
                if (Def == null)
                    return;

                Def.settlementTexturePath = OldSettlementTexturePath;
                Def.factionIconPath = OldFactionIconPath;
                MechanoidSettlementIconUtility.ClearFactionIconCache(Def);
            }
        }

        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(Settlement), "Draw");
        }

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static void Prefix(Settlement __instance, ref IconOverrideState __state)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(__instance?.Faction))
                return;

            FactionDef factionDef = __instance.Faction.def;
            if (factionDef == null)
                return;

            __state = new IconOverrideState(factionDef);
            string iconPath = MechanoidSettlementBaseGenerator.TierIconPath(MechanoidSettlementBaseGenerator.TierFromWorldObject(__instance));
            factionDef.settlementTexturePath = iconPath;
            factionDef.factionIconPath = iconPath;
            MechanoidSettlementIconUtility.ClearFactionIconCache(factionDef);
        }

        public static void Postfix(IconOverrideState __state)
        {
            __state?.Restore();
        }
    }

    [HarmonyPatch]
    public static class Settlement_Material_MechanoidTierIconPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.PropertyGetter(typeof(Settlement), "Material");
        }

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static bool Prefix(Settlement __instance, ref Material __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(__instance?.Faction))
                return true;

            __result = MechanoidSettlementBaseGenerator.TierWorldMaterial(MechanoidSettlementBaseGenerator.TierFromWorldObject(__instance));
            return false;
        }
    }

    [HarmonyPatch]
    public static class Settlement_ExpandingIcon_MechanoidTierIconPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.PropertyGetter(typeof(Settlement), "ExpandingIcon");
        }

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static bool Prefix(Settlement __instance, ref Texture2D __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(__instance?.Faction))
                return true;

            __result = MechanoidSettlementBaseGenerator.TierIconTexture(MechanoidSettlementBaseGenerator.TierFromWorldObject(__instance));
            return false;
        }
    }





    [HarmonyPatch]
    public static class Settlement_ExpandingIconColor_MechanoidTierIconPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.PropertyGetter(typeof(Settlement), "ExpandingIconColor");
        }

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static bool Prefix(Settlement __instance, ref Color __result)
        {
            if (!MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(__instance?.Faction))
                return true;

            __result = Color.white;
            return false;
        }
    }

    [HarmonyPatch]
    public static class WorldObject_Material_MechanoidTierIconPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.PropertyGetter(typeof(WorldObject), "Material");
        }

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static bool Prefix(WorldObject __instance, ref Material __result)
        {
            if (!(__instance is Settlement settlement) || !MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(settlement.Faction))
                return true;

            __result = MechanoidSettlementBaseGenerator.TierWorldMaterial(MechanoidSettlementBaseGenerator.TierFromWorldObject(settlement));
            return false;
        }
    }

    [HarmonyPatch]
    public static class WorldObject_ExpandingIcon_MechanoidTierIconPatch
    {
        public static MethodBase TargetMethod()
        {
            return AccessTools.PropertyGetter(typeof(WorldObject), "ExpandingIcon");
        }

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static bool Prefix(WorldObject __instance, ref Texture2D __result)
        {
            if (!(__instance is Settlement settlement) || !MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(settlement.Faction))
                return true;

            __result = MechanoidSettlementBaseGenerator.TierIconTexture(MechanoidSettlementBaseGenerator.TierFromWorldObject(settlement));
            return false;
        }
    }

    [HarmonyPatch]
    public static class WorldObject_ExpandingIconPriority_MechanoidTierIconPatch
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (Type type in new[] { typeof(WorldObject), typeof(Settlement) })
            {
                MethodInfo getter = AccessTools.PropertyGetter(type, "ExpandingIconPriority");
                if (getter != null && getter.ReturnType == typeof(float))
                    yield return getter;
            }
        }

        public static bool Prefix(object __instance, ref float __result)
        {
            Settlement settlement = __instance as Settlement;
            if (settlement == null || !MechanoidSettlementInspectUtility.IsMechanoidSettlersFaction(settlement.Faction))
                return true;

            MechanoidSettlementTier tier = MechanoidSettlementBaseGenerator.TierFromWorldObject(settlement);
            __result = tier == MechanoidSettlementTier.FortressCore ? 85f : tier == MechanoidSettlementTier.HiveCluster ? 75f : 65f;
            return false;
        }
    }

    public static class MechanoidSettlementIconUtility
    {
        public static void ClearFactionIconCache(FactionDef factionDef)
        {
            if (factionDef == null)
                return;

            try
            {
                foreach (FieldInfo field in typeof(FactionDef).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    string name = field.Name.ToLowerInvariant();
                    if (!name.Contains("icon") && !name.Contains("texture") && !name.Contains("material"))
                        continue;

                    if (field.FieldType == typeof(Texture2D) || field.FieldType == typeof(Material))
                        field.SetValue(factionDef, null);
                }
            }
            catch
            {
                // Cache clearing is best-effort only; drawing should not fail because of it.
            }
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
        private const int MaxSettlements = 200;
        private const int MinDistanceBetweenSettlements = 8;
        private const int MinDistanceFromPlayer = 5;
        private const int BuildIntervalDays = 5;
        private const int ProductionIntervalDays = 15;
        private static readonly int DailyTickInterval = GenDate.TicksPerDay;
        private const int NewBaseCost = 25;
        private const int UpgradeCost = 50;
        private const int NewBasesPerBuildCycle = 3;
        private const int NearPlayerBuildRadius = 20;
        private const float BaseUpgradeGainPerDay = 100f;
        private const float UpgradeGainCapPerDay = 250f;

        private int ticksUntilNextBuildCycle;
        private int ticksUntilNextProductionCycle;
        private int ticksUntilNextDailyStrategicTick;
        private int nextRetaliationRaidTick = -1;
        private int upgradeCooldownEndTick = -1;
        private bool starterStockpileGranted;

        private float mechResources;
        private float productionPoints;
        private float raidPoints;
        private int lastPlayerMechRaidTick = -99999999;
        private List<int> alertedSettlementTiles = new List<int>();
        private List<MechanoidSettlement> settlements = new List<MechanoidSettlement>();

        public IEnumerable<MechanoidSettlement> Settlements => settlements;
        public float MechResources => mechResources;
        public float ProductionPoints => productionPoints;
        public float RaidPoints => raidPoints;

        public WorldComponent_MechanoidSettlements(World world) : base(world)
        {
            ticksUntilNextBuildCycle = 0;
            ticksUntilNextProductionCycle = ProductionIntervalDays * GenDate.TicksPerDay;
            ticksUntilNextDailyStrategicTick = GenDate.TicksPerDay;
        }

        public void RegisterSettlement(MechanoidSettlement settlement)
        {
            if (settlement == null)
                return;

            MechanoidSettlement existing = settlements.FirstOrDefault(e => e != null && e.Tile == settlement.Tile);
            if (existing != null)
            {
                existing.Tier = settlement.Tier;
                existing.UpgradePoints = Math.Max(existing.UpgradePoints, settlement.UpgradePoints);
                existing.WorldObjectRef = settlement.WorldObjectRef ?? existing.WorldObjectRef;
                return;
            }

            settlements.Add(settlement);
        }

        public void RegisterExistingWorldSettlements()
        {
            foreach (Settlement worldSettlement in Find.WorldObjects.Settlements)
            {
                if (worldSettlement?.Faction?.def?.defName != "MechanoidSettlers")
                    continue;

                MechanoidSettlement existing = settlements.FirstOrDefault(s => s != null && s.Tile == worldSettlement.Tile);
                if (existing != null)
                {
                    existing.WorldObjectRef = worldSettlement;
                    existing.Tier = MechanoidSettlementBaseGenerator.TierFromWorldObject(worldSettlement);
                    continue;
                }

                var data = new MechanoidSettlement();
                data.Initialize(worldSettlement.Tile, MechanoidSettlementBaseGenerator.TierFromWorldObject(worldSettlement));
                data.WorldObjectRef = worldSettlement;
                settlements.Add(data);
            }
        }

        public override void WorldComponentTick()
        {
            base.WorldComponentTick();
            EnsureStarterStockpile();

            // Resource spending priority is: new T1 construction, then nearest upgrades.
            // Therefore production/build cycles are processed before the daily upgrade-spend pass.
            ticksUntilNextProductionCycle--;
            if (ticksUntilNextProductionCycle <= 0)
            {
                ticksUntilNextProductionCycle = ProductionIntervalDays * GenDate.TicksPerDay;
                RunProductionCycle();
            }

            ticksUntilNextBuildCycle--;
            if (ticksUntilNextBuildCycle <= 0)
            {
                ticksUntilNextBuildCycle = BuildIntervalDays * GenDate.TicksPerDay;
                RunBuildCycle();
            }

            ticksUntilNextDailyStrategicTick--;
            if (ticksUntilNextDailyStrategicTick <= 0)
            {
                ticksUntilNextDailyStrategicTick = DailyTickInterval;
                RunDailyStrategicTick();
            }

            TryLaunchScheduledRetaliationRaid();
        }

        private void EnsureStarterStockpile()
        {
            if (!starterStockpileGranted)
            {
                starterStockpileGranted = true;

                // Bootstrap the strategic economy. New T1 construction is the highest priority,
                // so the collective starts with enough resources for one full build cycle.
                mechResources = Mathf.Max(mechResources, NewBaseCost * NewBasesPerBuildCycle);
                ticksUntilNextBuildCycle = Mathf.Min(ticksUntilNextBuildCycle, 60);
            }

            // Save compatibility: old saves may have the starter flag set but zero active/tracked bases
            // and zero resources, leaving the new construction system permanently stalled.
            RegisterExistingWorldSettlements();
            if (!settlements.Any(s => s != null && s.WorldObjectRef != null && !s.WorldObjectRef.Destroyed) && mechResources < NewBaseCost * NewBasesPerBuildCycle)
            {
                mechResources = NewBaseCost * NewBasesPerBuildCycle;
                ticksUntilNextBuildCycle = Mathf.Min(ticksUntilNextBuildCycle, 60);
            }
        }

        private void RunDailyStrategicTick()
        {
            RegisterExistingWorldSettlements();
            PruneInvalidSettlementRecords();
            DecayRaidPoints();
            ApplyUpgradePointGrowth();
            TrySpendResourcesOnUpgrades();
            UpdateRetaliationSchedule();
        }

        private void DecayRaidPoints()
        {
            if (raidPoints <= 0f)
                return;

            int ticksSinceRaid = Find.TickManager.TicksGame - lastPlayerMechRaidTick;
            float decay = ticksSinceRaid >= 15 * GenDate.TicksPerDay ? 500f : 100f;
            raidPoints = Mathf.Max(0f, raidPoints - decay);
        }

        private void ApplyUpgradePointGrowth()
        {
            foreach (MechanoidSettlement settlement in settlements.ToList())
            {
                if (settlement == null)
                    continue;

                settlement.AgeTicks += GenDate.TicksPerDay;
                if (settlement.Tier == MechanoidSettlementTier.FortressCore)
                    continue;

                settlement.UpgradePoints += CalculateDailyUpgradeGain(settlement);
            }
        }

        private float CalculateDailyUpgradeGain(MechanoidSettlement settlement)
        {
            float totalBonus = 0f;
            totalBonus += CurrentAlertUpgradeBonus();
            totalBonus += RaidPointConstructionBonus();
            totalBonus += ProximityUpgradeBonus(settlement.Tile);
            totalBonus += ColonyWealthUpgradeBonus();
            totalBonus += DaysPassedUpgradeBonus();
            totalBonus += ProductionUpgradeBonus();

            return Mathf.Clamp(BaseUpgradeGainPerDay * (1f + totalBonus), 0f, UpgradeGainCapPerDay);
        }

        private float CurrentAlertUpgradeBonus()
        {
            switch (CurrentAlertLevel())
            {
                case MechanoidAlertLevel.Level1: return 0.10f;
                case MechanoidAlertLevel.Level2: return 0.30f;
                case MechanoidAlertLevel.Level3: return 0.50f;
                case MechanoidAlertLevel.RedAlert: return 0.80f;
                case MechanoidAlertLevel.ImmediateElimination: return 2.00f;
                default: return 0f;
            }
        }

        private float RaidPointConstructionBonus()
        {
            float scaled = raidPoints * 0.5f;
            int steps = Mathf.FloorToInt(scaled / 1500f);
            return Mathf.Min(0.25f, steps * 0.05f);
        }

        private float ProductionUpgradeBonus()
        {
            // +y%, where y = productionPoints / 100.
            return Mathf.Max(0f, productionPoints / 10000f);
        }

        private float ProximityUpgradeBonus(int tile)
        {
            int distance = DistanceToClosestPlayerSettlement(tile);
            if (distance < 0)
                return 0f;
            if (distance <= 20)
                return 0.15f;
            if (distance <= 40)
                return 0.10f;
            if (distance <= 60)
                return 0.05f;
            return 0f;
        }

        private float ColonyWealthUpgradeBonus()
        {
            float points = SafePlayerThreatPoints();
            if (points >= 5000f)
                return 0.15f;
            if (points >= 2500f)
                return 0.10f;
            if (points >= 1200f)
                return 0.05f;
            return 0f;
        }

        private float DaysPassedUpgradeBonus()
        {
            int days = GenDate.DaysPassed;
            if (days >= 180)
                return 0.15f;
            if (days >= 91)
                return 0.10f;
            if (days >= 31)
                return 0.05f;
            return 0f;
        }

        private float SafePlayerThreatPoints()
        {
            try
            {
                Map home = Find.Maps.Where(m => m != null && m.IsPlayerHome)
                    .OrderByDescending(m => StorytellerUtility.DefaultThreatPointsNow(m))
                    .FirstOrDefault();
                return home == null ? 800f : StorytellerUtility.DefaultThreatPointsNow(home);
            }
            catch
            {
                return 800f;
            }
        }

        private void RunBuildCycle()
        {
            RegisterExistingWorldSettlements();
            PruneInvalidSettlementRecords();

            int built = 0;
            int attempts = 0;
            int maxAttempts = NewBasesPerBuildCycle * 4;

            while (built < NewBasesPerBuildCycle && attempts++ < maxAttempts)
            {
                if (mechResources < NewBaseCost || ActiveSettlementCount() >= MaxSettlements)
                    break;

                if (TryBuildNewT1Base())
                {
                    mechResources -= NewBaseCost;
                    built++;
                }
                else
                {
                    // Try a few times in the same cycle. A single blocked nearby tile should not kill construction.
                    continue;
                }
            }

            if (built > 0)
            {
                MarkWorldObjectsDirty();
                Log.Message($"[MechanoidSettlements] Built {built} new T1 base(s). Resources left={mechResources:F0}. Active settlements={ActiveSettlementCount()}.");
            }
            else if (mechResources >= NewBaseCost && ActiveSettlementCount() < MaxSettlements)
            {
                Log.Message($"[MechanoidSettlements] Build cycle found no valid tile. Resources={mechResources:F0}, active settlements={ActiveSettlementCount()}.");
            }
        }

        private bool TryBuildNewT1Base()
        {
            int tile = FindBuildTileNearPlayerOrRandom();
            if (tile < 0)
                return false;

            var settlement = new MechanoidSettlement();
            settlement.Initialize(tile, MechanoidSettlementTier.Outpost);
            settlement.SpawnWorldObject();

            if (settlement.WorldObjectRef == null || settlement.WorldObjectRef.Destroyed)
                return false;

            RegisterSettlement(settlement);
            return true;
        }

        private int FindBuildTileNearPlayerOrRandom()
        {
            Faction faction = MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null)
                return -1;

            foreach (int playerTile in CurrentPlayerHomeTiles().InRandomOrder())
            {
                int nearTile = FindValidTileNear(playerTile, NearPlayerBuildRadius, faction);
                if (nearTile >= 0)
                    return nearTile;
            }

            // If the strict radius is blocked, widen once before falling back to a random world tile.
            foreach (int playerTile in CurrentPlayerHomeTiles().InRandomOrder())
            {
                int nearTile = FindValidTileNear(playerTile, NearPlayerBuildRadius * 2, faction);
                if (nearTile >= 0)
                    return nearTile;
            }

            return FindValidRandomTile(faction);
        }

        private int FindValidTileNear(int playerTile, int radius, Faction faction)
        {
            if (playerTile < 0)
                return -1;

            List<int> candidates = TilesInRadius(playerTile, radius)
                .Where(tile => tile != playerTile)
                .Where(tile => IsUsableSettlementTile(tile, faction))
                .Where(tile => !IsTooCloseToAnyMechanoidSettlement(tile, MinDistanceBetweenSettlements))
                .InRandomOrder()
                .ToList();

            return candidates.Count > 0 ? candidates[0] : -1;
        }

        private int FindValidRandomTile(Faction faction)
        {
            const int Attempts = 1200;
            for (int i = 0; i < Attempts; i++)
            {
                int tile = TileFinder.RandomSettlementTileFor(faction);
                if (tile < 0)
                    continue;
                if (!IsUsableSettlementTile(tile, faction))
                    continue;
                if (IsTooCloseToAnyMechanoidSettlement(tile, MinDistanceBetweenSettlements))
                    continue;
                return tile;
            }

            // Last-resort looser pass. Some heavily modded faction/worldgen setups make
            // TileFinder reject the custom faction too aggressively. Still avoid occupied tiles.
            for (int i = 0; i < Attempts; i++)
            {
                int tile = TileFinder.RandomSettlementTileFor(faction);
                if (tile < 0)
                    continue;
                if (IsTileOccupiedBySettlement(tile))
                    continue;
                if (IsTooCloseToAnyMechanoidSettlement(tile, MinDistanceBetweenSettlements))
                    continue;
                return tile;
            }

            return -1;
        }

        private void RunProductionCycle()
        {
            float resourcesGained = 0f;
            float productionGained = 0f;

            foreach (MechanoidSettlement settlement in settlements.ToList())
            {
                if (settlement == null)
                    continue;

                switch (settlement.Tier)
                {
                    case MechanoidSettlementTier.Outpost:
                        resourcesGained += 10f;
                        productionGained += 10f;
                        break;
                    case MechanoidSettlementTier.HiveCluster:
                        resourcesGained += 20f;
                        productionGained += 15f;
                        break;
                    case MechanoidSettlementTier.FortressCore:
                        resourcesGained += 30f;
                        productionGained += 30f;
                        break;
                }
            }

            mechResources += resourcesGained;
            productionPoints += productionGained;

            if (resourcesGained > 0f || productionGained > 0f)
                Log.Message($"[MechanoidSettlements] Production cycle: +{resourcesGained:F0} resources, +{productionGained:F0} production. Totals: resources={mechResources:F0}, production={productionPoints:F0}.");
        }

        private void TrySpendResourcesOnUpgrades()
        {
            // Cooldown of 1 in-game day after any successful upgrade.
            if (upgradeCooldownEndTick >= 0 && Find.TickManager.TicksGame < upgradeCooldownEndTick)
                return;

            RegisterExistingWorldSettlements();
            PruneInvalidSettlementRecords();

            int upgraded = 0;
            int safety = 0;
            float spendableResources = mechResources - ConstructionReserveForPriority();
            int maxUpgradesThisCycle = MechanoidSettlementsModMain.Settings?.maxUpgradesPerCycle ?? 3;

            while (spendableResources >= UpgradeCost && safety++ < 256 && upgraded < maxUpgradesThisCycle)
            {
                MechanoidSettlement settlement = settlements
                    .Where(s => s != null && s.CanUpgrade && s.UpgradePoints >= s.UpgradePointCostToNextTier)
                    .OrderByDescending(s => WasPlayerInteractedSettlement(s))
                    .ThenBy(s => DistanceToClosestPlayerSettlement(s.Tile) < 0 ? int.MaxValue : DistanceToClosestPlayerSettlement(s.Tile))
                    .ThenByDescending(s => s.UpgradePoints - s.UpgradePointCostToNextTier)
                    .FirstOrDefault();

                if (settlement == null)
                    break;

                if (settlement.Upgrade())
                {
                    mechResources -= UpgradeCost;
                    spendableResources -= UpgradeCost;
                    upgraded++;
                    MarkWorldObjectsDirty();
                    // Activate 1-day cooldown after successful upgrade.
                    upgradeCooldownEndTick = Find.TickManager.TicksGame + GenDate.TicksPerDay;
                    // Re-register immediately because Upgrade replaces the world object.
                    RegisterExistingWorldSettlements();
                    continue;
                }

                break;
            }

            if (upgraded > 0)
                Log.Message($"[MechanoidSettlements] Strategic upgrades completed: {upgraded}. Resources left={mechResources:F0}.");
        }

        private float ConstructionReserveForPriority()
        {
            // New T1 construction is priority #1. Keep enough resources for the next build cycle
            // whenever the collective can still expand. Upgrades then spend everything above that reserve.
            if (ActiveSettlementCount() >= MaxSettlements)
                return 0f;

            return NewBaseCost * NewBasesPerBuildCycle;
        }

        private bool WasPlayerInteractedSettlement(MechanoidSettlement settlement)
        {
            if (settlement == null || settlement.Tile < 0 || alertedSettlementTiles == null)
                return false;

            int prefix = settlement.Tile * 10;
            return alertedSettlementTiles.Any(key => key >= prefix && key < prefix + 10);
        }

        private int ActiveSettlementCount()
        {
            PruneInvalidSettlementRecords();
            return settlements.Count(s => s != null && s.WorldObjectRef != null && !s.WorldObjectRef.Destroyed);
        }

        private void PruneInvalidSettlementRecords()
        {
            if (settlements == null)
            {
                settlements = new List<MechanoidSettlement>();
                return;
            }

            settlements.RemoveAll(s => s == null || s.Tile < 0 || (s.WorldObjectRef != null && s.WorldObjectRef.Destroyed && !WorldHasMechanoidSettlementAt(s.Tile)));

            // Merge duplicate records for the same tile, keeping the most advanced/most progressed one.
            settlements = settlements
                .Where(s => s != null)
                .GroupBy(s => s.Tile)
                .Select(g => g.OrderByDescending(s => s.WorldObjectRef != null && !s.WorldObjectRef.Destroyed).ThenByDescending(s => s.Tier).ThenByDescending(s => s.UpgradePoints).First())
                .ToList();
        }

        private bool WorldHasMechanoidSettlementAt(int tile)
        {
            return Find.WorldObjects.Settlements.Any(s => s != null && s.Tile == tile && s.Faction?.def?.defName == "MechanoidSettlers");
        }

        private bool IsTileOccupiedBySettlement(int tile)
        {
            return Find.WorldObjects.Settlements.Any(s => s != null && s.Tile == tile);
        }

        public void NotifyMechanoidSettlementRaided(MechanoidSettlementTier tier, int tile)
        {
            int alertKey = tile >= 0 ? tile * 10 + (int)tier : -1;
            if (alertKey >= 0 && alertedSettlementTiles.Contains(alertKey))
                return;

            if (alertKey >= 0)
                alertedSettlementTiles.Add(alertKey);

            int gained = tier switch
            {
                MechanoidSettlementTier.FortressCore => 1000,
                MechanoidSettlementTier.HiveCluster => 600,
                _ => 350
            };

            raidPoints += gained;
            lastPlayerMechRaidTick = Find.TickManager.TicksGame;
            UpdateRetaliationSchedule();

            if (tile >= 0)
            {
                Find.LetterStack.ReceiveLetter(
                    "Механоиды засекли вторжение",
                    $"Механоидный коллектив зарегистрировал атаку на объект уровня {MechanoidSettlementBaseGenerator.TierLabel(tier)}. Очки тревоги: {raidPoints:F0}.",
                    LetterDefOf.ThreatSmall,
                    new GlobalTargetInfo(tile)
                );
            }
            else
            {
                Find.LetterStack.ReceiveLetter(
                    "Механоиды засекли вторжение",
                    $"Механоидный коллектив зарегистрировал атаку на объект уровня {MechanoidSettlementBaseGenerator.TierLabel(tier)}. Очки тревоги: {raidPoints:F0}.",
                    LetterDefOf.ThreatSmall
                );
            }
        }

        private enum MechanoidAlertLevel
        {
            None,
            Level1,
            Level2,
            Level3,
            RedAlert,
            ImmediateElimination
        }

        private MechanoidAlertLevel CurrentAlertLevel()
        {
            // Immediate elimination is reserved for future content and is intentionally not activated.
            if (raidPoints > 16000f)
                return MechanoidAlertLevel.RedAlert;
            if (raidPoints >= 8000f)
                return MechanoidAlertLevel.Level3;
            if (raidPoints >= 2500f)
                return MechanoidAlertLevel.Level2;
            if (raidPoints >= 1000f)
                return MechanoidAlertLevel.Level1;
            return MechanoidAlertLevel.None;
        }

        private void UpdateRetaliationSchedule()
        {
            if (CurrentAlertLevel() == MechanoidAlertLevel.None)
            {
                nextRetaliationRaidTick = -1;
                return;
            }

            if (nextRetaliationRaidTick < 0)
                nextRetaliationRaidTick = Find.TickManager.TicksGame + 7 * GenDate.TicksPerDay;
        }

        private void TryLaunchScheduledRetaliationRaid()
        {
            if (nextRetaliationRaidTick < 0 || Find.TickManager.TicksGame < nextRetaliationRaidTick)
                return;

            MechanoidAlertLevel level = CurrentAlertLevel();
            if (level == MechanoidAlertLevel.None)
            {
                nextRetaliationRaidTick = -1;
                return;
            }

            if (TryLaunchRetaliationRaid(level))
                nextRetaliationRaidTick = Find.TickManager.TicksGame + RetaliationIntervalTicks(level);
            else
                nextRetaliationRaidTick = Find.TickManager.TicksGame + GenDate.TicksPerDay;
        }

        private int RetaliationIntervalTicks(MechanoidAlertLevel level)
        {
            if (level == MechanoidAlertLevel.ImmediateElimination)
                return 3 * GenDate.TicksPerDay;
            return 7 * GenDate.TicksPerDay;
        }

        private bool TryLaunchRetaliationRaid(MechanoidAlertLevel level)
        {
            Map map = Find.Maps.Where(m => m != null && m.IsPlayerHome)
                .OrderByDescending(m => StorytellerUtility.DefaultThreatPointsNow(m))
                .FirstOrDefault();
            if (map == null)
                return false;

            Faction faction = MechanoidFactionUtility.EnsureFactionExists();
            if (faction == null)
                return false;

            float points = RetaliationPointsFor(level);
            List<Pawn> pawns = GenerateMechanoidRaidPawns(faction, points);
            if (pawns.NullOrEmpty())
                return false;

            IntVec3 spawnCenter;
            if (!RCellFinder.TryFindRandomPawnEntryCell(out spawnCenter, map, 0.35f))
                spawnCenter = CellFinder.RandomEdgeCell(map);

            foreach (Pawn pawn in pawns)
            {
                IntVec3 loc = CellFinder.RandomClosewalkCellNear(spawnCenter, map, 6);
                GenSpawn.Spawn(pawn, loc, map);
            }

            LordMaker.MakeNewLord(faction, new LordJob_AssaultColony(faction), map, pawns);

            Find.LetterStack.ReceiveLetter(
                "Ответный рейд механоидов",
                $"Механоидный коллектив начал карательный рейд. Уровень тревоги: {AlertLevelLabel(level)}. Сила рейда: {points:F0}.",
                LetterDefOf.ThreatBig,
                new GlobalTargetInfo(spawnCenter, map)
            );

            Log.Message($"[MechanoidSettlements] Retaliation raid launched. Level={level}, points={points:F0}, pawns={pawns.Count}.");
            return true;
        }

        private float RetaliationPointsFor(MechanoidAlertLevel level)
        {
            float points;
            float cap;
            switch (level)
            {
                case MechanoidAlertLevel.Level1:
                    points = 2000f + raidPoints;
                    cap = 12000f;
                    break;
                case MechanoidAlertLevel.Level2:
                    points = 5000f + raidPoints;
                    cap = 15000f;
                    break;
                case MechanoidAlertLevel.Level3:
                    points = 10000f + raidPoints;
                    cap = -1f;
                    break;
                case MechanoidAlertLevel.RedAlert:
                    points = 12000f + raidPoints;
                    cap = -1f;
                    break;
                case MechanoidAlertLevel.ImmediateElimination:
                    points = 12000f + raidPoints;
                    cap = -1f;
                    break;
                default:
                    points = 0f;
                    cap = 0f;
                    break;
            }

            if (cap > 0f)
                points = Mathf.Min(points, cap);
            return Mathf.Max(0f, points);
        }

        private string AlertLevelLabel(MechanoidAlertLevel level)
        {
            switch (level)
            {
                case MechanoidAlertLevel.Level1: return "1";
                case MechanoidAlertLevel.Level2: return "2";
                case MechanoidAlertLevel.Level3: return "3";
                case MechanoidAlertLevel.RedAlert: return "красная тревога";
                case MechanoidAlertLevel.ImmediateElimination: return "немедленная ликвидация";
                default: return "нет";
            }
        }

        private List<Pawn> GenerateMechanoidRaidPawns(Faction faction, float points)
        {
            List<PawnKindDef> kinds = MechanoidRaidPawnKinds();
            List<Pawn> result = new List<Pawn>();
            if (kinds.Count == 0)
                return result;

            float budget = Mathf.Max(300f, points);
            int safety = 0;
            while (budget > 0f && result.Count < 80 && safety++ < 160)
            {
                PawnKindDef kind = kinds.Where(k => k != null && k.combatPower <= budget * 1.25f)
                    .DefaultIfEmpty(kinds.RandomElement())
                    .RandomElementByWeight(k => Mathf.Max(1f, k.combatPower));

                if (kind == null)
                    break;

                try
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(kind, faction);
                    if (pawn != null && IsMechanoidPawn(pawn))
                    {
                        result.Add(pawn);
                        budget -= Mathf.Max(50f, kind.combatPower);
                    }
                    else if (pawn != null)
                    {
                        pawn.Destroy(DestroyMode.Vanish);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("[MechanoidSettlements] Failed to generate retaliation mech pawn " + kind.defName + ": " + ex.Message);
                    budget -= Mathf.Max(50f, kind.combatPower);
                }
            }

            return result;
        }

        private static bool IsMechanoidPawn(Pawn pawn)
        {
            try
            {
                if (pawn?.RaceProps?.IsMechanoid == true)
                    return true;
            }
            catch { }
            return pawn?.kindDef?.defName?.StartsWith("Mech_") == true;
        }

        private List<PawnKindDef> MechanoidRaidPawnKinds()
        {
            string[] names =
            {
                "Mech_Militor", "Mech_Scyther", "Mech_PReaperX", "Mech_Lancer", "Mech_Pikeman", "Mech_Tesseron",
                "Mech_Tunneler", "Mech_CentipedeGunner", "Mech_CentipedeBlaster", "Mech_CentipedeBurner",
                "Mech_Diabolus", "Mech_Warqueen", "Mech_Apocriton"
            };

            List<PawnKindDef> kinds = new List<PawnKindDef>();
            foreach (string name in names)
            {
                PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(name);
                if (kind != null)
                    kinds.Add(kind);
            }
            return kinds;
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

        private int DistanceToClosestPlayerSettlement(int tile)
        {
            if (tile < 0)
                return -1;

            int best = int.MaxValue;
            foreach (int playerTile in CurrentPlayerHomeTiles())
            {
                if (playerTile < 0)
                    continue;
                int distance = Find.WorldGrid.TraversalDistanceBetween(tile, playerTile);
                if (distance < best)
                    best = distance;
            }

            return best == int.MaxValue ? -1 : best;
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
            // Legacy API kept for compatibility. The new construction system handles this.
            return false;
        }

        public int TryEnsureTierClusterNearPlayerSettlement(int playerTile)
        {
            // Legacy API kept for compatibility. The new construction system handles this.
            return 0;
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

            if (origin < 0)
                return result;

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
            catch
            {
                // No log spam. Neighbor lookup failure just means no nearby construction this cycle.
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

        private static void MarkWorldObjectsDirty()
        {
            try
            {
                object renderer = Find.World?.renderer;
                if (renderer == null)
                    return;

                MethodInfo setAllDirty = AccessTools.Method(renderer.GetType(), "SetAllLayersDirty");
                if (setAllDirty != null)
                {
                    setAllDirty.Invoke(renderer, null);
                    return;
                }

                MethodInfo setDirty = renderer.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "SetDirty" && m.GetParameters().Length == 0);
                setDirty?.Invoke(renderer, null);
            }
            catch { }
        }

        public void RemoveSettlement(MechanoidSettlement s)
        {
            if (s == null)
                return;
            settlements.Remove(s);
            Log.Message($"[MechanoidSettlements] Settlement at tile {s.Tile} destroyed.");
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref settlements, "settlements", LookMode.Deep);
            Scribe_Values.Look(ref ticksUntilNextBuildCycle, "ticksUntilNextBuildCycle", BuildIntervalDays * GenDate.TicksPerDay);
            Scribe_Values.Look(ref ticksUntilNextProductionCycle, "ticksUntilNextProductionCycle", ProductionIntervalDays * GenDate.TicksPerDay);
            Scribe_Values.Look(ref ticksUntilNextDailyStrategicTick, "ticksUntilNextDailyStrategicTick", GenDate.TicksPerDay);
            Scribe_Values.Look(ref nextRetaliationRaidTick, "nextRetaliationRaidTick", -1);
            Scribe_Values.Look(ref upgradeCooldownEndTick, "upgradeCooldownEndTick", -1);
            Scribe_Values.Look(ref starterStockpileGranted, "starterStockpileGranted", false);
            Scribe_Values.Look(ref mechResources, "mechResources", 0f);
            Scribe_Values.Look(ref productionPoints, "productionPoints", 0f);
            Scribe_Values.Look(ref raidPoints, "raidPoints", 0f);
            Scribe_Values.Look(ref lastPlayerMechRaidTick, "lastPlayerMechRaidTick", -99999999);
            Scribe_Collections.Look(ref alertedSettlementTiles, "alertedSettlementTiles", LookMode.Value);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (settlements == null)
                    settlements = new List<MechanoidSettlement>();
                if (alertedSettlementTiles == null)
                    alertedSettlementTiles = new List<int>();

                // Save compatibility for the first versions of the strategic system:
                // do not make players wait a full old timer before the corrected build cycle runs.
                ticksUntilNextBuildCycle = Mathf.Min(ticksUntilNextBuildCycle, GenDate.TicksPerDay);
                ticksUntilNextDailyStrategicTick = Mathf.Min(ticksUntilNextDailyStrategicTick, GenDate.TicksPerDay);
            }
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
        public float UpgradePoints;
        public WorldObject WorldObjectRef;

        public bool CanUpgrade => Tier != MechanoidSettlementTier.FortressCore;

        public float UpgradePointCostToNextTier
        {
            get
            {
                if (Tier == MechanoidSettlementTier.Outpost)
                    return 1000f;
                if (Tier == MechanoidSettlementTier.HiveCluster)
                    return 1500f;
                return float.MaxValue;
            }
        }

        public void Initialize(int tile, MechanoidSettlementTier tier)
        {
            Tile = tile;
            Tier = tier;
            AgeTicks = 0;
            UpgradePoints = 0f;
        }

        private void TrySetSettlementName(Settlement settlement)
        {
            if (settlement == null)
                return;

            string name = Tier switch
            {
                MechanoidSettlementTier.FortressCore => "Mechanoid Fortress Core",
                MechanoidSettlementTier.HiveCluster => "Mechanoid Hive Cluster",
                _ => "Mechanoid Scout Outpost"
            };

            try
            {
                PropertyInfo property = AccessTools.Property(settlement.GetType(), "Name");
                if (property != null && property.CanWrite)
                {
                    property.SetValue(settlement, name, null);
                    return;
                }

                FieldInfo field = AccessTools.Field(settlement.GetType(), "name");
                if (field != null)
                    field.SetValue(settlement, name);
            }
            catch { }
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
            if (wo is MechanoidSettlementSite site)
                site.settlementTier = Tier;
            TrySetSettlementName(wo);
            Find.WorldObjects.Add(wo);
            WorldObjectRef = wo;
            MarkWorldObjectsDirtyCompat();
        }

        public void TryUpgrade()
        {
            // Legacy incident API. Strategic upgrades are normally handled by the world component.
            if (CanUpgrade && UpgradePoints >= UpgradePointCostToNextTier)
                Upgrade();
        }

        public bool Upgrade()
        {
            if (!CanUpgrade)
                return false;
            if (UpgradePoints < UpgradePointCostToNextTier)
                return false;

            UpgradePoints -= UpgradePointCostToNextTier;
            Tier++;

            if (WorldObjectRef != null && !WorldObjectRef.Destroyed)
                WorldObjectRef.Destroy();

            SpawnWorldObject();

            Find.LetterStack.ReceiveLetter(
                "MS_SettlementUpgraded".Translate(),
                "MS_SettlementUpgradedDesc".Translate(Tier.ToString()),
                LetterDefOf.ThreatBig,
                new GlobalTargetInfo(Tile)
            );

            Log.Message($"[MechanoidSettlements] Settlement upgraded to {Tier} at tile {Tile}. Remaining upgrade points={UpgradePoints:F0}.");
            return true;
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

        private static void MarkWorldObjectsDirtyCompat()
        {
            try
            {
                object renderer = Find.World?.renderer;
                MethodInfo setAllDirty = renderer == null ? null : AccessTools.Method(renderer.GetType(), "SetAllLayersDirty");
                setAllDirty?.Invoke(renderer, null);
            }
            catch { }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref Tile, "tile", 0);
            Scribe_Values.Look(ref Tier, "tier", MechanoidSettlementTier.Outpost);
            Scribe_Values.Look(ref AgeTicks, "ageTicks", 0);
            Scribe_Values.Look(ref UpgradePoints, "upgradePoints", 0f);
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
        public MechanoidSettlementTier settlementTier = MechanoidSettlementTier.Outpost;

        private MechanoidSettlementTier ResolvedTier => MechanoidSettlementBaseGenerator.TierFromWorldObject(this);

        public override Material Material => MechanoidSettlementBaseGenerator.TierWorldMaterial(ResolvedTier);

        public override Texture2D ExpandingIcon => MechanoidSettlementBaseGenerator.TierIconTexture(ResolvedTier);

        public override Color ExpandingIconColor => Color.white;

        public override string GetInspectString()
        {
            return MechanoidSettlementInspectUtility.BuildInspectString(this);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref settlementTier, "settlementTier", MechanoidSettlementTier.Outpost);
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
    // ════════════════════════════���══════════════════════════════════════

    public class MapComponent_MechanoidSettlementContent : MapComponent
    {
        private bool generated;
        private int ticksSinceMapInit;
        private int ticksSinceGenerated;

        public bool Generated => generated;
        public int TicksSinceGenerated => ticksSinceGenerated;

        public MapComponent_MechanoidSettlementContent(Map map) : base(map) { }

        public void MarkGenerated()
        {
            if (!generated)
                ticksSinceGenerated = 0;
            generated = true;
        }

        public override void MapComponentTick()
        {
            base.MapComponentTick();

            if (generated)
            {
                ticksSinceGenerated++;
                return;
            }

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
            Scribe_Values.Look(ref ticksSinceGenerated, "ticksSinceGenerated", 0);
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
            public int TurretBase;
            public int LootStacks;
            public int LootMultiplier;
            public float ThreatMultiplier;
            public string LogName;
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
            TryNotifyRetaliationSystem(tier, map.Tile);
            BaseSettings settings = SettingsForTier(tier);
            float playerPoints = GetPlayerThreatPoints(map);
            float strengthScale = Mathf.Clamp(playerPoints / 1000f, 0.85f, 3.5f);
            float tierThreat = settings.ThreatMultiplier;
            int pawnCount = Mathf.RoundToInt(Rand.RangeInclusive(settings.PawnMin, settings.PawnMax) * Mathf.Clamp(strengthScale * tierThreat, 0.85f, 3.0f));
            if (tier == MechanoidSettlementTier.FortressCore)
                pawnCount = Mathf.RoundToInt(pawnCount * 1.2f);
            else
                pawnCount = Mathf.RoundToInt(pawnCount * 1.4f);

            int turretCount = Mathf.RoundToInt(settings.TurretBase * Mathf.Clamp(strengthScale, 0.9f, 2.0f));
            int lootMultiplier = Mathf.Clamp(settings.LootMultiplier + Mathf.FloorToInt((strengthScale - 1f) * 0.6f), settings.LootMultiplier, settings.LootMultiplier + 2);
            int lootStacks = Mathf.Clamp(settings.LootStacks + Mathf.RoundToInt((strengthScale - 1f) * 0.8f), settings.LootStacks, settings.LootStacks + 3);
            if (tier == MechanoidSettlementTier.FortressCore)
            {
                // T3 resource loot was previously cut hard; bring it back up by x2 without restoring the old overloot.
                lootMultiplier = 2;
                lootStacks = Mathf.Clamp(lootStacks, 5, 7);
            }

            IntVec3 center = FindSafeCenter(map);
            int width = Mathf.Min(map.Size.x - 30, settings.Width);
            int height = Mathf.Min(map.Size.z - 30, settings.Height);
            CellRect rect = CellRect.CenteredOn(center, width, height).ClipInsideMap(map);
            CellRect clearRect = rect.ExpandedBy(8).ClipInsideMap(map);

            PrepareArea(map, clearRect, rect);
            BuildCompoundShell(map, faction, rect, tier);
            BuildInteriorLayout(map, faction, rect, tier);
            BuildDefensiveApproaches(map, faction, rect, tier);
            IntVec3 powerHub = SpawnPowerGrid(map, faction, rect, tier);
            SpawnTurrets(map, faction, rect, tier, turretCount, powerHub);
            SpawnLoot(map, rect, lootStacks, lootMultiplier, tier);
            SpawnMechanoids(map, faction, center, tier, pawnCount, playerPoints);

            Log.Message($"[MechanoidSettlements] Generated {settings.LogName} interior at tile {map.Tile}. Threat points={playerPoints:F0}, scale={strengthScale:F2}, pawns={pawnCount}, turrets={turretCount}, lootMultiplier={lootMultiplier}.");
        }

        private static void TryNotifyRetaliationSystem(MechanoidSettlementTier tier, int tile)
        {
            try
            {
                Current.Game?.GetComponent<GameComponent_MechanoidInit>()?.NotifyMechanoidSettlementEntered(tier, tile);
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Failed to notify retaliation system: " + ex.Message);
            }
        }

        public static string TierIconPath(MechanoidSettlementTier tier)
        {
            switch (tier)
            {
                case MechanoidSettlementTier.FortressCore:
                    return "World/WorldObjects/Tier3";
                case MechanoidSettlementTier.HiveCluster:
                    return "World/WorldObjects/Tier2";
                default:
                    return "World/WorldObjects/Tier1";
            }
        }

        public static Texture2D TierIconTexture(MechanoidSettlementTier tier)
        {
            return ContentFinder<Texture2D>.Get(TierIconPath(tier), false) ?? BaseContent.BadTex;
        }

        public static Material TierWorldMaterial(MechanoidSettlementTier tier)
        {
            return MaterialPool.MatFrom(TierIconPath(tier), ShaderDatabase.WorldOverlayTransparentLit, Color.white);
        }

        public static bool HasActiveDefendersOrTurrets(Map map, Faction faction)
        {
            if (map == null || faction == null)
                return false;

            try
            {
                if (map.mapPawns.AllPawnsSpawned.Any(pawn => pawn?.Faction == faction && !pawn.Dead && !pawn.Downed))
                    return true;
            }
            catch { }

            try
            {
                foreach (Thing thing in map.listerThings.AllThings)
                {
                    if (thing == null || thing.Destroyed || thing.Faction != faction)
                        continue;

                    string defName = thing.def?.defName ?? string.Empty;
                    if (defName.IndexOf("Turret", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }

            return false;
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

                return best > 0f ? best : Mathf.Max(500f, StorytellerUtility.DefaultThreatPointsNow(fallbackMap));
            }
            catch
            {
                return 900f;
            }
        }

        private static IntVec3 FindSafeCenter(Map map)
        {
            if (CellFinder.TryFindRandomCell(map, c => c.Standable(map) && c.x > 35 && c.z > 35 && c.x < map.Size.x - 35 && c.z < map.Size.z - 35, out IntVec3 result))
                return result;
            return map.Center;
        }

        public static MechanoidSettlementTier TierFromWorldObject(Settlement settlement)
        {
            switch (settlement?.def?.defName)
            {
                case "MechanoidHiveCluster":
                    return MechanoidSettlementTier.HiveCluster;
                case "MechanoidFortressCore":
                    return MechanoidSettlementTier.FortressCore;
                case "MechanoidScoutOutpost":
                    return MechanoidSettlementTier.Outpost;
            }

            if (settlement is MechanoidSettlementSite site)
                return site.settlementTier;

            string label = (settlement?.Label ?? settlement?.def?.label ?? string.Empty).ToLowerInvariant();
            if (label.Contains("t3") || label.Contains("fortress") || label.Contains("core"))
                return MechanoidSettlementTier.FortressCore;
            if (label.Contains("t2") || label.Contains("hive") || label.Contains("cluster") || label.Contains("relay") || label.Contains("node"))
                return MechanoidSettlementTier.HiveCluster;
            return MechanoidSettlementTier.Outpost;
        }

        public static string TierLabel(MechanoidSettlementTier tier)
        {
            switch (tier)
            {
                case MechanoidSettlementTier.FortressCore:
                    return "T3 Fortress Core";
                case MechanoidSettlementTier.HiveCluster:
                    return "T2 Hive Cluster";
                default:
                    return "T1 Scout Outpost";
            }
        }

        public static float TierThreatMultiplier(MechanoidSettlementTier tier)
        {
            switch (tier)
            {
                case MechanoidSettlementTier.FortressCore:
                    return 2.35f;
                case MechanoidSettlementTier.HiveCluster:
                    return 1.55f;
                default:
                    return 1.0f;
            }
        }

        private static BaseSettings SettingsForTier(MechanoidSettlementTier tier)
        {
            switch (tier)
            {
                case MechanoidSettlementTier.FortressCore:
                    return new BaseSettings
                    {
                        Width = 64,
                        Height = 52,
                        PawnMin = 18,
                        PawnMax = 28,
                        TurretBase = 13,
                        LootStacks = 6,
                        LootMultiplier = 2,
                        ThreatMultiplier = 2.35f,
                        LogName = "T3 Fortress Core"
                    };
                case MechanoidSettlementTier.HiveCluster:
                    return new BaseSettings
                    {
                        Width = 48,
                        Height = 40,
                        PawnMin = 11,
                        PawnMax = 18,
                        TurretBase = 8,
                        LootStacks = 7,
                        LootMultiplier = 2,
                        ThreatMultiplier = 1.55f,
                        LogName = "T2 Hive Cluster"
                    };
                default:
                    return new BaseSettings
                    {
                        Width = 34,
                        Height = 28,
                        PawnMin = 6,
                        PawnMax = 10,
                        TurretBase = 4,
                        LootStacks = 4,
                        LootMultiplier = 1,
                        ThreatMultiplier = 1.0f,
                        LogName = "T1 Scout Outpost"
                    };
            }
        }

        private static void PrepareArea(Map map, CellRect clearRect, CellRect baseRect)
        {
            TerrainDef exterior = DefDatabase<TerrainDef>.GetNamedSilentFail("Gravel") ?? DefDatabase<TerrainDef>.GetNamedSilentFail("PackedDirt");
            TerrainDef interior = DefDatabase<TerrainDef>.GetNamedSilentFail("Concrete") ?? DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile");
            TerrainDef hallway = DefDatabase<TerrainDef>.GetNamedSilentFail("Tile_Sterile") ?? DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile") ?? interior;

            foreach (IntVec3 cell in clearRect.Cells)
            {
                if (!cell.InBounds(map))
                    continue;

                ClearThingsAt(cell, map, clearPlants: true, clearBuildings: true);
                ClearRoofAndMarkNoRoof(cell, map);

                if (exterior != null)
                    map.terrainGrid.SetTerrain(cell, exterior);
            }

            foreach (IntVec3 cell in baseRect.Cells)
            {
                if (!cell.InBounds(map))
                    continue;

                if (interior != null)
                    map.terrainGrid.SetTerrain(cell, interior);
            }

            foreach (IntVec3 cell in CrossCells(baseRect, 2))
            {
                if (cell.InBounds(map) && hallway != null)
                    map.terrainGrid.SetTerrain(cell, hallway);
            }
        }

        private static IEnumerable<IntVec3> CrossCells(CellRect rect, int halfWidth)
        {
            int cx = rect.CenterCell.x;
            int cz = rect.CenterCell.z;
            for (int x = rect.minX + 2; x <= rect.maxX - 2; x++)
            {
                for (int dz = -halfWidth; dz <= halfWidth; dz++)
                    yield return new IntVec3(x, 0, cz + dz);
            }
            for (int z = rect.minZ + 2; z <= rect.maxZ - 2; z++)
            {
                for (int dx = -halfWidth; dx <= halfWidth; dx++)
                    yield return new IntVec3(cx + dx, 0, z);
            }
        }

        private static void BuildCompoundShell(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier)
        {
            ThingDef wall = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef door = DefDatabase<ThingDef>.GetNamedSilentFail("Door");
            ThingDef wallStuff = WallStuffForTier(tier);
            int wallLayers = tier == MechanoidSettlementTier.Outpost ? 1 : 2;

            for (int layer = 0; layer < wallLayers; layer++)
            {
                CellRect shell = new CellRect(rect.minX + layer, rect.minZ + layer, rect.Width - layer * 2, rect.Height - layer * 2);
                foreach (IntVec3 cell in shell.Cells)
                {
                    if (!cell.InBounds(map))
                        continue;

                    bool border = cell.x == shell.minX || cell.x == shell.maxX || cell.z == shell.minZ || cell.z == shell.maxZ;
                    if (!border)
                        continue;

                    if (IsGateCell(cell, shell, tier))
                        SpawnBuilding(door, cell, map, faction, wallStuff);
                    else
                        SpawnBuilding(wall, cell, map, faction, wallStuff);
                }
            }
        }

        private static bool IsGateCell(IntVec3 cell, CellRect shell, MechanoidSettlementTier tier)
        {
            int cx = shell.CenterCell.x;
            int cz = shell.CenterCell.z;
            if (cell.z == shell.minZ && Mathf.Abs(cell.x - cx) <= 1)
                return true;
            if (tier >= MechanoidSettlementTier.HiveCluster && cell.z == shell.maxZ && Mathf.Abs(cell.x - cx) <= 1)
                return true;
            if (tier == MechanoidSettlementTier.FortressCore && cell.x == shell.minX && Mathf.Abs(cell.z - cz) <= 1)
                return true;
            if (tier == MechanoidSettlementTier.FortressCore && cell.x == shell.maxX && Mathf.Abs(cell.z - cz) <= 1)
                return true;
            return false;
        }

        private static void BuildInteriorLayout(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier)
        {
            ThingDef stuff = WallStuffForTier(tier);
            IntVec3 c = rect.CenterCell;

            // Symmetric rooms that leave a clean central cross corridor.
            CellRect core = CellRect.CenteredOn(c, tier == MechanoidSettlementTier.Outpost ? 10 : tier == MechanoidSettlementTier.HiveCluster ? 14 : 18, tier == MechanoidSettlementTier.Outpost ? 8 : tier == MechanoidSettlementTier.HiveCluster ? 12 : 14).ClipInsideMap(map);
            BuildRoom(map, faction, core, stuff, DoorSide.South | DoorSide.North | DoorSide.East | DoorSide.West);

            CellRect loot = CellRect.CenteredOn(new IntVec3(rect.maxX - 9, 0, rect.maxZ - 8), tier == MechanoidSettlementTier.Outpost ? 8 : 11, tier == MechanoidSettlementTier.Outpost ? 7 : 9).ClipInsideMap(map);
            BuildRoom(map, faction, loot, stuff, DoorSide.West | DoorSide.South);

            CellRect power = CellRect.CenteredOn(new IntVec3(rect.minX + 9, 0, rect.maxZ - 8), tier == MechanoidSettlementTier.Outpost ? 8 : 11, tier == MechanoidSettlementTier.Outpost ? 7 : 9).ClipInsideMap(map);
            BuildRoom(map, faction, power, stuff, DoorSide.East | DoorSide.South);

            if (tier >= MechanoidSettlementTier.HiveCluster)
            {
                CellRect westGuard = CellRect.CenteredOn(new IntVec3(rect.minX + 9, 0, rect.minZ + 8), 11, 9).ClipInsideMap(map);
                CellRect eastGuard = CellRect.CenteredOn(new IntVec3(rect.maxX - 9, 0, rect.minZ + 8), 11, 9).ClipInsideMap(map);
                BuildRoom(map, faction, westGuard, stuff, DoorSide.East | DoorSide.North);
                BuildRoom(map, faction, eastGuard, stuff, DoorSide.West | DoorSide.North);
            }

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                CellRect northBunker = CellRect.CenteredOn(new IntVec3(c.x, 0, rect.maxZ - 9), 20, 8).ClipInsideMap(map);
                CellRect southBunker = CellRect.CenteredOn(new IntVec3(c.x, 0, rect.minZ + 9), 20, 8).ClipInsideMap(map);
                BuildRoom(map, faction, northBunker, stuff, DoorSide.South | DoorSide.East | DoorSide.West);
                BuildRoom(map, faction, southBunker, stuff, DoorSide.North | DoorSide.East | DoorSide.West);
            }

            SpawnCoreProps(map, faction, core, tier);
        }

        [Flags]
        private enum DoorSide
        {
            None = 0,
            North = 1,
            South = 2,
            East = 4,
            West = 8
        }

        private static void BuildRoom(Map map, Faction faction, CellRect room, ThingDef stuff, DoorSide doors)
        {
            ThingDef wall = DefDatabase<ThingDef>.GetNamedSilentFail("Wall");
            ThingDef door = DefDatabase<ThingDef>.GetNamedSilentFail("Door");
            if (wall == null)
                return;

            List<IntVec3> doorCells = new List<IntVec3>();
            if ((doors & DoorSide.North) != 0)
                doorCells.Add(new IntVec3(room.CenterCell.x, 0, room.maxZ));
            if ((doors & DoorSide.South) != 0)
                doorCells.Add(new IntVec3(room.CenterCell.x, 0, room.minZ));
            if ((doors & DoorSide.East) != 0)
                doorCells.Add(new IntVec3(room.maxX, 0, room.CenterCell.z));
            if ((doors & DoorSide.West) != 0)
                doorCells.Add(new IntVec3(room.minX, 0, room.CenterCell.z));

            foreach (IntVec3 cell in room.Cells)
            {
                if (!cell.InBounds(map))
                    continue;

                bool border = cell.x == room.minX || cell.x == room.maxX || cell.z == room.minZ || cell.z == room.maxZ;
                if (!border)
                    continue;

                if (doorCells.Contains(cell))
                    SpawnBuilding(door, cell, map, faction, stuff);
                else
                    SpawnBuilding(wall, cell, map, faction, stuff);
            }
        }

        private static void SpawnCoreProps(Map map, Faction faction, CellRect core, MechanoidSettlementTier tier)
        {
            IntVec3 c = core.CenterCell;
            ThingDef node = DefDatabase<ThingDef>.GetNamedSilentFail("MechNode")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("AncientGenerator")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Ship_Reactor");
            ThingDef unstablePowerCell = DefDatabase<ThingDef>.GetNamedSilentFail("UnstablePowerCell");
            ThingDef lamp = DefDatabase<ThingDef>.GetNamedSilentFail("StandingLamp");
            ThingDef chargeTurret = DefDatabase<ThingDef>.GetNamedSilentFail("Turret_MechChargeBlaster")
                ?? DefDatabase<ThingDef>.GetNamedSilentFail("Turret_Autocannon");

            SpawnBuilding(node, c, map, faction, null);

            if (tier >= MechanoidSettlementTier.HiveCluster && unstablePowerCell != null)
            {
                // One unstable cell is enough as a core prop. Multiple large power-transmitter cells
                // overlapped and spammed "Two power nets on the same cell" in heavily modded builds.
                SpawnBuilding(unstablePowerCell, c + new IntVec3(-6, 0, 0), map, faction, null);
            }

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                SpawnBuilding(chargeTurret, c + new IntVec3(0, 0, -4), map, faction, null);
                SpawnBuilding(chargeTurret, c + new IntVec3(0, 0, 4), map, faction, null);
            }

            foreach (IntVec3 offset in new[] { new IntVec3(-4, 0, -3), new IntVec3(4, 0, -3), new IntVec3(-4, 0, 3), new IntVec3(4, 0, 3) })
                SpawnBuilding(lamp, c + offset, map, faction, null);
        }

        private static void BuildDefensiveApproaches(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier)
        {
            ThingDef barricade = DefDatabase<ThingDef>.GetNamedSilentFail("Barricade") ?? DefDatabase<ThingDef>.GetNamedSilentFail("Sandbags");
            ThingDef trap = DefDatabase<ThingDef>.GetNamedSilentFail("TrapSpike");
            ThingDef stuff = ThingDefOf.Steel;
            IntVec3 c = rect.CenterCell;

            List<CellRect> killboxes = new List<CellRect>
            {
                CellRect.CenteredOn(new IntVec3(c.x, 0, rect.minZ + 4), Mathf.Min(18, rect.Width - 8), 5).ClipInsideMap(map)
            };

            if (tier >= MechanoidSettlementTier.HiveCluster)
                killboxes.Add(CellRect.CenteredOn(new IntVec3(c.x, 0, rect.maxZ - 4), Mathf.Min(18, rect.Width - 8), 5).ClipInsideMap(map));
            if (tier == MechanoidSettlementTier.FortressCore)
            {
                killboxes.Add(CellRect.CenteredOn(new IntVec3(rect.minX + 4, 0, c.z), 5, Mathf.Min(18, rect.Height - 8)).ClipInsideMap(map));
                killboxes.Add(CellRect.CenteredOn(new IntVec3(rect.maxX - 4, 0, c.z), 5, Mathf.Min(18, rect.Height - 8)).ClipInsideMap(map));
            }

            foreach (CellRect box in killboxes)
            {
                foreach (IntVec3 cell in box.Cells)
                {
                    if (!cell.InBounds(map) || !cell.Standable(map))
                        continue;

                    bool edgeLine = cell.x == box.minX || cell.x == box.maxX || cell.z == box.minZ || cell.z == box.maxZ;
                    if (edgeLine && Rand.Chance(tier == MechanoidSettlementTier.Outpost ? 0.45f : 0.72f))
                        SpawnBuilding(barricade, cell, map, faction, stuff);
                    else if (trap != null && tier != MechanoidSettlementTier.Outpost && Rand.Chance(0.055f))
                        SpawnBuilding(trap, cell, map, faction, stuff);
                }
            }
        }

        private static IntVec3 SpawnPowerGrid(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier)
        {
            ThingDef conduit = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
            ThingDef battery = DefDatabase<ThingDef>.GetNamedSilentFail("Battery");
            ThingDef solar = DefDatabase<ThingDef>.GetNamedSilentFail("SolarGenerator");
            ThingDef chemfuel = DefDatabase<ThingDef>.GetNamedSilentFail("ChemfuelPoweredGenerator");
            ThingDef vanometric = DefDatabase<ThingDef>.GetNamedSilentFail("VanometricPowerCell");
            IntVec3 c = rect.CenterCell;
            CellRect powerRoom = CellRect.CenteredOn(new IntVec3(rect.minX + 9, 0, rect.maxZ - 8), tier == MechanoidSettlementTier.Outpost ? 8 : 11, tier == MechanoidSettlementTier.Outpost ? 7 : 9).ClipInsideMap(map);
            IntVec3 hub = powerRoom.CenterCell;

            // Vanilla-like power backbone: a clean cross in the main corridors, plus a small grid in the power room.
            for (int x = rect.minX + 4; x <= rect.maxX - 4; x++)
                PlaceConduit(conduit, new IntVec3(x, 0, c.z), map, faction);
            for (int z = rect.minZ + 4; z <= rect.maxZ - 4; z++)
                PlaceConduit(conduit, new IntVec3(c.x, 0, z), map, faction);

            for (int x = powerRoom.minX + 1; x <= powerRoom.maxX - 1; x++)
                PlaceConduit(conduit, new IntVec3(x, 0, hub.z), map, faction);
            for (int z = powerRoom.minZ + 1; z <= powerRoom.maxZ - 1; z++)
                PlaceConduit(conduit, new IntVec3(hub.x, 0, z), map, faction);

            PlaceConduitPath(conduit, hub, c, map, faction);

            List<Thing> powerThings = new List<Thing>();
            powerThings.Add(SpawnBuilding(battery, hub + new IntVec3(-3, 0, -1), map, faction, null));
            powerThings.Add(SpawnBuilding(battery, hub + new IntVec3(-1, 0, -1), map, faction, null));
            powerThings.Add(SpawnBuilding(chemfuel, hub + new IntVec3(2, 0, -1), map, faction, null));
            powerThings.Add(SpawnBuilding(solar, hub + new IntVec3(0, 0, 3), map, faction, null));

            if (tier >= MechanoidSettlementTier.HiveCluster)
            {
                powerThings.Add(SpawnBuilding(battery, hub + new IntVec3(-3, 0, 2), map, faction, null));
                powerThings.Add(SpawnBuilding(chemfuel, hub + new IntVec3(3, 0, 2), map, faction, null));
            }

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                powerThings.Add(SpawnBuilding(vanometric ?? chemfuel, hub + new IntVec3(0, 0, -4), map, faction, null));
                powerThings.Add(SpawnBuilding(battery, hub + new IntVec3(4, 0, -4), map, faction, null));
            }

            foreach (Thing thing in powerThings)
                RouteConduitToThing(conduit, hub, thing, map, faction);

            return hub;
        }

        private static void SpawnTurrets(Map map, Faction faction, CellRect rect, MechanoidSettlementTier tier, int turretCount, IntVec3 powerHub)
        {
            List<ThingDef> turrets = TurretDefsForTier(tier);
            if (turrets.Count == 0 || turretCount <= 0)
                return;

            ThingDef plasteel = DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") ?? ThingDefOf.Steel;
            ThingDef conduit = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
            List<IntVec3> spots = TurretSpots(rect, tier);

            for (int i = 0; i < turretCount && i < spots.Count; i++)
            {
                IntVec3 spot = spots[i];
                if (!spot.InBounds(map))
                    continue;

                ThingDef turret = turrets[i % turrets.Count];
                Thing spawnedTurret = SpawnBuilding(turret, spot, map, faction, turret.MadeFromStuff ? plasteel : null);
                RingWithBarricades(map, faction, spot, tier);
                RouteConduitToThing(conduit, powerHub, spawnedTurret, map, faction);
            }
        }

        private static List<ThingDef> TurretDefsForTier(MechanoidSettlementTier tier)
        {
            List<string> names = new List<string>();
            if (tier == MechanoidSettlementTier.Outpost)
            {
                names.AddRange(new[] { "Turret_MiniTurret", "Turret_Autocannon" });
            }
            else if (tier == MechanoidSettlementTier.HiveCluster)
            {
                names.AddRange(new[] { "Turret_Autocannon", "Turret_Slug", "Turret_MechMiniBlaster", "Turret_MechChargeBlaster", "Turret_AutoMiniTurret" });
            }
            else
            {
                names.AddRange(new[] { "Turret_Slug", "Turret_MechChargeBlaster", "Turret_MechHeavyChargeBlaster", "Turret_MechInferno", "Turret_MechMortar", "Turret_Autocannon" });
            }

            return names.Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name)).Where(def => def != null).Distinct().ToList();
        }

        private static List<IntVec3> TurretSpots(CellRect rect, MechanoidSettlementTier tier)
        {
            IntVec3 c = rect.CenterCell;
            List<IntVec3> spots = new List<IntVec3>
            {
                new IntVec3(rect.minX + 5, 0, rect.minZ + 5),
                new IntVec3(rect.maxX - 5, 0, rect.minZ + 5),
                new IntVec3(rect.minX + 5, 0, rect.maxZ - 5),
                new IntVec3(rect.maxX - 5, 0, rect.maxZ - 5),
                new IntVec3(c.x - 8, 0, c.z - 1),
                new IntVec3(c.x + 8, 0, c.z + 1),
                new IntVec3(c.x - 1, 0, c.z - 8),
                new IntVec3(c.x + 1, 0, c.z + 8)
            };

            if (tier >= MechanoidSettlementTier.HiveCluster)
            {
                spots.AddRange(new[]
                {
                    new IntVec3(rect.minX + 5, 0, c.z),
                    new IntVec3(rect.maxX - 5, 0, c.z),
                    new IntVec3(c.x, 0, rect.minZ + 5),
                    new IntVec3(c.x, 0, rect.maxZ - 5),
                    new IntVec3(c.x - 13, 0, c.z - 7),
                    new IntVec3(c.x + 13, 0, c.z + 7)
                });
            }

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                spots.AddRange(new[]
                {
                    new IntVec3(c.x - 17, 0, c.z + 8),
                    new IntVec3(c.x + 17, 0, c.z - 8),
                    new IntVec3(c.x - 17, 0, c.z - 8),
                    new IntVec3(c.x + 17, 0, c.z + 8),
                    new IntVec3(rect.minX + 8, 0, rect.maxZ - 12),
                    new IntVec3(rect.maxX - 8, 0, rect.maxZ - 12)
                });
            }

            return spots;
        }

        private static void RingWithBarricades(Map map, Faction faction, IntVec3 center, MechanoidSettlementTier tier)
        {
            ThingDef barricade = DefDatabase<ThingDef>.GetNamedSilentFail("Barricade") ?? DefDatabase<ThingDef>.GetNamedSilentFail("Sandbags");
            if (barricade == null)
                return;

            foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, tier == MechanoidSettlementTier.Outpost ? 2.0f : 2.5f, true))
            {
                if (!cell.InBounds(map) || !cell.Standable(map) || cell == center)
                    continue;
                if (Rand.Chance(tier == MechanoidSettlementTier.Outpost ? 0.35f : 0.55f))
                    SpawnBuilding(barricade, cell, map, faction, ThingDefOf.Steel);
            }
        }


        private static ThingDef WallStuffForTier(MechanoidSettlementTier tier)
        {
            if (tier == MechanoidSettlementTier.FortressCore)
                return DefDatabase<ThingDef>.GetNamedSilentFail("Uranium") ?? DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") ?? ThingDefOf.Steel;
            if (tier == MechanoidSettlementTier.HiveCluster)
                return DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") ?? ThingDefOf.Steel;
            return ThingDefOf.Steel;
        }


        private static void ClearRoofAndMarkNoRoof(IntVec3 cell, Map map)
        {
            if (map == null || !cell.InBounds(map))
                return;

            try
            {
                map.roofGrid.SetRoof(cell, null);
            }
            catch { }

            try
            {
                if (map.areaManager?.NoRoof != null)
                    map.areaManager.NoRoof[cell] = true;
            }
            catch { }
        }

        private static void ClearThingsAt(IntVec3 cell, Map map, bool clearPlants, bool clearBuildings)
        {
            List<Thing> things = cell.GetThingList(map).ToList();
            foreach (Thing thing in things)
            {
                if (thing is Pawn)
                    continue;
                if (!clearPlants && thing.def.category == ThingCategory.Plant)
                    continue;
                if (!clearBuildings && thing.def.category == ThingCategory.Building)
                    continue;
                if (thing.def.destroyable)
                    thing.Destroy(DestroyMode.Vanish);
            }
        }

        private static void PlaceConduit(ThingDef conduit, IntVec3 cell, Map map, Faction faction)
        {
            if (conduit == null || !cell.InBounds(map))
                return;

            if (cell.GetThingList(map).Any(t => t.def == conduit || t.TryGetComp<CompPowerTrader>() != null || t.TryGetComp<CompPowerBattery>() != null))
                return;

            try
            {
                Thing thing = ThingMaker.MakeThing(conduit);
                if (thing.def.CanHaveFaction && faction != null)
                    thing.SetFaction(faction);
                GenSpawn.Spawn(thing, cell, map);
            }
            catch
            {
                // Conduits can fail on occupied cells; routed networks have multiple segments, so skip blocked cells.
            }
        }

        private static void PlaceConduitPath(ThingDef conduit, IntVec3 from, IntVec3 to, Map map, Faction faction)
        {
            if (conduit == null || !from.InBounds(map) || !to.InBounds(map))
                return;

            int stepX = Math.Sign(to.x - from.x);
            int stepZ = Math.Sign(to.z - from.z);
            IntVec3 cur = from;
            PlaceConduit(conduit, cur, map, faction);

            while (cur.x != to.x)
            {
                cur = new IntVec3(cur.x + stepX, 0, cur.z);
                PlaceConduit(conduit, cur, map, faction);
            }

            while (cur.z != to.z)
            {
                cur = new IntVec3(cur.x, 0, cur.z + stepZ);
                PlaceConduit(conduit, cur, map, faction);
            }
        }

        private static void RouteConduitToThing(ThingDef conduit, IntVec3 hub, Thing thing, Map map, Faction faction)
        {
            if (conduit == null || thing == null || !thing.Spawned)
                return;

            IntVec3 anchor = BestConduitAnchorFor(thing, hub, map);
            PlaceConduitPath(conduit, hub, anchor, map, faction);
            PlaceConduit(conduit, anchor, map, faction);
        }

        private static IntVec3 BestConduitAnchorFor(Thing thing, IntVec3 hub, Map map)
        {
            CellRect occupied = GenAdj.OccupiedRect(thing.Position, thing.Rotation, thing.def.Size);
            List<IntVec3> candidates = occupied.ExpandedBy(1).Cells
                .Where(c => c.InBounds(map) && !occupied.Contains(c))
                .Where(c => c.GetEdifice(map) == null)
                .OrderBy(c => c.DistanceToSquared(hub))
                .ToList();

            if (candidates.Count > 0)
                return candidates[0];

            return thing.Position;
        }

        private static void PrimePowerBuilding(Thing thing)
        {
            if (thing == null)
                return;

            try
            {
                CompRefuelable refuelable = thing.TryGetComp<CompRefuelable>();
                if (refuelable != null)
                    refuelable.Refuel(refuelable.Props.fuelCapacity);
            }
            catch { }

            try
            {
                CompPowerBattery battery = thing.TryGetComp<CompPowerBattery>();
                if (battery != null)
                    battery.SetStoredEnergyPct(1f);
            }
            catch { }
        }

        private static void SpawnLoot(Map map, CellRect rect, int stackCount, int multiplier, MechanoidSettlementTier tier)
        {
            List<string> names = new List<string>();
            if (tier == MechanoidSettlementTier.Outpost)
            {
                names.AddRange(new[] { "Steel", "Steel", "Plasteel", "ComponentIndustrial" });
                if (Rand.Chance(0.25f)) names.Add("ComponentSpacer");
            }
            else if (tier == MechanoidSettlementTier.HiveCluster)
            {
                names.AddRange(new[] { "Steel", "Plasteel", "Plasteel", "Uranium", "Gold", "ComponentIndustrial", "ComponentSpacer", "SubcoreBasic", "SubcoreStandard" });
            }
            else
            {
                // T3 resource loot was intentionally cut down: fewer stacks, no scaling multiplier,
                // and much smaller component stacks. The special reward table below carries the rare prizes.
                names.AddRange(new[] { "Steel", "Plasteel", "Uranium", "Gold", "ComponentIndustrial", "ComponentSpacer", "SubcoreStandard", "SubcoreHigh" });
                if (Rand.Chance(0.08f)) names.Add("MechSerumHealer");
                if (Rand.Chance(0.03f)) names.Add("MechSerumResurrector");
            }

            List<ThingDef> lootDefs = names.Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name)).Where(def => def != null).ToList();
            CellRect lootArea = CellRect.CenteredOn(new IntVec3(rect.maxX - 9, 0, rect.maxZ - 8), tier == MechanoidSettlementTier.Outpost ? 7 : 10, tier == MechanoidSettlementTier.Outpost ? 6 : 8).ClipInsideMap(map);
            List<IntVec3> cells = lootArea.Cells.Where(c => c.InBounds(map) && c.Standable(map)).InRandomOrder().ToList();
            if (cells.Count == 0)
                cells.Add(rect.CenterCell);

            if (lootDefs.Count > 0)
            {
                for (int i = 0; i < stackCount; i++)
                {
                    ThingDef def = lootDefs[Rand.RangeInclusive(0, lootDefs.Count - 1)];
                    Thing thing = MakeLootThing(def);
                    if (thing == null)
                        continue;

                    thing.stackCount = Mathf.Min(def.stackLimit, LootStackCount(def, multiplier, tier));
                    GenPlace.TryPlaceThing(thing, cells[i % cells.Count], map, ThingPlaceMode.Near);
                }
            }

            SpawnSpecialRewardLoot(map, cells, tier);
        }

        private static int LootStackCount(ThingDef def, int multiplier, MechanoidSettlementTier tier)
        {
            switch (def.defName)
            {
                case "Steel":
                    return (tier == MechanoidSettlementTier.Outpost ? Rand.RangeInclusive(80, 160) : tier == MechanoidSettlementTier.HiveCluster ? Rand.RangeInclusive(180, 300) : Rand.RangeInclusive(160, 260)) * multiplier;
                case "Plasteel":
                    return (tier == MechanoidSettlementTier.Outpost ? Rand.RangeInclusive(12, 28) : tier == MechanoidSettlementTier.HiveCluster ? Rand.RangeInclusive(35, 70) : Rand.RangeInclusive(30, 55)) * multiplier;
                case "Uranium":
                    return (tier == MechanoidSettlementTier.HiveCluster ? Rand.RangeInclusive(20, 45) : Rand.RangeInclusive(18, 35)) * multiplier;
                case "Gold":
                    return (tier == MechanoidSettlementTier.HiveCluster ? Rand.RangeInclusive(8, 18) : Rand.RangeInclusive(8, 18)) * multiplier;
                case "ComponentIndustrial":
                    return (tier == MechanoidSettlementTier.Outpost ? Rand.RangeInclusive(2, 5) : tier == MechanoidSettlementTier.HiveCluster ? Rand.RangeInclusive(5, 10) : Rand.RangeInclusive(4, 8)) * multiplier;
                case "ComponentSpacer":
                    return (tier == MechanoidSettlementTier.Outpost ? 1 : tier == MechanoidSettlementTier.HiveCluster ? Rand.RangeInclusive(1, 3) : Rand.RangeInclusive(2, 4)) * multiplier;
                case "SubcoreBasic":
                case "SubcoreStandard":
                case "SubcoreHigh":
                    return 1;
                default:
                    return 1;
            }
        }

        private static void SpawnSpecialRewardLoot(Map map, List<IntVec3> cells, MechanoidSettlementTier tier)
        {
            if (map == null || cells == null || cells.Count == 0)
                return;

            if (tier == MechanoidSettlementTier.FortressCore)
            {
                SpawnGuaranteedRewardSet(map, cells, SpacerWeaponDefs(), T3ArmorDefs());
                return;
            }

            if (tier == MechanoidSettlementTier.HiveCluster)
            {
                SpawnGuaranteedRewardSet(map, cells, IndustrialWeaponDefs().ToList(), T2ArmorDefs());
            }
        }

        private static void SpawnGuaranteedRewardSet(Map map, List<IntVec3> cells, List<ThingDef> weaponPool, List<ThingDef> armorPool)
        {
            List<ThingDef> rewards = new List<ThingDef>();

            ThingDef guaranteedWeapon = RandomDefFrom(weaponPool);
            ThingDef guaranteedArmor = RandomDefFrom(armorPool);
            if (guaranteedWeapon != null)
                rewards.Add(guaranteedWeapon);
            if (guaranteedArmor != null)
                rewards.Add(guaranteedArmor);

            List<ThingDef> mixedPool = new List<ThingDef>();
            if (weaponPool != null)
                mixedPool.AddRange(weaponPool);
            if (armorPool != null)
                mixedPool.AddRange(armorPool);
            mixedPool = mixedPool.Where(def => def != null).Distinct().ToList();

            if (Rand.Chance(0.50f))
            {
                ThingDef extra = RandomDefFrom(mixedPool);
                if (extra != null)
                    rewards.Add(extra);
            }
            if (Rand.Chance(0.25f))
            {
                ThingDef extra = RandomDefFrom(mixedPool);
                if (extra != null)
                    rewards.Add(extra);
            }

            for (int i = 0; i < rewards.Count; i++)
            {
                Thing thing = MakeLootThing(rewards[i]);
                if (thing == null)
                    continue;

                thing.stackCount = 1;
                GenPlace.TryPlaceThing(thing, cells[(i + Rand.Range(0, cells.Count)) % cells.Count], map, ThingPlaceMode.Near);
            }
        }

        private static ThingDef RandomDefFrom(List<ThingDef> defs)
        {
            if (defs == null || defs.Count == 0)
                return null;
            return defs.Where(def => def != null).Distinct().RandomElementWithFallback(null);
        }

        private static List<ThingDef> T3ArmorDefs()
        {
            string[] names =
            {
                "MS_Apparel_EgerSuit",
                "MS_Apparel_EgerArmor",
                "MS_Apparel_EgerHelmet",
                "Apparel_PowerArmor",
                "Apparel_ArmorMarine",
                "Apparel_ArmorCataphract"
            };
            return names.Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name)).Where(def => def != null).Distinct().ToList();
        }

        private static List<ThingDef> T2ArmorDefs()
        {
            string[] names =
            {
                "Apparel_ArmorRecon",
                "Apparel_PowerArmor",
                "Apparel_ArmorMarine"
            };
            return names.Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name)).Where(def => def != null).Distinct().ToList();
        }

        private static List<ThingDef> SpacerWeaponDefs()
        {
            List<ThingDef> result = new List<ThingDef>();
            string[] preferred =
            {
                "MS_Gun_EMIRifle",
                "MS_Gun_EMIMachineGun",
                "MS_Gun_EMISniperRifle",
                "Gun_ChargeLance",
                "Gun_ChargeRifle"
            };

            result.AddRange(preferred.Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name)).Where(def => def != null));

            try
            {
                result.AddRange(DefDatabase<ThingDef>.AllDefs
                    .Where(def => def != null && def.IsWeapon && def.techLevel == TechLevel.Spacer)
                    .Where(def => !def.destroyOnDrop && def.category == ThingCategory.Item));
            }
            catch { }

            return result.Where(def => def != null).Distinct().ToList();
        }

        private static IEnumerable<ThingDef> IndustrialWeaponDefs()
        {
            try
            {
                return DefDatabase<ThingDef>.AllDefs
                    .Where(def => def != null && def.IsWeapon && def.techLevel == TechLevel.Industrial)
                    .Where(def => !def.destroyOnDrop && def.category == ThingCategory.Item)
                    .ToList();
            }
            catch
            {
                string[] fallback =
                {
                    "Gun_AssaultRifle",
                    "Gun_HeavySMG",
                    "Gun_LMG",
                    "Gun_SniperRifle",
                    "Gun_ChainShotgun",
                    "Gun_MachinePistol",
                    "Gun_Autopistol",
                    "Gun_BoltActionRifle"
                };
                return fallback.Select(name => DefDatabase<ThingDef>.GetNamedSilentFail(name)).Where(def => def != null).ToList();
            }
        }

        private static Thing MakeLootThing(ThingDef def)
        {
            if (def == null)
                return null;

            ThingDef stuff = null;
            try
            {
                if (def.MadeFromStuff)
                    stuff = GenStuff.DefaultStuffFor(def);
            }
            catch { }

            try
            {
                return ThingMaker.MakeThing(def, stuff);
            }
            catch
            {
                try
                {
                    return ThingMaker.MakeThing(def);
                }
                catch
                {
                    return null;
                }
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
            SpawnMandatoryBosses(map, faction, center, tier, pawns, count + 10);

            for (int i = 0; i < count; i++)
            {
                PawnKindDef kind = validKinds[Rand.RangeInclusive(0, validKinds.Count - 1)];
                SpawnPawnOfKind(kind, faction, map, center, pawns, Mathf.Max(8, count));
            }

            if (pawns.Count > 0)
                LordMaker.MakeNewLord(faction, new LordJob_AssaultColony(faction), map, pawns);
        }

        private static void SpawnMandatoryBosses(Map map, Faction faction, IntVec3 center, MechanoidSettlementTier tier, List<Pawn> pawns, int radius)
        {
            if (tier == MechanoidSettlementTier.FortressCore)
            {
                EnsureMandatoryBoss(map, faction, center, "Mech_Warqueen", pawns, radius, "T3 Warqueen");
                EnsureMandatoryBoss(map, faction, center, "Mech_Apocriton", pawns, radius, "T3 Apocriton");
                return;
            }

            if (tier == MechanoidSettlementTier.HiveCluster)
            {
                List<PawnKindDef> bosses = BossPawnKindsForTier(tier, 999999f);
                if (bosses.Count > 0)
                    EnsureMandatoryBoss(map, faction, center, bosses.RandomElement().defName, pawns, radius, "T2 random boss");
            }
        }

        private static void EnsureMandatoryBoss(Map map, Faction faction, IntVec3 center, string pawnKindDefName, List<Pawn> pawns, int radius, string logName)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(pawnKindDefName);
            if (kind == null)
            {
                Log.Warning("[MechanoidSettlements] Mandatory boss missing from def database: " + pawnKindDefName);
                return;
            }

            try
            {
                bool alreadySpawned = map.mapPawns.AllPawnsSpawned.Any(pawn => pawn?.kindDef == kind && !pawn.Destroyed && !pawn.Dead);
                if (alreadySpawned || pawns.Any(pawn => pawn?.kindDef == kind && !pawn.Destroyed && !pawn.Dead))
                    return;
            }
            catch { }

            if (SpawnPawnOfKind(kind, faction, map, center, pawns, Mathf.Max(radius, 24), attempts: 12))
            {
                Log.Message("[MechanoidSettlements] Mandatory boss spawned: " + logName + " (" + pawnKindDefName + ").");
                return;
            }

            Log.Warning("[MechanoidSettlements] Failed to place mandatory boss after retries: " + logName + " (" + pawnKindDefName + ").");
        }


        private static bool SpawnPawnOfKind(PawnKindDef kind, Faction faction, Map map, IntVec3 center, List<Pawn> pawns, int radius, int attempts = 4)
        {
            if (kind == null || map == null)
                return false;

            Exception lastException = null;
            int tries = Mathf.Max(1, attempts);
            for (int attempt = 0; attempt < tries; attempt++)
            {
                try
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(kind, faction);
                    IntVec3 cell = FindSpawnCellNear(center, map, Mathf.Max(8, radius + attempt * 3));
                    if (!cell.InBounds(map) || !cell.Standable(map))
                    {
                        pawn.Destroy(DestroyMode.Vanish);
                        continue;
                    }

                    GenSpawn.Spawn(pawn, cell, map);
                    pawns.Add(pawn);
                    return true;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                }
            }

            Log.Warning("[MechanoidSettlements] Failed to spawn mechanoid " + kind.defName + ": " + (lastException == null ? "no valid cell" : lastException.Message));
            return false;
        }

        private static List<PawnKindDef> PawnKindsForTier(MechanoidSettlementTier tier, float playerPoints)
        {
            List<string> names = new List<string>();
            if (tier == MechanoidSettlementTier.Outpost)
            {
                names.AddRange(new[] { "Mech_Militor", "Mech_Scyther", "Mech_Lancer", "Mech_Pikeman" });
                if (playerPoints >= 1400f) names.Add("Mech_PReaperX");
                if (playerPoints >= 1600f) names.Add("Mech_Tesseron");
            }
            else if (tier == MechanoidSettlementTier.HiveCluster)
            {
                names.AddRange(new[] { "Mech_Scyther", "Mech_PReaperX", "Mech_Lancer", "Mech_Pikeman", "Mech_Tesseron", "Mech_Tunneler", "Mech_CentipedeGunner", "Mech_CentipedeBlaster", "Mech_CentipedeBurner" });
            }
            else
            {
                names.AddRange(new[] { "Mech_PReaperX", "Mech_Tesseron", "Mech_Tunneler", "Mech_CentipedeGunner", "Mech_CentipedeBlaster", "Mech_CentipedeBurner", "Mech_Scyther", "Mech_Lancer", "Mech_Pikeman" });
            }

            return names.Select(name => DefDatabase<PawnKindDef>.GetNamedSilentFail(name)).Where(def => def != null).Distinct().ToList();
        }

        private static List<PawnKindDef> BossPawnKindsForTier(MechanoidSettlementTier tier, float playerPoints)
        {
            List<string> names = new List<string>();
            if (tier >= MechanoidSettlementTier.HiveCluster)
                names.AddRange(new[] { "Mech_Diabolus", "Mech_Warqueen", "Mech_Apocriton" });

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

        private static Thing SpawnBuilding(ThingDef def, IntVec3 cell, Map map, Faction faction, ThingDef stuff)
        {
            if (def == null || !cell.InBounds(map))
                return null;

            try
            {
                CellRect occupied = GenAdj.OccupiedRect(cell, Rot4.North, def.Size);
                foreach (IntVec3 c in occupied.Cells)
                {
                    if (!c.InBounds(map))
                        return null;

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
                PrimePowerBuilding(spawnedThing);
                return spawnedThing;
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] Failed to spawn building " + def.defName + " at " + cell + ": " + ex.Message);
                return null;
            }
        }
    }


    public class EMIProjectileExtension : DefModExtension
    {
        public int stunTicks = 240;
    }

    // ═══════════════════════════════════════════════════════════════════
    //  EMI SERIES PROJECTILE — damages mechanoids and turrets, ignores living flesh
    // ═══════════════════════════════════════════════════════════════════

    public class Projectile_EMIRifle : Bullet
    {
        protected override void Impact(Thing hitThing, bool blockedByShield = false)
        {
            Pawn pawn = hitThing as Pawn;
            bool isMechanoid = pawn != null && pawn.RaceProps != null && pawn.RaceProps.IsMechanoid;
            bool isTurret = hitThing is Building_Turret;

            // EMI-series weapons are anti-machine weapons. They damage mechanoids
            // and turrets, but intentionally do nothing to living flesh and other targets.
            if (!isMechanoid && !isTurret)
            {
                Destroy(DestroyMode.Vanish);
                return;
            }

            try
            {
                // Let vanilla Bullet.Impact apply HP damage, armor penetration, battle log,
                // impact effects, and hit-part handling from the XML projectile def.
                if (isMechanoid)
                {
                    EMIProjectileExtension extension = def.GetModExtension<EMIProjectileExtension>();
                    int stunTicks = extension != null ? extension.stunTicks : 240;
                    if (stunTicks > 0)
                        pawn.stances?.stunner?.StunFor(stunTicks, launcher);
                }

                base.Impact(hitThing, blockedByShield);
            }
            catch (Exception ex)
            {
                Log.Warning("[MechanoidSettlements] EMI-series projectile failed on mechanical target: " + ex.Message);
                Destroy(DestroyMode.Vanish);
            }
        }
    }
    // ═══════════════════════════════════════════════════════════════════
    //  GAME COMPONENT — initializes mechanoid faction at game start
    // ═══════════════════════════════════════════════════════════════════

    public class GameComponent_MechanoidInit : GameComponent
    {
        private bool initialized = false;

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
            // Old immediate retaliation-wave and forced-nearby-spawn systems are removed.
            // Strategic construction, alert decay, upgrades, and weekly raids live in WorldComponent_MechanoidSettlements.
        }

        public void NotifyMechanoidSettlementEntered(MechanoidSettlementTier tier, int tile)
        {
            Find.World?.GetComponent<WorldComponent_MechanoidSettlements>()?.NotifyMechanoidSettlementRaided(tier, tile);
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
            comp?.RegisterExistingWorldSettlements();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref initialized, "initialized", false);
        }
}

}
