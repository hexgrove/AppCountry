using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using IP2Location;
using Microsoft.Extensions.Options;
using WebCountry.Models;

namespace WebCountry.Services
{
    /// <summary>
    /// IP2Location LITE BIN database: loading, lookup and download.
    /// The BIN file is read into memory and queried through a stream. The library's memory-mapped
    /// mode is avoided because it uses one fixed map name, so a second database (a reload, or another
    /// process on the same machine) fails to open; reading into memory also leaves the file unlocked
    /// so an update can replace it.
    /// </summary>
    public class IP2LocationDatabase : IDisposable
    {
        private const string StatusOk = "OK";

        // The library returns this text for fields the loaded database type does not contain.
        private const string NotSupportedPrefix = "This method is not applicable";

        // Addresses used to check that a database answers queries and whether it holds IPv6 data.
        private const string ProbeIPv4 = "8.8.8.8";
        private const string ProbeIPv6 = "2001:4860:4860::8888";

        private readonly IP2LocationOptions _options;
        private readonly ILogger<IP2LocationDatabase> _logger;
        private readonly HttpClient _httpClient;
        private readonly object _lockObject = new();
        private Component? _component;

        public IP2LocationDatabase(
            IOptions<IP2LocationOptions> options,
            ILogger<IP2LocationDatabase> logger,
            HttpClient httpClient)
        {
            _options = options.Value;
            _logger = logger;
            _httpClient = httpClient;
            Load();
        }

        public string DatabasePath => _options.DatabasePath;

        public bool IsLoaded
        {
            get
            {
                lock (_lockObject)
                {
                    return _component != null;
                }
            }
        }

        /// <summary>
        /// Looks up an address. Returns null when the database is not loaded or has no country for the address.
        /// The returned response carries location fields only; Ip and Source are left to the caller.
        /// </summary>
        public IPLocationResponse? Lookup(IPAddress ip)
        {
            IPResult result;
            lock (_lockObject)
            {
                if (_component == null)
                {
                    return null;
                }

                // Stream mode shares one stream position, so queries must not overlap.
                result = _component.IPQuery(ip.ToString());
            }

            if (result.Status != StatusOk)
            {
                _logger.LogDebug("IP2Location lookup for {Ip} returned status {Status}", ip, result.Status);
                return null;
            }

            var country = Clean(result.CountryShort);
            if (country == null)
            {
                return null;
            }

            var city = Clean(result.City);
            var hasCoordinates = city != null && (result.Latitude != 0 || result.Longitude != 0);

            return new IPLocationResponse
            {
                Country = country,
                CountryName = Clean(result.CountryLong),
                Region = Clean(result.Region),
                City = city,
                // Without a city the database falls back to the capital's coordinates; omit them.
                Latitude = hasCoordinates ? ToCoordinate(result.Latitude) : null,
                Longitude = hasCoordinates ? ToCoordinate(result.Longitude) : null
            };
        }

        /// <summary>
        /// Downloads the database zip, checks it, and replaces the loaded database.
        /// </summary>
        public async Task<bool> UpdateAsync()
        {
            _logger.LogInformation("Starting IP2Location database update");

            var tempZip = Path.GetTempFileName();
            var tempBin = _options.DatabasePath + ".download";
            try
            {
                var dataDirectory = Path.GetDirectoryName(_options.DatabasePath);
                if (!string.IsNullOrEmpty(dataDirectory) && !Directory.Exists(dataDirectory))
                {
                    Directory.CreateDirectory(dataDirectory);
                }

                var downloadUrl = string.Format(_options.DownloadUrl, _options.Token, _options.DatabaseCode);
                try
                {
                    // Headers-only completion keeps HttpClient.Timeout from cutting off a large body.
                    using var response = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
                    response.EnsureSuccessStatusCode();

                    await using var fileStream = File.Create(tempZip);
                    await response.Content.CopyToAsync(fileStream);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to download IP2Location database");
                    return false;
                }

                // Errors such as an invalid token or an exceeded download limit come back as plain text.
                if (!IsZipFile(tempZip))
                {
                    _logger.LogError("IP2Location download is not a zip file, server response: {Response}", ReadTextPrefix(tempZip, 500));
                    return false;
                }

                if (!ExtractBin(tempZip, tempBin))
                {
                    return false;
                }

                var component = OpenComponent(File.ReadAllBytes(tempBin));

                File.Move(tempBin, _options.DatabasePath, overwrite: true);
                Swap(component);

                _logger.LogInformation("IP2Location database updated successfully");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update IP2Location database");
                return false;
            }
            finally
            {
                TryDelete(tempZip);
                TryDelete(tempBin);
            }
        }

        public void Dispose()
        {
            Swap(null);
        }

        private void Load()
        {
            if (!File.Exists(_options.DatabasePath))
            {
                _logger.LogWarning("IP2Location database not found at: {DatabasePath}", _options.DatabasePath);
                return;
            }

            try
            {
                Swap(OpenComponent(File.ReadAllBytes(_options.DatabasePath)));
                _logger.LogInformation("IP2Location database loaded from: {DatabasePath}", _options.DatabasePath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to initialize IP2Location database");
            }
        }

        private Component OpenComponent(byte[] data)
        {
            var component = new Component();
            component.Open(new MemoryStream(data, writable: false));

            var probe = component.IPQuery(ProbeIPv4);
            if (probe.Status != StatusOk || Clean(probe.CountryShort) == null)
            {
                component.Close();
                throw new InvalidDataException($"IP2Location database failed a test lookup (status: {probe.Status})");
            }

            if (component.IPQuery(ProbeIPv6).Status != StatusOk)
            {
                _logger.LogWarning("IP2Location database has no IPv6 data; IPv6 lookups fall back to other sources");
            }

            return component;
        }

        private void Swap(Component? component)
        {
            Component? old;
            lock (_lockObject)
            {
                old = _component;
                _component = component;
                // Closed inside the lock so no query is still using the old stream.
                old?.Close();
            }
        }

        private bool ExtractBin(string zipPath, string binPath)
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith(".BIN", StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                _logger.LogError("IP2Location download contains no .BIN file: {Entries}",
                    string.Join(", ", archive.Entries.Select(e => e.FullName)));
                return false;
            }

            entry.ExtractToFile(binPath, overwrite: true);
            return true;
        }

        private static string? Clean(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value == "-" || value.StartsWith(NotSupportedPrefix, StringComparison.Ordinal))
            {
                return null;
            }

            return value;
        }

        private static double ToCoordinate(float value)
        {
            // Go through the shortest round-trip text so 37.38605f becomes 37.38605, not 37.38605117797852.
            var shortest = double.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            return Math.Round(shortest, 6);
        }

        private static bool IsZipFile(string path)
        {
            var header = new byte[4];
            using var stream = File.OpenRead(path);
            var read = stream.Read(header, 0, header.Length);
            return read == 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04;
        }

        private static string ReadTextPrefix(string path, int maxBytes)
        {
            var buffer = new byte[maxBytes];
            using var stream = File.OpenRead(path);
            var read = stream.Read(buffer, 0, buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, read).Trim();
        }

        private void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete temporary file {Path}", path);
            }
        }
    }
}
