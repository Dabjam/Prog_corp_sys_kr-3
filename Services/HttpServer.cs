using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HttpMonitorSystem.Models;

namespace HttpMonitorSystem.Services;

public class HttpServer
{
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentBag<LogEntry> _logs = new();
    private readonly ConcurrentBag<Message> _messages = new();
    
    // Событие для обновления UI
    public event Action<LogEntry>? OnLogAdded;

    public void Start(string port)
    {
        if (_listener != null && _listener.IsListening)
            return;

        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add($"http://localhost:{port}/");
        
        try
        {
            _listener.Start();
        }
        catch (Exception ex)
        {
            throw new Exception($"Не удалось запустить сервер на порту {port}. Возможно, он занят или требуются права администратора.\nДетали: {ex.Message}");
        }

        _cts = new CancellationTokenSource();
        Task.Run(() => Listen(_cts.Token));
    }

    public void Stop()
    {
        if (_listener == null || !_listener.IsListening)
            return;

        _cts?.Cancel();
        _listener.Stop();
        _listener.Close();
        _listener = null;
    }

    private async Task Listen(CancellationToken token)
    {
        if (_listener == null) return;
        
        try
        {
            while (!token.IsCancellationRequested)
            {
                var context = await _listener.GetContextAsync();
                _ = Task.Run(() => ProcessRequest(context), token);
            }
        }
        catch (HttpListenerException)
        {
            // Ожидаемое исключение при остановке Listener.
        }
    }

    private async Task ProcessRequest(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        var sw = Stopwatch.StartNew();
        
        string? requestBody = null;
        string statusCode = "200";

        try
        {
            if (request.HttpMethod == "GET")
            {
                var stats = new
                {
                    ProcessedGetRequests = GetGetRequestsCount(),
                    ProcessedPostRequests = GetPostRequestsCount(),
                    AverageProcessingTimeMs = GetAverageProcessingTime(),
                    TotalMessagesStored = _messages.Count,
                    Uptime = DateTime.Now
                };
                
                var json = JsonSerializer.Serialize(stats);
                var buffer = Encoding.UTF8.GetBytes(json);
                response.ContentType = "application/json";
                response.ContentLength64 = buffer.Length;
                await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            }
            else if (request.HttpMethod == "POST")
            {
                using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
                requestBody = await reader.ReadToEndAsync();
                
                try
                {
                    var msg = JsonSerializer.Deserialize<Message>(requestBody, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (msg != null && !string.IsNullOrWhiteSpace(msg.Text))
                    {
                        if (msg.Id == Guid.Empty) msg.Id = Guid.NewGuid();
                        if (msg.ReceivedAt == default) msg.ReceivedAt = DateTime.Now;
                        _messages.Add(msg);
                        
                        var result = new { msg.Id, Status = "Success" };
                        var json = JsonSerializer.Serialize(result);
                        var buffer = Encoding.UTF8.GetBytes(json);
                        response.ContentType = "application/json";
                        response.ContentLength64 = buffer.Length;
                        await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
                    }
                    else
                    {
                        statusCode = "400";
                        response.StatusCode = 400;
                    }
                }
                catch
                {
                    statusCode = "400";
                    response.StatusCode = 400;
                }
            }
            else
            {
                statusCode = "405";
                response.StatusCode = 405;
            }
        }
        catch (Exception ex)
        {
            statusCode = "500";
            response.StatusCode = 500;
            Console.WriteLine(ex);
        }
        finally
        {
            response.Close();
            sw.Stop();
            AddLog(request.HttpMethod, request.RawUrl ?? "/", statusCode, sw.ElapsedMilliseconds, requestBody);
        }
    }

    private void AddLog(string method, string url, string statusCode, long processingTimeMs, string? requestBody)
    {
        var entry = new LogEntry
        {
            Timestamp = DateTime.Now,
            Method = method,
            Url = url,
            StatusCode = statusCode,
            ProcessingTimeMs = processingTimeMs,
            RequestBody = requestBody
        };
        
        _logs.Add(entry);
        try
        {
            File.AppendAllText("logs.txt", $"{entry.Timestamp:O} | {entry.Method} {entry.Url} | {entry.StatusCode} | {entry.ProcessingTimeMs}ms\n");
        }
        catch { /* Игнорируем ошибку записи логов на диск */ }

        OnLogAdded?.Invoke(entry);
    }

    public List<LogEntry> GetLogs() => _logs.OrderByDescending(x => x.Timestamp).ToList();
    
    public int GetGetRequestsCount() => _logs.Count(l => l.Method == "GET");
    
    public int GetPostRequestsCount() => _logs.Count(l => l.Method == "POST");
    
    public double GetAverageProcessingTime() => _logs.IsEmpty ? 0 : _logs.Average(l => l.ProcessingTimeMs);

    public Dictionary<DateTime, int> GetRequestsPerMinute()
    {
        return _logs
            .GroupBy(l => new DateTime(l.Timestamp.Year, l.Timestamp.Month, l.Timestamp.Day, l.Timestamp.Hour, l.Timestamp.Minute, 0))
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Count());
    }
}
