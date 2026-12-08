using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.PreTranslation;

public enum PreTranslationStage { TmMatching, AiTranslating, Completed }

public sealed record PreTranslationOptions(
    bool EnableTmPreFill,
    int TmMinMatchPercent = 85,
    bool ConfirmExactTmMatches = false,
    bool EnableAiPreTranslate = false,
    bool AiOnlyWhenNoTmMatch = true,
    bool UseMountedTbTermsForAi = true,
    bool SkipExistingTranslations = true,
    SegmentStatus TmFilledStatus = SegmentStatus.Translated,
    SegmentStatus AiFilledStatus = SegmentStatus.Draft,
    AgentLlmOptions? LlmOptions = null,
    int AiBatchSize = 8);

public sealed record PreTranslationProgress(
    PreTranslationStage Stage, string DocumentId, string DocumentName,
    int ProcessedSegments, int TotalSegments, int TmFilledCount, int AiFilledCount,
    int SkippedCount, int FailedCount);

public sealed record PreTranslationResult(
    int TotalSegments, int TmFilledCount, int AiFilledCount, int SkippedCount,
    int FailedCount, bool WasCancelled, IReadOnlyList<string> Errors);
