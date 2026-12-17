using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Parser.Models
{
    public class SearchHistory
    {
        [Key]
        public int Id { get; set; }
        public DateTime SearchDate { get; set; } = DateTime.Now;
        public string SearchQuery { get; set; } = string.Empty;
        public decimal? MinPrice { get; set; }
        public decimal? MaxPrice { get; set; }

        // Связь один-ко-многим: одна история поиска содержит много машин
        public List<CarListing> Results { get; set; } = new List<CarListing>();
    }
}   