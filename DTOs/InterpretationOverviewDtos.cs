namespace Clienta.Api.DTOs;

public sealed record InterpretationOverviewResponse(
    InterpretationOverviewSummaryDto Summary,
    IReadOnlyList<InterpretationOverviewItemDto> Items,
    InterpretationOverviewPaginationDto Pagination);

public sealed record InterpretationOverviewSummaryDto(
    int TotalExams,
    int NotSentCount,
    int PendingCount,
    int CompletedCount);

public sealed record InterpretationOverviewPaginationDto(
    int Page,
    int PageSize,
    int TotalCount);

public sealed record InterpretationOverviewItemDto(
    Guid ImagingOrderId,
    Guid ImagingStudyId,
    string AccessionNumber,
    Guid ClientId,
    string ClientFullName,
    string? ClientIdNumber,
    string Modality,
    DateTime ReceivedAt,
    string OverviewStatus,
    Guid? InterpretationRequestId,
    string? ActualInterpretationStatus,
    DateTime? RequestedAt,
    Guid? InterpreterId,
    string? InterpreterName,
    DateTime? CompletedAt,
    DateTime? SentToClientAt,
    bool HasReportPdf);
