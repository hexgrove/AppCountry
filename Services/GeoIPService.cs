using System.Net;
using MaxMind.GeoIP2;
using MaxMind.GeoIP2.Exceptions;
using Microsoft.Extensions.Options;
using WebCountry.Models;
using WebCountry.Utils;
using ICSharpCode.SharpZipLib.GZip;
using ICSharpCode.SharpZipLib.Tar;
using MaxMind.Db;

namespace WebCountry.Services
{
    public class GeoIPService : IGeoIPService, IDisposable
    {
        private readonly MaxMindOptions _maxMindOptions;
        private readonly IPInfoOptions _ipInfoOptions;
        private readonly IP2LocationDatabase _ip2Location;
        private readonly IReadOnlyList<string> _sourcePriority;
        private readonly ILogger<GeoIPService> _logger;
        private readonly HttpClient _httpClient;
        private Reader? _ipInfoReader;
        private DatabaseReader? _maxMindReader;
        private readonly object _lockObject = new();

        public GeoIPService(
            IOptions<MaxMindOptions> maxMindOptions,
            IOptions<IPInfoOptions> ipInfoOptions,
            IOptions<GeoIPOptions> geoIPOptions,
            IP2LocationDatabase ip2Location,
            ILogger<GeoIPService> logger,
            HttpClient httpClient)
        {
            _maxMindOptions = maxMindOptions.Value;
            _ipInfoOptions = ipInfoOptions.Value;
            _ip2Location = ip2Location;
            _logger = logger;
            _httpClient = httpClient;
            _sourcePriority = ResolveSourcePriority(geoIPOptions.Value.SourcePriority);
            _logger.LogInformation("GeoIP source priority: {Sources}", string.Join(" > ", _sourcePriority));
            InitializeDatabases();
        }

