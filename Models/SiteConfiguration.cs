namespace Parser.Models
{
    public class SiteConfiguration
    {
        public string Name { get; set; } = string.Empty;
        public string BaseUrl { get; set; } = string.Empty;
        public string SearchUrlTemplate { get; set; } = string.Empty;
        public string ItemSelector { get; set; } = string.Empty;
        public string TitleSelector { get; set; } = string.Empty;
        public string PriceSelector { get; set; } = string.Empty;
        public string UrlSelector { get; set; } = string.Empty;
        public string MileageSelector { get; set; } = string.Empty;
    }
}