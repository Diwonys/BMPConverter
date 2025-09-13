using Converter.Framework;
using Converter.Infrustructure;
using Converter.Infrustructure.DatabaseEntities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Converter
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {

        private readonly string _settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
        private string? _selectedImagePath;
        private string? _outputFolder;

        public MainWindow()
        {
            InitializeComponent();
            LoadSettings();

            if (!string.IsNullOrEmpty(_outputFolder))
                StatusText.Text = $"Папка сохранения (из настроек): {_outputFolder}";

            // ✅ Применяем миграции при старте
            using (var db = new AppDbContext())
            {
                db.Database.Migrate(); // создаст таблицы, если их нет
            }
            LoadHistory();
        }


        private AppSettings _settings = new AppSettings();

        private void LoadSettings()
        {
            if (File.Exists(_settingsPath))
            {
                try
                {
                    string json = File.ReadAllText(_settingsPath);
                    _settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                    _outputFolder = _settings.OutputFolder;
                }
                catch
                {
                    _settings = new AppSettings();
                }
            }
        }
        private void SaveSettings()
        {
            try
            {
                string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_settingsPath, json);
            }
            catch
            {
                // Игнорируем ошибки записи, чтобы не падало приложение
            }
        }

        private void OnSelectImageHandler(object sender, RoutedEventArgs e)
        {
            var openFileDialog = new OpenFileDialog
            {
                Title = "Выберите изображение",
                Filter = "Изображения (*.bmp;*.jpg;*.jpeg)|*.bmp;*.jpg;*.jpeg",
                Multiselect = false
            };

            if (openFileDialog.ShowDialog() == true)
            {
                try
                {
                    _selectedImagePath = openFileDialog.FileName;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.UriSource = new Uri(_selectedImagePath);
                    bitmap.EndInit();

                    PreviewImage.Source = bitmap;
                    PreviewHintText.Visibility = Visibility.Collapsed;
                    StatusText.Text = $"Загружено: {_selectedImagePath}";
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show($"Ошибка при загрузке: {ex.Message}");
                }
            }
        }

        private void OnSelectFolderHandler(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonOpenFileDialog
            {
                IsFolderPicker = true,
                Title = "Выберите папку для сохранения"
            };

            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                _outputFolder = dialog.FileName;
                _settings.OutputFolder = _outputFolder;
                SaveSettings();

                StatusText.Text = $"Папка сохранения: {_outputFolder}";
            }
        }

        private void SaveConverted(string extension, BitmapEncoder encoder)
        {
            if (_selectedImagePath == null)
            {
                System.Windows.MessageBox.Show("Сначала выберите изображение!");
                return;
            }

            string outputDir = _outputFolder ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Converted");
            Directory.CreateDirectory(outputDir);

            string fileName = Path.GetFileNameWithoutExtension(_selectedImagePath);
            string outputPath = Path.Combine(outputDir, $"{fileName}.{extension}");

            try
            {
                var bitmap = new BitmapImage(new Uri(_selectedImagePath));
                encoder.Frames.Add(BitmapFrame.Create(bitmap));

                using (var fs = new FileStream(outputPath, FileMode.Create))
                {
                    encoder.Save(fs);
                }

                // ✅ сохраняем в базу
                using (var db = new AppDbContext())
                {
                    var history = new ConversionHistory
                    {
                        SourcePath = _selectedImagePath,
                        OutputPath = outputPath,
                        Format = extension.ToUpper(), // "JPEG" или "BMP"
                        ConvertedAt = DateTime.Now
                    };

                    db.ConversionHistories.Add(history);
                    db.SaveChanges();
                }

                LoadHistory();

                StatusText.Text = $"Сохранено: {outputPath}";
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Ошибка при сохранении: {ex.Message}");
            }
        }

        private ObservableCollection<ConversionHistory> _historyCollection = new();
        private ICollectionView? _historyView;

        private void LoadHistory()
        {
            using (var db = new AppDbContext())
            {
                var histories = db.ConversionHistories
                    .OrderByDescending(h => h.ConvertedAt)
                    .Take(100)
                    .ToList();

                foreach (var h in histories)
                {
                    if (!File.Exists(h.OutputPath) && !h.IsDeleted)
                    {
                        h.IsDeleted = true;
                        db.Update(h);
                    }
                }
                db.SaveChanges();

                _historyCollection = new ObservableCollection<ConversionHistory>(histories);
                _historyView = CollectionViewSource.GetDefaultView(_historyCollection);
                _historyView.Filter = FilterHistory;

                HistoryList.ItemsSource = _historyView;
            }
        }
        private bool FilterHistory(object obj)
        {
            if (obj is not ConversionHistory h) return false;

            // Фильтр по имени
            if (!string.IsNullOrEmpty(SearchBox.Text) &&
                !h.OutputPath.Contains(SearchBox.Text, StringComparison.OrdinalIgnoreCase))
                return false;

            // Фильтр по удалённым
            if (!ShowDeletedCheckBox.IsChecked.GetValueOrDefault(false) && h.IsDeleted)
                return false;

            return true;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _historyView?.Refresh();
        }

        private void FilterChanged(object sender, RoutedEventArgs e)
        {
            _historyView?.Refresh();
        }

        private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_historyView == null) return;
            using (_historyView.DeferRefresh())
            {
                _historyView.SortDescriptions.Clear();
                if (SortComboBox.SelectedItem is ComboBoxItem item)
                {
                    if (item.Content.ToString() == "По имени")
                        _historyView.SortDescriptions.Add(new SortDescription(nameof(ConversionHistory.OutputPath), ListSortDirection.Ascending));
                    else if (item.Content.ToString() == "По дате")
                        _historyView.SortDescriptions.Add(new SortDescription(nameof(ConversionHistory.ConvertedAt), ListSortDirection.Descending));
                }
            }
        }

        private void ClearSearch(object sender, RoutedEventArgs e)
        {
            SearchBox.Text = "";
            ShowDeletedCheckBox.IsChecked = false;
            SortComboBox.SelectedIndex = 1; // По дате по умолчанию
        }

        private void OnConvertToJpegHandler(object sender, RoutedEventArgs e)
        {
            SaveConverted("jpg", new JpegBitmapEncoder());
        }

        private void OnConvertToBmpHandler(object sender, RoutedEventArgs e)
        {
            SaveConverted("bmp", new BmpBitmapEncoder());
        }

        private void HistoryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (HistoryList.SelectedItem is ConversionHistory history &&
                File.Exists(history.OutputPath))
            {
                var psi = new ProcessStartInfo(history.OutputPath)
                {
                    UseShellExecute = true
                };
                Process.Start(psi);
            }
        }

        private void OnOpenFolderHandler(object sender, RoutedEventArgs e)
        {
            string outputDir = _outputFolder ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Converted");

            if (Directory.Exists(outputDir))
            {
                try
                {
                    var psi = new ProcessStartInfo(outputDir)
                    {
                        UseShellExecute = true
                    };
                    Process.Start(psi);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Не удалось открыть папку: {ex.Message}");
                }
            }
            else
            {
                MessageBox.Show("Папка для сохранения пока не создана.");
            }
        }

        private void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "Вы уверены, что хотите очистить всю историю?",
                "Подтверждение",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                using (var db = new AppDbContext())
                {
                    db.ConversionHistories.RemoveRange(db.ConversionHistories);
                    db.SaveChanges();
                }

                _historyCollection.Clear();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось очистить историю: {ex.Message}");
            }
        }

        private void PreviewBorder_DragEnter(object sender, DragEventArgs e)
        {
            // Проверяем, что перетаскивают файлы
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop)!;
                // Проверяем расширения
                if (files.Length > 0 && (files[0].EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                    || files[0].EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                    || files[0].EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)))
                {
                    e.Effects = DragDropEffects.Copy;
                }
                else
                {
                    e.Effects = DragDropEffects.None;
                }
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void PreviewBorder_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop)!;
                if (files.Length > 0)
                {
                    string filePath = files[0];
                    // Загружаем файл так же, как при выборе через OpenFileDialog
                    _selectedImagePath = filePath;

                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.UriSource = new Uri(_selectedImagePath);
                    bitmap.EndInit();

                    PreviewHintText.Visibility = Visibility.Collapsed;
                    PreviewImage.Source = bitmap;
                    StatusText.Text = $"Загружено из {_selectedImagePath}";
                }
            }
        }
    }
}