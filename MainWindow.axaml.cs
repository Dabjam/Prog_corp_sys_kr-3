using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HttpMonitorSystem.Models;
using HttpMonitorSystem.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.Defaults;
using SkiaSharp;
using System.Collections.ObjectModel;

namespace HttpMonitorSystem;

public partial class MainWindow : Window
{
    private readonly HttpServer _server;
    private bool _isServerRunning = false;
    private readonly HttpClient _httpClient = new();
    private readonly HttpClient _localHttpClient = new(new HttpClientHandler { UseProxy = false });
    
    public ObservableCollection<ISeries> Series { get; set; } = new();
    public Axis[] XAxes { get; set; } = new Axis[] { new Axis { LabelsRotation = 15, TextSize = 12 } };
    public Axis[] YAxes { get; set; } = new Axis[] { new Axis { MinLimit = 0 } };

    public MainWindow()
    {
        _server = new HttpServer();
        _server.OnLogAdded += Server_OnLogAdded;

        DataContext = this;

        InitializeComponent();
        
        // Настройка графика
        Series.Add(new LineSeries<ObservablePoint>
        {
            Values = new ObservableCollection<ObservablePoint>(),
            Fill = null,
            Stroke = new SolidColorPaint(SKColor.Parse("#475569")) { StrokeThickness = 3 },
            GeometrySize = 8,
            GeometryStroke = new SolidColorPaint(SKColor.Parse("#475569")) { StrokeThickness = 2 }
        });
    }

    private void Server_OnLogAdded(LogEntry log)
    {
        // Обновление UI из фонового потока
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            UpdateStats();
            UpdateLogsDataGrid();
            DrawChart();
        });
    }

    private void OnStartStopClick(object? sender, RoutedEventArgs e)
    {
        if (!_isServerRunning)
        {
            string port = PortTextBox?.Text?.Trim() ?? "8080";
            try
            {
                var actualPort = _server.Start(port);
                _isServerRunning = true;
                if (PortTextBox != null)
                    PortTextBox.Text = actualPort.ToString();

                if (ClientUrlTextBox != null)
                    ClientUrlTextBox.Text = $"http://127.0.0.1:{actualPort}/";

                if (ClientResponseTextBox != null)
                    ClientResponseTextBox.Text = $"Сервер запущен на порту {actualPort}.";

                if (StartStopButton != null)
                {
                    StartStopButton.Content = "Остановить";
                    StartStopButton.Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#DC2626"));
                }
            }
            catch (Exception ex)
            {
                if (ClientResponseTextBox != null)
                    ClientResponseTextBox.Text = $"Ошибка запуска: {ex.Message}";
            }
        }
        else
        {
            _server.Stop();
            _isServerRunning = false;
            if (StartStopButton != null)
            {
                StartStopButton.Content = "Запустить";
                StartStopButton.Background = null;
            }
        }
    }

    private void UpdateStats()
    {
        if (StatsTextBlock == null) return;
        var getCount = _server.GetGetRequestsCount();
        var postCount = _server.GetPostRequestsCount();
        var avgTime = _server.GetAverageProcessingTime();
        
        StatsTextBlock.Text = $"GET: {getCount} | POST: {postCount} | Среднее время: {avgTime:F2} мс";
    }

    private void UpdateLogsDataGrid()
    {
        if (LogsDataGrid == null) return;
        var logs = _server.GetLogs();
        
        // Фильтрация
        var methodFilter = (MethodFilterComboBox?.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (methodFilter == "GET" || methodFilter == "POST")
        {
            logs = logs.Where(l => l.Method == methodFilter).ToList();
        }

        var statusFilter = StatusFilterTextBox?.Text?.Trim();
        if (!string.IsNullOrEmpty(statusFilter))
        {
            logs = logs.Where(l => l.StatusCode.Contains(statusFilter)).ToList();
        }

        LogsDataGrid.ItemsSource = logs;
    }

    private void OnFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateLogsDataGrid();
    }

    private void OnStatusFilterChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateLogsDataGrid();
    }

    private async void OnSaveLogsClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var logs = _server.GetLogs();
            var lines = logs.Select(l =>
                $"{l.Timestamp:O} | {l.Method} {l.Url} | {l.StatusCode} | {l.ProcessingTimeMs}ms | " +
                $"Headers: {l.RequestHeaders} | Request: {l.RequestBody ?? "-"} | Response: {l.ResponseBody ?? "-"}");
            await File.WriteAllLinesAsync("exported_logs.txt", lines);
            if (ClientResponseTextBox != null)
                ClientResponseTextBox.Text = $"Логов экспортировано: {logs.Count} в файл exported_logs.txt";
        }
        catch (Exception ex)
        {
            if (ClientResponseTextBox != null)
                ClientResponseTextBox.Text = $"Ошибка сохранения логов: {ex.Message}";
        }
    }

    private void DrawChart()
    {
        var chartMode = (ChartRangeComboBox?.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var useHourly = chartMode == "По часам";
        var stats = useHourly ? _server.GetRequestsPerHour() : _server.GetRequestsPerMinute();
        if (!stats.Any()) return;

        var values = new ObservableCollection<ObservablePoint>();
        var labels = new List<string>();
        
        int i = 0;
        foreach (var stat in stats.OrderBy(s => s.Key))
        {
            values.Add(new ObservablePoint(i, stat.Value));
            labels.Add(stat.Key.ToString(useHourly ? "dd.MM HH:00" : "HH:mm"));
            i++;
        }

        if (Series.Count > 0 && Series[0] is LineSeries<ObservablePoint> lineSeries)
        {
            lineSeries.Values = values;
        }

        if (XAxes.Length > 0)
        {
            XAxes[0].Labels = labels;
        }
    }

    private void OnChartRangeChanged(object? sender, SelectionChangedEventArgs e)
    {
        DrawChart();
    }

    private void OnClientMethodChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ClientBodyTextBox == null || ClientMethodComboBox == null) return;
        
        var method = (ClientMethodComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        ClientBodyTextBox.IsEnabled = method == "POST";
    }

    private async void OnSendRequestClick(object? sender, RoutedEventArgs e)
    {
        var url = ClientUrlTextBox?.Text?.Trim();
        if (string.IsNullOrEmpty(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var requestUri))
        {
            if (ClientResponseTextBox != null)
                ClientResponseTextBox.Text = "Некорректный URL. Пример: http://127.0.0.1:8080/";
            return;
        }

        var method = (ClientMethodComboBox?.SelectedItem as ComboBoxItem)?.Content?.ToString();
        string responseText = "";
        var client = requestUri.IsLoopback ? _localHttpClient : _httpClient;

        try
        {
            HttpResponseMessage response;
            if (method == "GET")
            {
                response = await client.GetAsync(requestUri);
            }
            else
            {
                var content = new StringContent(ClientBodyTextBox?.Text ?? "", Encoding.UTF8);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                response = await client.PostAsync(requestUri, content);
            }

            var body = await response.Content.ReadAsStringAsync();
            responseText = $"Статус: {(int)response.StatusCode} {response.StatusCode}\n\nТело ответа:\n{body}";
        }
        catch (Exception ex)
        {
            responseText = $"Ошибка запроса: {ex.Message}";
        }

        if (ClientResponseTextBox != null)
            ClientResponseTextBox.Text = responseText;
    }
}