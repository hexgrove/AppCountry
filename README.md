# WebCountry - IP to Country Lookup API

A .NET 6 Web API service that provides IP address geolocation (country, region, city, latitude and longitude) using three data sources: IP2Location LITE, IPInfo and MaxMind GeoLite2 databases with automatic fallback.

## Features

- RESTful API for IP geolocation lookup
- **Three data sources** with automatic fallback (IP2Location → IPInfo → MaxMind by default, configurable order)
- Region, city, latitude and longitude from IP2Location LITE DB11
- Automatic database updates for all data sources (configurable interval)
- Support for both IPv4 and IPv6 addresses
- Client IP detection for "my location" queries
- Manual database update endpoint
- Database status monitoring
- Source tracking (indicates which database provided the result)
- Comprehensive error handling and logging

## Configuration

### Required Setup

1. **IP2Location Configuration** (Primary):
   - Register for a free IP2Location LITE account at https://www.ip2location.com/register?id=lite
   - Copy the download token from your account download page
   - Check the package code of "DB11 LITE BIN IPv6" on that page (default `DB11LITEBINIPV6`)

2. **IPInfo Configuration**:
   - Obtain your IPInfo token from https://ipinfo.io
   - Update `appsettings.json` with your IPInfo token

3. **MaxMind Configuration**:
   - Register for a free MaxMind account at https://www.maxmind.com/en/geolite2/signup
   - Obtain your Account ID and License Key from MaxMind dashboard

4. **Update `appsettings.json`** with your credentials:

```json
{
  "GeoIP": {
    "SourcePriority": [ "ip2location", "ipinfo", "maxmind" ]
  },
  "IP2Location": {
    "Token": "YOUR_IP2LOCATION_TOKEN",
    "DatabaseCode": "DB11LITEBINIPV6",
    "DatabasePath": "Data/IP2LOCATION-LITE-DB11.IPV6.BIN",
    "DownloadUrl": "https://www.ip2location.com/download?token={0}&file={1}",
    "UpdateIntervalHours": 168
  },
  "IPInfo": {
    "Token": "YOUR_IPINFO_TOKEN",
    "DatabasePath": "Data/ipinfo_lite.mmdb",
    "DownloadUrl": "https://ipinfo.io/data/ipinfo_lite.mmdb?_src=frontend&token={0}",
    "UpdateIntervalHours": 168,
    "DatabaseEdition": "ipinfo_lite"
  },
  "MaxMind": {
    "AccountId": "YOUR_ACCOUNT_ID",
    "LicenseKey": "YOUR_LICENSE_KEY",
    "DatabasePath": "Data/GeoLite2-Country.mmdb",
    "DownloadUrl": "https://download.maxmind.com/app/geoip_download?edition_id=GeoLite2-Country&license_key={0}&suffix=tar.gz",
    "UpdateIntervalHours": 168,
    "DatabaseEdition": "GeoLite2-Country"
  }
}
```

**Security Note**: Never commit actual tokens or API keys to version control. Use environment variables or secure configuration management.

## Installation

1. Clone the repository
2. Install dependencies:
   ```
   dotnet restore
   ```
3. Configure your IP2Location token, IPInfo token and MaxMind credentials in `appsettings.json` or use environment variables
4. Run the application:
   ```
   dotnet run
   ```

## API Endpoints

The API provides 2 simple endpoints:

### 1. Get Location Information (GET)

#### Get Client's Location
```
GET /api/ip
```
Returns the geolocation of the requesting client's IP address.

#### Get Specific IP Location
```
GET /api/ip/{ipAddress}
```
Returns the geolocation of the specified IP address.

Examples:
```
GET /api/ip                    # Get client's location
GET /api/ip/8.8.8.8           # Lookup Google DNS
GET /api/ip/1.1.1.1           # Lookup Cloudflare DNS
```

#### Get Database Status
```
GET /api/ip/status
```
Returns detailed information about all database statuses.

**Success Response** (clean, data-only with source tracking):
```json
{
  "ip": "8.8.8.8",
  "country": "US",
  "countryName": "United States of America",
  "region": "California",
  "city": "Mountain View",
  "latitude": 37.38605,
  "longitude": -122.0838,
  "source": "ip2location"
}
```

Note: The `source` field indicates which database provided the result (`"ip2location"`, `"ipinfo"` or `"maxmind"`). Only IP2Location provides `region`, `city`, `latitude` and `longitude`; they are `null` when the result comes from IPInfo or MaxMind, or when IP2Location does not know the city. Country names follow the naming of the source database.

**Error Response** (includes error details):
```json
{
  "ip": "192.168.1.1",
  "country": null,
  "countryName": null,
  "region": null,
  "city": null,
  "latitude": null,
  "longitude": null,
  "isSuccess": false,
  "message": "Private IP addresses do not have geolocation data"
}
```

**Database Status Response**:
```json
{
  "isAvailable": true,
  "message": "IP2Location: available (last modified: 2024-11-08T04:06:00); IPInfo: available (last modified: 2024-11-08T04:06:00); MaxMind: available (last modified: 2024-11-08T04:06:00)",
  "lastModified": "2024-11-08T04:06:00.000Z"
}
```

### 2. Update Database (POST)

```
POST /api/ip/update
```

Manually triggers a database update for all data sources.

