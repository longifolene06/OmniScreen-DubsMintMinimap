// AI 辅助生成
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace OmniScreenDubsMintMinimap
{
    /// <summary>
    /// 零硬依赖软反射桥接层：
    /// 1. 运行时可选探测 OmniScreen EventBus（绝不硬引用 Omniscreen.dll）
    /// 2. 安全读取 Dubs Mint Minimap 的 PrereqMode 与 MotePlayerPing 字段
    /// 3. 安全兼容可选 Mod：Real Fog of War (RimWorldRealFoW) 与 Rimatomics TACS
    /// </summary>
    public static class OmniScreenSoftBridge
    {
        // --- OmniScreen EventBus (optional soft reflection) ---
        private static bool _omniInitialized;
        private static MethodInfo _omniPublish;
        private static PropertyInfo _omniClientCountProp;

        // --- Dubs Mint Minimap (safe runtime reflection) ---
        private static bool _dubsInitialized;
        private static FieldInfo _dubsSettingsField;
        private static FieldInfo _dubsPrereqModeField;
        private static FieldInfo _dubsMinimapOpenField;
        private static FieldInfo _dubsMinimapWindowField;
        private static Type _motePlayerPingType;
        private static FieldInfo _pingColField;

        // --- Real Fog of War (optional) ---
        private static bool _fowProbed;
        private static bool _fowAssemblyPresent;
        private static MethodInfo _fowIsVisibleMethod;
        private static int _fowMapId = -1;
        private static Traverse<bool[]> _fowKnownCells;

        // --- Rimatomics TACS (optional) ---
        private static bool _rimatomicsProbed;
        private static bool _rimatomicsAssemblyPresent;
        private static int _rimatomicsMapId = -1;
        private static bool _rimatomicsPresentOnMap;
        private static Traverse _rimatomicsRadarActive;

        private static void EnsureOmniInit()
        {
            if (_omniInitialized)
                return;

            _omniInitialized = true;
            try
            {
                Assembly asm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "Omniscreen", StringComparison.OrdinalIgnoreCase));
                if (asm == null)
                    return;

                Type busType = asm.GetType("Omniscreen.EventBus");
                if (busType == null)
                    return;

                _omniPublish = busType.GetMethod("Publish", new[] { typeof(string), typeof(object) });
                _omniClientCountProp = busType.GetProperty("ClientCount", BindingFlags.Public | BindingFlags.Static);
            }
            catch (Exception ex)
            {
                Log.Warning($"[OmniScreenDubsMintMinimap] OmniScreen 软反射初始化跳过: {ex.Message}");
            }
        }

        public static int OmniBusClientCount
        {
            get
            {
                EnsureOmniInit();
                if (_omniClientCountProp == null)
                    return 0;

                try
                {
                    object val = _omniClientCountProp.GetValue(null);
                    return val is int n ? n : 0;
                }
                catch
                {
                    return 0;
                }
            }
        }

        public static void PublishEvent(string topic, object payload)
        {
            if (string.IsNullOrWhiteSpace(topic))
                return;

            EnsureOmniInit();
            if (_omniPublish == null)
                return;

            try
            {
                _omniPublish.Invoke(null, new object[] { topic, payload });
            }
            catch
            {
            }
        }

        private static void EnsureDubsInit()
        {
            if (_dubsInitialized)
                return;

            _dubsInitialized = true;
            try
            {
                Assembly asm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "DubsMintMinimap", StringComparison.OrdinalIgnoreCase));
                if (asm == null)
                    return;

                Type modType = asm.GetType("DubsMintMinimap.DubsMintMinimapMod");
                if (modType != null)
                {
                    _dubsSettingsField = modType.GetField("Settings", BindingFlags.Public | BindingFlags.Static);
                }

                Type settingsType = asm.GetType("DubsMintMinimap.Settings");
                if (settingsType != null)
                {
                    _dubsPrereqModeField = settingsType.GetField("PrereqMode", BindingFlags.Public | BindingFlags.Instance);
                    _dubsMinimapOpenField = settingsType.GetField("MinimapOpen", BindingFlags.Public | BindingFlags.Instance);
                }

                Type minimapWindowType = asm.GetType("DubsMintMinimap.MainTabWindow_MiniMap");
                if (minimapWindowType != null)
                {
                    _dubsMinimapWindowField = minimapWindowType.GetField("minimapWindow", BindingFlags.Public | BindingFlags.Static);
                }

                _motePlayerPingType = asm.GetType("DubsMintMinimap.MotePlayerPing");
                if (_motePlayerPingType != null)
                {
                    _pingColField = _motePlayerPingType.GetField("PingCol", BindingFlags.Public | BindingFlags.Instance);
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[OmniScreenDubsMintMinimap] DubsMintMinimap 软反射初始化异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 读取 Dubs Mint Minimap 在游戏内设置的 PrereqMode（0=无条件, 1=通讯台, 2=Rimatomics TACS）。
        /// </summary>
        public static int GetDubsGamePrereqMode()
        {
            EnsureDubsInit();
            if (_dubsSettingsField == null || _dubsPrereqModeField == null)
                return 0;

            try
            {
                object settingsObj = _dubsSettingsField.GetValue(null);
                if (settingsObj == null)
                    return 0;

                object modeObj = _dubsPrereqModeField.GetValue(settingsObj);
                return modeObj is int m ? m : 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// 查询游戏内原版 Dubs Mint Minimap 窗口当前是否处于打开状态及其屏幕矩形（仅用于弹窗定位与自动消退）。
        /// </summary>
        public static bool TryGetInGameMinimapState(out bool isOpen, out Rect windowRect)
        {
            isOpen = false;
            windowRect = default;
            EnsureDubsInit();

            try
            {
                bool settingOpen = false;
                if (_dubsSettingsField != null && _dubsMinimapOpenField != null)
                {
                    object settingsObj = _dubsSettingsField.GetValue(null);
                    if (settingsObj != null && _dubsMinimapOpenField.GetValue(settingsObj) is bool b)
                    {
                        settingOpen = b;
                    }
                }

                if (_dubsMinimapWindowField != null)
                {
                    Window win = _dubsMinimapWindowField.GetValue(null) as Window;
                    if (win != null && win.IsOpen)
                    {
                        isOpen = settingOpen || win.IsOpen;
                        windowRect = win.windowRect;
                        return true;
                    }
                }

                isOpen = settingOpen;
                return false;
            }
            catch
            {
                isOpen = false;
                return false;
            }
        }

        /// <summary>
        /// 判断给定 Mote 是否为 DubsMintMinimap.MotePlayerPing，并提取 PingCol。
        /// </summary>
        public static bool TryReadPlayerPing(Mote mote, out Color pingColor)
        {
            pingColor = Color.yellow;
            if (mote == null)
                return false;

            EnsureDubsInit();
            if (_motePlayerPingType == null || !_motePlayerPingType.IsInstanceOfType(mote))
                return false;

            try
            {
                if (_pingColField != null)
                {
                    object val = _pingColField.GetValue(mote);
                    if (val is Color c)
                    {
                        pingColor = c;
                    }
                }
            }
            catch
            {
            }

            return true;
        }

        public static void EnsureMapIntegrations(Map map)
        {
            if (map == null)
                return;

            // 1. Real Fog of War
            if (!_fowProbed)
            {
                _fowProbed = true;
                try
                {
                    _fowAssemblyPresent = AppDomain.CurrentDomain.GetAssemblies()
                        .Any(a => string.Equals(a.GetName().Name, "RimWorldFoWMod", StringComparison.OrdinalIgnoreCase));
                    if (_fowAssemblyPresent)
                    {
                        _fowIsVisibleMethod = AccessTools.Method("RimWorldRealFoW.Utils.FoWThingUtils:fowIsVisible");
                    }
                }
                catch
                {
                    _fowAssemblyPresent = false;
                }
            }

            if (_fowAssemblyPresent && _fowMapId != map.uniqueID)
            {
                _fowMapId = map.uniqueID;
                _fowKnownCells = null;
                try
                {
                    MapComponent comp = map.components?.FirstOrDefault(c => c != null && c.GetType().Name.Contains("MapComponentSeenFog"));
                    if (comp != null)
                    {
                        _fowKnownCells = Traverse.Create(comp).Field<bool[]>("knownCells");
                    }
                }
                catch
                {
                    _fowKnownCells = null;
                }
            }

            // 2. Rimatomics TACS
            if (!_rimatomicsProbed)
            {
                _rimatomicsProbed = true;
                try
                {
                    _rimatomicsAssemblyPresent = AppDomain.CurrentDomain.GetAssemblies()
                        .Any(a => string.Equals(a.GetName().Name, "Rimatomics", StringComparison.OrdinalIgnoreCase));
                }
                catch
                {
                    _rimatomicsAssemblyPresent = false;
                }
            }

            if (_rimatomicsAssemblyPresent && _rimatomicsMapId != map.uniqueID)
            {
                _rimatomicsMapId = map.uniqueID;
                _rimatomicsPresentOnMap = false;
                _rimatomicsRadarActive = null;
                try
                {
                    MapComponent comp = map.components?.FirstOrDefault(c => c != null && c.GetType().Name.Contains("MapComponent_Rimatomics"));
                    if (comp != null)
                    {
                        _rimatomicsPresentOnMap = true;
                        _rimatomicsRadarActive = Traverse.Create(comp).Property("RadarActive");
                    }
                }
                catch
                {
                    _rimatomicsPresentOnMap = false;
                    _rimatomicsRadarActive = null;
                }
            }
        }

        public static bool HasRealFoWActive(Map map)
        {
            if (map == null)
                return false;

            EnsureMapIntegrations(map);
            return _fowKnownCells != null;
        }

        public static bool IsCellFogged(IntVec3 c, Map map)
        {
            if (map == null)
                return false;

            EnsureMapIntegrations(map);
            if (_fowKnownCells != null)
            {
                try
                {
                    bool[] arr = _fowKnownCells.Value;
                    int idx = map.cellIndices.CellToIndex(c);
                    if (arr != null && (uint)idx < (uint)arr.Length)
                    {
                        return !arr[idx];
                    }
                }
                catch
                {
                }
            }

            return c.Fogged(map);
        }

        public static bool IsThingFogged(Thing thing, Map map)
        {
            if (thing == null)
                return false;

            Map m = map ?? thing.Map;
            if (m != null)
            {
                EnsureMapIntegrations(m);
            }

            if (_fowIsVisibleMethod != null)
            {
                try
                {
                    object res = _fowIsVisibleMethod.Invoke(null, new object[] { thing, true });
                    if (res is bool vis)
                        return !vis;
                }
                catch
                {
                }
            }

            if (_fowKnownCells != null && m != null)
            {
                try
                {
                    bool[] arr = _fowKnownCells.Value;
                    int idx = m.cellIndices.CellToIndex(thing.Position);
                    if (arr != null && (uint)idx < (uint)arr.Length)
                        return !arr[idx];
                }
                catch
                {
                }
            }

            return thing.Fogged();
        }

        public static void GetRimatomicsStatus(Map map, out bool installed, out bool radarActive)
        {
            installed = false;
            radarActive = false;
            if (map == null)
                return;

            EnsureMapIntegrations(map);
            installed = _rimatomicsPresentOnMap;
            if (!installed || _rimatomicsRadarActive == null)
                return;

            try
            {
                radarActive = _rimatomicsRadarActive.GetValue<bool>();
            }
            catch
            {
                radarActive = false;
            }
        }
    }
}
