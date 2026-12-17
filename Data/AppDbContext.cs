using Microsoft.EntityFrameworkCore;
using Parser.Models;
using Polly;
using System;
using System.IO;

namespace Parser.Data
{
    public class AppDbContext : DbContext
    {
        public DbSet<CarListing> Cars { get; set; }
        public DbSet<SearchHistory> SearchHistories { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            if (!optionsBuilder.IsConfigured)
            {
                string dbPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cars.db");
                optionsBuilder.UseSqlite($"Data Source={dbPath};Cache=Shared");
            }
        }
    }
}