using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using Parser.Data;
using Parser.Models;
using Parser.Services;

namespace Parser.ViewModels
{
    public class MainViewModel : ObservableObject
    {
        private readonly IEnumerable<ICarParser> _carParsers;
        private readonly IProxyManager _proxyManager;

        private string _selectedBrand = "Toyota";
        public string SelectedBrand { get => _selectedBrand; set => SetProperty(ref _selectedBrand, value); }

        private decimal? _minPrice;
        public decimal? MinPrice { get => _minPrice; set => SetProperty(ref _minPrice, value); }

        private decimal? _maxPrice;
        public decimal? MaxPrice { get => _maxPrice; set => SetProperty(ref _maxPrice, value); }

        private int? _minYear;
        public int? MinYear { get => _minYear; set => SetProperty(ref _minYear, value); }

        private int? _maxYear;
        public int? MaxYear { get => _maxYear; set => SetProperty(ref _maxYear, value); }

        private int? _maxMileage;
        public int? MaxMileage { get => _maxMileage; set => SetProperty(ref _maxMileage, value); }

        private string _transmission = "Любая";
        public string Transmission { get => _transmission; set => SetProperty(ref _transmission, value); }

        private string _statusText = "Готов к работе";
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

        private bool _isBusy;
        public bool IsBusy { get => _isBusy; set => SetProperty(ref _isBusy, value); }

        private int _selectedTabIndex = 0;
        public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }

        public ObservableCollection<CarListing> Cars { get; } = new ObservableCollection<CarListing>();
        public ObservableCollection<SearchHistory> History { get; } = new ObservableCollection<SearchHistory>();

        private SearchHistory? _selectedHistory;
        public SearchHistory? SelectedHistory { get => _selectedHistory; set => SetProperty(ref _selectedHistory, value); }

        public IAsyncRelayCommand StartSearchCommand { get; }
        public IAsyncRelayCommand ExportToCsvCommand { get; }
        public IAsyncRelayCommand LoadHistoryResultsCommand { get; }

        public MainViewModel(IEnumerable<ICarParser> carParsers, IProxyManager proxyManager)
        {
            _carParsers = carParsers;
            _proxyManager = proxyManager;

            StartSearchCommand = new AsyncRelayCommand(StartSearchAsync, () => !IsBusy);
            ExportToCsvCommand = new AsyncRelayCommand(ExportToCsvAsync);
            LoadHistoryResultsCommand = new AsyncRelayCommand(LoadHistoryResultsAsync);

            _ = InitializeAppAsync();
        }

        private async Task InitializeAppAsync()
        {
            try
            {
                using (var db = new AppDbContext())
                {
                    await db.Database.EnsureCreatedAsync();
                }
                await LoadHistoryFromDbAsync();

                StatusText = "Инициализация прокси...";
                await _proxyManager.InitializeAsync();
                StatusText = "Готов. Прокси: " + _proxyManager.GetAvailableProxiesCount();
            }
            catch (Exception ex)
            {
                StatusText = "Ошибка инициализации: " + ex.Message;
            }
        }

