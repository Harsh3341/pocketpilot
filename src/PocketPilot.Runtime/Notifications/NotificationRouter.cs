using PocketPilot.Contracts;
using PocketPilot.Runtime.Events;

namespace PocketPilot.Runtime.Notifications;

/// <summary>
/// Manages Away Mode state, remote-channel notification routing policy,
/// and the "While You Were Away" event summary buffer.
/// </summary>
public sealed class NotificationRouter
{
    private const int MaxSummaryItems = 100;

    private readonly object _lock = new();
    private readonly RuntimeEventBus _eventBus;
    private readonly Func<string, string?> _sessionLabelResolver;
    private readonly List<AwaySummaryItemDto> _awayItems = new();
    private bool _awayEnabled;
    private DateTimeOffset? _awayEnabledAt;
    /// <summary>
    /// Subscribes to published runtime events and resolves session labels for away summaries.
    /// The summary buffer is bounded and is owned by this router instance.
    /// </summary>
    public NotificationRouter(
        RuntimeEventBus eventBus,
        Func<string, string?> sessionLabelResolver,
        bool initialAwayMode = false)
    {
        _eventBus = eventBus;
        _sessionLabelResolver = sessionLabelResolver;
        _awayEnabled = initialAwayMode;
        _awayEnabledAt = initialAwayMode ? DateTimeOffset.UtcNow : null;
        _eventBus.Published += ObserveEvent;
    }
    /// <summary>
    /// Returns the current Away Mode flag, enable time, and queued summary item count.
    /// The values are captured together under the router lock.
    /// </summary>
    public AwayModeStateDto GetState()
    {
        lock (_lock)
        {
            return new AwayModeStateDto(_awayEnabled, _awayEnabledAt, _awayItems.Count);
        }
    }
    /// <summary>
    /// Enables or disables Away Mode and returns the updated state snapshot.
    /// Disabling preserves queued events until the user reads or clears the summary.
    /// </summary>
    public AwayModeStateDto SetAwayMode(bool enabled)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AwayModeStateDto state;
        bool changed;

        lock (_lock)
        {
            changed = _awayEnabled != enabled;
            _awayEnabled = enabled;
            if (enabled && _awayEnabledAt is null)
            {
                _awayEnabledAt = now;
            }
            else if (!enabled)
            {
                // Keep queued summary items until the user reads/clears them on return
                _awayEnabledAt = _awayItems.Count > 0 ? _awayEnabledAt : null;
            }

            state = new AwayModeStateDto(_awayEnabled, _awayEnabledAt, _awayItems.Count);
        }

        if (changed)
        {
            _eventBus.Publish(new AwayModeChangedEvent(state.Enabled, state.EnabledAt, now));
        }

        return state;
    }
    /// <summary>
    /// Returns buffered events collected while Away Mode was active.
    /// When <paramref name="clear"/> is true, the returned items are removed atomically.
    /// </summary>
    public AwaySummaryDto GetAwaySummary(bool clear = false)
    {
        lock (_lock)
        {
            AwaySummaryDto summary = new(
                _awayEnabled,
                _awayEnabledAt,
                _awayItems.ToList());

            if (clear)
            {
                _awayItems.Clear();
                if (!_awayEnabled)
                    _awayEnabledAt = null;
            }

            return summary;
        }
    }

    /// <summary>
    /// Determines whether a remote messaging channel should emit a notification for this event.
    /// Approvals and questions are always forwarded; when Away Mode is enabled, high-signal
    /// completions and failures are prioritized while noisy mid-turn streaming is suppressed
    /// unless the turn originated on the same remote channel.
    /// </summary>
    /// <summary>
    /// Applies Away Mode and origin-channel policy to one outbound event.
    /// Events are not echoed to the channel that originated them.
    /// </summary>
    public bool ShouldNotifyRemote(RuntimeEvent ev, bool isOriginChannel)
    {
        bool away;
        lock (_lock) away = _awayEnabled;

        return ev switch
        {
            ApprovalRequestedEvent => true,
            ApprovalResolvedEvent => true,
            QuestionAskedEvent => true,
            QuestionResolvedEvent => true,
            TurnCompletedEvent => true,
            TurnFailedEvent => true,
            TurnStartedEvent => isOriginChannel || !away,
            TextDeltaEvent => isOriginChannel,
            ToolStartedEvent => isOriginChannel && !away,
            ToolOutputDeltaEvent => isOriginChannel && !away,
            ToolCompletedEvent => isOriginChannel && !away,
            ActivityNoteEvent => isOriginChannel && !away,
            FileChangedEvent => isOriginChannel && !away,
            _ => false,
        };
    }

    private void ObserveEvent(RuntimeEvent ev)
    {
        bool away;
        lock (_lock) away = _awayEnabled;
        if (!away) return;

        AwaySummaryItemDto? item = BuildSummaryItem(ev);
        if (item is null) return;

        lock (_lock)
        {
            _awayItems.Add(item);
            if (_awayItems.Count > MaxSummaryItems)
                _awayItems.RemoveAt(0);
        }
    }

    private AwaySummaryItemDto? BuildSummaryItem(RuntimeEvent ev)
    {
        string? label = ev.SessionId is not null ? _sessionLabelResolver(ev.SessionId) : null;

        return ev switch
        {
            TurnCompletedEvent completed => new AwaySummaryItemDto(
                Guid.NewGuid().ToString("N")[..10],
                "turn_completed",
                completed.SessionId,
                label,
                TrimPreview(completed.FinalText ?? "Turn completed.", 180),
                completed.Timestamp),

            TurnFailedEvent failed => new AwaySummaryItemDto(
                Guid.NewGuid().ToString("N")[..10],
                "turn_failed",
                failed.SessionId,
                label,
                TrimPreview(failed.Reason, 180),
                failed.Timestamp),

            ApprovalRequestedEvent approval => new AwaySummaryItemDto(
                Guid.NewGuid().ToString("N")[..10],
                "approval_requested",
                approval.Decision.SessionId,
                approval.Decision.SessionLabel ?? label,
                $"Approval requested for {approval.Decision.ToolName} ({approval.Decision.Source})",
                approval.Timestamp),

            QuestionAskedEvent question => new AwaySummaryItemDto(
                Guid.NewGuid().ToString("N")[..10],
                "question_asked",
                question.Decision.SessionId,
                question.Decision.SessionLabel ?? label,
                $"Question asked ({question.Questions.Count} item(s))",
                question.Timestamp),

            FileChangedEvent files when files.Paths.Count > 0 => new AwaySummaryItemDto(
                Guid.NewGuid().ToString("N")[..10],
                "file_changed",
                files.SessionId,
                label,
                $"{files.Paths.Count} file(s) {files.Status}: {string.Join(", ", files.Paths.Take(3))}",
                files.Timestamp),

            _ => null,
        };
    }

    private static string TrimPreview(string text, int maxLen)
    {
        string singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= maxLen ? singleLine : singleLine[..(maxLen - 1)] + "…";
    }
}
