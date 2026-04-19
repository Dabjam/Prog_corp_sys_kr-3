using System;

namespace HttpMonitorSystem.Models;

public class LogEntry
{
    public DateTime Timestamp { get; set; }
    public string Method { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string StatusCode { get; set; } = string.Empty;
    public long ProcessingTimeMs { get; set; }
    public string RequestHeaders { get; set; } = string.Empty;
    public string? RequestBody { get; set; }
    public string? ResponseBody { get; set; }
}
