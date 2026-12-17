using System.ComponentModel.DataAnnotations;

namespace Parser.Models
{
    public class CarListing
    {
        [Key]
        public int Id { get; set; }
        public string Source { get; set; } = string.Empty;
        public string Brand { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public int Year { get; set; }
        public decimal Price { get; set; }
        public int Mileage { get; set; }
        public string Url { get; set; } = string.Empty;
        public string Transmission { get; set; } = string.Empty; // Новое поле
        public int? SearchHistoryId { get; set; }
    }
}