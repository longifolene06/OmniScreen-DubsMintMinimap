// AI 辅助生成
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using RIMAPI.Core;
using RIMAPI.Http;
using Verse;

namespace OmniScreenDubsMintMinimap
{
    /// <summary>
    /// RIMAPI 2.0 扩展路由（自动挂载到 /api/v1/dubs-minimap/*）：
    /// - GET  /api/v1/dubs-minimap/state             实时态势 JSON（精确 camelCase，同时续期副屏活跃租约）
    /// - GET  /api/v1/dubs-minimap/terrain           独立设置的地形底图二进制 PNG + ETag/304
    /// - GET  /api/v1/dubs-minimap/texture           Dubs Mint Minimap / 原版 UI 与标记贴图 PNG + ETag/304
    /// - GET  /api/v1/dubs-minimap/silhouette/image  生物纯白剪影 PNG + ETag/304
    /// - POST /api/v1/dubs-minimap/camera/set        点击/拖拽小地图跳转游戏主相机（可选指定缩放）
    /// - GET  /api/v1/dubs-minimap/asset/{file}      无 OmniScreen 时的独立浏览器静态资源访问（/asset/index.html）
    /// </summary>
    public sealed class DubsMinimapExtension : IRimApiExtension
    {
        private const string AssetRoutePrefix = "/api/v1/dubs-minimap/asset/";

        private static readonly JsonSerializerOptions CamelJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly HashSet<string> AllowedStaticExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".html", ".htm", ".css", ".js", ".mjs", ".json", ".svg", ".png", ".ico"
        };

        public string ExtensionId => "dubs-minimap";
        public string ExtensionName => "OmniScreen Dubs Mint Minimap";
        public string Version => "1.0.0";

        public void RegisterServices(IServiceCollection services)
        {
        }

        public void RegisterEvents(IEventRegistry eventRegistry)
        {
        }

        public void RegisterEndpoints(IExtensionRouter router)
        {
            if (router == null)
                return;

            router.Get("state", HandleGetStateAsync);
            router.Get("terrain", HandleGetTerrainPngAsync);
            router.Get("texture", HandleGetNamedTextureAsync);
            router.Get("silhouette/image", HandleGetSilhouetteImageAsync);
            router.Post("camera/set", HandlePostCameraJumpAsync);

            // Standalone browser access fallback (/api/v1/dubs-minimap/asset/index.html)
            router.Get("asset/{file}", HandleGetUiFileAsync);

            Log.Message("[OmniScreenDubsMintMinimap] 已挂载 RIMAPI 2.0 路由: /api/v1/dubs-minimap/{state,terrain,texture,silhouette/image,camera/set,asset/{file}}");
        }

