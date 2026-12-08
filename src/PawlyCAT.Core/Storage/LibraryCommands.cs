using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Events;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Storage;

internal static class LibraryCommands
{
    internal static void Register(CommandRegistry registry, PawlyCATDatabase database, IEventBus events)
    {
        var tm = new LibraryStore(database, "tm");
        var tb = new LibraryStore(database, "tb");
        Add<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(TmCommandNames.LibraryList, CommandPermission.Read,
            async (i, t) => (await tm.ListAsync(i.Query, t).ConfigureAwait(false)).Select(l => l.Tm()).ToArray());
        Add<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, CommandPermission.Write, async (i, t) =>
        {
            var library = (await tm.SaveAsync(null, i.Name, i.SourceLang, i.TargetLang, i.Description, t).ConfigureAwait(false)).Tm();
            events.Publish(new TmLibraryUpsertedEvent(library));
            return library;
        });
        Add<UpdateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryUpdate, CommandPermission.Write, async (i, t) =>
        {
            LibraryStore.Require(i.Id, "Id");
            var library = (await tm.SaveAsync(i.Id, i.Name, i.SourceLang, i.TargetLang, i.Description, t).ConfigureAwait(false)).Tm();
            events.Publish(new TmLibraryUpsertedEvent(library));
            return library;
        });
        Add<DeleteTmLibraryInput, DeleteTmLibraryResult>(TmCommandNames.LibraryDelete, CommandPermission.Write, async (i, t) =>
        {
            await tm.DeleteAsync(i.Id, t).ConfigureAwait(false);
            events.Publish(new TmLibraryDeletedEvent(i.Id));
            return new(i.Id);
        });
        Add<ExportTmLibraryInput, ExportTmLibraryResult>(TmCommandNames.LibraryExport, CommandPermission.Write, async (i, t) =>
        {
            var result = await tm.ExportAsync(i.LibraryId, i.OutputPath, t).ConfigureAwait(false);
            return new(i.LibraryId, result.Path, result.Count);
        });
        Add<ImportTmLibraryInput, ImportTmLibraryResult>(TmCommandNames.LibraryImport, CommandPermission.Write, async (i, t) =>
        {
            var result = await tm.ImportAsync(i.FilePath, i.NameOverride, t).ConfigureAwait(false);
            var library = result.Library.Tm();
            events.Publish(new TmLibraryUpsertedEvent(library));
            return new(library, result.Count);
        });
        Add<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(TbCommandNames.LibraryList, CommandPermission.Read,
            async (i, t) => (await tb.ListAsync(i.Query, t).ConfigureAwait(false)).Select(l => l.Tb()).ToArray());
        Add<CreateTbLibraryInput, TbLibraryDto>(TbCommandNames.LibraryCreate, CommandPermission.Write, async (i, t) =>
        {
            var library = (await tb.SaveAsync(null, i.Name, i.SourceLang, i.TargetLang, i.Description, t).ConfigureAwait(false)).Tb();
            events.Publish(new TbLibraryUpsertedEvent(library));
            return library;
        });
        Add<UpdateTbLibraryInput, TbLibraryDto>(TbCommandNames.LibraryUpdate, CommandPermission.Write, async (i, t) =>
        {
            LibraryStore.Require(i.Id, "Id");
            var library = (await tb.SaveAsync(i.Id, i.Name, i.SourceLang, i.TargetLang, i.Description, t).ConfigureAwait(false)).Tb();
            events.Publish(new TbLibraryUpsertedEvent(library));
            return library;
        });
        Add<DeleteTbLibraryInput, DeleteTbLibraryResult>(TbCommandNames.LibraryDelete, CommandPermission.Write, async (i, t) =>
        {
            await tb.DeleteAsync(i.Id, t).ConfigureAwait(false);
            events.Publish(new TbLibraryDeletedEvent(i.Id));
            return new(i.Id);
        });
        Add<ExportTbLibraryInput, ExportTbLibraryResult>(TbCommandNames.LibraryExport, CommandPermission.Write, async (i, t) =>
        {
            var result = await tb.ExportAsync(i.LibraryId, i.OutputPath, t).ConfigureAwait(false);
            return new(i.LibraryId, result.Path, result.Count);
        });
        Add<ImportTbLibraryInput, ImportTbLibraryResult>(TbCommandNames.LibraryImport, CommandPermission.Write, async (i, t) =>
        {
            var result = await tb.ImportAsync(i.FilePath, i.NameOverride, t).ConfigureAwait(false);
            var library = result.Library.Tb();
            events.Publish(new TbLibraryUpsertedEvent(library));
            return new(library, result.Count);
        });
        void Add<TIn, TOut>(string name, CommandPermission permission, Func<TIn, CancellationToken, Task<TOut>> execute) where TIn : class =>
            registry.Register(new Handler<TIn, TOut>(name, permission, execute));
    }

    private sealed class Handler<TIn, TOut>(string name, CommandPermission permission,
        Func<TIn, CancellationToken, Task<TOut>> execute) : ICommand<TIn, TOut> where TIn : class
    {
        public string Name => name;
        public string Description => $"Manage independent library: {name}.";
        public CommandPermission Permission => permission;
        public Task<TOut> ExecuteAsync(TIn input, CancellationToken cancellationToken = default) => execute(input, cancellationToken);
    }
}
