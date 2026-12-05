using WebCountry.Models;

namespace WebCountry.Services
{
    public interface IGeoIPService
    {
        Task<IPLocationResponse> GetCountryByIPAsync(string ipAddress);
        Task<bool> UpdateDatabaseAsync();
        Task<bool> UpdateMissingDatabasesAsync();
        bool IsDatabaseAvailable();
        DatabaseStatusResponse GetDatabaseStatus();
    }
}
