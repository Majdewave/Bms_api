using Clienta.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public sealed class DicomFilePerformanceMiddlewareTests
{
    [TestMethod]
    public async Task TargetFileRequestLogsOneCorrelatedTimingEntry()
    {
        var logger = new CapturingLogger<DicomFilePerformanceMiddleware>();
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "request-123";
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/imaging/instances/11111111-1111-1111-1111-111111111111/file";

        var middleware = new DicomFilePerformanceMiddleware(httpContext =>
        {
            var timing = DicomFilePerformanceMiddleware.GetTiming(httpContext);
            Assert.IsNotNull(timing);
            timing.ControllerStarted();
            timing.RecordInstanceQuery(TimeSpan.FromMilliseconds(12.3));
            timing.RecordS3GetObject(TimeSpan.FromMilliseconds(45.6));
            timing.ControllerReturned();
            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, logger);

        await middleware.InvokeAsync(context);

        var log = logger.Messages.Single();
        StringAssert.Contains(log, "[DICOM-FILE-PERF]");
        StringAssert.Contains(log, "requestId=request-123");
        StringAssert.Contains(log, "instanceId=11111111-1111-1111-1111-111111111111");
        StringAssert.Contains(log, "preControllerMs=");
        StringAssert.Contains(log, "instanceQueryMs=12.3");
        StringAssert.Contains(log, "s3GetObjectMs=45.6");
        StringAssert.Contains(log, "controllerMs=");
        StringAssert.Contains(log, "totalMs=");
    }

    [TestMethod]
    public async Task NonTargetRequestsAreNotLogged()
    {
        var logger = new CapturingLogger<DicomFilePerformanceMiddleware>();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/imaging/studies/11111111-1111-1111-1111-111111111111";
        var downstreamCalls = 0;
        var middleware = new DicomFilePerformanceMiddleware(_ =>
        {
            downstreamCalls++;
            return Task.CompletedTask;
        }, logger);

        await middleware.InvokeAsync(context);

        Assert.AreEqual(1, downstreamCalls);
        Assert.AreEqual(0, logger.Messages.Count);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