        private async Task StartSearchAsync()
        {
            if (IsBusy) return;
            IsBusy = true;
            StartSearchCommand.NotifyCanExecuteChanged();
            StatusText = "Идет параллельный поиск по сайтам...";
            Cars.Clear();

            try
            {
                var criteria = new Search
                {
                    Brand = SelectedBrand,
                    MinPrice = MinPrice,
                    MaxPrice = MaxPrice,
                    MinYear = MinYear,
                    MaxYear = MaxYear,
                    MaxMileage = MaxMileage,
                    Transmission = Transmission
                };

                var searchTasks = _carParsers.Select(parser => parser.SearchAsync(criteria, CancellationToken.None));
                var allResultsArrays = await Task.WhenAll(searchTasks);
                var combinedResults = allResultsArrays.SelectMany(r => r).ToList();

                var filteredResults = combinedResults.Where(car =>
                    (MinPrice == null || car.Price == 0 || car.Price >= MinPrice) &&
                    (MaxPrice == null || car.Price == 0 || car.Price <= MaxPrice) &&
                    (MinYear == null || car.Year == 0 || car.Year >= MinYear) &&
                    (MaxYear == null || car.Year == 0 || car.Year <= MaxYear) &&
                    (MaxMileage == null || car.Mileage == 0 || car.Mileage <= MaxMileage) &&
                    (Transmission == "Любая" || string.IsNullOrEmpty(car.Transmission) || car.Transmission == Transmission)
                );

                var uniqueResults = filteredResults
                    .GroupBy(car => string.IsNullOrEmpty(car.Url)
                        ? (car.Source + "|" + car.Brand + "|" + car.Model + "|" + car.Year + "|" + car.Price)
                        : car.Url)
                    .Select(group => group.First())
                    .ToList();

                foreach (var car in uniqueResults) Cars.Add(car);

                if (uniqueResults.Count > 0)
                {
                    using (var db = new AppDbContext())
                    {
                        var history = new SearchHistory
                        {
                            SearchQuery = SelectedBrand,
                            MinPrice = MinPrice,
                            MaxPrice = MaxPrice,
                            Results = uniqueResults
                        };
                        db.SearchHistories.Add(history);
                        await db.SaveChangesAsync();
                    }
                    await LoadHistoryFromDbAsync();
                }

                StatusText = "Поиск завершен. Уникальных авто: " + Cars.Count;
            }
            catch (Exception ex)
            {
                StatusText = "Ошибка поиска: " + ex.Message;
            }
            finally
            {
                IsBusy = false;
                StartSearchCommand.NotifyCanExecuteChanged();
            }
        }

        private async Task LoadHistoryFromDbAsync()
        {
            try
            {
                using (var db = new AppDbContext())
                {
                    var historyList = await db.SearchHistories
                        .OrderByDescending(h => h.SearchDate)
                        .ToListAsync();

                    History.Clear();
                    foreach (var item in historyList) History.Add(item);
                }
            }
            catch (Exception ex)
            {
                StatusText = "Ошибка истории: " + ex.Message;
            }
        }

        private async Task LoadHistoryResultsAsync()
        {
            if (SelectedHistory == null) return;

            try
            {
                using (var db = new AppDbContext())
                {
                    var carsFromDb = await db.Cars
                        .Where(c => c.SearchHistoryId == SelectedHistory.Id)
                        .ToListAsync();

                    Cars.Clear();
                    foreach (var car in carsFromDb) Cars.Add(car);

                    SelectedTabIndex = 0;
                    StatusText = "Загружена история. Найдено: " + Cars.Count;
                }
            }
            catch (Exception ex)
            {
                StatusText = "Ошибка загрузки: " + ex.Message;
            }
        }

        private async Task ExportToCsvAsync()
        {
            if (Cars.Count == 0)
            {
                StatusText = "Нет данных для экспорта.";
                return;
            }

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "CSV файл (*.csv)|*.csv",
                FileName = "Автомобили_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("Марка;Модель;Год;Пробег;Цена;КПП;Источник;Ссылка");
                    foreach (var car in Cars)
                    {
                        sb.AppendLine(car.Brand + ";" + car.Model + ";" + car.Year + ";" +
                                      car.Mileage + ";" + car.Price + ";" + car.Transmission + ";" +
                                      car.Source + ";" + car.Url);
                    }

                    using (var writer = new StreamWriter(saveFileDialog.FileName, false, new UTF8Encoding(true)))
                    {
                        await writer.WriteAsync(sb.ToString());
                    }

                    StatusText = "Экспортировано: " + saveFileDialog.FileName;
                }
                catch (Exception ex)
                {
                    StatusText = "Ошибка экспорта: " + ex.Message;
                }
            }
        }
    }
}