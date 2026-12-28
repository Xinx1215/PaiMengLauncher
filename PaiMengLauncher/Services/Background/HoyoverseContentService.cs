/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using System.Text.Json;
using PaiMengLauncher.Constants;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Models;

namespace PaiMengLauncher.Services.Background
{
    public interface IHoyoverseContentService
    {
        Task<ContentInfo> GetGameContentAsync(ServerType server);
    }

    public class HoyoverseContentService : IHoyoverseContentService
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        static HoyoverseContentService()
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            DebugLog.Info("HoyoverseContentService", "HoyoverseContentService: HttpClient initialized");
        }

        private static string GetApiLanguage()
        {
            var culture = ResourceExtensions.CurrentCulture;
            return string.IsNullOrEmpty(culture) ? "zh-cn" : culture.ToLowerInvariant();
        }


        public async Task<ContentInfo> GetGameContentAsync(ServerType server)
        {
            try
            {
                DebugLog.Info("HoyoverseContentService",
                    $"HoyoverseContentService: Requesting announcement content for {server}");

                var apiUrl = server switch
                {
                    ServerType.CN => ApiEndpoints.ContentCnApi,
                    ServerType.OS =>
                        ApiEndpoints.ContentOsApi.Replace("language=zh-cn", $"language={GetApiLanguage()}"),
                    _ => ApiEndpoints.ContentCnApi
                };

                var response = await _httpClient.GetStringAsync(apiUrl);
                DebugLog.Info("HoyoverseContentService", $"HoyoverseContentService: Response length {response.Length}");

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = false,
                    ReadCommentHandling = JsonCommentHandling.Skip
                };

                var result = JsonSerializer.Deserialize<HoyoverseContentResponse>(response, options);

                if (result?.Retcode != 0)
                {
                    DebugLog.Info("HoyoverseContentService",
                        $"HoyoverseContentService: API error code {result?.Retcode}");
                    return LoadBundledContent();
                }

                var content = result?.Data?.Content;
                if (content?.Banners == null || content.Banners.Length == 0)
                {
                    return LoadBundledContent();
                }
                return content;
            }
            catch (Exception ex)
            {
                DebugLog.Info("HoyoverseContentService",
                    $"HoyoverseContentService: Request failed - {ex.GetType().Name}: {ex.Message}");
                return LoadBundledContent();
            }
        }

        // The launcher stays useful on networks where the official endpoints are slow or blocked:
        // show a bundled snapshot of the official feed instead of an empty home page.
        private static ContentInfo? LoadBundledContent()
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Official", "content.json");
                if (!File.Exists(path))
                {
                    DebugLog.Info("HoyoverseContentService", "Bundled official content is missing");
                    return null;
                }

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = false,
                    ReadCommentHandling = JsonCommentHandling.Skip
                };
                var response = JsonSerializer.Deserialize<HoyoverseContentResponse>(
                    File.ReadAllText(path), options);
                var content = response?.Data?.Content;
                if (content == null)
                {
                    return null;
                }

                if (content.Banners != null)
                {
                    for (var i = 0; i < content.Banners.Length; i++)
                    {
                        if (content.Banners[i]?.Image != null)
                        {
                            content.Banners[i].Image.Url =
                                $"ms-appx:///Assets/Official/banner-{i + 1}.png";
                        }
                    }
                }

                DebugLog.Info("HoyoverseContentService",
                    $"Serving bundled official snapshot: {content.Banners?.Length ?? 0} banners, {content.Posts?.Length ?? 0} posts");
                return content;
            }
            catch (Exception ex)
            {
                DebugLog.Info("HoyoverseContentService",
                    $"Bundled official content failed to load - {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }
    }
}
