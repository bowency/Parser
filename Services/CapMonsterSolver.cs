using Microsoft.Extensions.Logging;
using PuppeteerSharp;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Parser.Services
{
    public class CapMonsterSolver : ICaptchaSolver
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<CapMonsterSolver> _logger;
        private readonly string _apiKey;

        // По документации CapMonster Cloud
        private const string ApiBaseUrl = "https://api.capmonster.cloud";

        private class CaptchaInfo
        {
            public string Type { get; set; } = string.Empty;
            public string SiteKey { get; set; } = string.Empty;
        }

        public CapMonsterSolver(string apiKey, ILogger<CapMonsterSolver> logger)
        {
            _apiKey = apiKey ?? string.Empty;
            _logger = logger;
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        }

        public async Task<bool> SolveCaptchaAsync(IPage page, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                _logger.LogError("API-ключ CapMonster не задан!");
                return false;
            }

            for (int attempt = 0; attempt < 2; attempt++)
            {
                await Task.Delay(2000, cancellationToken);
                var info = await DetectCaptchaAsync(page);
                if (info == null)
                {
                    _logger.LogInformation("Капча не обнаружена.");
                    return true;
                }

                _logger.LogWarning("Обнаружена капча: {Type}, sitekey={SiteKey}", info.Type, info.SiteKey);
                if (string.IsNullOrEmpty(info.SiteKey))
                {
                    _logger.LogError("Не удалось определить sitekey капчи.");
                    return false;
                }

                string taskType;
                if (info.Type == "Yandex")
                    taskType = "YandexSmartCaptchaTaskProxyless";
                else if (info.Type == "Turnstile")
                    taskType = "TurnstileTaskProxyless";
                else if (info.Type == "RecaptchaV2")
                    taskType = "RecaptchaV2TaskProxyless";
                else
                {
                    _logger.LogError("Неизвестный тип капчи: {Type}", info.Type);
                    return false;
                }

                int? taskId = await CreateTaskAsync(taskType, page.Url, info.SiteKey, cancellationToken);
                if (!taskId.HasValue)
                    return false;

                string token = await GetTaskResultAsync(taskId.Value, cancellationToken);
                if (string.IsNullOrEmpty(token))
                    return false;

                await InjectTokenAsync(page, token);
                await Task.Delay(3000, cancellationToken);

                try
                {
                    await page.WaitForNavigationAsync(new NavigationOptions { Timeout = 10000 });
                }
                catch
                {
                    // Навигация могла не произойти, если капча решается без перезагрузки
                }

                var after = await DetectCaptchaAsync(page);
                if (after == null)
                {
                    _logger.LogInformation("Капча успешно решена.");
                    return true;
                }

                _logger.LogWarning("Капча всё ещё на странице, пробуем ещё раз...");
            }

            return false;
        }

        private async Task<CaptchaInfo?> DetectCaptchaAsync(IPage page)
        {
            var frames = page.Frames;
            if (frames != null)
            {
                foreach (var frame in frames)
                {
                    string url = frame.Url ?? string.Empty;

                    if (url.Contains("smartcaptcha.yandexcloud.net") || url.Contains("captcha.yandexcloud.net"))
                    {
                        return new CaptchaInfo
                        {
                            Type = "Yandex",
                            SiteKey = GetQueryParam(url, "sitekey")
                        };
                    }

                    if (url.Contains("challenges.cloudflare.com"))
                    {
                        return new CaptchaInfo
                        {
                            Type = "Turnstile",
                            SiteKey = GetQueryParam(url, "sitekey")
                        };
                    }

                    if (url.Contains("google.com/recaptcha"))
                    {
                        return new CaptchaInfo
                        {
                            Type = "RecaptchaV2",
                            SiteKey = GetQueryParam(url, "k")
                        };
                    }
                }
            }

            try
            {
                var domInfo = await page.EvaluateFunctionAsync<Dictionary<string, object>?>(@"
                    () => {
                        const y = document.querySelector('[data-sitekey]');
                        if (y) return { type: 'Yandex', sitekey: y.getAttribute('data-sitekey') };
                        const t = document.querySelector('.cf-turnstile');
                        if (t) return { type: 'Turnstile', sitekey: t.getAttribute('data-sitekey') };
                        const r = document.querySelector('.g-recaptcha');
                        if (r) return { type: 'RecaptchaV2', sitekey: r.getAttribute('data-sitekey') };
                        return null;
                    }");

                if (domInfo != null && domInfo.ContainsKey("type"))
                {
                    return new CaptchaInfo
                    {
                        Type = Convert.ToString(domInfo["type"]) ?? string.Empty,
                        SiteKey = domInfo.ContainsKey("sitekey")
                            ? Convert.ToString(domInfo["sitekey"]) ?? string.Empty
                            : string.Empty
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ошибка при DOM-детекте капчи");
            }

            return null;
        }

        private string GetQueryParam(string url, string key)
        {
            try
            {
                var uri = new Uri(url);
                var query = uri.Query;
                if (string.IsNullOrEmpty(query))
                    return string.Empty;

                var pairs = query.TrimStart('?').Split('&');
                foreach (var pair in pairs)
                {
                    var kv = pair.Split('=');
                    if (kv.Length == 2 &&
                        Uri.UnescapeDataString(kv[0]).Equals(key, StringComparison.OrdinalIgnoreCase))
                    {
                        return Uri.UnescapeDataString(kv[1]);
                    }
                }
            }
            catch
            {
                // ignored
            }

            return string.Empty;
        }

        private async Task<int?> CreateTaskAsync(string taskType, string pageUrl, string siteKey, CancellationToken ct)
        {
            var task = new Dictionary<string, object>
            {
                { "type", taskType },
                { "websiteURL", pageUrl },
                { "websiteKey", siteKey }
            };

            var payload = new Dictionary<string, object>
            {
                { "clientKey", _apiKey },
                { "task", task }
            };

            string json = JsonSerializer.Serialize(payload);

            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                {
                    var response = await _httpClient.PostAsync(ApiBaseUrl + "/createTask", content, ct);
                    var responseString = await response.Content.ReadAsStringAsync();

                    using (var doc = JsonDocument.Parse(responseString))
                    {
                        var root = doc.RootElement;

                        if (root.TryGetProperty("errorId", out JsonElement errorIdProp) &&
                            errorIdProp.TryGetInt32(out int errorId) &&
                            errorId != 0)
                        {
                            string desc = root.TryGetProperty("errorDescription", out JsonElement d) &&
                                          d.ValueKind == JsonValueKind.String
                                ? d.GetString() ?? "unknown"
                                : "unknown";

                            _logger.LogError("CapMonster createTask error: {Desc}", desc);
                            return null;
                        }

                        if (root.TryGetProperty("taskId", out JsonElement taskIdProp) &&
                            taskIdProp.TryGetInt32(out int taskId))
                        {
                            _logger.LogInformation("CapMonster задача создана, taskId={TaskId}", taskId);
                            return taskId;
                        }

                        _logger.LogError("CapMonster createTask: в ответе нет taskId. Ответ: {Response}", responseString);
                        return null;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка сети при CreateTaskAsync");
                return null;
            }
        }

        private async Task<string> GetTaskResultAsync(int taskId, CancellationToken ct)
        {
            var payload = new Dictionary<string, object>
            {
                { "clientKey", _apiKey },
                { "taskId", taskId }
            };

            string json = JsonSerializer.Serialize(payload);

            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(2000, ct);

                try
                {
                    using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                    {
                        var response = await _httpClient.PostAsync(ApiBaseUrl + "/getTaskResult", content, ct);
                        var responseString = await response.Content.ReadAsStringAsync();

                        using (var doc = JsonDocument.Parse(responseString))
                        {
                            var root = doc.RootElement;

                            if (root.TryGetProperty("errorId", out JsonElement errorIdProp) &&
                                errorIdProp.TryGetInt32(out int errorId) &&
                                errorId != 0)
                            {
                                string desc = root.TryGetProperty("errorDescription", out JsonElement d) &&
                                              d.ValueKind == JsonValueKind.String
                                    ? d.GetString() ?? "unknown"
                                    : "unknown";

                                _logger.LogError("CapMonster getTaskResult error: {Desc}", desc);
                                return string.Empty;
                            }

                            if (root.TryGetProperty("status", out JsonElement statusProp) &&
                                statusProp.ValueKind == JsonValueKind.String &&
                                statusProp.GetString() == "ready")
                            {
                                if (root.TryGetProperty("solution", out JsonElement sol))
                                {
                                    // 1) Yandex SmartCaptcha / Turnstile / HCaptcha -> "token"
                                    if (sol.TryGetProperty("token", out JsonElement tokenProp) &&
                                        tokenProp.ValueKind == JsonValueKind.String)
                                    {
                                        return tokenProp.GetString() ?? string.Empty;
                                    }

                                    // 2) reCAPTCHA v2/v3 -> "gRecaptchaResponse"
                                    if (sol.TryGetProperty("gRecaptchaResponse", out JsonElement gr) &&
                                        gr.ValueKind == JsonValueKind.String)
                                    {
                                        return gr.GetString() ?? string.Empty;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Ошибка при опросе GetTaskResultAsync (попытка {Attempt})", i + 1);
                }
            }

            _logger.LogError("Таймаут ожидания решения капчи.");
            return string.Empty;
        }

        private async Task InjectTokenAsync(IPage page, string token)
        {
            await page.EvaluateFunctionAsync(@"
                (args) => {
                    const token = args.token;
                    const names = ['smart-token', 'cf-turnstile-response', 'g-recaptcha-response'];

                    for (let i = 0; i < names.length; i++) {
                        const els = document.getElementsByName(names[i]);
                        for (let j = 0; j < els.length; j++) {
                            els[j].value = token;
                            els[j].dispatchEvent(new Event('input', { bubbles: true }));
                            els[j].dispatchEvent(new Event('change', { bubbles: true }));
                        }
                    }

                    const btn = document.querySelector('button[type=submit]');
                    if (btn) btn.click();
                }", new { token });
        }
    }
}