using PuppeteerSharp;
using System.Threading;
using System.Threading.Tasks;

namespace Parser.Services
{
    public interface ICaptchaSolver
    {
        Task<bool> SolveCaptchaAsync(IPage page, CancellationToken cancellationToken = default);
    }
}