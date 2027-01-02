// AI 辅助生成
using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace OmniScreenDubsMintMinimap
{
    public sealed class MinimapStateDto
    {
        public bool inGame { get; set; }
        public bool worldSelected { get; set; }
        public string programState { get; set; }
        public int tick { get; set; }
        public bool paused { get; set; }
        public int mapId { get; set; }
        public string mapName { get; set; }
        public MapSizeDto mapSize { get; set; }
        public long terrainVersion { get; set; }
        public SignalStateDto signal { get; set; }
        public CameraStateDto camera { get; set; }
        public List<PawnMarkerDto> pawns { get; set; }
        public List<FireMarkerDto> fires { get; set; }
        public List<ProjectileMarkerDto> projectiles { get; set; }
        public List<PingMarkerDto> pings { get; set; }
        public LocatorStateDto locator { get; set; }
    }

    public sealed class MapSizeDto
    {
        public int x { get; set; }
        public int z { get; set; }
    }

    public sealed class SignalStateDto
    {
        public int gamePrereqMode { get; set; }
        public bool hasCommsConsole { get; set; }
        public bool rimatomicsInstalled { get; set; }
        public bool rimatomicsRadarActive { get; set; }
    }

    public sealed class CameraStateDto
    {
        public float x { get; set; }
        public float z { get; set; }
        public int mapX { get; set; }
        public int mapZ { get; set; }
        public float rootSize { get; set; }
        public ViewRectDto viewRect { get; set; }
    }

    public sealed class ViewRectDto
    {
        public float minX { get; set; }
        public float maxX { get; set; }
        public float minZ { get; set; }
        public float maxZ { get; set; }
    }

    public sealed class PawnMarkerDto
    {
        public int id { get; set; }
        public float x { get; set; }
        public float z { get; set; }
        public int rot { get; set; }
        public string cat { get; set; }
        public bool isPredator { get; set; }
        public bool downed { get; set; }
        public bool fogged { get; set; }
        public bool selected { get; set; }
        public string factionCol { get; set; }
        public string silKey { get; set; }
        public float silScale { get; set; }
    }

    public sealed class FireMarkerDto
    {
        public int id { get; set; }
        public float x { get; set; }
        public float z { get; set; }
    }

    public sealed class ProjectileMarkerDto
    {
        public float x { get; set; }
        public float z { get; set; }
        public string kind { get; set; }
        public bool fogged { get; set; }
    }

    public sealed class PingMarkerDto
    {
        public float x { get; set; }
        public float z { get; set; }
        public string col { get; set; }
        public float scale { get; set; }
        public string source { get; set; }
    }

    public sealed class LocatorStateDto
    {
        public string activeDefName { get; set; }
        public string activeDefLabel { get; set; }
        public List<LocatorItemDto> items { get; set; }
    }

    public sealed class LocatorItemDto
    {
        public float x { get; set; }
        public float z { get; set; }
        public bool fogged { get; set; }
    }

    public sealed class CameraJumpResultDto
    {
        public bool ok { get; set; }
        public float x { get; set; }
        public float z { get; set; }
        public float rootSize { get; set; }
    }

    /// <summary>
    /// 实时态势快照与副屏活跃租约中心：
    /// - 维护 30 秒 WebUI 活跃租约（Lease），确保隐藏游戏内原窗口后仍持续追踪脏块与警报
    /// - 构建与 MainTabWindow_MiniMap 绘制逻辑 1:1 对齐的实时状态快照
    /// - 通过零硬依赖 OmniScreenSoftBridge 向共享事件总线推送轻量脉冲通知
    /// </summary>
    public static class MinimapStateService
    {
        private const double LeaseDurationSeconds = 30.0;
        private const double WebAlertDurationSeconds = 4.5;
        private const double WebAlertCooldownSeconds = 12.0;
        private const double BusPulseIntervalSeconds = 1.0;
        private const double SignalCacheDurationSeconds = 1.0;
        private const int MaxLocatorItems = 2000;

        // 每帧平滑相机平移参数（替代离散瞬移，兼顾拖拽跟手与点击丝滑滑行）
        private const float CamGlideRateDrag = 20f;
        private const float CamGlideRateClick = 14f;
        private const float CamGlideMaxSeconds = 2.5f;
        private const float CamGlideStopEps = 0.05f;
        private const float CamExternalOverrideSq = 16f;

        private sealed class WebAttackAlertEntry
        {
            public int MapId;
            public float X;
            public float Z;
            public DateTime CreatedUtc;
        }

        private static readonly object AlertLock = new object();
        private static readonly List<WebAttackAlertEntry> WebAlerts = new List<WebAttackAlertEntry>();
        private static readonly Dictionary<int, DateTime> LastAlertPerMapUtc = new Dictionary<int, DateTime>();

        private static long _lastWebUiTicksUtc;
        private static int _webUiEverConnected;
        private static DateTime _lastBusPulseUtc = DateTime.MinValue;
        private static long _lastPublishedTerrainVersion = -1;
        private static int _lastPublishedMapId = -1;

        // 1 秒信号缓存（避免高频轮询反复扫全图通讯台与核能雷达）
        private static int _signalCacheMapId = -1;
        private static DateTime _signalCacheUtc = DateTime.MinValue;
        private static SignalStateDto _cachedSignalDto;

        // 主线程平滑相机追踪状态
        private static bool _camGlideActive;
        private static int _camGlideMapId = -1;
        private static float _camCurX;
        private static float _camCurZ;
        private static float _camTargetX;
        private static float _camTargetZ;
        private static float? _camTargetRootSize;
        private static bool _camGlideDragging;
        private static float _camGlideLastInputRealtime;
        private static int _camGlideStepsApplied;
        private static int _camGlideLastFrame = -1;
        private static float _camLastAppliedX;
        private static float _camLastAppliedZ;

        public static bool IsWebUiLeaseActive
        {
            get
            {
                long ticks = System.Threading.Interlocked.Read(ref _lastWebUiTicksUtc);
                if (ticks <= 0)
                    return false;

                return (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalSeconds <= LeaseDurationSeconds;
            }
        }

        public static void TouchWebUiLease()
        {
            System.Threading.Interlocked.Exchange(ref _webUiEverConnected, 1);
            long nowTicks = DateTime.UtcNow.Ticks;
            long prevTicks = System.Threading.Interlocked.Exchange(ref _lastWebUiTicksUtc, nowTicks);
            if (prevTicks <= 0 || (new DateTime(nowTicks, DateTimeKind.Utc) - new DateTime(prevTicks, DateTimeKind.Utc)).TotalSeconds > LeaseDurationSeconds)
            {
                MinimapTerrainService.MarkFullRebuildNeeded();
            }
        }

        public static bool HasWebUiConnected => System.Threading.Volatile.Read(ref _webUiEverConnected) != 0;

        public static void RecordWebAttackAlert(IntVec3 pos, int mapId)
        {
            DateTime now = DateTime.UtcNow;
            lock (AlertLock)
            {
                if (LastAlertPerMapUtc.TryGetValue(mapId, out DateTime last) &&
                    (now - last).TotalSeconds < WebAlertCooldownSeconds)
                {
                    return;
                }

                LastAlertPerMapUtc[mapId] = now;
                WebAlerts.Add(new WebAttackAlertEntry
                {
                    MapId = mapId,
                    X = pos.x + 0.5f,
                    Z = pos.z + 0.5f,
                    CreatedUtc = now
                });

                if (WebAlerts.Count > 24)
                {
                    WebAlerts.RemoveRange(0, WebAlerts.Count - 24);
                }
            }
        }

        /// <summary>
        /// 每帧由 MinimapRunner.Update() 调用：推进平滑相机平移、检查网页连接提示弹窗，并在有 OmniScreen 总线订阅者时按 1s 节拍发布轻量脉冲事件。
        /// </summary>
        public static void PumpOnMainThread()
        {
            StepSmoothCameraGlideOnMainThread();

            if (HasWebUiConnected && IsWebUiLeaseActive)
            {
                Window_HideMinimapTip.TryShowOnWebConnect();
            }

            int busClients = OmniScreenSoftBridge.OmniBusClientCount;
            if (busClients <= 0 && !IsWebUiLeaseActive)
                return;

            DateTime now = DateTime.UtcNow;
            bool playing = Current.ProgramState == ProgramState.Playing;
            Map map = playing ? Find.CurrentMap : null;
            int mapId = map != null ? map.uniqueID : -1;
            long terrainVer = MinimapTerrainService.CurrentVersion;

            bool changed = mapId != _lastPublishedMapId || terrainVer != _lastPublishedTerrainVersion;
            if (!changed && (now - _lastBusPulseUtc).TotalSeconds < BusPulseIntervalSeconds)
                return;

            if (busClients > 0)
            {
                _lastBusPulseUtc = now;
                _lastPublishedMapId = mapId;
                _lastPublishedTerrainVersion = terrainVer;

                int tick = playing && Find.TickManager != null ? Find.TickManager.TicksGame : 0;
                OmniScreenSoftBridge.PublishEvent("dubs-minimap.tick", new
                {
                    inGame = playing && map != null,
                    tick = tick,
                    mapId = mapId,
                    terrainVersion = terrainVer
                });
            }
        }

        /// <summary>
        /// 在主线程采集完整的小地图态势快照（不修改任何游戏内 Dubs 设置）。
        /// </summary>
        public static MinimapStateDto BuildStateSnapshotOnMainThread(bool includeLocators)
        {
            TouchWebUiLease();

            string progState = Current.ProgramState.ToString();
            bool playing = Current.ProgramState == ProgramState.Playing;
            bool worldSelected = false;
            try
            {
                worldSelected = playing && WorldRendererUtility.WorldSelected;
            }
            catch
            {
            }

            Map map = playing ? Find.CurrentMap : null;
            int tick = playing && Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            bool paused = playing && Find.TickManager != null && Find.TickManager.Paused;

            if (!playing || map == null)
            {
                return new MinimapStateDto
                {
                    inGame = false,
                    worldSelected = worldSelected,
                    programState = progState,
                    tick = tick,
                    paused = paused,
                    mapId = -1,
                    mapName = string.Empty,
                    mapSize = new MapSizeDto { x = 0, z = 0 },
                    terrainVersion = 0,
                    signal = new SignalStateDto(),
                    camera = new CameraStateDto { viewRect = new ViewRectDto() },
                    pawns = new List<PawnMarkerDto>(0),
                    fires = new List<FireMarkerDto>(0),
                    projectiles = new List<ProjectileMarkerDto>(0),
                    pings = new List<PingMarkerDto>(0),
                    locator = new LocatorStateDto { items = new List<LocatorItemDto>(0) }
                };
            }

            OmniScreenSoftBridge.EnsureMapIntegrations(map);
            long terrainVersion = MinimapTerrainService.EnsureMapReadyOnMainThread(map);

            // 1. Signal prerequisites (cached 1s per map to keep 20Hz polling lightweight)
            SignalStateDto signalDto = GetSignalDtoCached(map);

            // 2. Camera position & viewport rectangle (matching MainTabWindow_MiniMap.CurrentViewRect)
            CameraStateDto cameraDto = BuildCameraDto(map);

            // 3. Pawns (matching MainTabWindow_MiniMap.DrawAllPawns)
            List<PawnMarkerDto> pawnDtos = BuildPawnsDto(map);

            // 4. Fires
            List<FireMarkerDto> fireDtos = BuildFiresDto(map);

            // 5. Projectiles & ActiveTransporters (drop pods)
            List<ProjectileMarkerDto> projDtos = BuildProjectilesDto(map);

            // 6. Pings (Dubs MotePlayerPing + independent WebUI attack alerts)
            List<PingMarkerDto> pingDtos = BuildPingsDto(map);

            // 7. Same-thing locator (SneakyFinder)
            LocatorStateDto locatorDto = includeLocators
                ? BuildLocatorDto(map)
                : new LocatorStateDto { activeDefName = string.Empty, activeDefLabel = string.Empty, items = new List<LocatorItemDto>(0) };

            string mapLabel = string.Empty;
            try
            {
                mapLabel = map.Parent?.LabelCap ?? map.ToString();
            }
            catch
            {
                mapLabel = $"Map {map.uniqueID}";
            }

            return new MinimapStateDto
            {
                inGame = true,
                worldSelected = worldSelected,
                programState = progState,
                tick = tick,
                paused = paused,
                mapId = map.uniqueID,
                mapName = mapLabel,
                mapSize = new MapSizeDto { x = map.Size.x, z = map.Size.z },
                terrainVersion = terrainVersion,
                signal = signalDto,
                camera = cameraDto,
                pawns = pawnDtos,
                fires = fireDtos,
                projectiles = projDtos,
                pings = pingDtos,
                locator = locatorDto
            };
        }

        public static CameraJumpResultDto JumpCameraOnMainThread(float x, float z, float? rootSize, bool dragging = false)
        {
            TouchWebUiLease();

            if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || Find.CameraDriver == null)
            {
                CancelCameraGlide();
                return new CameraJumpResultDto { ok = false };
            }

            Map map = Find.CurrentMap;
            float minEdgeX = map.Size.x > 4 ? 2f : 0f;
            float maxEdgeX = map.Size.x > 4 ? map.Size.x - 2f : map.Size.x;
            float minEdgeZ = map.Size.z > 4 ? 2f : 0f;
            float maxEdgeZ = map.Size.z > 4 ? map.Size.z - 2f : map.Size.z;
            float clampedX = Mathf.Clamp(x, minEdgeX, maxEdgeX);
            float clampedZ = Mathf.Clamp(z, minEdgeZ, maxEdgeZ);

            CameraDriver driver = Find.CameraDriver;
            Vector3 realPos = ReadCameraPosition(driver);
            if (!_camGlideActive || _camGlideMapId != map.uniqueID)
            {
                _camCurX = realPos.x;
                _camCurZ = realPos.z;
                _camGlideStepsApplied = 0;
            }

            _camGlideActive = true;
            _camGlideMapId = map.uniqueID;
            _camTargetX = clampedX;
            _camTargetZ = clampedZ;
            _camTargetRootSize = (rootSize.HasValue && rootSize.Value > 0f)
                ? Mathf.Clamp(rootSize.Value, 11f, 70f)
                : (float?)null;
            _camGlideDragging = dragging;
            _camGlideLastInputRealtime = Time.realtimeSinceStartup;

            // 本帧立即推进一小步，让相机当帧即起滑，同时通过 _camGlideLastFrame 避免同帧重复步进
            StepSmoothCameraGlideOnMainThread();

            return new CameraJumpResultDto
            {
                ok = true,
                x = clampedX,
                z = clampedZ,
                rootSize = _camTargetRootSize ?? driver.RootSize
            };
        }

        private static void CancelCameraGlide()
        {
            _camGlideActive = false;
            _camTargetRootSize = null;
            _camGlideDragging = false;
            _camGlideStepsApplied = 0;
        }

        private static void StepSmoothCameraGlideOnMainThread()
        {
            if (!_camGlideActive)
                return;

            int frame = Time.frameCount;
            if (_camGlideLastFrame == frame)
                return;
            _camGlideLastFrame = frame;

            if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || Find.CameraDriver == null)
            {
                CancelCameraGlide();
                return;
            }

            Map map = Find.CurrentMap;
            if (map.uniqueID != _camGlideMapId)
            {
                CancelCameraGlide();
                return;
            }

            try
            {
                if (WorldRendererUtility.WorldSelected)
                {
                    CancelCameraGlide();
                    return;
                }
            }
            catch
            {
                CancelCameraGlide();
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (now - _camGlideLastInputRealtime > CamGlideMaxSeconds)
            {
                CancelCameraGlide();
                return;
            }

            // 玩家在游戏内手动按方向键/WASD/中键拖拽时，立即让出相机控制权
            try
            {
                if (Input.GetMouseButton(2) ||
                    KeyBindingDefOf.MapDolly_Left.IsDown ||
                    KeyBindingDefOf.MapDolly_Right.IsDown ||
                    KeyBindingDefOf.MapDolly_Up.IsDown ||
                    KeyBindingDefOf.MapDolly_Down.IsDown)
                {
                    CancelCameraGlide();
                    return;
                }
            }
            catch
            {
            }

            CameraDriver driver = Find.CameraDriver;
            Vector3 realPos = ReadCameraPosition(driver);
            if (_camGlideStepsApplied >= 2)
            {
                float extDx = realPos.x - _camLastAppliedX;
                float extDz = realPos.z - _camLastAppliedZ;
                if (extDx * extDx + extDz * extDz > CamExternalOverrideSq)
                {
                    // 游戏内发生其他跳转（例如点击信封或殖民者头像），立即让出控制权
                    CancelCameraGlide();
                    return;
                }
            }

            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.08f);
            float rate = _camGlideDragging ? CamGlideRateDrag : CamGlideRateClick;
            float alpha = 1f - Mathf.Exp(-rate * dt);

            float dx = _camTargetX - _camCurX;
            float dz = _camTargetZ - _camCurZ;
            bool posDone = (dx * dx + dz * dz) <= (CamGlideStopEps * CamGlideStopEps);

            if (posDone)
            {
                _camCurX = _camTargetX;
                _camCurZ = _camTargetZ;
            }
            else
            {
                _camCurX += dx * alpha;
                _camCurZ += dz * alpha;
            }

            driver.JumpToCurrentMapLoc(new Vector3(_camCurX, 0f, _camCurZ));
            _camLastAppliedX = _camCurX;
            _camLastAppliedZ = _camCurZ;
            _camGlideStepsApplied++;

            bool sizeDone = true;
            if (_camTargetRootSize.HasValue)
            {
                float curSize = driver.RootSize;
                float ds = _camTargetRootSize.Value - curSize;
                if (Mathf.Abs(ds) <= 0.1f)
                {
                    driver.SetRootSize(_camTargetRootSize.Value);
                    _camTargetRootSize = null;
                }
                else
                {
                    driver.SetRootSize(curSize + ds * alpha);
                    sizeDone = false;
                }
            }

            if (posDone && sizeDone)
            {
                CancelCameraGlide();
            }
        }

        private static Vector3 ReadCameraPosition(CameraDriver driver)
        {
            try
            {
                return driver.MyCamera != null
                    ? driver.MyCamera.transform.position
                    : driver.MapPosition.ToVector3Shifted();
            }
            catch
            {
                return driver.MapPosition.ToVector3Shifted();
            }
        }

        private static SignalStateDto GetSignalDtoCached(Map map)
        {
            DateTime now = DateTime.UtcNow;
            if (_cachedSignalDto != null &&
                _signalCacheMapId == map.uniqueID &&
                (now - _signalCacheUtc).TotalSeconds < SignalCacheDurationSeconds)
            {
                return _cachedSignalDto;
            }

            bool hasComms = false;
            try
            {
                hasComms = CommsConsoleUtility.PlayerHasPoweredCommsConsole();
            }
            catch
            {
            }

            OmniScreenSoftBridge.GetRimatomicsStatus(map, out bool rimatomicsInstalled, out bool rimatomicsActive);
            _cachedSignalDto = new SignalStateDto
            {
                gamePrereqMode = OmniScreenSoftBridge.GetDubsGamePrereqMode(),
                hasCommsConsole = hasComms,
                rimatomicsInstalled = rimatomicsInstalled,
                rimatomicsRadarActive = rimatomicsActive
            };
            _signalCacheMapId = map.uniqueID;
            _signalCacheUtc = now;
            return _cachedSignalDto;
        }

        private static CameraStateDto BuildCameraDto(Map map)
        {
            CameraDriver driver = Find.CameraDriver;
            if (driver == null)
            {
                return new CameraStateDto { viewRect = new ViewRectDto() };
            }

            Vector3 camPos;
            try
            {
                camPos = driver.MyCamera != null
                    ? driver.MyCamera.transform.position
                    : driver.MapPosition.ToVector3Shifted();
            }
            catch
            {
                camPos = driver.MapPosition.ToVector3Shifted();
            }

            float rootSize = driver.RootSize;
            float aspect = UI.screenHeight > 0 ? (float)UI.screenWidth / (float)UI.screenHeight : 16f / 9f;
            float minX = camPos.x - rootSize * aspect - 1f;
            float maxX = camPos.x + rootSize * aspect;
            float minZ = camPos.z - rootSize - 1f;
            float maxZ = camPos.z + rootSize;
            IntVec3 mapPos = driver.MapPosition;

            return new CameraStateDto
            {
                x = Round2(camPos.x),
                z = Round2(camPos.z),
                mapX = mapPos.x,
                mapZ = mapPos.z,
                rootSize = Round2(rootSize),
                viewRect = new ViewRectDto
                {
                    minX = Round2(minX),
                    maxX = Round2(maxX),
                    minZ = Round2(minZ),
                    maxZ = Round2(maxZ)
                }
            };
        }

        private static List<PawnMarkerDto> BuildPawnsDto(Map map)
        {
            var result = new List<PawnMarkerDto>();
            IReadOnlyList<Pawn> allPawns = map.mapPawns?.AllPawnsSpawned;
            if (allPawns == null || allPawns.Count == 0)
                return result;

            var selectedIds = new HashSet<int>();
            try
            {
                List<object> sel = Find.Selector?.SelectedObjects;
                if (sel != null)
                {
                    for (int i = 0; i < sel.Count; i++)
                    {
                        if (sel[i] is Pawn sp && sp.Map == map)
                        {
                            selectedIds.Add(sp.thingIDNumber);
                        }
                    }
                }
            }
            catch
            {
            }

            for (int i = 0; i < allPawns.Count; i++)
            {
                Pawn p = allPawns[i];
                if (p == null || !p.Spawned)
                    continue;

                try
                {
                    if (p.IsHiddenFromPlayer())
                        continue;

                    bool fogged = OmniScreenSoftBridge.IsThingFogged(p, map);
                    string cat;
                    bool isPredator = false;
                    bool downed = false;

                    if (p.IsColonist)
                    {
                        cat = "colonist";
                        downed = p.Downed && !p.InBed();
                    }
                    else if (p.IsPrisonerOfColony)
                    {
                        cat = "prisoner";
                    }
                    else if (p.HostileTo(Faction.OfPlayer))
                    {
                        cat = "hostile";
                    }
                    else if (p.AnimalOrWildMan())
                    {
                        if (p.Faction == Faction.OfPlayer)
                        {
                            cat = "colonyAnimal";
                        }
                        else
                        {
                            cat = "animal";
                            isPredator = p.RaceProps != null && p.RaceProps.predator;
                        }
                    }
                    else
                    {
                        cat = "friendly";
                    }

                    string factionHex = null;
                    if (p.Faction != null)
                    {
                        factionHex = ColorToHex(p.Faction.Color);
                    }

                    MinimapTextureService.ResolvePawnSilhouetteOnMainThread(p, out string silKey, out float silScale);
                    Vector3 pos = p.DrawPos;

                    result.Add(new PawnMarkerDto
                    {
                        id = p.thingIDNumber,
                        x = Round2(pos.x),
                        z = Round2(pos.z),
                        rot = p.Rotation.AsInt,
                        cat = cat,
                        isPredator = isPredator,
                        downed = downed,
                        fogged = fogged,
                        selected = selectedIds.Contains(p.thingIDNumber),
                        factionCol = factionHex,
                        silKey = silKey,
                        silScale = Round2(silScale)
                    });
                }
                catch
                {
                }
            }

            return result;
        }

        private static List<FireMarkerDto> BuildFiresDto(Map map)
        {
            var result = new List<FireMarkerDto>();
            try
            {
                List<Thing> fires = map.listerThings.ThingsOfDef(ThingDefOf.Fire);
                if (fires == null)
                    return result;

                for (int i = 0; i < fires.Count; i++)
                {
                    Thing f = fires[i];
                    if (f == null || !f.Spawned)
                        continue;

                    Vector3 pos = f.DrawPos;
                    result.Add(new FireMarkerDto
                    {
                        id = f.thingIDNumber,
                        x = Round2(pos.x),
                        z = Round2(pos.z)
                    });
                }
            }
            catch
            {
            }
            return result;
        }

        private static List<ProjectileMarkerDto> BuildProjectilesDto(Map map)
        {
            var result = new List<ProjectileMarkerDto>();
            try
            {
                // Direct O(active projectiles) lookup via ThingRequestGroup.Projectile
                List<Thing> projectiles = map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile);
                if (projectiles != null && projectiles.Count > 0)
                {
                    bool hasRealFoW = OmniScreenSoftBridge.HasRealFoWActive(map);
                    for (int i = 0; i < projectiles.Count; i++)
                    {
                        Thing t = projectiles[i];
                        if (t == null || !t.Spawned || t.def?.projectile == null)
                            continue;

                        string kind = t.def.projectile.flyOverhead ? "overhead" : "small";
                        bool fogged = hasRealFoW && OmniScreenSoftBridge.IsThingFogged(t, map);
                        Vector3 pos = t.DrawPos;
                        result.Add(new ProjectileMarkerDto
                        {
                            x = Round2(pos.x),
                            z = Round2(pos.z),
                            kind = kind,
                            fogged = fogged
                        });
                    }
                }

                // ActiveTransporter (drop pods), matching MainTabWindow_MiniMap.DrawProjectiles
                List<Thing> pods = map.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter);
                if (pods != null)
                {
                    for (int i = 0; i < pods.Count; i++)
                    {
                        Thing pod = pods[i];
                        if (pod == null || !pod.Spawned)
                            continue;

                        Vector3 pos = pod.DrawPos;
                        result.Add(new ProjectileMarkerDto
                        {
                            x = Round2(pos.x),
                            z = Round2(pos.z),
                            kind = "pod",
                            fogged = false
                        });
                    }
                }
            }
            catch
            {
            }
            return result;
        }

        private static List<PingMarkerDto> BuildPingsDto(Map map)
        {
            var result = new List<PingMarkerDto>();

            // 1. In-game DubsMintMinimap MotePlayerPing instances
            try
            {
                List<Mote> allMotes = RealTime.moteList?.allMotes;
                if (allMotes != null)
                {
                    for (int i = 0; i < allMotes.Count; i++)
                    {
                        Mote m = allMotes[i];
                        if (m == null || m.Map != map)
                            continue;

                        if (!OmniScreenSoftBridge.TryReadPlayerPing(m, out Color pingCol))
                            continue;

                        Vector3 pos = m.DrawPos;
                        result.Add(new PingMarkerDto
                        {
                            x = Round2(pos.x),
                            z = Round2(pos.z),
                            col = ColorToHex(pingCol),
                            scale = Round2(m.ExactScale.x),
                            source = "game"
                        });
                    }
                }
            }
            catch
            {
            }

            // 2. Independent WebUI attack alert pings (works even when in-game minimap is hidden)
            DateTime now = DateTime.UtcNow;
            lock (AlertLock)
            {
                for (int i = WebAlerts.Count - 1; i >= 0; i--)
                {
                    WebAttackAlertEntry e = WebAlerts[i];
                    double age = (now - e.CreatedUtc).TotalSeconds;
                    if (age > WebAlertDurationSeconds)
                    {
                        WebAlerts.RemoveAt(i);
                        continue;
                    }

                    if (e.MapId != map.uniqueID)
                        continue;

                    // Mirror MotePlayerPing PingScaler=8f wrapping every 4.0
                    float animScale = (float)((age * 8.0) % 4.0);
                    result.Add(new PingMarkerDto
                    {
                        x = Round2(e.X),
                        z = Round2(e.Z),
                        col = "#ff2e2e",
                        scale = Round2(animScale),
                        source = "webAlert"
                    });
                }
            }

            return result;
        }

        private static LocatorStateDto BuildLocatorDto(Map map)
        {
            var dto = new LocatorStateDto
            {
                activeDefName = string.Empty,
                activeDefLabel = string.Empty,
                items = new List<LocatorItemDto>()
            };

            try
            {
                Thing selected = Find.Selector?.FirstSelectedObject as Thing;
                if (selected == null || selected.def == null)
                    return dto;

                dto.activeDefName = selected.def.defName ?? string.Empty;
                dto.activeDefLabel = selected.def.LabelCap.ToString();

                List<Thing> list = map.listerThings.ThingsOfDef(selected.def);
                if (list == null)
                    return dto;

                int limit = Math.Min(list.Count, MaxLocatorItems);
                for (int i = 0; i < limit; i++)
                {
                    Thing t = list[i];
                    if (t == null || !t.Spawned)
                        continue;

                    Vector3 pos = t.DrawPos;
                    dto.items.Add(new LocatorItemDto
                    {
                        x = Round2(pos.x),
                        z = Round2(pos.z),
                        fogged = OmniScreenSoftBridge.IsThingFogged(t, map)
                    });
                }
            }
            catch
            {
            }

            return dto;
        }

        private static float Round2(float v)
        {
            return (float)Math.Round(v, 2);
        }

        private static string ColorToHex(Color c)
        {
            int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255);
            int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255);
            int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255);
            return $"#{r:x2}{g:x2}{b:x2}";
        }
    }
}
