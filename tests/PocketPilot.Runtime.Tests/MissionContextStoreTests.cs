using PocketPilot.Contracts;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionContextStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-context-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteSessionStore _sessions;
    private readonly TestClock _clock = new();
    private readonly MissionContextStore _context;

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public MissionContextStoreTests()
    {
        _sessions = new SqliteSessionStore(_directory);
        _context = new MissionContextStore(_sessions.DatabasePath, _clock);
    }

    [Fact]
    public void Retrieve_ScopesConventionsDecisionsAndDependencyFindings()
    {
        MissionDto mission = _sessions.CreateMission(Path.Combine(_directory, "workspace"), "Goal");
        MissionDto sameWorkspace = _sessions.CreateMission(Path.Combine(_directory, "workspace"), "Other");
        MissionDto otherWorkspace = _sessions.CreateMission(Path.Combine(_directory, "other"), "Other");
        MissionTaskDto first = _sessions.AddMissionTask(new(mission.Id, "First", "worker", TaskId: "first"));
        MissionTaskDto second = _sessions.AddMissionTask(new(mission.Id, "Second", "worker", DependsOn: [first.Id], TaskId: "second"));
        MissionTaskDto unrelated = _sessions.AddMissionTask(new(mission.Id, "Unrelated", "worker", TaskId: "unrelated"));

        var convention = _context.Add(mission.Id, MissionContextKind.Convention, "README.md", "Use tabs");
        var decision = _context.Add(mission.Id, MissionContextKind.Decision, "meeting:1", "Use SQLite");
        var finding = _context.Add(mission.Id, MissionContextKind.Finding, "src/a.cs:4", "API is ready", first.Id);
        _context.Add(mission.Id, MissionContextKind.Finding, "src/b.cs", "Unrelated", unrelated.Id);
        _context.Add(sameWorkspace.Id, MissionContextKind.Decision, "meeting:2", "Other mission");
        _context.Add(otherWorkspace.Id, MissionContextKind.Convention, "README", "Other workspace");

        var reopened = new MissionContextStore(_sessions.DatabasePath, _clock);
        var results = reopened.Retrieve(mission.Id, second.Id);
        Assert.Equal(3, results.Count);
        Assert.Contains(results, item => item.Id == convention.Id);
        Assert.Contains(results, item => item.Id == decision.Id);
        Assert.Contains(results, item => item.Id == finding.Id);
        Assert.Equal(4, reopened.Inspect(mission.Id).Count);
        Assert.Single(reopened.Retrieve(sameWorkspace.Id).Where(item => item.Kind == MissionContextKind.Convention));
        Assert.DoesNotContain(reopened.Retrieve(sameWorkspace.Id), item => item.Id == decision.Id);
        Assert.Throws<InvalidOperationException>(() => reopened.Retrieve(sameWorkspace.Id, first.Id));
    }

    [Fact]
    public void CorrectRemoveAndExpiry_AreScopedAndBounded()
    {
        MissionDto mission = _sessions.CreateMission(Path.Combine(_directory, "workspace"), "Goal");
        MissionDto other = _sessions.CreateMission(Path.Combine(_directory, "other"), "Goal");
        var item = _context.Add(mission.Id, MissionContextKind.Decision, "source:1", "Original", lifetime: TimeSpan.FromSeconds(2));
        Assert.False(_context.Correct(other.Id, item.Id, "Wrong"));
        Assert.False(_context.Remove(other.Id, item.Id));
        _clock.Now += TimeSpan.FromSeconds(3);
        Assert.Empty(_context.Retrieve(mission.Id));
        Assert.Single(_context.Retrieve(mission.Id, includeExpired: true));
        Assert.True(_context.Correct(mission.Id, item.Id, "Corrected"));
        Assert.Equal("Corrected", Assert.Single(_context.Retrieve(mission.Id)).Content);
        Assert.Empty(_context.Retrieve(mission.Id, maxCharacters: 2));
        Assert.True(_context.Remove(mission.Id, item.Id));
        Assert.False(_context.Remove(mission.Id, item.Id));
        Assert.Throws<ArgumentException>(() => _context.Add(mission.Id, MissionContextKind.Decision, "", "Text"));
        Assert.Throws<ArgumentException>(() => _context.Add(mission.Id, MissionContextKind.Decision, "source", new string('x', 4097)));
        Assert.Throws<ArgumentOutOfRangeException>(() => _context.Retrieve(mission.Id, limit: 51));
        Assert.Throws<ArgumentOutOfRangeException>(() => _context.Add(mission.Id, MissionContextKind.Decision, "source", "Text", lifetime: TimeSpan.FromDays(91)));
    }

    public void Dispose()
    {
        _sessions.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
