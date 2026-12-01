using Amazon.S3;
using Amazon.S3.Model;
using Amazon.Runtime;
using Clienta.Api.Controllers;
using Clienta.Api.Data;
using Clienta.Api.DTOs;
using Clienta.Api.Entities;
using Clienta.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Security.Claims;
using System.Text.Json;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Clienta.Api.IntegrationTests;

[TestClass]
public class InterpreterMarkerAnnotationTests
{
    [TestMethod]
    public async Task AssignedInterpreter_CreatesSharedMarker_VisibleFromClinicAnnotations()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id);
        var request = new CreateImagingAnnotationRequest(
            fixture.Instance.Id, 1, "marker-uid", "LMarker",
            JsonDocument.Parse("{\"data\":{\"handles\":{\"points\":[[1,2,0]]}},\"metadata\":{}}" ).RootElement,
            "L");

        var created = await controller.CreateInstanceMarker(fixture.Request.Id, fixture.Instance.Id, request, CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(created);

        var annotation = await context.ImagingAnnotations.SingleAsync();
        Assert.AreEqual("LMarker", annotation.ToolName);
        Assert.AreEqual(fixture.Instance.Id, annotation.ImagingInstanceId);
        Assert.AreEqual(fixture.Interpreter.Id, annotation.CreatedByUserId);

        var sharedView = new ImagingAnnotationsController(context, fixture.TenantContext, NullLogger<ImagingAnnotationsController>.Instance);
        var loaded = await sharedView.GetAnnotations(fixture.Instance.Id, 1, CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(loaded);
        Assert.AreEqual(1, ((IEnumerable<ImagingAnnotationDto>)((OkObjectResult)loaded).Value!).Count());

        var interpreterView = await controller.GetInstanceAnnotations(fixture.Request.Id, fixture.Instance.Id, 1, CancellationToken.None);
        Assert.IsInstanceOfType<OkObjectResult>(interpreterView);
        var visibleMarker = ((IEnumerable<ImagingAnnotationDto>)((OkObjectResult)interpreterView).Value!).Single();
        Assert.AreEqual(annotation.Id, visibleMarker.Id);
    }

    [TestMethod]
    public async Task InterpreterMarkerWrites_RequireAssignedRequestAndMarkerOnlyRows()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id);
        var payload = JsonDocument.Parse("{\"data\":{\"label\":\"L\"},\"metadata\":{}}" ).RootElement;
        var create = new CreateImagingAnnotationRequest(fixture.Instance.Id, 1, "marker-uid", "LMarker", payload, "L");

        var wrongAssignment = await controller.CreateInstanceMarker(Guid.NewGuid(), fixture.Instance.Id, create, CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(wrongAssignment);

        context.ImagingAnnotations.Add(new ImagingAnnotation
        {
            Id = Guid.NewGuid(), TenantId = fixture.Tenant.Id, ImagingInstanceId = fixture.Instance.Id,
            FrameNumber = 1, AnnotationUid = "measurement-uid", ToolName = "Length",
            Geometry = "{}", CreatedByUserId = fixture.Interpreter.Id,
        });
        await context.SaveChangesAsync();
        var nonMarkerId = await context.ImagingAnnotations.Select(item => item.Id).SingleAsync();
        var rejectedMutation = await controller.DeleteInstanceMarker(fixture.Request.Id, nonMarkerId, CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(rejectedMutation);

        var result = await controller.CreateInstanceMarker(fixture.Request.Id, fixture.Instance.Id,
            create with { ToolName = "ArrowAnnotate", Label = "L" }, CancellationToken.None);
        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
    }

    [TestMethod]
    public async Task InterpreterCannotMutateMarkerOutsideAssignedStudy()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var otherStudy = new ImagingStudy
        {
            Id = Guid.NewGuid(), TenantId = fixture.Tenant.Id, ClientId = fixture.Client.Id,
            AccessionNumber = "A2", StudyInstanceUID = "study-2", Modality = "XR",
            LocalStoragePath = "", StorageStatus = ImagingStudyStorageStatuses.Local,
        };
        context.ImagingStudies.Add(otherStudy);
        var otherSeries = new ImagingSeries
        {
            Id = Guid.NewGuid(), TenantId = fixture.Tenant.Id, ImagingStudyId = otherStudy.Id,
            SeriesInstanceUID = "series-2", Modality = "XR",
        };
        context.ImagingSeries.Add(otherSeries);
        var otherInstance = new ImagingInstance
        {
            Id = Guid.NewGuid(), TenantId = fixture.Tenant.Id, ImagingStudyId = otherStudy.Id,
            ImagingSeriesId = otherSeries.Id, SOPInstanceUID = "instance-2", SOPClassUID = "class",
            LocalFilePath = "", StorageStatus = ImagingStudyStorageStatuses.Local,
        };
        context.ImagingInstances.Add(otherInstance);
        var marker = new ImagingAnnotation
        {
            Id = Guid.NewGuid(), TenantId = fixture.Tenant.Id, ImagingInstanceId = otherInstance.Id,
            FrameNumber = 1, AnnotationUid = "outside-marker", ToolName = "RMarker", Label = "R",
            Geometry = "{}", CreatedByUserId = fixture.Interpreter.Id,
        };
        context.ImagingAnnotations.Add(marker);
        await context.SaveChangesAsync();

        var controller = fixture.CreateController(context, fixture.Interpreter.Id);
        var update = await controller.UpdateInstanceMarker(fixture.Request.Id, marker.Id,
            new UpdateImagingAnnotationRequest(JsonDocument.Parse("{\"data\":{}}" ).RootElement, "R"), CancellationToken.None);
        var delete = await controller.DeleteInstanceMarker(fixture.Request.Id, marker.Id, CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(update);
        Assert.IsInstanceOfType<NotFoundResult>(delete);
        Assert.IsTrue(await context.ImagingAnnotations.AnyAsync(item => item.Id == marker.Id));
    }

    [TestMethod]
    public async Task MarkerWrites_RequireInterpreterRole()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id, "Owner");
        var payload = JsonDocument.Parse("{\"data\":{}}" ).RootElement;
        var result = await controller.CreateInstanceMarker(fixture.Request.Id, fixture.Instance.Id,
            new CreateImagingAnnotationRequest(fixture.Instance.Id, 1, "unauthorized", "LMarker", payload, "L"),
            CancellationToken.None);

        Assert.IsInstanceOfType<ForbidResult>(result);
        Assert.AreEqual(0, await context.ImagingAnnotations.CountAsync());
    }

    [TestMethod]
    public async Task GetInstanceFile_ReturnsS3StreamAndLogsOnePerformanceEntry()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var storedInstance = await context.ImagingInstances.SingleAsync(instance => instance.Id == fixture.Instance.Id);
        storedInstance.StorageStatus = ImagingStudyStorageStatuses.LocalAndS3;
        storedInstance.S3Bucket = "test-bucket";
        storedInstance.S3Key = "dicom/instance.dcm";
        await context.SaveChangesAsync();

        using var s3 = new TrackingS3Client();
        var logger = new CapturingLogger<InterpreterPortalController>();
        var controller = fixture.CreateController(
            context,
            fixture.Interpreter.Id,
            s3Client: s3,
            logger: logger);

        var result = await controller.GetInstanceFile(
            fixture.Request.Id,
            fixture.Instance.Id,
            CancellationToken.None);

        Assert.IsInstanceOfType<FileStreamResult>(result);
        var file = (FileStreamResult)result;
        Assert.AreSame(s3.ResponseStream, file.FileStream);
        Assert.AreEqual("application/dicom", file.ContentType);
        Assert.AreEqual("instance.dcm", file.FileDownloadName);
        Assert.AreEqual(1, s3.GetObjectCalls);

        var performanceEntries = logger.Messages
            .Where(message => message.Contains("[DICOM-PERF]", StringComparison.Ordinal))
            .ToArray();
        Assert.AreEqual(1, performanceEntries.Length);
        StringAssert.Contains(performanceEntries[0], $"RequestId={fixture.Request.Id}");
        StringAssert.Contains(performanceEntries[0], $"InstanceId={fixture.Instance.Id}");
        StringAssert.Contains(performanceEntries[0], "ViewerContextHit=False");
        StringAssert.Contains(performanceEntries[0], "RequestLookupMs=");
        StringAssert.Contains(performanceEntries[0], "InstanceLookupMs=");
        StringAssert.Contains(performanceEntries[0], "S3GetObjectMs=");
        StringAssert.Contains(performanceEntries[0], "ControllerBeforeStreamMs=");

        file.FileStream.Dispose();
    }

    [TestMethod]
    public async Task GetInstanceFile_RejectsContextInstanceOutsideAuthorizedStudyBeforeS3()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var otherStudy = new ImagingStudy
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            ClientId = fixture.Client.Id,
            AccessionNumber = "A2",
            StudyInstanceUID = "study-2",
            Modality = "XR",
            LocalStoragePath = "",
            StorageStatus = ImagingStudyStorageStatuses.Local,
        };
        var otherSeries = new ImagingSeries
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            ImagingStudyId = otherStudy.Id,
            SeriesInstanceUID = "series-2",
            Modality = "XR",
        };
        var otherInstance = new ImagingInstance
        {
            Id = Guid.NewGuid(),
            TenantId = fixture.Tenant.Id,
            ImagingStudyId = otherStudy.Id,
            ImagingSeriesId = otherSeries.Id,
            SOPInstanceUID = "instance-2",
            SOPClassUID = "class",
            LocalFilePath = "",
            StorageStatus = ImagingStudyStorageStatuses.LocalAndS3,
            S3Bucket = "other-bucket",
            S3Key = "other/study.dcm",
        };
        context.ImagingStudies.Add(otherStudy);
        context.ImagingSeries.Add(otherSeries);
        context.ImagingInstances.Add(otherInstance);
        await context.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var viewerContextService = new InterpreterViewerContextService(cache, TimeProvider.System);
        var created = viewerContextService.Create(
            fixture.Tenant.Id,
            fixture.Interpreter.Id,
            fixture.Request.Id,
            fixture.Study.Id,
            [new InterpreterViewerInstanceMetadata(
                fixture.Instance.Id,
                ImagingStudyStorageStatuses.LocalAndS3,
                "authorized-bucket",
                "authorized/instance.dcm")]);
        using var s3 = new TrackingS3Client();
        var controller = fixture.CreateController(context, fixture.Interpreter.Id, s3Client: s3);
        controller.ControllerContext.HttpContext.Request.Method = HttpMethods.Get;
        controller.ControllerContext.HttpContext.Request.Path =
            $"/api/interpreter/interpretation-requests/{fixture.Request.Id}/instances/{otherInstance.Id}/file";
        InterpreterViewerContextHttpContext.SetLookup(
            controller.ControllerContext.HttpContext,
            viewerContextService.TryResolve(
                created.ViewerSessionToken,
                fixture.Tenant.Id,
                fixture.Interpreter.Id,
                fixture.Request.Id,
                otherInstance.Id));

        var result = await controller.GetInstanceFile(
            fixture.Request.Id,
            otherInstance.Id,
            CancellationToken.None);

        Assert.IsInstanceOfType<NotFoundResult>(result);
        Assert.AreEqual(0, s3.GetObjectCalls);
    }

    [TestMethod]
    public async Task GetCase_CreatesBoundViewerContextWithoutReturningS3Metadata()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        await using var context = fixture.CreateContext();
        var storedInstance = await context.ImagingInstances.SingleAsync(instance => instance.Id == fixture.Instance.Id);
        storedInstance.StorageStatus = ImagingStudyStorageStatuses.LocalAndS3;
        storedInstance.S3Bucket = "private-bucket";
        storedInstance.S3Key = "private/object-key";
        await context.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var viewerContextService = new InterpreterViewerContextService(cache, TimeProvider.System);
        var controller = fixture.CreateController(
            context,
            fixture.Interpreter.Id,
            viewerContextService: viewerContextService);

        var result = await controller.GetCase(fixture.Request.Id, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        var caseDto = (InterpreterCaseDto)((OkObjectResult)result).Value!;
        Assert.IsFalse(string.IsNullOrWhiteSpace(caseDto.ViewerSessionToken));
        Assert.IsNotNull(caseDto.ViewerSessionExpiresAt);
        Assert.IsFalse(JsonSerializer.Serialize(caseDto).Contains("private-bucket", StringComparison.Ordinal));
        Assert.IsFalse(JsonSerializer.Serialize(caseDto).Contains("private/object-key", StringComparison.Ordinal));

        var resolved = viewerContextService.TryResolve(
            caseDto.ViewerSessionToken!,
            fixture.Tenant.Id,
            fixture.Interpreter.Id,
            fixture.Request.Id,
            fixture.Instance.Id);
        Assert.IsTrue(resolved.IsHit);
        Assert.AreEqual("private-bucket", resolved.Instance!.S3Bucket);
        Assert.AreEqual("private/object-key", resolved.Instance.S3Key);

        var unauthorizedController = fixture.CreateController(
            context,
            Guid.NewGuid(),
            viewerContextService: viewerContextService);
        var unauthorizedResult = await unauthorizedController.GetCase(
            fixture.Request.Id,
            CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(unauthorizedResult);
    }

    [TestMethod]
    public async Task GetInstanceFile_ValidViewerContextUsesCachedMetadataWithoutDatabaseLookups()
    {
        await using var fixture = await MarkerFixture.CreateAsync();
        var commandCounter = new CountingDbCommandInterceptor();
        await using var context = fixture.CreateContext(commandCounter);
        var storedInstance = await context.ImagingInstances.SingleAsync(instance => instance.Id == fixture.Instance.Id);
        storedInstance.StorageStatus = ImagingStudyStorageStatuses.LocalAndS3;
        storedInstance.S3Bucket = "cached-bucket";
        storedInstance.S3Key = "cached/instance.dcm";
        await context.SaveChangesAsync();
        commandCounter.Reset();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var viewerContextService = new InterpreterViewerContextService(cache, TimeProvider.System);
        var created = viewerContextService.Create(
            fixture.Tenant.Id,
            fixture.Interpreter.Id,
            fixture.Request.Id,
            fixture.Study.Id,
            [new InterpreterViewerInstanceMetadata(
                fixture.Instance.Id,
                ImagingStudyStorageStatuses.LocalAndS3,
                "cached-bucket",
                "cached/instance.dcm")]);
        using var s3 = new TrackingS3Client();
        var logger = new CapturingLogger<InterpreterPortalController>();
        var controller = fixture.CreateController(
            context,
            fixture.Interpreter.Id,
            s3Client: s3,
            logger: logger);
        controller.ControllerContext.HttpContext.Request.Method = HttpMethods.Get;
        controller.ControllerContext.HttpContext.Request.Path =
            $"/api/interpreter/interpretation-requests/{fixture.Request.Id}/instances/{fixture.Instance.Id}/file";
        InterpreterViewerContextHttpContext.SetLookup(
            controller.ControllerContext.HttpContext,
            viewerContextService.TryResolve(
                created.ViewerSessionToken,
                fixture.Tenant.Id,
                fixture.Interpreter.Id,
                fixture.Request.Id,
                fixture.Instance.Id));

        var result = await controller.GetInstanceFile(
            fixture.Request.Id,
            fixture.Instance.Id,
            CancellationToken.None);

        Assert.IsInstanceOfType<FileStreamResult>(result);
        var file = (FileStreamResult)result;
        Assert.AreSame(s3.ResponseStream, file.FileStream);
        Assert.AreEqual("cached-bucket", s3.LastBucketName);
        Assert.AreEqual("cached/instance.dcm", s3.LastKey);
        Assert.AreEqual(0, commandCounter.CommandCount);

        var performanceEntry = logger.Messages.Single(message =>
            message.Contains("[DICOM-PERF]", StringComparison.Ordinal));
        StringAssert.Contains(performanceEntry, "ViewerContextHit=True");
        StringAssert.Contains(performanceEntry, "RequestLookupMs=0");
        StringAssert.Contains(performanceEntry, "InstanceLookupMs=0");

        file.FileStream.Dispose();
    }

    private sealed class TrackingS3Client : AmazonS3Client
    {
        public TrackingS3Client() : base(new AnonymousAWSCredentials(), new AmazonS3Config
        {
            ServiceURL = "http://localhost",
            ForcePathStyle = true,
        }) { }

        public MemoryStream ResponseStream { get; } = new(new byte[] { 1, 2, 3 }, writable: false);
        public int GetObjectCalls { get; private set; }
        public string? LastBucketName { get; private set; }
        public string? LastKey { get; private set; }

        public override Task<GetObjectResponse> GetObjectAsync(
            GetObjectRequest request,
            CancellationToken cancellationToken = default)
        {
            GetObjectCalls++;
            LastBucketName = request.BucketName;
            LastKey = request.Key;
            return Task.FromResult(new GetObjectResponse { ResponseStream = ResponseStream });
        }
    }

    private sealed class CountingDbCommandInterceptor : DbCommandInterceptor
    {
        public int CommandCount { get; private set; }

        public void Reset() => CommandCount = 0;

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            CommandCount++;
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            CommandCount++;
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result)
        {
            CommandCount++;
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            CommandCount++;
            return ValueTask.FromResult(result);
        }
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

internal sealed class MarkerFixture : IAsyncDisposable
{
    private readonly string _dbPath;
    private MarkerFixture(string dbPath) => _dbPath = dbPath;

    public required Tenant Tenant { get; init; }
    public required User Interpreter { get; init; }
    public required Client Client { get; init; }
    public required ImagingStudy Study { get; init; }
    public required ImagingSeries Series { get; init; }
    public required ImagingInstance Instance { get; init; }
    public required InterpretationRequest Request { get; init; }
    public required TestTenantContext TenantContext { get; init; }

    public static async Task<MarkerFixture> CreateAsync()
    {
        var fixture = new MarkerFixture(Path.Combine(Path.GetTempPath(), $"marker-tests-{Guid.NewGuid():N}.db"))
        {
            TenantContext = new TestTenantContext(),
            Tenant = new Tenant { Id = Guid.NewGuid(), Name = "Marker Tenant", Subdomain = $"marker-{Guid.NewGuid():N}" },
            Interpreter = new User { Id = Guid.NewGuid(), TenantId = Guid.Empty, Email = "interpreter@test.local", PasswordHash = "hash", Role = "Interpreter" },
            Client = new Client { Id = Guid.NewGuid(), TenantId = Guid.Empty, FullName = "Marker Client" },
            Study = new ImagingStudy { Id = Guid.NewGuid(), TenantId = Guid.Empty, ClientId = Guid.Empty, AccessionNumber = "A1", StudyInstanceUID = "study-1", Modality = "XR", LocalStoragePath = "", StorageStatus = ImagingStudyStorageStatuses.Local },
            Series = new ImagingSeries { Id = Guid.NewGuid(), TenantId = Guid.Empty, ImagingStudyId = Guid.Empty, SeriesInstanceUID = "series-1", Modality = "XR" },
            Instance = new ImagingInstance { Id = Guid.NewGuid(), TenantId = Guid.Empty, ImagingStudyId = Guid.Empty, ImagingSeriesId = Guid.Empty, SOPInstanceUID = "instance-1", SOPClassUID = "class", LocalFilePath = "", StorageStatus = ImagingStudyStorageStatuses.Local },
            Request = new InterpretationRequest { Id = Guid.NewGuid(), TenantId = Guid.Empty, ImagingOrderId = Guid.NewGuid(), ImagingStudyId = Guid.Empty, AssignedInterpreterId = Guid.Empty, RequestedByUserId = Guid.Empty },
        };
        fixture.Interpreter.TenantId = fixture.Tenant.Id;
        fixture.Client.TenantId = fixture.Tenant.Id;
        fixture.Study.TenantId = fixture.Tenant.Id;
        fixture.Study.ClientId = fixture.Client.Id;
        fixture.Series.TenantId = fixture.Tenant.Id;
        fixture.Series.ImagingStudyId = fixture.Study.Id;
        fixture.Instance.TenantId = fixture.Tenant.Id;
        fixture.Instance.ImagingStudyId = fixture.Study.Id;
        fixture.Instance.ImagingSeriesId = fixture.Series.Id;
        fixture.Request.TenantId = fixture.Tenant.Id;
        fixture.Request.ImagingStudyId = fixture.Study.Id;
        fixture.Request.AssignedInterpreterId = fixture.Interpreter.Id;
        fixture.Request.RequestedByUserId = fixture.Interpreter.Id;
        fixture.TenantContext.SetTenant(fixture.Tenant.Id);
        fixture.TenantContext.SetUserId(fixture.Interpreter.Id);

        await using var context = fixture.CreateContext();
        await context.Database.EnsureCreatedAsync();
        context.Tenants.Add(fixture.Tenant);
        await context.SaveChangesAsync();
        context.Users.Add(fixture.Interpreter);
        context.Clients.Add(fixture.Client);
        await context.SaveChangesAsync();
        fixture.Tenant.OwnerUserId = fixture.Interpreter.Id;
        await context.SaveChangesAsync();
        context.ImagingStudies.Add(fixture.Study);
        await context.SaveChangesAsync();
        context.ImagingSeries.Add(fixture.Series);
        await context.SaveChangesAsync();
        context.ImagingInstances.Add(fixture.Instance);
        context.ImagingOrders.Add(new ImagingOrder
        {
            Id = fixture.Request.ImagingOrderId, TenantId = fixture.Tenant.Id, ClientId = fixture.Client.Id,
            AccessionNumber = "A1", Modality = "XR", ScheduledStartTime = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();
        context.InterpretationRequests.Add(fixture.Request);
        await context.SaveChangesAsync();
        return fixture;
    }

    public AppDbContext CreateContext(DbCommandInterceptor? interceptor = null)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}");
        if (interceptor != null)
            optionsBuilder.AddInterceptors(interceptor);

        return new AppDbContext(optionsBuilder.Options, TenantContext);
    }

    public InterpreterPortalController CreateController(
        AppDbContext context,
        Guid actingUserId,
        string role = "Interpreter",
        IAmazonS3? s3Client = null,
        ILogger<InterpreterPortalController>? logger = null,
        IInterpreterViewerContextService? viewerContextService = null)
    {
        TenantContext.SetUserId(actingUserId);
        var controller = new InterpreterPortalController(
            context, TenantContext, s3Client ?? (IAmazonS3)null!, logger ?? NullLogger<InterpreterPortalController>.Instance,
            new ConfigurationBuilder().Build(),
            new InterpretationPdfService((IAmazonS3)null!, new ConfigurationBuilder().Build(), NullLogger<InterpretationPdfService>.Instance),
            new InterpreterWorkSummaryService(context, TenantContext),
            viewerContextService);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("tenant_id", TenantContext.TenantId.ToString()),
                    new Claim(ClaimTypes.NameIdentifier, actingUserId.ToString()),
                    new Claim(ClaimTypes.Role, role),
                }, "test")),
            },
        };
        return controller;
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
        return ValueTask.CompletedTask;
    }
}