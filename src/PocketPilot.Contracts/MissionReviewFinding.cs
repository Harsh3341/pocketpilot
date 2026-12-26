namespace PocketPilot.Contracts;

public sealed record MissionReviewFindingDto(string Id, string MissionId, string CandidateId,
    string Path, int Line, string Severity, string Message, DateTimeOffset CreatedAt);

public sealed record AddMissionReviewFindingRequest(string MissionId, string CandidateId,
    string Path, int Line, string Severity, string Message);

public sealed record RemoveMissionReviewFindingRequest(string MissionId, string CandidateId, string FindingId);
