// AI 辅助生成
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace OmniScreenDubsMintMinimap
{
    public sealed class CachedPngEntry
    {
        public byte[] PngBytes { get; set; }
        public string ETag { get; set; }
    }

    /// <summary>
    /// 贴图与剪影（Silhouette）二进制 PNG 导出服务：
    /// - 严格白名单托管 Dubs Mint Minimap 与原版使用的全部 UI/标记/火焰/倒地/无信号贴图
    /// - 动态导出任意生物/种族的纯白透明通道剪影 PNG（1:1 复刻 MainTabWindow_MiniMap.SilhouetteTexture）
    /// - 绝不在 JSON/SSE 中塞 Base64，全部走二进制 PNG + ETag 强缓存
    /// </summary>
    public static class MinimapTextureService
    {
        private static readonly Dictionary<string, string> NamedTextureWhitelist =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "DotGeneric", "MMinimap/UI/DotGeneric" },
                { "DotTip", "MMinimap/UI/DotTip" },
                { "DotDiamond", "MMinimap/UI/DotDiamond" },
                { "DotDiamond1", "MMinimap/UI/DotDiamond1" },
                { "DotDiamond2", "MMinimap/UI/DotDiamond2" },
                { "DotDiamond3", "MMinimap/UI/DotDiamond3" },
                { "DotEgg", "MMinimap/UI/DotEgg" },
                { "DotEgg1", "MMinimap/UI/DotEgg1" },
                { "DotEgg2", "MMinimap/UI/DotEgg2" },
                { "DotEgg3", "MMinimap/UI/DotEgg3" },
                { "DotPredator", "MMinimap/UI/DotPredator" },
                { "DotProjectile", "MMinimap/UI/DotProjectile" },
                { "IncapIcon", "Things/Mote/IncapIcon" },
                { "FireA", "Things/Special/Fire/FireA" },
                { "PingBase", "MMinimap/UI/PingBase" },
                { "MapAnchor", "MMinimap/UI/MapAnchor" },
                { "SneakyFinder", "MMinimap/UI/SneakyFinder" },
                { "MenuSett", "MMinimap/UI/MenuSett" },
                { "MinimapToggle", "MMinimap/UI/MinimapToggle" },
                { "statico1", "MMinimap/UI/statico1" },
                { "statico2", "MMinimap/UI/statico2" },
                { "statico3", "MMinimap/UI/statico3" }
            };

        private static readonly ConcurrentDictionary<string, CachedPngEntry> NamedPngCache =
            new ConcurrentDictionary<string, CachedPngEntry>(StringComparer.OrdinalIgnoreCase);

        private static readonly object SilRegistryLock = new object();
        private static readonly Dictionary<int, string> TextureHashToSilKey = new Dictionary<int, string>();
        private static readonly ConcurrentDictionary<string, Texture> SilKeyToTexture =
            new ConcurrentDictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, CachedPngEntry> SilhouettePngCache =
            new ConcurrentDictionary<string, CachedPngEntry>(StringComparer.OrdinalIgnoreCase);

        private static int _nextSilId;

        /// <summary>
        /// 获取指定白名单 UI/标记贴图的 PNG 字节流与 ETag。
        /// </summary>
        public static async Task<CachedPngEntry> GetNamedTexturePngAsync(string name)
        {
            string cleanName = string.IsNullOrWhiteSpace(name) ? "MinimapToggle" : name.Trim();
            if (!NamedTextureWhitelist.TryGetValue(cleanName, out string unityPath))
                return null;

            if (NamedPngCache.TryGetValue(cleanName, out CachedPngEntry cached))
                return cached;

            return await MinimapMainThreadDispatcher.EnqueueAsync(delegate
            {
                if (NamedPngCache.TryGetValue(cleanName, out CachedPngEntry doubleChecked))
                    return doubleChecked;

                Texture2D tex = ContentFinder<Texture2D>.Get(unityPath, false);
                if (tex == null)
                    return null;

                byte[] png = ExportUnityTexturePngOnMainThread(tex);
                if (png == null || png.Length == 0)
                    return null;

                var entry = new CachedPngEntry
                {
                    PngBytes = png,
                    ETag = PngEncoder.ComputeETag(png)
                };
                NamedPngCache[cleanName] = entry;
                return entry;
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// 在主线程为指定 Pawn 注册剪影贴图键（1:1 复刻 MainTabWindow_MiniMap.SilhouetteGraphic）。
        /// </summary>
        public static void ResolvePawnSilhouetteOnMainThread(Pawn pawn, out string silKey, out float silScale)
        {
            silKey = "preview";
            silScale = 2.4f;
            if (pawn == null)
                return;

            try
            {
                Graphic graphic = ResolveSilhouetteGraphic(pawn);
                if (graphic == null)
                    return;

                silScale = Mathf.Clamp(graphic.drawSize.x, 1.4f, 3.0f);
                Texture tex = graphic.MatEast != null ? graphic.MatEast.mainTexture : null;
                if (tex == null)
                    return;

                int token = RuntimeHelpers.GetHashCode(tex);
                lock (SilRegistryLock)
                {
                    if (!TextureHashToSilKey.TryGetValue(token, out string key))
                    {
                        key = "s" + Interlocked.Increment(ref _nextSilId);
                        TextureHashToSilKey[token] = key;
                        SilKeyToTexture[key] = tex;
                    }
                    silKey = key;
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// 导出指定剪影键的纯白透明通道 PNG（支持 "preview" 预览键与各生物实机键）。
        /// </summary>
        public static async Task<CachedPngEntry> GetSilhouettePngAsync(string rawKey)
        {
            string key = string.IsNullOrWhiteSpace(rawKey) ? "preview" : rawKey.Trim();
            if (SilhouettePngCache.TryGetValue(key, out CachedPngEntry cached))
                return cached;

            return await MinimapMainThreadDispatcher.EnqueueAsync(delegate
            {
                if (SilhouettePngCache.TryGetValue(key, out CachedPngEntry doubleChecked))
                    return doubleChecked;

                Texture src = null;
                if (string.Equals(key, "preview", StringComparison.OrdinalIgnoreCase))
                {
                    src = ResolvePreviewSilhouetteTexture();
                }
                else
                {
                    SilKeyToTexture.TryGetValue(key, out src);
                }

                if (src == null)
                {
                    src = ResolvePreviewSilhouetteTexture() ?? ContentFinder<Texture2D>.Get("MMinimap/UI/DotGeneric", false);
                }

                if (src == null)
                    return null;

                byte[] png = ExportWhiteSilhouettePngOnMainThread(src);
                if (png == null || png.Length == 0)
                    return null;

                var entry = new CachedPngEntry
                {
                    PngBytes = png,
                    ETag = PngEncoder.ComputeETag(png)
                };
                SilhouettePngCache[key] = entry;
                return entry;
            }).ConfigureAwait(false);
        }

        private static Graphic ResolveSilhouetteGraphic(Pawn pawn)
        {
            if (pawn == null || pawn.ageTracker == null)
                return null;

            if (pawn.RaceProps != null && pawn.RaceProps.Humanlike)
            {
                GraphicData gd = pawn.ageTracker.CurLifeStage?.silhouetteGraphicData;
                return gd?.Graphic;
            }

            PawnKindLifeStage lifeStage = pawn.ageTracker.CurKindLifeStage;
            if (lifeStage == null)
                return null;

            Graphic g = lifeStage.silhouetteGraphicData?.Graphic;
            if (g != null)
                return g;

            g = pawn.Drawer?.renderer?.BodyGraphic;
            if (g != null)
                return g;

            return lifeStage.bodyGraphicData?.Graphic;
        }

        private static Texture ResolvePreviewSilhouetteTexture()
        {
            try
            {
                PawnKindDef muffalo = DefDatabase<PawnKindDef>.GetNamedSilentFail("Muffalo");
                PawnKindLifeStage stage = muffalo?.lifeStages?.LastOrDefault();
                return stage?.bodyGraphicData?.Graphic?.MatEast?.mainTexture;
            }
            catch
            {
                return null;
            }
        }

        private static byte[] ExportUnityTexturePngOnMainThread(Texture2D tex)
        {
            if (tex == null || tex.width <= 0 || tex.height <= 0)
                return null;

            // 1. Waylith 1.7 CPU-direct encode
            try
            {
                byte[] direct = ImageConversion.EncodeToPNG(tex);
                if (direct != null && direct.Length > 0)
                    return direct;
            }
            catch
            {
            }

            // 2. RenderTexture Blit fallback
            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D readable = null;
            try
            {
                rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                readable = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0f, 0f, tex.width, tex.height), 0, 0);
                readable.Apply(false);
                return ImageConversion.EncodeToPNG(readable);
            }
            catch
            {
                return null;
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
        }

        private static byte[] ExportWhiteSilhouettePngOnMainThread(Texture src)
        {
            if (src == null || src.width <= 0 || src.height <= 0)
                return null;

            int srcW = src.width;
            int srcH = src.height;
            Color32[] srcPixels = TryReadPixels32(src, out int readW, out int readH);
            if (srcPixels == null || srcPixels.Length == 0 || readW <= 0 || readH <= 0)
                return null;

            // Cap output resolution to 128px max (matching MainTabWindow_MiniMap.SilhouetteTexture)
            int maxDim = Math.Max(readW, readH);
            int dstW = readW;
            int dstH = readH;
            if (maxDim > 128)
            {
                float scale = 128f / maxDim;
                dstW = Math.Max(1, Mathf.RoundToInt(readW * scale));
                dstH = Math.Max(1, Mathf.RoundToInt(readH * scale));
            }

            Color32[] outPixels = new Color32[dstW * dstH];
            if (dstW == readW && dstH == readH)
            {
                for (int i = 0; i < srcPixels.Length; i++)
                {
                    outPixels[i] = new Color32(255, 255, 255, srcPixels[i].a);
                }
            }
            else
            {
                for (int y = 0; y < dstH; y++)
                {
                    int sy = Math.Min(readH - 1, (int)((y + 0.5f) * readH / dstH));
                    for (int x = 0; x < dstW; x++)
                    {
                        int sx = Math.Min(readW - 1, (int)((x + 0.5f) * readW / dstW));
                        byte a = srcPixels[sy * readW + sx].a;
                        outPixels[y * dstW + x] = new Color32(255, 255, 255, a);
                    }
                }
            }

            Texture2D outTex = null;
            try
            {
                outTex = new Texture2D(dstW, dstH, TextureFormat.RGBA32, false);
                outTex.SetPixels32(outPixels);
                outTex.Apply(false);
                return ImageConversion.EncodeToPNG(outTex);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (outTex != null)
                {
                    try { UnityEngine.Object.Destroy(outTex); } catch { }
                }
            }
        }

        private static Color32[] TryReadPixels32(Texture src, out int width, out int height)
        {
            width = src.width;
            height = src.height;

            // 1. Direct Texture2D CPU path (Waylith 1.7)
            if (src is Texture2D tex2d)
            {
                try
                {
                    Color32[] direct = tex2d.GetPixels32();
                    if (direct != null && direct.Length == tex2d.width * tex2d.height)
                    {
                        width = tex2d.width;
                        height = tex2d.height;
                        return direct;
                    }
                }
                catch
                {
                }
            }

            // 2. RenderTexture Blit fallback
            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D readable = null;
            try
            {
                int size = Math.Min(128, Math.Max(src.width, src.height));
                rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
                RenderTexture.active = rt;
                GL.Clear(true, true, Color.clear);
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                readable = new Texture2D(size, size, TextureFormat.RGBA32, false);
                readable.ReadPixels(new Rect(0f, 0f, size, size), 0, 0);
                readable.Apply(false);
                width = size;
                height = size;
                return readable.GetPixels32();
            }
            catch
            {
                return null;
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
        }
    }
}
