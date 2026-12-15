namespace InvoiceValidation.Contracts;

public sealed record ValidationReportDto(Guid RunId, Guid VersionId, int VersionNo, Guid ProfileId, int ProfileVersion,
    string Status, bool SearchComplete, bool Synthetic, RuleResultDto[] Results, CandidateDto[] Candidates);

public sealed record RuleResultDto(string RuleCode, string FieldPath, string Outcome, string Severity,
    string Message, decimal? Actual, decimal? Expected, decimal? Delta, decimal? Tolerance);

public sealed record CandidateDto(Guid Id, Guid OtherVersionId, Guid OtherDocumentId, string Decision, bool IsCurrent,
    int? NumberDistance, decimal? NumberSimilarity, decimal? SupplierSimilarity);
