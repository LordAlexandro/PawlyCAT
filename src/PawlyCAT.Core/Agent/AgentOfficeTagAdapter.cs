using System.Text.Json;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.Storage;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Agent;

/// <summary>
/// Translates segment and TM tool payloads at the Core gateway boundary so PawlyAgent
/// operates strictly on clean plain text when Office format tags are hidden, while keeping
/// canonical &lt;g&gt;/&lt;x&gt; XML schemas valid in storage.
/// </summary>
internal static class AgentOfficeTagAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = CommandJson.CreateOptions();

    public static async Task<CommandResult<JsonElement?>> ExecuteAsync(
        CommandRegistry registry,
        DocumentStore documentStore,
        string commandName,
        string normalizedInputJson,
        AgentOfficeTagVisibility visibility,
        CancellationToken cancellationToken)
    {
        return commandName switch
        {
            SegmentCommandNames.List => await HandleSegmentListAsync(
                registry, documentStore, normalizedInputJson, visibility, cancellationToken).ConfigureAwait(false),
            SegmentCommandNames.Update => await HandleSegmentUpdateAsync(
                registry, documentStore, normalizedInputJson, visibility, cancellationToken).ConfigureAwait(false),
            SegmentCommandNames.Confirm => await HandleSegmentConfirmAsync(
                registry, documentStore, normalizedInputJson, visibility, cancellationToken).ConfigureAwait(false),
            TmCommandNames.Search => await HandleTmSearchAsync(
                registry, normalizedInputJson, visibility, cancellationToken).ConfigureAwait(false),
            TmCommandNames.List or TmCommandNames.Upsert => await HandleTmEntryOrListAsync(
                registry, commandName, normalizedInputJson, visibility, cancellationToken).ConfigureAwait(false),
            _ => await registry.ExecuteJsonAsync(commandName, normalizedInputJson, cancellationToken).ConfigureAwait(false)
        };
    }

    private static async Task<CommandResult<JsonElement?>> HandleSegmentListAsync(
        CommandRegistry registry,
        DocumentStore documentStore,
        string normalizedInputJson,
        AgentOfficeTagVisibility visibility,
        CancellationToken cancellationToken)
    {
        var result = await registry
            .ExecuteJsonAsync(SegmentCommandNames.List, normalizedInputJson, cancellationToken)
            .ConfigureAwait(false);

        if (!result.Success || result.Data is not { } data)
            return result;

        var input = DeserializeOrNull<ListSegmentsInput>(normalizedInputJson);
        if (input is null || string.IsNullOrWhiteSpace(input.DocumentId))
            return result;

        var format = await documentStore.GetDocumentFormatAsync(input.DocumentId, cancellationToken).ConfigureAwait(false);
        if (!visibility.ShouldHideTags(format))
            return result;

        var segments = DeserializeOrNull<SegmentDto[]>(data);
        if (segments is null)
            return result;

        var projected = segments.Select(ProjectSegmentToVisible).ToArray();
        return CommandResult<JsonElement?>.Ok(JsonSerializer.SerializeToElement(projected, JsonOptions));
    }

    private static async Task<CommandResult<JsonElement?>> HandleSegmentUpdateAsync(
        CommandRegistry registry,
        DocumentStore documentStore,
        string normalizedInputJson,
        AgentOfficeTagVisibility visibility,
        CancellationToken cancellationToken)
    {
        var input = DeserializeOrNull<UpdateSegmentInput>(normalizedInputJson);
        if (input is null || string.IsNullOrWhiteSpace(input.SegmentId))
        {
            return await registry
                .ExecuteJsonAsync(SegmentCommandNames.Update, normalizedInputJson, cancellationToken)
                .ConfigureAwait(false);
        }

        var lookup = await documentStore.GetSegmentWithFormatAsync(input.SegmentId, cancellationToken).ConfigureAwait(false);
        var hideTags = lookup is { } info && visibility.ShouldHideTags(info.Format);
        var effectiveInputJson = normalizedInputJson;

        if (hideTags && lookup is { } found && ShouldMapTaggedSegment(found.Segment))
        {
            if (!TryMapTargetText(found.Segment, input.TargetText, out var mappedTarget, out var conflictError))
                return conflictError!;

            effectiveInputJson = JsonSerializer.Serialize(input with { TargetText = mappedTarget }, JsonOptions);
        }

        var result = await registry
            .ExecuteJsonAsync(SegmentCommandNames.Update, effectiveInputJson, cancellationToken)
            .ConfigureAwait(false);

        return ProjectSingleSegmentResult(result, hideTags);
    }

    private static async Task<CommandResult<JsonElement?>> HandleSegmentConfirmAsync(
        CommandRegistry registry,
        DocumentStore documentStore,
        string normalizedInputJson,
        AgentOfficeTagVisibility visibility,
        CancellationToken cancellationToken)
    {
        var input = DeserializeOrNull<ConfirmSegmentInput>(normalizedInputJson);
        if (input is null || string.IsNullOrWhiteSpace(input.SegmentId))
        {
            return await registry
                .ExecuteJsonAsync(SegmentCommandNames.Confirm, normalizedInputJson, cancellationToken)
                .ConfigureAwait(false);
        }

        var lookup = await documentStore.GetSegmentWithFormatAsync(input.SegmentId, cancellationToken).ConfigureAwait(false);
        var hideTags = lookup is { } info && visibility.ShouldHideTags(info.Format);
        var effectiveInputJson = normalizedInputJson;

        if (hideTags && input.TargetText is not null && lookup is { } found && ShouldMapTaggedSegment(found.Segment))
        {
            if (!TryMapTargetText(found.Segment, input.TargetText, out var mappedTarget, out var conflictError))
                return conflictError!;

            effectiveInputJson = JsonSerializer.Serialize(input with { TargetText = mappedTarget }, JsonOptions);
        }

        var result = await registry
            .ExecuteJsonAsync(SegmentCommandNames.Confirm, effectiveInputJson, cancellationToken)
            .ConfigureAwait(false);

        return ProjectSingleSegmentResult(result, hideTags);
    }

    private static async Task<CommandResult<JsonElement?>> HandleTmSearchAsync(
        CommandRegistry registry,
        string normalizedInputJson,
        AgentOfficeTagVisibility visibility,
        CancellationToken cancellationToken)
    {
        var result = await registry
            .ExecuteJsonAsync(TmCommandNames.Search, normalizedInputJson, cancellationToken)
            .ConfigureAwait(false);

        if (!result.Success || !visibility.HideAnyOfficeTags || result.Data is not { } data)
            return result;

        var matches = DeserializeOrNull<TmMatchDto[]>(data);
        if (matches is null)
            return result;

        var projected = matches
            .Select(match => match with { Entry = ProjectTmEntryToVisible(match.Entry) })
            .ToArray();
        return CommandResult<JsonElement?>.Ok(JsonSerializer.SerializeToElement(projected, JsonOptions));
    }

    private static async Task<CommandResult<JsonElement?>> HandleTmEntryOrListAsync(
        CommandRegistry registry,
        string commandName,
        string normalizedInputJson,
        AgentOfficeTagVisibility visibility,
        CancellationToken cancellationToken)
    {
        var result = await registry
            .ExecuteJsonAsync(commandName, normalizedInputJson, cancellationToken)
            .ConfigureAwait(false);

        if (!result.Success || !visibility.HideAnyOfficeTags || result.Data is not { } data)
            return result;

        if (data.ValueKind == JsonValueKind.Array)
        {
            var entries = DeserializeOrNull<TmEntryDto[]>(data);
            if (entries is null)
                return result;

            var projected = entries.Select(ProjectTmEntryToVisible).ToArray();
            return CommandResult<JsonElement?>.Ok(JsonSerializer.SerializeToElement(projected, JsonOptions));
        }

        if (data.ValueKind == JsonValueKind.Object)
        {
            var entry = DeserializeOrNull<TmEntryDto>(data);
            if (entry is null)
                return result;

            return CommandResult<JsonElement?>.Ok(JsonSerializer.SerializeToElement(ProjectTmEntryToVisible(entry), JsonOptions));
        }

        return result;
    }

    private static bool ShouldMapTaggedSegment(SegmentDto segment) =>
        segment.HasTags || OfficeInlineTagMapper.ContainsInlineTags(segment.SourceText);

    private static bool TryMapTargetText(
        SegmentDto segment,
        string rawTargetText,
        out string mappedTargetText,
        out CommandResult<JsonElement?>? conflictResult)
    {
        if (OfficeInlineTagMapper.TryParseTokens(segment.SourceText, out var sourceTokens)
            && OfficeInlineTagMapper.TryParseTokens(rawTargetText, out var candidateTokens)
            && OfficeInlineTagMapper.HasMatchingSchema(sourceTokens, candidateTokens))
        {
            mappedTargetText = rawTargetText;
            conflictResult = null;
            return true;
        }

        var plainTarget = OfficeInlineTagMapper.ContainsInlineTags(rawTargetText)
            ? OfficeInlineTagMapper.GetVisibleText(rawTargetText)
            : rawTargetText;

        var mapped = OfficeInlineTagMapper.TryMapHiddenEditToTaggedTarget(
            segment.SourceText,
            segment.TargetText,
            plainTarget,
            allowCrossRunCollapseWhenNoInteriorProtectedX: true);

        if (mapped.IsSuccess)
        {
            mappedTargetText = mapped.MappedTargetText ?? string.Empty;
            conflictResult = null;
            return true;
        }

        mappedTargetText = string.Empty;
        conflictResult = CommandResult<JsonElement?>.Fail(
            "hidden_tag_mapping_conflict",
            $"Segment #{segment.Seq} contains an interior protected Office element (such as a line break, tab, or inline object) whose position cannot be inferred while format tags are hidden. Enable 'Show Format Tags' for this document to edit it safely.");
        return false;
    }

    private static CommandResult<JsonElement?> ProjectSingleSegmentResult(CommandResult<JsonElement?> result, bool hideTags)
    {
        if (!result.Success || !hideTags || result.Data is not { } data)
            return result;

        var segment = DeserializeOrNull<SegmentDto>(data);
        if (segment is null)
            return result;

        return CommandResult<JsonElement?>.Ok(JsonSerializer.SerializeToElement(ProjectSegmentToVisible(segment), JsonOptions));
    }

    private static SegmentDto ProjectSegmentToVisible(SegmentDto segment)
    {
        if (!segment.HasTags
            && !OfficeInlineTagMapper.ContainsInlineTags(segment.SourceText)
            && !OfficeInlineTagMapper.ContainsInlineTags(segment.TargetText))
        {
            return segment;
        }

        return segment with
        {
            SourceText = OfficeInlineTagMapper.GetVisibleText(segment.SourceText),
            TargetText = OfficeInlineTagMapper.GetVisibleText(segment.TargetText)
        };
    }

    private static TmEntryDto ProjectTmEntryToVisible(TmEntryDto entry)
    {
        var visibleSource = OfficeInlineTagMapper.ContainsInlineTags(entry.SourceText)
            ? OfficeInlineTagMapper.GetVisibleText(entry.SourceText)
            : entry.SourceText;
        var visibleTarget = OfficeInlineTagMapper.ContainsInlineTags(entry.TargetText)
            ? OfficeInlineTagMapper.GetVisibleText(entry.TargetText)
            : entry.TargetText;

        if (string.Equals(visibleSource, entry.SourceText, StringComparison.Ordinal)
            && string.Equals(visibleTarget, entry.TargetText, StringComparison.Ordinal))
        {
            return entry;
        }

        return entry with
        {
            SourceText = visibleSource,
            TargetText = visibleTarget
        };
    }

    private static T? DeserializeOrNull<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    private static T? DeserializeOrNull<T>(JsonElement element) where T : class
    {
        try { return element.Deserialize<T>(JsonOptions); }
        catch (JsonException) { return null; }
    }
}
