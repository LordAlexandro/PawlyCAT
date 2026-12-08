using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public enum AgentChatMessageKind
{
    User = 0,
    Assistant = 1,
    ToolStep = 2,
    Notice = 3
}

public enum AgentChatNoticeTone
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public enum AgentChatToolState
{
    Running = 0,
    Completed = 1,
    Failed = 2
}

public sealed partial class AgentToolStepEntry : ObservableObject
{
    public string? ToolCallId { get; }
    public string ToolName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(IsCompleted))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(ToolStatusText))]
    private AgentChatToolState _toolState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    private string _summary;

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public bool IsRunning => ToolState == AgentChatToolState.Running;
    public bool IsCompleted => ToolState == AgentChatToolState.Completed;
    public bool IsFailed => ToolState == AgentChatToolState.Failed;

    public string ToolStatusText => ToolState switch
    {
        AgentChatToolState.Running => Loc.T("Loc.AgentChat.ToolRunning"),
        AgentChatToolState.Completed => Loc.T("Loc.AgentChat.ToolCompleted"),
        _ => Loc.T("Loc.AgentChat.ToolFailed")
    };

    public AgentToolStepEntry(
        string? toolCallId,
        string toolName,
        AgentChatToolState state = AgentChatToolState.Running,
        string? summary = null)
    {
        ToolCallId = toolCallId;
        ToolName = toolName;
        _toolState = state;
        _summary = AgentChatMessageItem.SummarizeSingleLine(summary);
    }

    public void Complete(bool isError, string? resultSummary)
    {
        ToolState = isError ? AgentChatToolState.Failed : AgentChatToolState.Completed;
        Summary = AgentChatMessageItem.SummarizeSingleLine(resultSummary);
    }

    public void NotifyLocalizationChanged() => OnPropertyChanged(nameof(ToolStatusText));
}

public sealed partial class AgentChatMessageItem : ObservableObject
{
    private readonly StringBuilder? _textBuilder;

    public AgentChatMessageKind Kind { get; }
    public AgentChatNoticeTone NoticeTone { get; }
    public string? ToolCallId { get; }
    public string ToolName { get; }
    public DateTimeOffset Timestamp { get; }

