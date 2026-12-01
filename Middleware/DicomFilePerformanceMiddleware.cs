using System.Diagnostics;

namespace Clienta.Api.Middleware;

public sealed class DicomFilePerformanceMiddleware
{
    private static readonly object TimingItemKey = new();
    private readonly RequestDelegate _next;
    private readonly ILogger<DicomFilePerformanceMiddleware> _logger;

    public DicomFilePerformanceMiddleware(
        RequestDelegate next,
        ILogger<DicomFilePerformanceMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!TryGetInstanceId(context, out var instanceId))
        {
            await _next(context);
            return;
        }

        var timing = new DicomFileRequestTiming();
        context.Items[TimingItemKey] = timing;

        try
        {
            await _next(context);
        }
        finally
        {
            _logger.LogInformation(
                "[DICOM-FILE-PERF] requestId={RequestId} instanceId={InstanceId} preControllerMs={PreControllerMs} instanceQueryMs={InstanceQueryMs} s3GetObjectMs={S3GetObjectMs} controllerMs={ControllerMs} totalMs={TotalMs}",
                context.TraceIdentifier,
                instanceId,
                Round(timing.PreControllerMs),
                Round(timing.InstanceQueryMs),
                Round(timing.S3GetObjectMs),
                Round(timing.ControllerMs),
                Round(timing.TotalMs));
        }
    }

    public static DicomFileRequestTiming? GetTiming(HttpContext context) =>
        context.Items.TryGetValue(TimingItemKey, out var value)
            ? value as DicomFileRequestTiming
            : null;

    private static bool TryGetInstanceId(HttpContext context, out Guid instanceId)
    {
        instanceId = Guid.Empty;
        if (!HttpMethods.IsGet(context.Request.Method))
            return false;

        var segments = context.Request.Path.Value?
            .Split('/', StringSplitOptions.RemoveEmptyEntries);

        return segments is { Length: 5 } &&
            string.Equals(segments[0], "api", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(segments[1], "imaging", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(segments[2], "instances", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(segments[3], out instanceId) &&
            string.Equals(segments[4], "file", StringComparison.OrdinalIgnoreCase);
    }

    private static double? Round(double? milliseconds) =>
        milliseconds.HasValue ? Math.Round(milliseconds.Value, 1) : null;
}

public sealed class DicomFileRequestTiming
{
    private readonly Stopwatch _requestStopwatch = Stopwatch.StartNew();
    private Stopwatch? _controllerStopwatch;

    public double? PreControllerMs { get; private set; }
    public double? InstanceQueryMs { get; private set; }
    public double? S3GetObjectMs { get; private set; }
    public double? ControllerMs { get; private set; }
    public double TotalMs => _requestStopwatch.Elapsed.TotalMilliseconds;

    public void ControllerStarted()
    {
        PreControllerMs = _requestStopwatch.Elapsed.TotalMilliseconds;
        _controllerStopwatch = Stopwatch.StartNew();
    }

    public void RecordInstanceQuery(TimeSpan duration) =>
        InstanceQueryMs = duration.TotalMilliseconds;

    public void RecordS3GetObject(TimeSpan duration) =>
        S3GetObjectMs = duration.TotalMilliseconds;

    public void ControllerReturned()
    {
        if (_controllerStopwatch != null)
            ControllerMs = _controllerStopwatch.Elapsed.TotalMilliseconds;
    }
}
