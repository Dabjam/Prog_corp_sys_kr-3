using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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

    public int Start(string port)
    {
        if (_listener != null && _listener.IsListening)
            return GetCurrentPort();

        if (!int.TryParse(port, out var preferredPort) || preferredPort < 1 || preferredPort > 65535)
            throw new ArgumentException("Укажите корректный порт в диапазоне 1-65535.");

        var selectedPort = FindAvailablePort(preferredPort);

        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{selectedPort}/");
        _listener.Prefixes.Add($"http://localhost:{selectedPort}/");
        
        try
        {
            _listener.Start();
        }
        catch (Exception ex)
        {
            throw new Exception($"Не удалось запустить сервер на порту {selectedPort}. Возможно, требуются права администратора.\nДетали: {ex.Message}");
        }

        _cts = new CancellationTokenSource();
        Task.Run(() => Listen(_cts.Token));
        return selectedPort;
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
        string? responseBody = null;
        var requestHeaders = string.Join("; ", request.Headers.AllKeys.Select(k => $"{k}: {request.Headers[k]}"));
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
                responseBody = json;
            }
            else if (request.HttpMethod == "POST")
            {
                using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
                requestBody = await reader.ReadToEndAsync();
                
                try
                {
                    var msg = ParseIncomingMessage(requestBody);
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
                        responseBody = json;
                    }
                    else
                    {
                        statusCode = "400";
                        response.StatusCode = 400;
                        responseBody = "{\"error\":\"Invalid payload. Use JSON like {\\\"Text\\\":\\\"hello\\\"} or {\\\"message\\\":\\\"hello\\\"}.\"}";
                        var buffer = Encoding.UTF8.GetBytes(responseBody);
                        response.ContentType = "application/json";
                        response.ContentLength64 = buffer.Length;
                        await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
                    }
                }
                catch
                {
                    statusCode = "400";
                    response.StatusCode = 400;
                    responseBody = "{\"error\":\"Malformed JSON\"}";
                    var buffer = Encoding.UTF8.GetBytes(responseBody);
                    response.ContentType = "application/json";
                    response.ContentLength64 = buffer.Length;
                    await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
                }
            }
            else
            {
                statusCode = "405";
                response.StatusCode = 405;
                responseBody = "{\"error\":\"Method Not Allowed\"}";
                var buffer = Encoding.UTF8.GetBytes(responseBody);
                response.ContentType = "application/json";
                response.ContentLength64 = buffer.Length;
                await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            }
        }
        catch (Exception ex)
        {
            statusCode = "500";
            response.StatusCode = 500;
            responseBody = "{\"error\":\"Internal Server Error\"}";
            Console.WriteLine(ex);
        }
        finally
        {
            statusCode = response.StatusCode.ToString();
            response.Close();
            sw.Stop();
            AddLog(request.HttpMethod, request.RawUrl ?? "/", statusCode, sw.ElapsedMilliseconds, requestHeaders, requestBody, responseBody);
        }
    }

    private void AddLog(string method, string url, string statusCode, long processingTimeMs, string requestHeaders, string? requestBody, string? responseBody)
    {
        var entry = new LogEntry
        {
            Timestamp = DateTime.Now,
            Method = method,
            Url = url,
            StatusCode = statusCode,
            ProcessingTimeMs = processingTimeMs,
            RequestHeaders = requestHeaders,
            RequestBody = requestBody,
            ResponseBody = responseBody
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

    public Dictionary<DateTime, int> GetRequestsPerHour()
    {
        return _logs
            .GroupBy(l => new DateTime(l.Timestamp.Year, l.Timestamp.Month, l.Timestamp.Day, l.Timestamp.Hour, 0, 0))
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private static int FindAvailablePort(int startPort)
    {
        for (var port = startPort; port <= 65535; port++)
        {
            if (IsPortAvailable(port))
                return port;
        }

        throw new Exception("Не удалось найти свободный порт в диапазоне 1-65535.");
    }

    private static bool IsPortAvailable(int port)
    {
        try
        {
            using var tcp = new TcpListener(IPAddress.Loopback, port);
            tcp.Start();
            tcp.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private int GetCurrentPort()
    {
        var prefix = _listener?.Prefixes.FirstOrDefault();
        if (prefix == null || !Uri.TryCreate(prefix, UriKind.Absolute, out var uri))
            return 0;
        return uri.Port;
    }

    private static Message? ParseIncomingMessage(string? requestBody)
    {
        if (string.IsNullOrWhiteSpace(requestBody))
            return null;

        try
        {
            var msg = JsonSerializer.Deserialize<Message>(requestBody, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            if (msg != null && !string.IsNullOrWhiteSpace(msg.Text))
                return msg;
        }
        catch
        {
            // Fallback below.
        }

        try
        {
            using var doc = JsonDocument.Parse(requestBody);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            string text = string.Empty;
            if (doc.RootElement.TryGetProperty("message", out var messageProp))
                text = messageProp.GetString() ?? string.Empty;
            else if (doc.RootElement.TryGetProperty("Message", out var messagePropPascal))
                text = messagePropPascal.GetString() ?? string.Empty;
            else if (doc.RootElement.TryGetProperty("text", out var textProp))
                text = textProp.GetString() ?? string.Empty;
            else if (doc.RootElement.TryGetProperty("Text", out var textPropPascal))
                text = textPropPascal.GetString() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(text))
                return null;

            return new Message
            {
                Text = text.Trim(),
                Id = Guid.NewGuid(),
                ReceivedAt = DateTime.Now
            };
        }
        catch
        {
            return null;
        }
    }
}
