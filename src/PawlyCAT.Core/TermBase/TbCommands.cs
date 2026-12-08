using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Events;

namespace PawlyCAT.Core.TermBase;

internal static class TbCommands
{
    public static void Register(CommandRegistry registry, TbStore store, IEventBus events)
    {
        registry.Register(new Handler<MatchTbInput, IReadOnlyList<TbMatchDto>>(
            TbCommandNames.Match, "Match terminology in source text by language pair.", CommandPermission.Read, (input, token) =>
            {
                Require(input.SourceText, nameof(input.SourceText));
                Require(input.SourceLang, nameof(input.SourceLang));
                Require(input.TargetLang, nameof(input.TargetLang));
                Limit(input.MaxResults, nameof(input.MaxResults));
                return store.MatchAsync(input, token);
            }));
        registry.Register(new Handler<ListTbInput, IReadOnlyList<TbEntryDto>>(
            TbCommandNames.List, "List and filter term base entries.", CommandPermission.Read, (input, token) =>
            {
                if (input.SourceLang is not null) Require(input.SourceLang, nameof(input.SourceLang));
                if (input.TargetLang is not null) Require(input.TargetLang, nameof(input.TargetLang));
                Limit(input.Limit, nameof(input.Limit));
                return store.ListAsync(input, token);
            }));
        registry.Register(new Handler<UpsertTbInput, TbEntryDto>(
            TbCommandNames.Upsert, "Insert or update a term base entry.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.SourceLang, nameof(input.SourceLang));
                Require(input.TargetLang, nameof(input.TargetLang));
                Require(input.SourceTerm, nameof(input.SourceTerm));
                Require(input.TargetTerm, nameof(input.TargetTerm));
                var entry = await store.UpsertAsync(input, token).ConfigureAwait(false);
                events.Publish(new TbEntryUpsertedEvent(entry));
                return entry;
            }));
        registry.Register(new Handler<DeleteTbInput, DeleteTbResult>(
            TbCommandNames.Delete, "Delete a term base entry.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.Id, nameof(input.Id));
                await store.DeleteAsync(input.Id, token).ConfigureAwait(false);
                events.Publish(new TbEntryDeletedEvent(input.Id));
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
