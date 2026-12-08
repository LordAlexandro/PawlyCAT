using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Events;
using PawlyCAT.Core.Storage;

namespace PawlyCAT.Core.TranslationMemory;

internal static class TmCommands
{
    public static void Register(CommandRegistry registry, TmStore store, IEventBus events)
    {
        registry.Register(new Handler<SearchTmInput, IReadOnlyList<TmMatchDto>>(
            TmCommandNames.Search, "Search translation memory by language pair and similarity.", CommandPermission.Read, (input, token) =>
            {
                Require(input.SourceText, nameof(input.SourceText));
                Require(input.SourceLang, nameof(input.SourceLang));
                Require(input.TargetLang, nameof(input.TargetLang));
                if (input.MinMatchPercent is < 0 or > 100) throw Invalid("MinMatchPercent must be between 0 and 100.");
                Limit(input.MaxResults, nameof(input.MaxResults));
                return store.SearchAsync(input, token);
            }));
        registry.Register(new Handler<ListTmInput, IReadOnlyList<TmEntryDto>>(
            TmCommandNames.List, "List and filter translation memory entries.", CommandPermission.Read, (input, token) =>
            {
                if (input.SourceLang is not null) Require(input.SourceLang, nameof(input.SourceLang));
                if (input.TargetLang is not null) Require(input.TargetLang, nameof(input.TargetLang));
                Limit(input.Limit, nameof(input.Limit));
                return store.ListAsync(input, token);
            }));
        registry.Register(new Handler<UpsertTmInput, TmEntryDto>(
            TmCommandNames.Upsert, "Insert or update a translation memory entry.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.SourceLang, nameof(input.SourceLang));
                Require(input.TargetLang, nameof(input.TargetLang));
                Require(input.SourceText, nameof(input.SourceText));
                if (string.IsNullOrEmpty(input.TargetText)) throw Invalid("TargetText must not be empty.");
                var entry = await store.UpsertAsync(input, token).ConfigureAwait(false);
                events.Publish(new TmEntryUpsertedEvent(entry));
                return entry;
            }));
        registry.Register(new Handler<DeleteTmInput, DeleteTmResult>(
            TmCommandNames.Delete, "Delete a translation memory entry.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.Id, nameof(input.Id));
                await store.DeleteAsync(input.Id, token).ConfigureAwait(false);
                events.Publish(new TmEntryDeletedEvent(input.Id));
                return new(input.Id);
            }));
    }

    private static void Require(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw Invalid($"{field} must not be empty.");
    }
    private static void Limit(int value, string field)
    {
        if (value is < 1 or > 10000) throw Invalid($"{field} must be between 1 and 10000.");
    }
    private static CommandException Invalid(string message) => new("validation_error", message);

    private sealed class Handler<TInput, TOutput>(string name, string description, CommandPermission permission,
        Func<TInput, CancellationToken, Task<TOutput>> execute) : ICommand<TInput, TOutput> where TInput : class
    {
        public string Name { get; } = name;
        public string Description { get; } = description;
        public CommandPermission Permission { get; } = permission;
        public Task<TOutput> ExecuteAsync(TInput input, CancellationToken cancellationToken = default) => execute(input, cancellationToken);
    }
}