    public ObservableCollection<AgentToolStepEntry> ToolSteps { get; } = [];

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText))]
    [NotifyPropertyChangedFor(nameof(IsWaitingForResponse))]
    private string _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    private string _summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToolRunning))]
    [NotifyPropertyChangedFor(nameof(IsToolCompleted))]
    [NotifyPropertyChangedFor(nameof(IsToolFailed))]
    [NotifyPropertyChangedFor(nameof(ToolStatusText))]
    private AgentChatToolState _toolState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaitingForResponse))]
    private bool _isStreaming;

    public bool IsUser => Kind == AgentChatMessageKind.User;
    public bool IsAssistant => Kind == AgentChatMessageKind.Assistant;
    public bool IsToolStep => Kind == AgentChatMessageKind.ToolStep;
    public bool IsNotice => Kind == AgentChatMessageKind.Notice;

    public bool HasText => !string.IsNullOrEmpty(Text);
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public bool IsWaitingForResponse => IsAssistant && IsStreaming && string.IsNullOrEmpty(Text);

    public bool IsToolRunning => IsToolStep && ToolState == AgentChatToolState.Running;
    public bool IsToolCompleted => IsToolStep && ToolState == AgentChatToolState.Completed;
    public bool IsToolFailed => IsToolStep && ToolState == AgentChatToolState.Failed;

    public bool IsNoticeInfo => IsNotice && NoticeTone == AgentChatNoticeTone.Info;
    public bool IsNoticeSuccess => IsNotice && NoticeTone == AgentChatNoticeTone.Success;
    public bool IsNoticeWarning => IsNotice && NoticeTone == AgentChatNoticeTone.Warning;
    public bool IsNoticeError => IsNotice && NoticeTone == AgentChatNoticeTone.Error;

    public int ToolStepCount => ToolSteps.Count;

    public string ToolRoundTitle => ToolSteps.Count switch
    {
        0 => ToolName,
        1 => Loc.F("Loc.AgentChat.ToolRoundSingleTitleFormat", ToolSteps[0].ToolName),
        _ => Loc.F("Loc.AgentChat.ToolRoundTitleFormat", ToolSteps.Count)
    };

    public string ToolStatusText
    {
        get
        {
            if (ToolSteps.Count == 0)
            {
                return ToolState switch
                {
                    AgentChatToolState.Running => Loc.T("Loc.AgentChat.ToolRunning"),
                    AgentChatToolState.Completed => Loc.T("Loc.AgentChat.ToolCompleted"),
                    _ => Loc.T("Loc.AgentChat.ToolFailed")
                };
            }

            var runningCount = 0;
            var failedCount = 0;
            foreach (var step in ToolSteps)
            {
                if (step.ToolState == AgentChatToolState.Running)
                    runningCount++;
                else if (step.ToolState == AgentChatToolState.Failed)
                    failedCount++;
            }

            if (runningCount > 0)
            {
                if (ToolSteps.Count == 1)
                    return Loc.T("Loc.AgentChat.ToolRunning");

                var doneCount = ToolSteps.Count - runningCount;
                return Loc.F("Loc.AgentChat.ToolRoundRunningFormat", doneCount, ToolSteps.Count);
            }

            if (failedCount > 0)
            {
                return ToolSteps.Count == 1
                    ? Loc.T("Loc.AgentChat.ToolFailed")
                    : Loc.F("Loc.AgentChat.ToolRoundFailedCountFormat", failedCount);
            }

            return Loc.T("Loc.AgentChat.ToolCompleted");
        }
    }

    private AgentChatMessageItem(
        AgentChatMessageKind kind,
        string text,
        AgentChatNoticeTone noticeTone = AgentChatNoticeTone.Info,
        string? toolCallId = null,
        string toolName = "",
        AgentChatToolState toolState = AgentChatToolState.Running,
        string summary = "",
        bool isStreaming = false)
    {
        Kind = kind;
        NoticeTone = noticeTone;
        ToolCallId = toolCallId;
        ToolName = toolName;
        Timestamp = DateTimeOffset.Now;
        _text = text;
        _summary = summary;
        _toolState = toolState;
        _isStreaming = isStreaming;

        if (kind == AgentChatMessageKind.Assistant)
        {
            _textBuilder = new StringBuilder(text);
        }
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    public static AgentChatMessageItem CreateUser(string text) =>
        new(AgentChatMessageKind.User, text);

    public static AgentChatMessageItem CreateAssistant(bool isStreaming = true, string initialText = "") =>
        new(AgentChatMessageKind.Assistant, initialText, isStreaming: isStreaming);

    public static AgentChatMessageItem CreateToolRound(
        string? toolCallId,
        string toolName,
        AgentChatToolState state = AgentChatToolState.Running,
        string? summary = null)
    {
        var item = new AgentChatMessageItem(
            AgentChatMessageKind.ToolStep,
            string.Empty,
            toolCallId: toolCallId,
            toolName: toolName,
            toolState: state,
            summary: SummarizeSingleLine(summary));
        item.AddToolStep(toolCallId, toolName, state, summary);
        return item;
    }

    public static AgentChatMessageItem CreateToolStep(
        string? toolCallId,
        string toolName,
        AgentChatToolState state = AgentChatToolState.Running,
        string? summary = null) =>
        CreateToolRound(toolCallId, toolName, state, summary);

    public static AgentChatMessageItem CreateNotice(AgentChatNoticeTone tone, string text) =>
        new(AgentChatMessageKind.Notice, text, noticeTone: tone);

    public AgentToolStepEntry AddToolStep(
        string? toolCallId,
        string toolName,
        AgentChatToolState state = AgentChatToolState.Running,
        string? summary = null)
    {
        var entry = new AgentToolStepEntry(toolCallId, toolName, state, summary);
        ToolSteps.Add(entry);
        RefreshToolRoundState();
        return entry;
    }

    public AgentToolStepEntry? FindRunningStep(string? toolCallId, string toolName)
    {
        if (!string.IsNullOrEmpty(toolCallId))
        {
            for (var i = ToolSteps.Count - 1; i >= 0; i--)
            {
                var entry = ToolSteps[i];
                if (entry.IsRunning &&
                    string.Equals(entry.ToolCallId, toolCallId, StringComparison.Ordinal))
                {
                    return entry;
                }
            }
        }

        for (var i = ToolSteps.Count - 1; i >= 0; i--)
        {
            var entry = ToolSteps[i];
            if (entry.IsRunning &&
                string.Equals(entry.ToolName, toolName, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    public void CompleteToolStep(AgentToolStepEntry step, bool isError, string? resultSummary)
    {
        step.Complete(isError, resultSummary);
        RefreshToolRoundState();
    }

    public void RefreshToolRoundState()
    {
        if (ToolSteps.Count == 0)
            return;

        var hasRunning = false;
        var hasFailed = false;
        foreach (var step in ToolSteps)
        {
            if (step.ToolState == AgentChatToolState.Running)
                hasRunning = true;
            else if (step.ToolState == AgentChatToolState.Failed)
                hasFailed = true;
        }

        ToolState = hasRunning
            ? AgentChatToolState.Running
            : hasFailed
                ? AgentChatToolState.Failed
                : AgentChatToolState.Completed;

        Summary = ToolSteps[^1].Summary;
        OnPropertyChanged(nameof(ToolStepCount));
        OnPropertyChanged(nameof(ToolRoundTitle));
        OnPropertyChanged(nameof(ToolStatusText));
    }

    public void AppendDelta(string delta)
    {
        if (string.IsNullOrEmpty(delta))
            return;

        if (_textBuilder is not null)
        {
            _textBuilder.Append(delta);
            Text = _textBuilder.ToString();
        }
        else
        {
            Text += delta;
        }
    }

    public void CompleteTool(bool isError, string? resultSummary)
    {
        if (ToolSteps.Count > 0)
        {
            CompleteToolStep(ToolSteps[^1], isError, resultSummary);
            return;
        }

        ToolState = isError ? AgentChatToolState.Failed : AgentChatToolState.Completed;
        Summary = SummarizeSingleLine(resultSummary);
    }

    public void NotifyLocalizationChanged()
    {
        if (!IsToolStep)
            return;

        foreach (var step in ToolSteps)
            step.NotifyLocalizationChanged();

        OnPropertyChanged(nameof(ToolRoundTitle));
        OnPropertyChanged(nameof(ToolStatusText));
    }

    public static string SummarizeSingleLine(string? raw, int maxLength = 140)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var builder = new StringBuilder(Math.Min(raw.Length, maxLength + 4));
        var previousWhitespace = false;
        foreach (var ch in raw.AsSpan().Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWhitespace)
                {
                    builder.Append(' ');
                    previousWhitespace = true;
                }
            }
            else
            {
                builder.Append(ch);
                previousWhitespace = false;
            }

            if (builder.Length > maxLength)
            {
                builder.Length = maxLength;
                builder.Append('…');
                break;
            }
        }

        return builder.ToString().Trim();
    }
}
