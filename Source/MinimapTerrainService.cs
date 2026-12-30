// AI 辅助生成
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace OmniScreenDubsMintMinimap
{
    /// <summary>
    /// 网页端独立底图渲染参数（完全独立于游戏内 DubsMintMinimapMod.Settings，修改互不干扰）。
    /// </summary>
    public sealed class WebTerrainSettings
    {
        public bool ShowFog { get; set; } = true;
        public bool Greenify { get; set; } = false;
        public bool RealBuildings { get; set; } = false;
        public bool NaturalTerrain { get; set; } = false;
        public bool NaturalPlantCol { get; set; } = false;

        public Color32 GroundCol { get; set; } = new Color32(7, 8, 13, 255);
        public Color32 PlantCol { get; set; } = new Color32(82, 104, 82, 255);
        public Color32 EdificeCol { get; set; } = new Color32(128, 128, 128, 255);
        public Color32 WaterCol { get; set; } = new Color32(21, 63, 73, 255);
        public Color32 FogCol { get; set; } = new Color32(20, 20, 20, 255);

        public string Key { get; private set; }

        public WebTerrainSettings()
        {
            RecomputeKey();
        }

        public static WebTerrainSettings Default { get; } = new WebTerrainSettings();

        public static WebTerrainSettings FromQuery(NameValueCollection query)
        {
            if (query == null || query.Count == 0)
                return Default;

            var s = new WebTerrainSettings
            {
                ShowFog = ParseBool(query["fog"], true),
                Greenify = ParseBool(query["plants"], false),
                RealBuildings = ParseBool(query["realBld"], false),
                NaturalTerrain = ParseBool(query["realTer"], false),
                NaturalPlantCol = ParseBool(query["realPlt"], false),
                GroundCol = ParseHexColor(query["cG"], new Color32(7, 8, 13, 255)),
                PlantCol = ParseHexColor(query["cP"], new Color32(82, 104, 82, 255)),
                EdificeCol = ParseHexColor(query["cE"], new Color32(128, 128, 128, 255)),
                WaterCol = ParseHexColor(query["cW"], new Color32(21, 63, 73, 255)),
                FogCol = ParseHexColor(query["cF"], new Color32(20, 20, 20, 255))
            };
            s.RecomputeKey();
            return s;
        }

        private void RecomputeKey()
        {
            Key = $"{(ShowFog ? 1 : 0)}{(Greenify ? 1 : 0)}{(RealBuildings ? 1 : 0)}{(NaturalTerrain ? 1 : 0)}{(NaturalPlantCol ? 1 : 0)}_" +
                  $"{ToHex(GroundCol)}_{ToHex(PlantCol)}_{ToHex(EdificeCol)}_{ToHex(WaterCol)}_{ToHex(FogCol)}";
        }

        private static bool ParseBool(string raw, bool fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return fallback;

            string t = raw.Trim().ToLowerInvariant();
            if (t == "1" || t == "true" || t == "yes")
                return true;
            if (t == "0" || t == "false" || t == "no")
                return false;

            return fallback;
        }

        private static Color32 ParseHexColor(string raw, Color32 fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return fallback;

            string s = raw.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal))
                s = s.Substring(1);

            if (s.Length == 6 &&
                byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
                byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
                byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                return new Color32(r, g, b, 255);
            }

            return fallback;
        }

        private static string ToHex(Color32 c)
        {
            return $"{c.r:x2}{c.g:x2}{c.b:x2}";
        }
    }

    public sealed class TerrainPngResult
    {
        public byte[] PngBytes { get; set; }
        public string ETag { get; set; }
        public long Version { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    /// <summary>
    /// 独立地形底图渲染与增量脏块缓存服务：
    /// - 维护独立 RGBA 顶向底缓冲，不接触原 Mod 的 MainTabWindow_MiniMap.MapTexture
    /// - 独立响应 Section.TryUpdate 脏块与 RealFoW 变化，游戏内小地图关闭时仍持续更新
    /// - PNG ZLib 压缩在后台 HTTP 线程执行，主线程仅做毫秒级像素拷贝
    /// </summary>
    public static class MinimapTerrainService
    {
        private static readonly object StateLock = new object();
        private static readonly Dictionary<Def, Color32> DefColorCache = new Dictionary<Def, Color32>();

        private static int _mapId = -1;
        private static int _width;
        private static int _height;
        private static byte[] _rgbaTopDown;
        private static bool[] _dirtyCells;
        private static bool _hasDirtyCells;
        private static bool _fullRebuildNeeded = true;
        private static long _terrainVersion = 1;
        private static WebTerrainSettings _activeSettings = WebTerrainSettings.Default;
        private static int _ticksSinceLastDirtySweep;
        private static int _ticksSinceLastFowSweep;

        // Cached encoded PNG (written/read under StateLock)
        private static byte[] _cachedPngBytes;
        private static string _cachedPngETag;
        private static long _cachedPngVersion;
        private static int _cachedPngMapId = -1;
        private static string _cachedPngSettingsKey;

        public static long CurrentVersion
        {
            get
            {
                lock (StateLock)
                {
                    return _terrainVersion;
                }
            }
        }

        public static int CurrentMapId
        {
            get
            {
                lock (StateLock)
                {
                    return _mapId;
                }
            }
        }

        public static void InvalidateAll()
        {
            lock (StateLock)
            {
                _mapId = -1;
                _width = 0;
                _height = 0;
                _rgbaTopDown = null;
                _dirtyCells = null;
                _hasDirtyCells = false;
                _fullRebuildNeeded = true;
                _terrainVersion++;
                _cachedPngBytes = null;
                _cachedPngETag = null;
                _cachedPngMapId = -1;
            }
        }

        public static void MarkFullRebuildNeeded()
        {
            lock (StateLock)
            {
                _fullRebuildNeeded = true;
            }
        }

        /// <summary>
        /// 由 Section.TryUpdate Harmony Prefix 调用（仅在主线程）。
        /// </summary>
        public static void MarkSectionDirty(Map map, CellRect rect)
        {
            if (map == null)
                return;

            lock (StateLock)
            {
                if (_mapId != map.uniqueID || _dirtyCells == null || _width != map.Size.x || _height != map.Size.z)
                {
                    _fullRebuildNeeded = true;
                    return;
                }

                int maxX = _width - 1;
                int maxZ = _height - 1;
                int minX = Math.Max(0, rect.minX);
                int minZ = Math.Max(0, rect.minZ);
                int hiX = Math.Min(maxX, rect.maxX);
                int hiZ = Math.Min(maxZ, rect.maxZ);

                for (int z = minZ; z <= hiZ; z++)
                {
                    int rowBase = z * _width;
                    for (int x = minX; x <= hiX; x++)
                    {
                        _dirtyCells[rowBase + x] = true;
                    }
                }
                _hasDirtyCells = true;
            }
        }

        /// <summary>
        /// 由 GameComponentTick 周期调用（主线程），确保游戏内窗口关闭时脏块仍能定时合并并推进 terrainVersion。
        /// </summary>
        public static void TickLeaseKeepAlive(Map map)
        {
            if (map == null)
                return;

            _ticksSinceLastDirtySweep++;
            _ticksSinceLastFowSweep++;

            bool mapChanged;
            bool needFull;
            bool hasDirty;
            lock (StateLock)
            {
                mapChanged = _mapId != map.uniqueID || _width != map.Size.x || _height != map.Size.z;
                needFull = _fullRebuildNeeded;
                hasDirty = _hasDirtyCells;
            }

            if (mapChanged || needFull)
            {
                UpdateBufferOnMainThread(map, _activeSettings, forceFull: true);
                _ticksSinceLastDirtySweep = 0;
                _ticksSinceLastFowSweep = 0;
                return;
            }

            if (hasDirty && _ticksSinceLastDirtySweep >= 30)
            {
                UpdateBufferOnMainThread(map, _activeSettings, forceFull: false);
                _ticksSinceLastDirtySweep = 0;
                return;
            }

            // Real Fog of War modifies knownCells independently of Section.TryUpdate
            if (_ticksSinceLastFowSweep >= 90 && OmniScreenSoftBridge.HasRealFoWActive(map))
            {
                UpdateBufferOnMainThread(map, _activeSettings, forceFull: true);
                _ticksSinceLastFowSweep = 0;
            }
        }

        /// <summary>
        /// 状态接口读取前确保当前地图缓冲区已就绪（主线程）。
        /// </summary>
        public static long EnsureMapReadyOnMainThread(Map map)
        {
            if (map == null)
                return CurrentVersion;

            bool needFull;
            lock (StateLock)
            {
                needFull = _mapId != map.uniqueID || _rgbaTopDown == null || _fullRebuildNeeded || _width != map.Size.x || _height != map.Size.z;
            }

            if (needFull)
            {
                UpdateBufferOnMainThread(map, _activeSettings, forceFull: true);
            }

            return CurrentVersion;
        }

        /// <summary>
        /// 异步获取指定网页端独立设置的地形底图 PNG。
        /// 命中缓存零主线程开销；未命中仅在主线程刷新并拷贝原始 RGBA，ZLib 压缩放到后台线程。
        /// </summary>
        public static async Task<TerrainPngResult> GetTerrainPngAsync(WebTerrainSettings requestedSettings)
        {
            WebTerrainSettings settings = requestedSettings ?? WebTerrainSettings.Default;

            // 1. 先检查缓存是否直接命中（无脏块且设置/版本一致）
            lock (StateLock)
            {
                if (_cachedPngBytes != null &&
                    _cachedPngMapId == _mapId &&
                    _cachedPngMapId >= 0 &&
                    _cachedPngVersion == _terrainVersion &&
                    string.Equals(_cachedPngSettingsKey, settings.Key, StringComparison.Ordinal) &&
                    !_hasDirtyCells &&
                    !_fullRebuildNeeded)
                {
                    return new TerrainPngResult
                    {
                        PngBytes = _cachedPngBytes,
                        ETag = _cachedPngETag,
                        Version = _cachedPngVersion,
                        Width = _width,
                        Height = _height
                    };
                }
            }

            // 2. 主线程同步更新缓冲并拷贝 RGBA 快照
            var snapshot = await MinimapMainThreadDispatcher.EnqueueAsync(delegate
            {
                Map map = Current.ProgramState == ProgramState.Playing ? Find.CurrentMap : null;
                if (map == null || map.Size.x <= 0 || map.Size.z <= 0)
                    return null;

                bool settingsChanged;
                lock (StateLock)
                {
                    settingsChanged = !string.Equals(_activeSettings.Key, settings.Key, StringComparison.Ordinal);
                }

                UpdateBufferOnMainThread(map, settings, forceFull: settingsChanged);

                lock (StateLock)
                {
                    if (_rgbaTopDown == null || _width <= 0 || _height <= 0)
                        return null;

                    // Re-check PNG cache after dirty sweep (in case dirty cells didn't actually change any pixel)
                    if (_cachedPngBytes != null &&
                        _cachedPngMapId == _mapId &&
                        _cachedPngVersion == _terrainVersion &&
                        string.Equals(_cachedPngSettingsKey, settings.Key, StringComparison.Ordinal))
                    {
                        return new TerrainSnapshot
                        {
                            CachedResult = new TerrainPngResult
                            {
                                PngBytes = _cachedPngBytes,
                                ETag = _cachedPngETag,
                                Version = _cachedPngVersion,
                                Width = _width,
                                Height = _height
                            }
                        };
                    }

                    byte[] copy = new byte[_rgbaTopDown.Length];
                    Buffer.BlockCopy(_rgbaTopDown, 0, copy, 0, _rgbaTopDown.Length);
                    return new TerrainSnapshot
                    {
                        MapId = _mapId,
                        Width = _width,
                        Height = _height,
                        Version = _terrainVersion,
                        SettingsKey = settings.Key,
                        RgbaCopy = copy
                    };
                }
            }).ConfigureAwait(false);

            if (snapshot == null)
            {
                return new TerrainPngResult
                {
                    PngBytes = PngEncoder.Transparent1x1Png,
                    ETag = PngEncoder.ComputeETag(PngEncoder.Transparent1x1Png),
                    Version = 0,
                    Width = 1,
                    Height = 1
                };
            }

            if (snapshot.CachedResult != null)
                return snapshot.CachedResult;

            // 3. 在后台线程编码 PNG（零主线程阻塞）
            byte[] png = PngEncoder.EncodeRgbaTopDown(snapshot.RgbaCopy, snapshot.Width, snapshot.Height);
            string etag = PngEncoder.ComputeETag(png);

            lock (StateLock)
            {
                if (_mapId == snapshot.MapId &&
                    _terrainVersion == snapshot.Version &&
                    string.Equals(_activeSettings.Key, snapshot.SettingsKey, StringComparison.Ordinal))
                {
                    _cachedPngBytes = png;
                    _cachedPngETag = etag;
                    _cachedPngVersion = snapshot.Version;
                    _cachedPngMapId = snapshot.MapId;
                    _cachedPngSettingsKey = snapshot.SettingsKey;
                }
            }

            return new TerrainPngResult
            {
                PngBytes = png,
                ETag = etag,
                Version = snapshot.Version,
                Width = snapshot.Width,
                Height = snapshot.Height
            };
        }

        private sealed class TerrainSnapshot
        {
            public TerrainPngResult CachedResult;
            public int MapId;
            public int Width;
            public int Height;
            public long Version;
            public string SettingsKey;
            public byte[] RgbaCopy;
        }

        private static void UpdateBufferOnMainThread(Map map, WebTerrainSettings settings, bool forceFull)
        {
            if (map == null || map.Size.x <= 0 || map.Size.z <= 0)
                return;

            OmniScreenSoftBridge.EnsureMapIntegrations(map);

            int w = map.Size.x;
            int h = map.Size.z;
            int totalCells = w * h;
            bool allocatedNew = false;

            lock (StateLock)
            {
                bool settingsChanged = !string.Equals(_activeSettings.Key, settings.Key, StringComparison.Ordinal);
                if (settingsChanged)
                {
                    _activeSettings = settings;
                    forceFull = true;
                }

                if (_mapId != map.uniqueID || _rgbaTopDown == null || _dirtyCells == null || _width != w || _height != h)
                {
                    _mapId = map.uniqueID;
                    _width = w;
                    _height = h;
                    _rgbaTopDown = new byte[totalCells * 4];
                    _dirtyCells = new bool[totalCells];
                    _fullRebuildNeeded = true;
                    _hasDirtyCells = false;
                    _cachedPngBytes = null;
                    allocatedNew = true;
                    forceFull = true;
                }
                else if (_fullRebuildNeeded)
                {
                    forceFull = true;
                }
            }

            bool anyChanged = allocatedNew;
            byte[] rgba = _rgbaTopDown;
            bool[] dirty = _dirtyCells;

            for (int z = 0; z < h; z++)
            {
                int cellRow = z * w;
                int topDownRow = (h - 1 - z) * w;
                for (int x = 0; x < w; x++)
                {
                    int cellIdx = cellRow + x;
                    if (!forceFull && !dirty[cellIdx])
                        continue;

                    dirty[cellIdx] = false;
                    Color32 col = ProcCell(new IntVec3(x, 0, z), map, settings);
                    int pxOffset = (topDownRow + x) * 4;
                    if (rgba[pxOffset] != col.r ||
                        rgba[pxOffset + 1] != col.g ||
                        rgba[pxOffset + 2] != col.b ||
                        rgba[pxOffset + 3] != 255)
                    {
                        rgba[pxOffset] = col.r;
                        rgba[pxOffset + 1] = col.g;
                        rgba[pxOffset + 2] = col.b;
                        rgba[pxOffset + 3] = 255;
                        anyChanged = true;
                    }
                }
            }

            lock (StateLock)
            {
                _fullRebuildNeeded = false;
                _hasDirtyCells = false;
                if (anyChanged)
                {
                    _terrainVersion++;
                    _cachedPngBytes = null;
                }
            }
        }

        /// <summary>
        /// 逐格配色逻辑（1:1 对齐 Dubs Mint Minimap MainTabWindow_MiniMap.procCell，但读取独立 WebTerrainSettings）。
        /// </summary>
        private static Color32 ProcCell(IntVec3 c, Map map, WebTerrainSettings s)
        {
            if (s.ShowFog && OmniScreenSoftBridge.IsCellFogged(c, map))
            {
                return s.FogCol;
            }

            Building edifice = c.GetEdifice(map);
            if (edifice != null)
            {
                if (s.RealBuildings)
                {
                    Color drawCol = edifice.DrawColor;
                    if (drawCol == Color.white)
                    {
                        return SampleThingColor(edifice.def);
                    }
                    return ToOpaqueColor32(drawCol);
                }

                if (edifice.def != null && edifice.def.Fillage == FillCategory.Full && !edifice.def.IsDoor)
                {
                    return s.EdificeCol;
                }

                return new Color32(
                    (byte)(s.EdificeCol.r / 2),
                    (byte)(s.EdificeCol.g / 2),
                    (byte)(s.EdificeCol.b / 2),
                    255);
            }

            TerrainDef terrain = c.GetTerrain(map);
            if (terrain != null && terrain.IsWater)
            {
                if (s.NaturalTerrain)
                {
                    return SampleTerrainColor(terrain);
                }
                return s.WaterCol;
            }

            if (s.Greenify)
            {
                Plant plant = c.GetPlant(map);
                if (plant != null)
                {
                    if (s.NaturalPlantCol)
                    {
                        return SampleThingColor(plant.def);
                    }
                    return s.PlantCol;
                }
            }

            if (s.NaturalTerrain && terrain != null)
            {
                if (terrain.color != Color.white)
                {
                    return ToOpaqueColor32(terrain.color);
                }
                return SampleTerrainColor(terrain);
            }

            return s.GroundCol;
        }

        private static Color32 SampleThingColor(ThingDef def)
        {
            if (def == null)
                return new Color32(255, 255, 255, 255);

            if (DefColorCache.TryGetValue(def, out Color32 cached))
                return cached;

            Color32 result = new Color32(255, 255, 255, 255);
            try
            {
                Texture2D uiIcon = def.uiIcon;
                if (uiIcon != null)
                {
                    result = SampleTextureAverageColor(uiIcon, result);
                }
            }
            catch
            {
            }

            DefColorCache[def] = result;
            return result;
        }

        private static Color32 SampleTerrainColor(TerrainDef def)
        {
            if (def == null || def == TerrainDefOf.Space)
                return new Color32(0, 0, 0, 255);

            if (DefColorCache.TryGetValue(def, out Color32 cached))
                return cached;

            Color32 result = new Color32(0, 0, 0, 255);
            try
            {
                Texture2D tex = null;
                if (!string.IsNullOrEmpty(def.texturePath))
                {
                    tex = ContentFinder<Texture2D>.Get(def.texturePath, false);
                }
                if (tex == null && def.graphic != null && def.graphic.MatSingle != null)
                {
                    tex = def.graphic.MatSingle.mainTexture as Texture2D;
                }

                if (tex != null)
                {
                    result = SampleTextureAverageColor(tex, result);
                }
                else if (def.color != Color.white)
                {
                    result = ToOpaqueColor32(def.color);
                }
            }
            catch
            {
            }

            DefColorCache[def] = result;
            return result;
        }

        private static Color32 SampleTextureAverageColor(Texture2D tex, Color32 fallback)
        {
            if (tex == null || tex.width <= 0 || tex.height <= 0)
                return fallback;

            // 1. Waylith 1.7 CPU-direct path (fast, no RenderTexture churn)
            try
            {
                Color32[] pixels = tex.GetPixels32();
                if (pixels != null && pixels.Length > 0)
                {
                    return AverageRgb(pixels);
                }
            }
            catch
            {
            }

            // 2. RenderTexture fallback
            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D readable = null;
            try
            {
                int w = Math.Min(64, tex.width);
                int h = Math.Min(64, tex.height);
                rt = RenderTexture.GetTemporary(w, h, 0);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                readable = new Texture2D(w, h, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0f, 0f, w, h), 0, 0);
                readable.Apply(false);
                Color32[] pixels = readable.GetPixels32();
                if (pixels != null && pixels.Length > 0)
                {
                    return AverageRgb(pixels);
                }
            }
            catch
            {
            }
            finally
            {
                RenderTexture.active = prev;
                if (readable != null)
                {
                    try { UnityEngine.Object.Destroy(readable); } catch { }
                }
                if (rt != null)
                {
                    try { RenderTexture.ReleaseTemporary(rt); } catch { }
                }
            }

            return fallback;
        }

        private static Color32 AverageRgb(Color32[] pixels)
        {
            long sumR = 0;
            long sumG = 0;
            long sumB = 0;
            int count = pixels.Length;
            int step = count > 4096 ? count / 2048 : 1;
            int samples = 0;
            for (int i = 0; i < count; i += step)
            {
                sumR += pixels[i].r;
                sumG += pixels[i].g;
                sumB += pixels[i].b;
                samples++;
            }

            if (samples <= 0)
                return new Color32(0, 0, 0, 255);

            return new Color32(
                (byte)(sumR / samples),
                (byte)(sumG / samples),
                (byte)(sumB / samples),
                255);
        }

        private static Color32 ToOpaqueColor32(Color c)
        {
            return new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255),
                255);
        }
    }
}
