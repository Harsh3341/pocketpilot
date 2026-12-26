using System.Text.Json.Serialization;

namespace PocketPilot.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MissionContextKind { Convention, Decision, Finding }

public sealed record MissionContextEntry(
    string Id, string WorkspacePath, string? MissionId, string? TaskId,
    MissionContextKind Kind, string Source, string Content,
    DateTimeOffset UpdatedAt, DateTimeOffset ExpiresAt);

public sealed record AddMissionContextRequest(
    string MissionId, MissionContextKind Kind, string Source, string Content,
    string? TaskId = null, int? LifetimeDays = null);

public sealed record CorrectMissionContextRequest(
    string MissionId, string Id, string Content, int? LifetimeDays = null);

public sealed record RemoveMissionContextRequest(string MissionId, string Id);
