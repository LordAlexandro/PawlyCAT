using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace PawlyCAT.Desktop.Controls;

public sealed partial class TmSourceDiff : TextBlock
{
    private const int MaxDiffCells = 65_536;

    public static readonly StyledProperty<string?> MemoryTextProperty =
        AvaloniaProperty.Register<TmSourceDiff, string?>(nameof(MemoryText));

    public static readonly StyledProperty<string?> CurrentTextProperty =
        AvaloniaProperty.Register<TmSourceDiff, string?>(nameof(CurrentText));

    public string? MemoryText
    {
        get => GetValue(MemoryTextProperty);
        set => SetValue(MemoryTextProperty, value);
    }

    public string? CurrentText
    {
        get => GetValue(CurrentTextProperty);
        set => SetValue(CurrentTextProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    static TmSourceDiff()
    {
        MemoryTextProperty.Changed.AddClassHandler<TmSourceDiff>((control, _) => control.RebuildInlines());
        CurrentTextProperty.Changed.AddClassHandler<TmSourceDiff>((control, _) => control.RebuildInlines());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        RebuildInlines();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) => RebuildInlines();

    private void RebuildInlines()
    {
        var inlines = Inlines ??= new InlineCollection();
        inlines.Clear();
        var memory = MemoryText ?? string.Empty;
        var current = CurrentText ?? string.Empty;
        var addedForeground = FindBrush("PawlySuccessBrush");
        var removedForeground = FindBrush("PawlyDangerBrush");

        var afterUnspacedRemoval = false;
        foreach (var part in BuildDiff(memory, current))
        {
            var run = new Run(part.Text);
            if (part.Change == Change.Added)
            {
                if (afterUnspacedRemoval && !char.IsWhiteSpace(part.Text[0]))
                    inlines.Add(new InlineUIContainer { Child = new Border { Width = 3, Height = 1 } });
                if (addedForeground is not null) run.Foreground = addedForeground;
                run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
            }
            else if (part.Change == Change.Removed)
            {
                if (removedForeground is not null) run.Foreground = removedForeground;
                run.TextDecorations = Avalonia.Media.TextDecorations.Strikethrough;
            }
            inlines.Add(run);
            afterUnspacedRemoval = part.Change == Change.Removed && !char.IsWhiteSpace(part.Text[^1]);
        }
    }

    private IBrush? FindBrush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var resource) ? resource as IBrush : null;

    private static IEnumerable<DiffRun> BuildDiff(string memory, string current)
    {
        if (memory == current)
        {
            if (memory.Length != 0) yield return new(memory, Change.Unchanged);
            yield break;
        }

        var before = Tokenize(memory);
        var after = Tokenize(current);
        var start = 0;
        while (start < before.Count && start < after.Count && before[start] == after[start])
            start++;
        if (start > 0)
            yield return new(string.Concat(before.GetRange(0, start)), Change.Unchanged);

        var beforeEnd = before.Count;
        var afterEnd = after.Count;
        while (beforeEnd > start && afterEnd > start && before[beforeEnd - 1] == after[afterEnd - 1])
        {
            beforeEnd--;
            afterEnd--;
        }

        var beforeLength = beforeEnd - start;
        var afterLength = afterEnd - start;
        if (beforeLength > 0 && afterLength > 0 && (long)(beforeLength + 1) * (afterLength + 1) <= MaxDiffCells)
        {
            foreach (var run in DiffMiddle(before.GetRange(start, beforeLength), after.GetRange(start, afterLength)))
                yield return run;
        }
        else
        {
            // Preserve the common edges while bounding work on very long, divergent segments.
            if (beforeLength > 0)
                yield return new(string.Concat(before.GetRange(start, beforeLength)), Change.Removed);
            if (afterLength > 0)
                yield return new(string.Concat(after.GetRange(start, afterLength)), Change.Added);
        }

        if (beforeEnd < before.Count)
            yield return new(string.Concat(before.GetRange(beforeEnd, before.Count - beforeEnd)), Change.Unchanged);
    }

    private static IEnumerable<DiffRun> DiffMiddle(List<string> before, List<string> after)
    {
        var commonLengths = new int[before.Count + 1, after.Count + 1];
        for (var i = before.Count - 1; i >= 0; i--)
        for (var j = after.Count - 1; j >= 0; j--)
        {
            commonLengths[i, j] = before[i] == after[j]
                ? commonLengths[i + 1, j + 1] + 1
                : Math.Max(commonLengths[i + 1, j], commonLengths[i, j + 1]);
        }

        var oldIndex = 0;
        var newIndex = 0;
        while (oldIndex < before.Count || newIndex < after.Count)
        {
            var oldStart = oldIndex;
            var newStart = newIndex;
            while (oldIndex < before.Count && newIndex < after.Count && before[oldIndex] == after[newIndex])
            {
                oldIndex++;
                newIndex++;
            }
            if (oldIndex > oldStart)
                yield return new(string.Concat(before.GetRange(oldStart, oldIndex - oldStart)), Change.Unchanged);

            oldStart = oldIndex;
            newStart = newIndex;
            while (oldIndex < before.Count && newIndex < after.Count && before[oldIndex] != after[newIndex])
            {
                if (commonLengths[oldIndex + 1, newIndex] >= commonLengths[oldIndex, newIndex + 1])
                    oldIndex++;
                else
                    newIndex++;
            }
            if (oldIndex == before.Count)
                newIndex = after.Count;
            if (newIndex == after.Count)
                oldIndex = before.Count;
            if (oldIndex > oldStart)
                yield return new(string.Concat(before.GetRange(oldStart, oldIndex - oldStart)), Change.Removed);
            if (newIndex > newStart)
                yield return new(string.Concat(after.GetRange(newStart, newIndex - newStart)), Change.Added);
        }
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var tag = text[start] == '<' ? InlineTag().Match(text, start) : Match.Empty;
            var end = start + (tag.Success ? tag.Length : StringInfo.GetNextTextElementLength(text.AsSpan(start)));
            if (IsWordCharacter(text, start))
            {
                while (end < text.Length && IsWordCharacter(text, end))
                    end += StringInfo.GetNextTextElementLength(text.AsSpan(end));
            }

            // Keep horizontal whitespace with the preceding token so shared spaces don't split replacements.
            while (end < text.Length && text[end] is ' ' or '\t')
                end++;
            tokens.Add(text[start..end]);
            start = end;
        }
        return tokens;
    }

    private static bool IsWordCharacter(string text, int index) =>
        Rune.TryGetRuneAt(text, index, out var rune) &&
        Rune.IsLetterOrDigit(rune) &&
        rune.Value is not (>= 0x0E00 and <= 0x0EFF or >= 0x1780 and <= 0x17FF or
            >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7FF or
            >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF);

    [GeneratedRegex("""\G(?:<g id="[0-9]+">|</g>|<x id="[0-9]+"/>)""", RegexOptions.CultureInvariant)]
    private static partial Regex InlineTag();

    private readonly record struct DiffRun(string Text, Change Change);
    private enum Change { Unchanged, Added, Removed }
}
