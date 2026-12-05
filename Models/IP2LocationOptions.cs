namespace WebCountry.Models
{
    public class IP2LocationOptions
    {
        public const string SectionName = "IP2Location";

        public string Token { get; set; } = string.Empty;

        /// <summary>
        /// Package code from the IP2Location download page, such as "DB11LITEBINIPV6"
        /// </summary>
        public string DatabaseCode { get; set; } = "DB11LITEBINIPV6";

        public string DatabasePath { get; set; } = string.Empty;

        /// <summary>
        /// Download URL template: {0} is the token, {1} is the database code
        /// </summary>
        public string DownloadUrl { get; set; } = string.Empty;

        public int UpdateIntervalHours { get; set; } = 168; // Default 1 week
    }
}
