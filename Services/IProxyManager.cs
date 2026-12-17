using System.Threading;
using System.Threading.Tasks;
using Parser.Models; // Подключи namespace, куда положил ProxyInfo

namespace Parser.Services
{
    public interface IProxyManager
    {
        Task InitializeAsync(CancellationToken cancellationToken = default);
        ProxyInfo GetRandomProxy();
        void ReportBadProxy(ProxyInfo proxy);
        int GetAvailableProxiesCount();
    }
}