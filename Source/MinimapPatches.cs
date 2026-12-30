// AI 辅助生成
using HarmonyLib;
using RimWorld;
using Verse;

namespace OmniScreenDubsMintMinimap
{
    /// <summary>
    /// 独立地形脏块追踪补丁：
    /// 仅受副屏活跃租约（IsWebUiLeaseActive）控制，不受 DubsMintMinimapMod.Settings.MinimapOpen 限制。
    /// 玩家隐藏或关闭游戏内小地图后，建筑施工、挖矿、地形变更与探索迷雾仍实时反映到副屏。
    /// </summary>
    [HarmonyPatch(typeof(Section), nameof(Section.TryUpdate))]
    internal static class Patch_Section_TryUpdate
    {
        public static void Prefix(Section __instance)
        {
            if (__instance == null || __instance.dirtyFlags == 0UL)
                return;

            if (!MinimapStateService.IsWebUiLeaseActive)
                return;

            Map map = __instance.map;
            if (map == null || map != Find.CurrentMap)
                return;

            ulong mask = (ulong)MapMeshFlagDefOf.Buildings
                       | (ulong)MapMeshFlagDefOf.FogOfWar
                       | (ulong)MapMeshFlagDefOf.Terrain
                       | (ulong)MapMeshFlagDefOf.Things;

            if ((__instance.dirtyFlags & mask) == 0UL)
                return;

            MinimapTerrainService.MarkSectionDirty(map, __instance.CellRect);
        }
    }

    /// <summary>
    /// 独立的网页端遇袭警报补丁：
    /// 不依赖游戏内小地图开启状态或游戏内 AttackAlerts 开关，只在副屏活跃租约期内记录敌方攻击坐标。
    /// </summary>
    [HarmonyPatch(typeof(Verb), "WarmupComplete")]
    internal static class Patch_Verb_WarmupComplete
    {
        public static void Postfix(Verb __instance, LocalTargetInfo ___currentTarget)
        {
            if (__instance == null || Current.Game == null)
                return;

            if (!MinimapStateService.IsWebUiLeaseActive)
                return;

            if (!__instance.CasterIsPawn)
                return;

            Pawn caster = __instance.CasterPawn;
            if (caster == null || caster.IsColonistPlayerControlled)
                return;

            LocalTargetInfo target = ___currentTarget;
            if (!target.HasThing || target.Thing == null)
                return;

            Thing targetThing = target.Thing;
            if (targetThing.Faction != Faction.OfPlayer || targetThing.MapHeld == null)
                return;

            MinimapStateService.RecordWebAttackAlert(targetThing.PositionHeld, targetThing.MapHeld.uniqueID);
        }
    }
}
