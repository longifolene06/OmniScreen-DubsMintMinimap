// AI 辅助生成
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace OmniScreenDubsMintMinimap
{
    /// <summary>
    /// 本伴生 Mod 独立设置（仅保存“不再显示网页连接后的隐藏小地图提示”，不写入存档）。
    /// </summary>
    public sealed class ODMMSettings : ModSettings
    {
        public bool SuppressHideMinimapHint;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref SuppressHideMinimapHint, "suppressHideMinimapHint", false);
        }
    }

    /// <summary>
    /// Mod 入口：记录根目录以便独立访问静态前端，并托管轻量级 Mod 设置。
    /// </summary>
    public sealed class OmniScreenDubsMintMinimapMod : Mod
    {
        public static OmniScreenDubsMintMinimapMod Instance { get; private set; }
        public static ODMMSettings Settings { get; private set; }
        public static string ModRootDir { get; private set; }

        public OmniScreenDubsMintMinimapMod(ModContentPack content)
            : base(content)
        {
            Instance = this;
            Settings = GetSettings<ODMMSettings>();
            ModRootDir = content?.RootDir ?? string.Empty;
        }

        public override string SettingsCategory()
        {
            return "ODMM_SettingsCategory".Translate();
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            if (Settings == null)
                return;

            var listing = new Listing_Standard();
            listing.Begin(inRect);
            bool showHint = !Settings.SuppressHideMinimapHint;
            listing.CheckboxLabeled("ODMM_Settings_ShowHideHint".Translate(), ref showHint);
            Settings.SuppressHideMinimapHint = !showHint;
            listing.End();
        }

        public static string ResolveWebUiDir()
        {
            if (string.IsNullOrEmpty(ModRootDir))
                return string.Empty;

            string candidate = Path.Combine(ModRootDir, "OmniScreen", "panels", "minimap");
            return Directory.Exists(candidate) ? candidate : string.Empty;
        }
    }

    /// <summary>
    /// 启动期初始化：捕获主线程 ID、打 Harmony 补丁、挂载隐藏 Runner 以驱动主线程队列与副屏保活。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class MinimapStartup
    {
        private const string HarmonyId = "Longifolene.OmniScreenDubsMintMinimap";
        private static GameObject _runnerObject;

        static MinimapStartup()
        {
            MinimapMainThreadDispatcher.Initialize();
            EnsureRunnerObject();

            try
            {
                var harmony = new Harmony(HarmonyId);
                harmony.PatchAll(typeof(MinimapStartup).Assembly);
                Log.Message("[OmniScreenDubsMintMinimap] 已初始化 Harmony 补丁（独立脏块追踪与副屏遇袭警报）。");
            }
            catch (Exception ex)
            {
                Log.Error($"[OmniScreenDubsMintMinimap] Harmony 补丁初始化失败: {ex}");
            }
        }

        private static void EnsureRunnerObject()
        {
            try
            {
                if (_runnerObject != null)
                    return;

                var go = new GameObject("OmniScreenDubsMintMinimap_Runner");
                go.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<MinimapRunner>();
                _runnerObject = go;
            }
            catch (Exception ex)
            {
                Log.Warning($"[OmniScreenDubsMintMinimap] 挂载主线程 Runner 失败: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 每帧在主线程执行：消费 HTTP 主线程任务队列，并在副屏活跃租约内维护独立底图脏块刷新与轻量事件推送。
    /// 即使游戏内 Dubs Mint Minimap 窗口完全关闭，副屏依然持续更新。
    /// </summary>
    public sealed class MinimapRunner : MonoBehaviour
    {
        public void Update()
        {
            MinimapMainThreadDispatcher.PumpFrame();
            MinimapStateService.PumpOnMainThread();
        }
    }

    /// <summary>
    /// 存档级 GameComponent：在存档切换与游戏 Tick 推进时配合副屏租约保活，确保关闭游戏内小地图后状态不休眠。
    /// </summary>
    public sealed class MinimapLeaseGameComponent : GameComponent
    {
        public MinimapLeaseGameComponent(Game game)
        {
        }

        public override void StartedNewGame()
        {
            base.StartedNewGame();
            MinimapTerrainService.InvalidateAll();
        }

        public override void LoadedGame()
        {
            base.LoadedGame();
            MinimapTerrainService.InvalidateAll();
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            if (!MinimapStateService.IsWebUiLeaseActive)
                return;

            Map map = Find.CurrentMap;
            if (map != null)
            {
                MinimapTerrainService.TickLeaseKeepAlive(map);
            }
        }
    }

    /// <summary>
    /// 零硬依赖的线程安全主线程调度器（不依赖 Omniscreen.dll）。
    /// </summary>
    public static class MinimapMainThreadDispatcher
    {
        private const int MaxActionsPerFrame = 24;
        private static int _mainThreadId;
        private static readonly ConcurrentQueue<Action> Queue = new ConcurrentQueue<Action>();

        public static bool IsMainThread
        {
            get
            {
                return _mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId == _mainThreadId;
            }
        }

        public static void Initialize()
        {
            if (_mainThreadId == 0)
            {
                _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            }
        }

        public static void PumpFrame()
        {
            int processed = 0;
            while (processed < MaxActionsPerFrame && Queue.TryDequeue(out Action action))
            {
                processed++;
                if (action == null)
                    continue;

                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log.Warning($"[OmniScreenDubsMintMinimap] 主线程回调异常: {ex.Message}");
                }
            }
        }

        public static async Task<T> EnqueueAsync<T>(Func<T> work, int timeoutMs = 5000)
        {
            if (work == null)
                throw new ArgumentNullException(nameof(work));

            if (IsMainThread)
            {
                try
                {
                    return work();
                }
                catch (Exception ex)
                {
                    return await Task.FromException<T>(ex).ConfigureAwait(false);
                }
            }

            if (timeoutMs <= 0)
                timeoutMs = 5000;

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Enqueue(delegate
            {
                if (tcs.Task.IsCompleted)
                    return;

                try
                {
                    tcs.TrySetResult(work());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            Task delayTask = Task.Delay(timeoutMs);
            Task completed = await Task.WhenAny(tcs.Task, delayTask).ConfigureAwait(false);
            if (completed != tcs.Task)
            {
                tcs.TrySetCanceled();
                throw new TimeoutException($"OmniScreenDubsMintMinimap main-thread dispatch timed out after {timeoutMs}ms.");
            }

            return await tcs.Task.ConfigureAwait(false);
        }
    }
}