        private static async Task HandleGetStateAsync(RimApiContext context)
        {
            try
            {
                string locParam = context.Request?.QueryString?["locators"];
                bool includeLocators = string.Equals(locParam, "1", StringComparison.Ordinal) ||
                                       string.Equals(locParam, "true", StringComparison.OrdinalIgnoreCase);

                MinimapStateDto dto = await MinimapMainThreadDispatcher.EnqueueAsync(
                    () => MinimapStateService.BuildStateSnapshotOnMainThread(includeLocators),
                    4000).ConfigureAwait(false);

                await SendJsonAsync(context.Response, dto).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.GatewayTimeout, ex.Message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.InternalServerError, ex.Message).ConfigureAwait(false);
            }
        }

        private static async Task HandleGetTerrainPngAsync(RimApiContext context)
        {
            try
            {
                MinimapStateService.TouchWebUiLease();
                WebTerrainSettings settings = WebTerrainSettings.FromQuery(context.Request?.QueryString);
                TerrainPngResult result = await MinimapTerrainService.GetTerrainPngAsync(settings).ConfigureAwait(false);

                context.Response.Headers.Set("ETag", result.ETag);
                context.Response.Headers.Set("Cache-Control", "no-cache");
                context.Response.Headers.Set("X-Minimap-Terrain-Version", result.Version.ToString());

                if (MatchesIfNoneMatch(context.Request, result.ETag))
                {
                    context.Response.StatusCode = (int)HttpStatusCode.NotModified;
                    context.Response.ContentType = "image/png";
                    await context.Response.SendAsync(Array.Empty<byte>()).ConfigureAwait(false);
                    return;
                }

                context.Response.StatusCode = (int)HttpStatusCode.OK;
                context.Response.ContentType = "image/png";
                await context.Response.SendAsync(result.PngBytes).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.GatewayTimeout, ex.Message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.InternalServerError, ex.Message).ConfigureAwait(false);
            }
        }

        private static async Task HandleGetNamedTextureAsync(RimApiContext context)
        {
            try
            {
                string name = context.Request?.QueryString?["name"];
                CachedPngEntry entry = await MinimapTextureService.GetNamedTexturePngAsync(name).ConfigureAwait(false);
                if (entry == null || entry.PngBytes == null || entry.PngBytes.Length == 0)
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.NotFound, $"Texture not found: {name}").ConfigureAwait(false);
                    return;
                }

                context.Response.Headers.Set("ETag", entry.ETag);
                context.Response.Headers.Set("Cache-Control", "public, max-age=600");

                if (MatchesIfNoneMatch(context.Request, entry.ETag))
                {
                    context.Response.StatusCode = (int)HttpStatusCode.NotModified;
                    context.Response.ContentType = "image/png";
                    await context.Response.SendAsync(Array.Empty<byte>()).ConfigureAwait(false);
                    return;
                }

                context.Response.StatusCode = (int)HttpStatusCode.OK;
                context.Response.ContentType = "image/png";
                await context.Response.SendAsync(entry.PngBytes).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.GatewayTimeout, ex.Message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.InternalServerError, ex.Message).ConfigureAwait(false);
            }
        }

        private static async Task HandleGetSilhouetteImageAsync(RimApiContext context)
        {
            try
            {
                string key = context.Request?.QueryString?["key"];
                CachedPngEntry entry = await MinimapTextureService.GetSilhouettePngAsync(key).ConfigureAwait(false);
                if (entry == null || entry.PngBytes == null || entry.PngBytes.Length == 0)
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.NotFound, $"Silhouette not found: {key}").ConfigureAwait(false);
                    return;
                }

                context.Response.Headers.Set("ETag", entry.ETag);
                context.Response.Headers.Set("Cache-Control", "public, max-age=600");

                if (MatchesIfNoneMatch(context.Request, entry.ETag))
                {
                    context.Response.StatusCode = (int)HttpStatusCode.NotModified;
                    context.Response.ContentType = "image/png";
                    await context.Response.SendAsync(Array.Empty<byte>()).ConfigureAwait(false);
                    return;
                }

                context.Response.StatusCode = (int)HttpStatusCode.OK;
                context.Response.ContentType = "image/png";
                await context.Response.SendAsync(entry.PngBytes).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.GatewayTimeout, ex.Message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.InternalServerError, ex.Message).ConfigureAwait(false);
            }
        }

        private static async Task HandlePostCameraJumpAsync(RimApiContext context)
        {
            try
            {
                if (context.Request == null || !context.Request.HasEntityBody)
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.BadRequest, "Missing JSON body.").ConfigureAwait(false);
                    return;
                }

                byte[] bodyBytes = await context.Request.ReadBodyBytesAsync().ConfigureAwait(false);
                if (bodyBytes == null || bodyBytes.Length == 0)
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.BadRequest, "Empty JSON body.").ConfigureAwait(false);
                    return;
                }

                float x = 0f;
                float z = 0f;
                bool hasX = false;
                bool hasZ = false;
                float? rootSize = null;
                bool dragging = false;

                string bodyText = Encoding.UTF8.GetString(bodyBytes);
                using (JsonDocument doc = JsonDocument.Parse(bodyText))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        await SendErrorJsonAsync(context.Response, HttpStatusCode.BadRequest, "JSON body must be an object.").ConfigureAwait(false);
                        return;
                    }

                    if (doc.RootElement.TryGetProperty("x", out JsonElement xElem) && xElem.TryGetSingle(out float xVal))
                    {
                        x = xVal;
                        hasX = true;
                    }
                    if (doc.RootElement.TryGetProperty("z", out JsonElement zElem) && zElem.TryGetSingle(out float zVal))
                    {
                        z = zVal;
                        hasZ = true;
                    }
                    if (doc.RootElement.TryGetProperty("rootSize", out JsonElement rsElem) && rsElem.TryGetSingle(out float rsVal))
                    {
                        rootSize = rsVal;
                    }
                    if (doc.RootElement.TryGetProperty("drag", out JsonElement dragElem) && dragElem.ValueKind == JsonValueKind.True)
                    {
                        dragging = true;
                    }
                }

                if (!hasX || !hasZ || float.IsNaN(x) || float.IsNaN(z) || float.IsInfinity(x) || float.IsInfinity(z))
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.BadRequest, "Missing or invalid numeric x/z coordinates.").ConfigureAwait(false);
                    return;
                }

                CameraJumpResultDto res = await MinimapMainThreadDispatcher.EnqueueAsync(
                    () => MinimapStateService.JumpCameraOnMainThread(x, z, rootSize, dragging),
                    3000).ConfigureAwait(false);

                await SendJsonAsync(context.Response, res).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.BadRequest, $"Invalid JSON: {ex.Message}").ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.GatewayTimeout, ex.Message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.InternalServerError, ex.Message).ConfigureAwait(false);
            }
        }

        private static Task HandleGetUiFileAsync(RimApiContext context)
        {
            string absPath = context?.Request?.Url?.AbsolutePath ?? string.Empty;
            string decoded = Uri.UnescapeDataString(absPath);
            if (!decoded.StartsWith(AssetRoutePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return SendErrorJsonAsync(context.Response, HttpStatusCode.NotFound, "Not found.");
            }

            string fileName = decoded.Substring(AssetRoutePrefix.Length).Trim('/');
            if (string.IsNullOrEmpty(fileName) ||
                fileName.Contains("..") ||
                fileName.IndexOf('/') >= 0 ||
                fileName.IndexOf('\\') >= 0 ||
                fileName.IndexOf(':') >= 0)
            {
                return SendErrorJsonAsync(context.Response, HttpStatusCode.NotFound, "Invalid file path.");
            }

            return ServeUiFileAsync(context, fileName);
        }

        private static async Task ServeUiFileAsync(RimApiContext context, string fileName)
        {
            try
            {
                string uiDir = OmniScreenDubsMintMinimapMod.ResolveWebUiDir();
                if (string.IsNullOrEmpty(uiDir))
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.NotFound, "WebUI folder not found.").ConfigureAwait(false);
                    return;
                }

                string ext = Path.GetExtension(fileName);
                if (string.IsNullOrEmpty(ext) || !AllowedStaticExts.Contains(ext))
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.NotFound, "Unsupported file type.").ConfigureAwait(false);
                    return;
                }

                string fullRoot = Path.GetFullPath(uiDir);
                if (!fullRoot.EndsWith(Path.DirectorySeparatorChar.ToString()))
                    fullRoot += Path.DirectorySeparatorChar;

                string fullPath = Path.GetFullPath(Path.Combine(fullRoot, fileName));
                if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                {
                    await SendErrorJsonAsync(context.Response, HttpStatusCode.NotFound, $"File not found: {fileName}").ConfigureAwait(false);
                    return;
                }

                byte[] content = await File.ReadAllBytesAsync(fullPath).ConfigureAwait(false);
                string etag = PngEncoder.ComputeETag(content);
                context.Response.Headers.Set("ETag", etag);
                context.Response.Headers.Set("Cache-Control", "no-cache");

                if (MatchesIfNoneMatch(context.Request, etag))
                {
                    context.Response.StatusCode = (int)HttpStatusCode.NotModified;
                    context.Response.ContentType = ResolveContentType(ext);
                    await context.Response.SendAsync(Array.Empty<byte>()).ConfigureAwait(false);
                    return;
                }

                context.Response.StatusCode = (int)HttpStatusCode.OK;
                context.Response.ContentType = ResolveContentType(ext);
                await context.Response.SendAsync(content).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await SendErrorJsonAsync(context.Response, HttpStatusCode.InternalServerError, ex.Message).ConfigureAwait(false);
            }
        }

        private static Task SendJsonAsync(RimApiResponse response, object payload, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            string json = JsonSerializer.Serialize(payload, CamelJsonOptions);
            return ResponseBuilder.SendRawJson(response, json, statusCode);
        }

        private static Task SendErrorJsonAsync(RimApiResponse response, HttpStatusCode statusCode, string message)
        {
            return SendJsonAsync(response, new { error = message }, statusCode);
        }

        private static bool MatchesIfNoneMatch(RimApiRequest request, string etag)
        {
            string header = request?.Headers?["If-None-Match"];
            if (string.IsNullOrWhiteSpace(header) || string.IsNullOrWhiteSpace(etag))
                return false;

            string trimmed = header.Trim();
            if (trimmed == "*")
                return true;

            string[] parts = trimmed.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string cand = parts[i].Trim();
                if (cand.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
                    cand = cand.Substring(2).Trim();

                if (string.Equals(cand, etag, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string ResolveContentType(string ext)
        {
            switch (ext?.ToLowerInvariant())
            {
                case ".html":
                case ".htm":
                    return "text/html; charset=utf-8";
                case ".css":
                    return "text/css; charset=utf-8";
                case ".js":
                case ".mjs":
                    return "application/javascript; charset=utf-8";
                case ".json":
                    return "application/json; charset=utf-8";
                case ".svg":
                    return "image/svg+xml";
                case ".png":
                    return "image/png";
                case ".ico":
                    return "image/x-icon";
                default:
                    return "application/octet-stream";
            }
        }
    }
}
