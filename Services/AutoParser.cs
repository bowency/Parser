using HtmlAgilityPack;
using Microsoft.Extensions.Logging;
using Parser.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net; // ОБЯЗАТЕЛЬНО: нужно для WebProxy
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Parser.Services
{
    public class AutoParser : ICarParser
    {
        private readonly IProxyManager _proxyManager;
        private readonly ILogger<AutoParser> _logger;

        private const string ItemNodeXPath = "//div[@data-marker='item']";
        private const string TitleNodeXPath = ".//a[@data-marker='item-title']";
        private const string PriceNodeXPath = ".//meta[@itemprop='price']";
        private const string UrlNodeXPath = ".//a[@data-marker='item-title']";

        public string SourceName => "Avito (HTTP)";

        public AutoParser(IProxyManager proxyManager, ILogger<AutoParser> logger)
        {
            _proxyManager = proxyManager;
            _logger = logger;
        }

        public async Task<List<CarListing>> SearchAsync(Search criteria, CancellationToken cancellationToken = default)
        {
            var results = new List<CarListing>();

            var searchUrl = $"https://www.avito.ru/rossiya/avtomobili?q={Uri.EscapeDataString(criteria.Brand)}";

            if (criteria.MinPrice.HasValue || criteria.MaxPrice.HasValue)
            {
                var min = criteria.MinPrice ?? 0;
                var max = criteria.MaxPrice ?? 999999999;
                searchUrl += $"&pmin={min}&pmax={max}";
            }

            _logger.LogInformation("Отправка запроса на URL: {Url}", searchUrl);

            // Получаем наш объект ProxyInfo
            var proxyInfo = _proxyManager.GetRandomProxy();

            using (var handler = new HttpClientHandler())
            {
                if (proxyInfo != null)
                {
                    var webProxy = new WebProxy(proxyInfo.Address);

                    // Если у прокси есть логин и пароль, передаем их
                    if (!string.IsNullOrEmpty(proxyInfo.Username))
                    {
                        webProxy.Credentials = new NetworkCredential(proxyInfo.Username, proxyInfo.Password);
                    }

                    handler.Proxy = webProxy;
                    handler.UseProxy = true;
                    _logger.LogInformation("Используется прокси для запроса.");
                }
                else
                {
                    _logger.LogWarning("Рабочий прокси не найден. Прямое подключение.");
                }

                using (var client = new HttpClient(handler))
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/91.0.4472.124 Safari/537.36");
                    client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
                    client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.8,en-US;q=0.5,en;q=0.3");

                    try
                    {
                        var response = await client.GetAsync(searchUrl, cancellationToken);

                        if (!response.IsSuccessStatusCode)
                        {
                            _logger.LogError("Сайт вернул ошибку: {StatusCode}", response.StatusCode);
                            return results;
                        }

                        var htmlContent = await response.Content.ReadAsStringAsync();

                        var doc = new HtmlDocument { OptionFixNestedTags = true };
                        doc.LoadHtml(htmlContent);

                        var itemNodes = doc.DocumentNode.SelectNodes(ItemNodeXPath);

                        if (itemNodes == null)
                        {
                            _logger.LogWarning("Не удалось найти карточки. Возможно, сработала защита (капча) или изменилась верстка.");
                            return results;
                        }

                        foreach (var itemNode in itemNodes)
                        {
                            try
                            {
                                var titleNode = itemNode.SelectSingleNode(TitleNodeXPath);
                                var priceNode = itemNode.SelectSingleNode(PriceNodeXPath);
                                var urlNode = itemNode.SelectSingleNode(UrlNodeXPath);

                                if (titleNode == null || priceNode == null || urlNode == null) continue;

                                var priceText = priceNode.GetAttributeValue("content", "0");

                                decimal price = 0;
                                decimal.TryParse(priceText, out price);

                                var title = titleNode.InnerText.Trim();
                                var parts = title.Split(',');

                                string fullCarName = parts[0].Trim();
                                int firstSpaceIndex = fullCarName.IndexOf(' ');
                                string brand = firstSpaceIndex > 0 ? fullCarName.Substring(0, firstSpaceIndex) : fullCarName;
                                string model = firstSpaceIndex > 0 ? fullCarName.Substring(firstSpaceIndex + 1).Trim() : "N/A";

                                int year = 0;
                                if (parts.Length > 1)
                                {
                                    int.TryParse(parts[1].Trim(), out year);
                                }

                                var car = new CarListing
                                {
                                    Source = SourceName,
                                    Brand = brand,
                                    Model = model,
                                    Price = price,
                                    Year = year,
                                    Url = urlNode.GetAttributeValue("href", "")
                                };

                                if (!car.Url.StartsWith("http"))
                                {
                                    car.Url = "https://www.avito.ru" + car.Url;
                                }

                                results.Add(car);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Ошибка при парсинге одной карточки.");
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        _logger.LogWarning("Запрос был отменен.");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Критическая ошибка во время HTTP-запроса.");
                    }
                }
            }

            _logger.LogInformation("Парсинг завершен. Найдено {Count} автомобилей.", results.Count);
            return results;
        }
    }
}