        public async Task<IPLocationResponse> GetCountryByIPAsync(string ipAddress)
        {
            await Task.CompletedTask;
            try
            {
                // Validate IP address format and check if it's suitable for geolocation
                if (!IPAddressValidator.IsValidForGeolocation(ipAddress, out var ip, out var validationError))
                {
                    return new IPLocationResponse
                    {
                        Ip = ipAddress,
                        IsSuccess = false,
                        Message = validationError
                    };
                }

                // Use lock to ensure thread safety when accessing readers
                lock (_lockObject)
                {
                    if (_ipInfoReader == null && _maxMindReader == null && !_ip2Location.IsLoaded)
                    {
                        return new IPLocationResponse
                        {
                            Ip = ipAddress,
                            IsSuccess = false,
                            Message = "GeoIP database is not available. Please try again later."
                        };
                    }

                    // The first source that knows the address answers; only IP2Location carries region and city.
                    foreach (var source in _sourcePriority)
                    {
                        var result = LookupSource(source, ip!);
                        if (result != null)
                        {
                            result.Ip = ipAddress;
                            result.Source = source;
                            return result;
                        }

                        _logger.LogDebug("IP address {Ip} not found in {Source} database", ipAddress, source);
                    }

                    return new IPLocationResponse
                    {
                        Ip = ipAddress,
                        IsSuccess = false,
                        Message = "IP address not found in database"
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while looking up IP address: {Ip}", ipAddress);
                return new IPLocationResponse
                {
                    Ip = ipAddress,
                    IsSuccess = false,
                    Message = "An error occurred while processing the request"
                };
            }
        }

        private IPLocationResponse? LookupSource(string source, IPAddress ip)
        {
            try
            {
                return source switch
                {
                    GeoIPOptions.IP2LocationSource => _ip2Location.Lookup(ip),
                    GeoIPOptions.IPInfoSource => LookupIPInfo(ip),
                    GeoIPOptions.MaxMindSource => LookupMaxMind(ip),
                    _ => null
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error querying {Source} database for IP {Ip}", source, ip);
                return null;
            }
        }

        private IPLocationResponse? LookupIPInfo(IPAddress ip)
        {
            if (_ipInfoReader == null)
            {
                return null;
            }

            var data = _ipInfoReader.Find<Dictionary<string, object>>(ip);
            var country = data != null && data.TryGetValue("country_code", out var countryCode) ? countryCode?.ToString() : null;
            if (string.IsNullOrEmpty(country))
            {
                return null;
            }

            return new IPLocationResponse
            {
                Country = country,
                CountryName = data!.TryGetValue("country", out var name) ? name?.ToString() : null
            };
        }

        private IPLocationResponse? LookupMaxMind(IPAddress ip)
        {
            if (_maxMindReader == null)
            {
                return null;
            }

            try
            {
                var response = _maxMindReader.Country(ip);

                // Anycast networks carry only a registered country; treat them as not found.
                if (string.IsNullOrEmpty(response.Country.IsoCode))
                {
                    return null;
                }

                return new IPLocationResponse
                {
                    Country = response.Country.IsoCode,
                    CountryName = response.Country.Name
                };
            }
            catch (AddressNotFoundException)
            {
                return null;
            }
        }

        private IReadOnlyList<string> ResolveSourcePriority(IEnumerable<string> configured)
        {
            var sources = new List<string>();
            foreach (var name in configured)
            {
                var source = name?.Trim().ToLowerInvariant() ?? string.Empty;
                if (!GeoIPOptions.DefaultSourcePriority.Contains(source))
                {
                    _logger.LogWarning("Unknown GeoIP source '{Source}' in {Section}:SourcePriority is ignored", name, GeoIPOptions.SectionName);
                    continue;
                }

                if (!sources.Contains(source))
                {
                    sources.Add(source);
                }
            }

            return sources.Count > 0 ? sources : GeoIPOptions.DefaultSourcePriority;
        }

        public async Task<bool> UpdateDatabaseAsync()
        {
            var ip2LocationSuccess = await _ip2Location.UpdateAsync();
            var ipInfoSuccess = await UpdateIPInfoDatabaseAsync();
            var maxMindSuccess = await UpdateMaxMindDatabaseAsync();

            return ip2LocationSuccess && ipInfoSuccess && maxMindSuccess;
        }

        public async Task<bool> UpdateMissingDatabasesAsync()
        {
            bool ip2LocationMissing, ipInfoMissing, maxMindMissing;
            lock (_lockObject)
            {
                ip2LocationMissing = !_ip2Location.IsLoaded;
                ipInfoMissing = _ipInfoReader == null;
                maxMindMissing = _maxMindReader == null;
            }

            var success = true;
            if (ip2LocationMissing)
            {
                _logger.LogInformation("IP2Location database not available, attempting initial download");
                success &= await _ip2Location.UpdateAsync();
            }

            if (ipInfoMissing)
            {
                _logger.LogInformation("IPInfo database not available, attempting initial download");
                success &= await UpdateIPInfoDatabaseAsync();
            }

            if (maxMindMissing)
            {
                _logger.LogInformation("MaxMind database not available, attempting initial download");
                success &= await UpdateMaxMindDatabaseAsync();
            }

            return success;
        }

        private async Task<bool> UpdateIPInfoDatabaseAsync()
        {
            try
            {
                _logger.LogInformation("Starting IPInfo database update");

                // Create data directory if it doesn't exist
                var dataDirectory = Path.GetDirectoryName(_ipInfoOptions.DatabasePath);
                if (!string.IsNullOrEmpty(dataDirectory) && !Directory.Exists(dataDirectory))
                {
                    Directory.CreateDirectory(dataDirectory);
                }

                // Download the database (direct .mmdb file, no need to extract)
                var downloadUrl = string.Format(_ipInfoOptions.DownloadUrl, _ipInfoOptions.Token);
                var tempFile = Path.GetTempFileName();

                try
                {
                    using var response = await _httpClient.GetAsync(downloadUrl);
                    response.EnsureSuccessStatusCode();

                    await using var fileStream = File.Create(tempFile);
                    await response.Content.CopyToAsync(fileStream);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to download IPInfo database");
                    File.Delete(tempFile);
                    return false;
                }

                // Replace the old database
                lock (_lockObject)
                {
                    _ipInfoReader?.Dispose();
                    _ipInfoReader = null;

                    if (File.Exists(_ipInfoOptions.DatabasePath))
                    {
                        File.Delete(_ipInfoOptions.DatabasePath);
                    }

                    File.Move(tempFile, _ipInfoOptions.DatabasePath);
                    InitializeIPInfoDatabase();
                }

                _logger.LogInformation("IPInfo database updated successfully");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update IPInfo database");
                return false;
            }
        }

        private async Task<bool> UpdateMaxMindDatabaseAsync()
        {
            try
            {
                _logger.LogInformation("Starting MaxMind database update");

                // Create data directory if it doesn't exist
                var dataDirectory = Path.GetDirectoryName(_maxMindOptions.DatabasePath);
                if (!string.IsNullOrEmpty(dataDirectory) && !Directory.Exists(dataDirectory))
                {
                    Directory.CreateDirectory(dataDirectory);
                }

                // Download the database
                var downloadUrl = string.Format(_maxMindOptions.DownloadUrl, _maxMindOptions.LicenseKey);
                var tempFile = Path.GetTempFileName();

                try
                {
                    using var response = await _httpClient.GetAsync(downloadUrl);
                    response.EnsureSuccessStatusCode();

                    await using var fileStream = File.Create(tempFile);
                    await response.Content.CopyToAsync(fileStream);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to download MaxMind database");
                    File.Delete(tempFile);
                    return false;
                }

                // Extract the database from tar.gz
                var extractedPath = await ExtractDatabaseAsync(tempFile);
                if (string.IsNullOrEmpty(extractedPath))
                {
                    File.Delete(tempFile);
                    return false;
                }

                // Replace the old database
                lock (_lockObject)
                {
                    _maxMindReader?.Dispose();
                    _maxMindReader = null;

                    if (File.Exists(_maxMindOptions.DatabasePath))
                    {
                        File.Delete(_maxMindOptions.DatabasePath);
                    }

                    File.Move(extractedPath, _maxMindOptions.DatabasePath);
                    InitializeMaxMindDatabase();
                }

                File.Delete(tempFile);
                _logger.LogInformation("MaxMind database updated successfully");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update MaxMind database");
                return false;
            }
        }

        public bool IsDatabaseAvailable()
        {
            lock (_lockObject)
            {
                return (_ip2Location.IsLoaded && File.Exists(_ip2Location.DatabasePath)) ||
                       (_ipInfoReader != null && File.Exists(_ipInfoOptions.DatabasePath)) ||
                       (_maxMindReader != null && File.Exists(_maxMindOptions.DatabasePath));
            }
        }

        public DatabaseStatusResponse GetDatabaseStatus()
        {
            lock (_lockObject)
            {
                var response = new DatabaseStatusResponse();
                var statuses = new List<string>();

                // Listed in lookup order (unqueried sources last), so LastModified comes from the first available source.
                foreach (var source in _sourcePriority.Concat(GeoIPOptions.DefaultSourcePriority.Except(_sourcePriority)))
                {
                    var (name, path, loaded) = source switch
                    {
                        GeoIPOptions.IP2LocationSource => ("IP2Location", _ip2Location.DatabasePath, _ip2Location.IsLoaded),
                        GeoIPOptions.IPInfoSource => ("IPInfo", _ipInfoOptions.DatabasePath, _ipInfoReader != null),
                        _ => ("MaxMind", _maxMindOptions.DatabasePath, _maxMindReader != null)
                    };
                    statuses.Add(GetFileStatus(name, path, loaded, response));
                }

                response.IsAvailable = _ip2Location.IsLoaded || _ipInfoReader != null || _maxMindReader != null;
                response.Message = string.Join("; ", statuses);

                return response;
            }
        }

        private string GetFileStatus(string name, string path, bool loaded, DatabaseStatusResponse response)
        {
            if (!File.Exists(path))
            {
                return $"{name}: database file not found";
            }

            try
            {
                var fileInfo = new FileInfo(path);
                if (loaded && response.LastModified == null)
                {
                    response.LastModified = fileInfo.LastWriteTime;
                }

                return $"{name}: {(loaded ? "available" : "file exists but not loaded")} (last modified: {fileInfo.LastWriteTime})";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting {Source} database file information", name);
                return $"{name}: error accessing database file";
            }
        }

        private void InitializeDatabases()
        {
            lock (_lockObject)
            {
                InitializeIPInfoDatabase();
                InitializeMaxMindDatabase();
            }
        }

        private void InitializeIPInfoDatabase()
        {
            try
            {
                _ipInfoReader?.Dispose();
                _ipInfoReader = null;

                if (File.Exists(_ipInfoOptions.DatabasePath))
                {
                    _ipInfoReader = new Reader(_ipInfoOptions.DatabasePath);
                    _logger.LogInformation("IPInfo database loaded from: {DatabasePath}", _ipInfoOptions.DatabasePath);
                }
                else
                {
                    _logger.LogWarning("IPInfo database not found at: {DatabasePath}", _ipInfoOptions.DatabasePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to initialize IPInfo database");
                _ipInfoReader?.Dispose();
                _ipInfoReader = null;
            }
        }

        private void InitializeMaxMindDatabase()
        {
            try
            {
                _maxMindReader?.Dispose();
                _maxMindReader = null;

                if (File.Exists(_maxMindOptions.DatabasePath))
                {
                    _maxMindReader = new DatabaseReader(_maxMindOptions.DatabasePath);
                    _logger.LogInformation("MaxMind database loaded from: {DatabasePath}", _maxMindOptions.DatabasePath);
                }
                else
                {
                    _logger.LogWarning("MaxMind database not found at: {DatabasePath}", _maxMindOptions.DatabasePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to initialize MaxMind database");
                _maxMindReader?.Dispose();
                _maxMindReader = null;
            }
        }

        private async Task<string?> ExtractDatabaseAsync(string tarGzPath)
        {
            try
            {
                var tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
                Directory.CreateDirectory(tempDirectory);

                // Extract tar.gz file using SharpZipLib
                await Task.Run(() =>
                {
                    using var fileStream = File.OpenRead(tarGzPath);
                    using var gzipStream = new GZipInputStream(fileStream);
                    using var tarArchive = TarArchive.CreateInputTarArchive(gzipStream, System.Text.Encoding.UTF8);

                    tarArchive.ExtractContents(tempDirectory);
                });

                // Find the .mmdb file in the extracted content
                var mmdbFiles = Directory.GetFiles(tempDirectory, "*.mmdb", SearchOption.AllDirectories);
                if (mmdbFiles.Length > 0)
                {
                    var mmdbFile = mmdbFiles[0];
                    var targetPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.mmdb");
                    File.Copy(mmdbFile, targetPath);

                    // Cleanup temp directory
                    Directory.Delete(tempDirectory, true);

                    return targetPath;
                }

                // Cleanup temp directory
                Directory.Delete(tempDirectory, true);
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to extract MaxMind database");
                return null;
            }
        }

        public void Dispose()
        {
            lock (_lockObject)
            {
                _ipInfoReader?.Dispose();
                _ipInfoReader = null;
                _maxMindReader?.Dispose();
                _maxMindReader = null;
            }
        }
    }
}