**Security**: Only accessible from localhost (127.0.0.1) for security reasons.

**Response**:
```json
{
  "message": "Database updated successfully"
}
```

## Configuration Options

### GeoIP Settings
- `SourcePriority`: Lookup order of the data sources (`ip2location`, `ipinfo`, `maxmind`). The first source that knows the address answers. Sources left out of the list are not queried, but their databases are still downloaded. Default: `ip2location`, `ipinfo`, `maxmind`

### IP2Location Settings (Primary Data Source)
- `Token`: Your IP2Location download token (from your account download page)
- `DatabaseCode`: Package code to download (default: `DB11LITEBINIPV6`, which covers both IPv4 and IPv6)
- `DatabasePath`: Local path where the BIN database file will be stored
- `DownloadUrl`: Download URL template (`{0}` = token, `{1}` = database code)
- `UpdateIntervalHours`: How often to check for database updates (default: 168 hours = 1 week; LITE data is released on the 1st and 15th of each month)

The BIN file is loaded into memory (about the size of the file). A downloaded file is checked before it replaces the current one, so a failed or rate-limited download keeps the old database.

### IPInfo Settings
- `Token`: Your IPInfo API token (obtain from https://ipinfo.io)
- `DatabasePath`: Local path where the IPInfo database file will be stored
- `DownloadUrl`: IPInfo download URL template
- `UpdateIntervalHours`: How often to check for database updates (default: 168 hours = 1 week)
- `DatabaseEdition`: IPInfo database edition (ipinfo_lite)

### MaxMind Settings
- `AccountId`: Your MaxMind account ID
- `LicenseKey`: Your MaxMind license key
- `DatabasePath`: Local path where the database file will be stored
- `DownloadUrl`: MaxMind download URL template
- `UpdateIntervalHours`: How often to check for database updates (default: 168 hours = 1 week)
- `DatabaseEdition`: MaxMind database edition (GeoLite2-Country)

### Query Flow
1. **Primary**: Query the first source in `GeoIP:SourcePriority` (IP2Location by default)
2. **Fallback**: If not found or error, query the next source in the list
3. **Response**: Include `source` field indicating which database was used

## Data Attribution

This product uses the IP2Location LITE database for IP geolocation. https://www.ip2location.com

IP2Location LITE DB11 is licensed under the [Creative Commons Attribution-ShareAlike 4.0 International License](https://creativecommons.org/licenses/by-sa/4.0/).

### Swagger Documentation Settings
- `EnableSwaggerInProduction`: Set to `true` to enable Swagger in production environment (default: `false`)

**Production Swagger Access:**
- Development: `https://yourapp.com/swagger`
- Production: `https://yourapp.com/docs` (when enabled)

## Error Handling

The API provides comprehensive error handling:

- Invalid IP address format
- IP address not found in database
- Database unavailable
- Network errors during database updates

All errors are returned with appropriate HTTP status codes and descriptive error messages.

## Logging

The application uses ASP.NET Core built-in logging. Log levels can be configured in `appsettings.json`:

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "WebCountry.Services": "Information"
    }
  }
}
```

## Swagger/OpenAPI Documentation

### Development Environment
Swagger is automatically available at: `http://localhost:5000/swagger`

### Production Environment
By default, Swagger is disabled in production for security reasons. To enable:

1. **Method 1**: Configuration file
   ```json
   {
     "EnableSwaggerInProduction": true
   }
   ```

2. **Method 2**: Environment variable
   ```bash
   export EnableSwaggerInProduction=true
   ```

3. **Method 3**: Command line
   ```bash
   dotnet run --EnableSwaggerInProduction=true
   ```

When enabled in production, Swagger will be available at: `https://yourapp.com/docs`

### Common Swagger Issues

**Issue 1**: "ipAddress parameter required in Swagger UI"
- **Solution**: Leave the field empty for client IP detection, or enter a space character
- The API correctly handles empty/null values despite Swagger UI display

**Issue 2**: "Can't access Swagger in production"
- **Cause**: Swagger is disabled by default in production environments
- **Solution**: Enable using one of the methods above

**Issue 3**: "Fetch error - Not Found swagger.json" in production
- **Error**: `Not Found http://yourserver.com:3001/docs/v1/swagger.json`
- **Cause**: Swagger JSON path mismatch in production environment
- **Solution**: This is automatically fixed in the latest configuration
- **Verification**: After deployment, check that both URLs work:
  - Swagger UI: `http://yourserver.com:3001/docs`
  - Swagger JSON: `http://yourserver.com:3001/docs/v1/swagger.json`

## Security Considerations

- **NEVER commit API tokens or credentials to version control**
- Store IPInfo tokens and MaxMind credentials securely (use environment variables, Azure Key Vault, or other secure configuration management)
- Implement rate limiting for production use
- Consider adding authentication for sensitive endpoints like manual database updates
- Validate and sanitize all input IP addresses
- **Swagger in Production**: Only enable if necessary, consider adding authentication
- Regularly rotate API tokens and credentials

## License

This project uses MaxMind GeoLite2 data. Please review MaxMind's license terms at:
https://dev.maxmind.com/geoip/geolite2-free-geolocation-data

## Support

For MaxMind-related issues, visit: https://support.maxmind.com/
For API-specific issues, please create an issue in this repository.
