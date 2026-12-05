namespace WebCountry.Models
{
    public class GeoIPOptions
    {
        public const string SectionName = "GeoIP";

        public const string IP2LocationSource = "ip2location";
        public const string IPInfoSource = "ipinfo";
        public const string MaxMindSource = "maxmind";

        public static readonly IReadOnlyList<string> DefaultSourcePriority = new[] { IP2LocationSource, IPInfoSource, MaxMindSource };

        /// <summary>
        /// Lookup order of the data sources; the first source that knows the address answers.
        /// Empty means <see cref="DefaultSourcePriority"/>.
        /// </summary>
        public List<string> SourcePriority { get; set; } = new();
    }
}
