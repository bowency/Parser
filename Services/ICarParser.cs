using Parser.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Parser.Services
{
    public interface ICarParser
    {
        string SourceName { get; }
        Task<List<CarListing>> SearchAsync(Search criteria, CancellationToken cancellationToken = default);
    }
}