using Microsoft.Extensions.Logging;
using Parser.Models;
using PuppeteerSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Parser.Services
{
    public class AutoSiteParser : ICarParser
    {
        private readonly SiteConfiguration _config;
        private readonly IProxyManager _proxyManager;
        private readonly ICaptchaSolver _captchaSolver;
        private readonly ILogger<AutoSiteParser> _logger;
        private static bool _isBrowserDownloaded = false;

        public string SourceName => _config.Name;

        public AutoSiteParser(SiteConfiguration config, IProxyManager proxyManager, ICaptchaSolver captchaSolver, ILogger<AutoSiteParser> logger)
        {
            _config = config;
            _proxyManager = proxyManager;
            _captchaSolver = captchaSolver;
            _logger = logger;
        }

        public async Task<List<CarListing>> SearchAsync(Search criteria, CancellationToken cancellationToken = default)
        {
            var results = new List<CarListing>();
            var searchUrl = BuildSearchUrl(criteria);
            _logger.LogInformation("[{Site}] URL: {Url}", SourceName, searchUrl);

            var proxy = _proxyManager.GetRandomProxy();
            bool hasProxy = proxy != null && !string.IsNullOrEmpty(proxy.Address);
            int attempts = hasProxy ? 2 : 1;

            for (int attempt = 0; attempt < attempts; attempt++)
            {
                bool useProxy = attempt == 0 && hasProxy;
                IBrowser browser = null;
                try
                {
                    if (!_isBrowserDownloaded)
                    {
                        var fetcher = new BrowserFetcher();
                        await fetcher.DownloadAsync();
                        _isBrowserDownloaded = true;
                    }

                    var args = new List<string>
                    {
                        "--no-sandbox",
                        "--disable-setuid-sandbox",
                        "--disable-blink-features=AutomationControlled",
                        "--lang=ru-RU"
                    };
                    if (useProxy) args.Add("--proxy-server=http://" + proxy.Address);

                    browser = await Puppeteer.LaunchAsync(new LaunchOptions
                    {
                        Headless = true,
                        Args = args.ToArray()
                    });

                    using (var page = await browser.NewPageAsync())
                    {
                        if (useProxy && !string.IsNullOrEmpty(proxy.Username))
                        {
                            await page.AuthenticateAsync(new Credentials { Username = proxy.Username, Password = proxy.Password });
                        }

                        await page.SetUserAgentAsync("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                        try
                        {
                            await page.SetExtraHttpHeadersAsync(new Dictionary<string, string>
                            {
                                { "Accept-Language", "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7" }
                            });
                        }
                        catch { }

                        try
                        {
                            await page.GoToAsync(searchUrl, new NavigationOptions
                            {
                                WaitUntil = new[] { WaitUntilNavigation.Networkidle2 },
                                Timeout = 30000
                            });
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[{Site}] Таймаут навигации, продолжаем...", SourceName);
                        }

                        await Task.Delay(2000, cancellationToken);

                        bool captchaOk = await _captchaSolver.SolveCaptchaAsync(page, cancellationToken);
                        if (!captchaOk)
                        {
                            _logger.LogError("[{Site}] Не удалось решить капчу.", SourceName);
                            await SaveDebugAsync(page, SourceName + "_captcha");
                            if (useProxy) { _proxyManager.ReportBadProxy(proxy); continue; }
                            return results;
                        }

                        bool selectorFound = false;
                        try
                        {
                            await page.WaitForSelectorAsync(_config.ItemSelector, new WaitForSelectorOptions { Timeout = 15000 });
                            selectorFound = true;
                        }
                        catch
                        {
                            _logger.LogWarning("[{Site}] Карточки не найдены по селектору: {Sel}", SourceName, _config.ItemSelector);
                        }

                        if (!selectorFound)
                        {
                            await SaveDebugAsync(page, SourceName + "_nocard");
                            if (useProxy) { _proxyManager.ReportBadProxy(proxy); continue; }
                            return results;
                        }

                        var extractedData = await page.EvaluateFunctionAsync<List<dynamic>>(ExtractScript, new
                        {
                            item = _config.ItemSelector,
                            title = _config.TitleSelector,
                            price = _config.PriceSelector,
                            url = _config.UrlSelector,
                            mileage = _config.MileageSelector
                        });

                        foreach (var item in extractedData)
                        {
                            string title = Convert.ToString(item.Title) ?? "";
                            if (string.IsNullOrEmpty(title)) continue;

                            string priceString = Convert.ToString(item.Price) ?? "";
                            string url = Convert.ToString(item.Url) ?? "";
                            string mileageStr = Convert.ToString(item.MileageText) ?? "";
                            string paramsText = Convert.ToString(item.ParamsText) ?? "";

                            decimal price = 0;
                            string cleanPrice = new string(priceString.Where(char.IsDigit).ToArray());
                            decimal.TryParse(cleanPrice, out price);

                            string[] parts = title.Split(',');
                            string fullName = parts[0].Trim();
                            int firstSpace = fullName.IndexOf(' ');
                            string brand = firstSpace > 0 ? fullName.Substring(0, firstSpace) : fullName;
                            string model = firstSpace > 0 ? fullName.Substring(firstSpace + 1).Trim() : "N/A";

                            int year = 0;
                            if (parts.Length > 1)
                            {
                                string yStr = new string(parts[1].Where(char.IsDigit).ToArray());
                                int.TryParse(yStr, out year);
                            }
                            if (year < 1980 || year > 2030)
                            {
                                var m = Regex.Match(title, @"\b(19\d{2}|20\d{2})\b");
                                if (m.Success) int.TryParse(m.Value, out year);
                            }

                            int mileage = 0;
                            if (!string.IsNullOrEmpty(mileageStr))
                            {
                                string d = new string(mileageStr.Where(char.IsDigit).ToArray());
                                int.TryParse(d, out mileage);
                            }

                            string trans = "";
                            string lower = (title + " " + paramsText).ToLower();
                            if (lower.Contains("автомат") || lower.Contains("акпп") || lower.Contains("вариатор") || lower.Contains(" at ") || lower.Contains("at,"))
                                trans = "Автомат";
                            else if (lower.Contains("механик") || lower.Contains("мкпп") || lower.Contains(" mt ") || lower.Contains("mt,"))
                                trans = "Механика";

                            if (!string.IsNullOrEmpty(url) && !url.StartsWith("http"))
                            {
                                try { url = new Uri(new Uri(_config.BaseUrl), url).ToString(); } catch { }
                            }

                            results.Add(new CarListing
                            {
                                Source = SourceName,
                                Brand = brand,
                                Model = model,
                                Year = year,
                                Price = price,
                                Mileage = mileage,
                                Url = url,
                                Transmission = trans
                            });
                        }

                        if (results.Count > 0) break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[{Site}] Ошибка парсинга", SourceName);
                    if (useProxy) { _proxyManager.ReportBadProxy(proxy); continue; }
                }
                finally
                {
                    if (browser != null)
                    {
                        try { await browser.CloseAsync(); } catch { }
                    }
                }
            }

            _logger.LogInformation("[{Site}] Найдено {Count} авто.", SourceName, results.Count);
            return results;
        }

        private string BuildSearchUrl(Search criteria)
        {
            string brand = Uri.EscapeDataString(criteria.Brand ?? "");
            string url = string.Format(_config.SearchUrlTemplate, brand);
            var sb = new StringBuilder(url);
            char sep = url.Contains("?") ? '&' : '?';

            Action<string, object> add = (key, val) =>
            {
                sb.Append(sep).Append(key).Append('=').Append(val);
                sep = '&';
            };

            if (_config.Name == "Avito")
            {
                if (criteria.MinPrice.HasValue) add("pmin", criteria.MinPrice.Value);
                if (criteria.MaxPrice.HasValue) add("pmax", criteria.MaxPrice.Value);
                if (criteria.MinYear.HasValue) add("year_from", criteria.MinYear.Value);
                if (criteria.MaxYear.HasValue) add("year_to", criteria.MaxYear.Value);
                if (criteria.MaxMileage.HasValue) add("mileage_max", criteria.MaxMileage.Value);
                if (criteria.Transmission == "Автомат") add("transmission", "2");
                else if (criteria.Transmission == "Механика") add("transmission", "1");
            }
            else if (_config.Name == "Drom.ru")
            {
                if (criteria.MinPrice.HasValue) add("minprice", criteria.MinPrice.Value);
                if (criteria.MaxPrice.HasValue) add("maxprice", criteria.MaxPrice.Value);
                if (criteria.MinYear.HasValue) add("minyear", criteria.MinYear.Value);
                if (criteria.MaxYear.HasValue) add("maxyear", criteria.MaxYear.Value);
                if (criteria.MaxMileage.HasValue) add("maxmileage", criteria.MaxMileage.Value);
            }
            else if (_config.Name == "Auto.ru")
            {
                if (criteria.MinPrice.HasValue) add("price_min", criteria.MinPrice.Value);
                if (criteria.MaxPrice.HasValue) add("price_max", criteria.MaxPrice.Value);
                if (criteria.MinYear.HasValue) add("year_from", criteria.MinYear.Value);
                if (criteria.MaxYear.HasValue) add("year_to", criteria.MaxYear.Value);
                if (criteria.MaxMileage.HasValue) add("mileage_to", criteria.MaxMileage.Value);
            }
            return sb.ToString();
        }

        private async Task SaveDebugAsync(IPage page, string prefix)
        {
            try
            {
                string ts = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string html = await page.GetContentAsync();
                File.WriteAllText("debug_" + prefix + "_" + ts + ".html", html);
                await page.ScreenshotAsync("debug_" + prefix + "_" + ts + ".png");
                _logger.LogWarning("Сохранены отладочные файлы debug_{Prefix}_{Ts}.html/png", prefix, ts);
            }
            catch (Exception ex) { _logger.LogError(ex, "Не удалось сохранить debug"); }
        }

        private const string ExtractScript = @"
(selectors) => {
    const items = Array.from(document.querySelectorAll(selectors.item));
    return items.map(item => {
        const titleEl = item.querySelector(selectors.title);
        const priceEl = item.querySelector(selectors.price);
        const urlEl = item.querySelector(selectors.url);
        let mileageEl = null;
        if (selectors.mileage) {
            try { mileageEl = item.querySelector(selectors.mileage); } catch (e) {}
        }
        let mileageText = mileageEl ? mileageEl.innerText : '';
        if (!mileageText) {
            const m = item.innerText.match(/(\d[\d\s]*)\s*км/);
            if (m) mileageText = m[0];
        }
        const paramsEl = item.querySelector('[data-marker=""item-specific-params""]');
        const paramsText = paramsEl ? paramsEl.innerText : item.innerText;
        return {
            Title: titleEl ? titleEl.innerText.trim() : '',
            Price: priceEl ? (priceEl.getAttribute('content') || priceEl.innerText || '') : '',
            Url: urlEl ? urlEl.href : '',
            MileageText: mileageText,
            ParamsText: paramsText
        };
    });
}";
    }
}