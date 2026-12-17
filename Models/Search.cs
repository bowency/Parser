namespace Parser.Models
{
    public class Search
    {
        public string Brand { get; set; } = string.Empty;
        public decimal? MinPrice { get; set; }
        public decimal? MaxPrice { get; set; }
        public int? MinYear { get; set; }
        public int? MaxYear { get; set; }
        public int? MaxMileage { get; set; }
        public string Transmission { get; set; } = "Любая"; // Автомат, Механика и т.д.
    }
}
