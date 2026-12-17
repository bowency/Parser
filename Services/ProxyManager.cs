using Microsoft.Extensions.Logging;
using Parser.Models;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Parser.Services
{
    public class ProxyManager : IProxyManager
    {
        private readonly ConcurrentQueue<ProxyInfo> _workingProxies = new ConcurrentQueue<ProxyInfo>();
        private readonly ILogger<ProxyManager> _logger;
        private readonly HttpClient _httpClient;
        private const string ProxyListUrl = "https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/http.txt";
        private const string CheckUrl = "http://api.ipify.org?format=json";

        public ProxyManager(ILogger<ProxyManager> logger)
        {
            _logger = logger;
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        }

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Загрузка прокси...");
            try
            {
                var response = await _httpClient.GetAsync(ProxyListUrl, cancellationToken);
                response.EnsureSuccessStatusCode();
                var proxyListText = await response.Content.ReadAsStringAsync();
                var proxyLines = proxyListText.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Take(15);
                var tasks = proxyLines.Select(line => ValidateProxyAsync(line.Trim(), cancellationToken));
                await Task.WhenAll(tasks);
                _logger.LogInformation("Прокси готовы: {Count}", _workingProxies.Count);
            }
            catch (Exception ex) { _logger.LogError(ex, "Ошибка загрузки прокси"); }
        }

        private async Task ValidateProxyAsync(string proxyString, CancellationToken ct)
        {
            try
            {
                if (ct.IsCancellationRequested) return;
                var parts = proxyString.Split(':');
                if (parts.Length != 2) return;
                var proxyInfo = new ProxyInfo { Address = parts[0] + ":" + parts[1] };
                var webProxy = new WebProxy(proxyInfo.Address);
                using (var handler = new HttpClientHandler { Proxy = webProxy, UseProxy = true })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) })
                {
                    var response = await client.GetAsync(CheckUrl, ct);
                    if (response.IsSuccessStatusCode) _workingProxies.Enqueue(proxyInfo);
                }
            }
            catch { }
        }

        public ProxyInfo GetRandomProxy()
        {
            if (_workingProxies.IsEmpty) return null;
            if (_workingProxies.TryDequeue(out var proxy))
            {
                _workingProxies.Enqueue(proxy);
                return proxy;
            }
            return null;
        }

        public void ReportBadProxy(ProxyInfo proxy)
        {
            if (proxy != null) _logger.LogWarning("Плохой прокси: {Address}", proxy.Address);
        }

        public int GetAvailableProxiesCount() => _workingProxies.Count;
    }
}