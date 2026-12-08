using System.Text.Json;
using PawlyCAT.Core;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Ipc;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.Storage;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Core.TermBase;
using System.Globalization;

namespace PawlyCAT.Cli;

public static class CliApplication
{
    private const string Usage = """
        PawlyCAT project and document management
        Usage:
          pawlycat project list [--json] [--db <path>]
          pawlycat project create --name <name> --source <lang> --target <lang> [--desc <text>] [--json] [--db <path>]
          pawlycat project open <id> [--json] [--db <path>]
          pawlycat project delete <id> [--json] [--db <path>]
          pawlycat project settings get <id> [--json] [--db <path>]
          pawlycat project settings update <id> --name <name> --tm-mounts <json> --tb-mounts <json> [--desc <text>] [--json] [--db <path>]
          pawlycat document import --project <id> --file <path> [--json] [--db <path>]
          pawlycat document list --project <id> [--json] [--db <path>]
          pawlycat document export <docId> --out <path> [--json] [--db <path>]
          pawlycat document delete <docId> [--json] [--db <path>]
          pawlycat segment list --doc <docId> [--json] [--db <path>]
          pawlycat segment update <segId> --target <text> [--status <Draft|Translated|Confirmed>] [--json] [--db <path>]
          pawlycat segment confirm <segId> [--target <text>] [--json] [--db <path>] [--tm-db <path>]
          pawlycat tm search --text <src> --source <lang> --target <lang> [--min <50>] [--limit <10>] [--json] [--db <path>] [--tm-db <path>]
          pawlycat tm list [--source <lang>] [--target <lang>] [--query <text>] [--limit <100>] [--json] [--db <path>] [--tm-db <path>]
          pawlycat tm add --source <lang> --target <lang> --src-text <text> --tgt-text <text> [--json] [--db <path>] [--tm-db <path>]
          pawlycat tm delete <id> [--json] [--db <path>] [--tm-db <path>]
          pawlycat tm library list [--query <text>]
          pawlycat tm library create --name <name> [--source <lang>] [--target <lang>] [--desc <text>]
          pawlycat tm library update <id> --name <name> [--source <lang>] [--target <lang>] [--desc <text>]
          pawlycat tm library delete <id>
          pawlycat tm library export <id> --out <path>
          pawlycat tm library import --file <path> [--name <name>]
          pawlycat tb list [--source <lang>] [--target <lang>] [--query <text>] [--limit <200>] [--json]
          pawlycat tb match --text <src> --source <lang> --target <lang> [--limit <50>] [--json]
          pawlycat tb upsert --source <lang> --target <lang> --src-term <term> --tgt-term <term> [--note <text>] [--case-sensitive] [--domain <name>] [--project <id>] [--json]
          pawlycat tb delete <id> [--json]
          pawlycat tb library list [--query <text>]
          pawlycat tb library create --name <name> [--source <lang>] [--target <lang>] [--desc <text>]
          pawlycat tb library update <id> --name <name> [--source <lang>] [--target <lang>] [--desc <text>]
          pawlycat tb library delete <id>
          pawlycat tb library export <id> --out <path>
          pawlycat tb library import --file <path> [--name <name>]
          project create accepts --tm-mounts <json> and --tb-mounts <json> (omitted = defaults, [] = none).
          tm/tb list and add/upsert accept --library <id>; tm search/tb match accept --project <id>, --library <id> or --libraries <json-array>.
          --json, --db <path>, --tm-db <path> and --tb-db <path> are supported by every command.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default)
    {
        if (args.Length > 0 && args[0] == "agent")
            return await RunAgentAsync(args, output, error, cancellationToken);

        var json = args.Contains("--json", StringComparer.Ordinal);
        var options = CommandJson.CreateOptions();
        try
        {
            if (args.Length == 0 || args is ["--help"] or ["-h"] or ["project" or "document" or "segment" or "tm" or "tb", "--help"])
            {
                await output.WriteLineAsync(Usage);
                return 0;
            }
            var request = Parse(args);
            using var maintenanceLease = DataMaintenanceLease.Acquire(
                request.DatabasePath, request.TmDatabasePath, request.TbDatabasePath);
            var runtime = new PawlyCATRuntime(request.DatabasePath, request.TmDatabasePath, request.TbDatabasePath);
            ICommandDispatcher dispatcher = runtime.Commands;
            var result = await dispatcher.ExecuteJsonAsync(request.Name, request.InputJson, cancellationToken);
            if (!result.Success)
            {
                await WriteErrorAsync(result.Error!, json, error, options);
                return 1;
            }
            if (json)
                await output.WriteLineAsync(JsonSerializer.Serialize(result, options));
            else
                await WriteHumanOutputAsync(request.Name, result.Data!.Value, output, options);
            return 0;
        }
        catch (ArgumentException exception)
        {
            await WriteErrorAsync(new("usage_error", exception.Message), json, error, options);
            return 2;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await WriteErrorAsync(new("cancelled", "The command was cancelled."), json, error, options);
            return 1;
        }
        catch (Exception)
        {
            await WriteErrorAsync(new("runtime_error", "PawlyCAT could not initialize or execute the command. Check the database path and permissions."), json, error, options);
            return 1;
        }
    }

    private static async Task<int> RunAgentAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken cancellationToken)
    {
        var options = CommandJson.CreateOptions();
        try
        {
            if (args.Length < 2 || args[1] is not ("tool" or "health"))
                throw new ArgumentException("Expected 'pawlycat agent tool <command> [--input <json>] [--db <path>]' or 'pawlycat agent health'.");

            var isTool = args[1] == "tool";
            if (isTool && (args.Length < 3 || args[2].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[2])))
                throw new ArgumentException("Specify one command name.");

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var index = isTool ? 3 : 2; index < args.Length; index++)
            {
                var option = args[index];
                if (option is not ("--input" or "--db" or "--tm-db" or "--tb-db"))
                    throw new ArgumentException($"Unknown agent option '{option}'.");
                if (!values.TryAdd(option, string.Empty))
                    throw new ArgumentException($"Duplicate option '{option}'.");
                if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"Option '{option}' requires a value.");
                values[option] = args[index];
            }

            if (!isTool && values.ContainsKey("--input"))
                throw new ArgumentException("Option '--input' is only supported by 'agent tool'.");

            var pipe = Environment.GetEnvironmentVariable(AgentIpcServer.PipeEnvironmentVariable);
            var capability = Environment.GetEnvironmentVariable(AgentIpcServer.CapabilityEnvironmentVariable);
            if (isTool && (pipe is not null || capability is not null))
            {
                if (string.IsNullOrWhiteSpace(pipe) || string.IsNullOrWhiteSpace(capability))
                {
                    await output.WriteLineAsync(JsonSerializer.Serialize(CommandResult<object>.Fail("bridge_unavailable", "Agent bridge configuration is incomplete."), options));
                    return 1;
                }
                try
                {
                    var remote = await AgentIpcClient.ExecuteAsync(pipe, capability, args[2], values.GetValueOrDefault("--input") ?? "{}", cancellationToken);
                    await output.WriteLineAsync(JsonSerializer.Serialize(remote, options));
                    return remote.Success ? 0 : 1;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    await output.WriteLineAsync(JsonSerializer.Serialize(CommandResult<object>.Fail("bridge_unavailable", "Agent bridge request failed."), options));
                    return 1;
                }
            }

            using var maintenanceLease = DataMaintenanceLease.Acquire(
                values.GetValueOrDefault("--db"), values.GetValueOrDefault("--tm-db"), values.GetValueOrDefault("--tb-db"));
            var runtime = new PawlyCATRuntime(values.GetValueOrDefault("--db"),
                values.GetValueOrDefault("--tm-db"), values.GetValueOrDefault("--tb-db"));
            if (!isTool)
            {
                await output.WriteLineAsync("{\"status\":\"ok\"}");
                return 0;
            }

            var commandName = args[2];
            var metadata = runtime.Commands.Commands.FirstOrDefault(command => command.Name == commandName);
            CommandResult<JsonElement?> result;
            if (metadata is null)
                result = CommandResult<JsonElement?>.Fail("command_not_found", $"Unknown command '{commandName}'.");
            else if (metadata.Permission != CommandPermission.Read)
                result = CommandResult<JsonElement?>.Fail("permission_denied", "Agent tools may only invoke Read commands.");
            else
                result = await runtime.Commands.ExecuteJsonAsync(commandName, values.GetValueOrDefault("--input") ?? "{}", cancellationToken);

            await output.WriteLineAsync(JsonSerializer.Serialize(result, options));
            return result.Success ? 0 : 1;
        }
        catch (ArgumentException exception)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(CommandResult<object>.Fail("usage_error", exception.Message), options));
            return 2;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(CommandResult<object>.Fail("cancelled", "The command was cancelled."), options));
            return 1;
        }
        catch (Exception)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(CommandResult<object>.Fail("runtime_error",
                "PawlyCAT could not initialize or execute the command. Check the database path and permissions."), options));
            return 1;
        }
    }

    private static Request Parse(string[] args)
    {
        var positional = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(argument);
                continue;
            }
            if (!seen.Add(argument)) throw new ArgumentException($"Duplicate option '{argument}'.");
            if (argument == "--json") continue;
            if (argument == "--case-sensitive")
            {
                values[argument] = "true";
                continue;
            }
            if (argument is not ("--db" or "--tm-db" or "--tb-db" or "--name" or "--source" or "--target" or "--desc" or "--project" or "--file" or "--out" or "--doc" or "--status" or "--text" or "--src-text" or "--tgt-text" or "--min" or "--limit" or "--query" or "--src-term" or "--tgt-term" or "--note" or "--domain" or "--tm-mounts" or "--tb-mounts" or "--library" or "--libraries"))
                throw new ArgumentException($"Unknown option '{argument}'.");
            if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Option '{argument}' requires a value.");
            values[argument] = args[index];
        }
        if (positional.Count < 2)
            throw new ArgumentException("Expected 'pawlycat <project|document|segment|tm|tb> <command>'.");
        var name = $"{positional[0]}.{positional[1]}";
        if (positional.Count >= 3 && (positional[0] is "tm" or "tb" && positional[1] == "library"
            || positional[0] == "project" && positional[1] == "settings")) name += $".{positional[2]}";
        string[] allowed = name switch
        {
            "project.create" => ["--db", "--name", "--source", "--target", "--desc", "--tm-mounts", "--tb-mounts"],
            "project.list" or "project.open" or "project.delete" or "document.delete" => ["--db"],
            "project.settings.get" => ["--db", "--project"],
            "project.settings.update" => ["--db", "--project", "--name", "--desc", "--tm-mounts", "--tb-mounts"],
            "tm.library.list" or "tb.library.list" => ["--db", "--query"],
            "tm.library.create" or "tb.library.create" => ["--db", "--name", "--source", "--target", "--desc"],
            "tm.library.update" or "tb.library.update" => ["--db", "--name", "--source", "--target", "--desc"],
            "tm.library.delete" or "tb.library.delete" => ["--db"],
            "tm.library.export" or "tb.library.export" => ["--db", "--out"],
            "tm.library.import" or "tb.library.import" => ["--db", "--file", "--name"],
            "document.import" => ["--db", "--project", "--file"],
            "document.list" => ["--db", "--project"],
            "document.export" => ["--db", "--out"],
            "segment.list" => ["--db", "--doc"],
            "segment.update" => ["--db", "--target", "--status"],
            "segment.confirm" => ["--db", "--target"],
            "tm.search" => ["--db", "--text", "--source", "--target", "--min", "--limit", "--project", "--library", "--libraries"],
            "tm.list" => ["--db", "--source", "--target", "--query", "--limit", "--library"],
            "tm.add" => ["--db", "--source", "--target", "--src-text", "--tgt-text", "--project", "--library"],
            "tm.delete" => ["--db"],
            "tb.list" => ["--db", "--source", "--target", "--query", "--limit", "--library"],
            "tb.match" => ["--db", "--text", "--source", "--target", "--limit", "--project", "--library", "--libraries"],
            "tb.upsert" => ["--db", "--source", "--target", "--src-term", "--tgt-term", "--note", "--case-sensitive", "--domain", "--project", "--library"],
            "tb.delete" => ["--db"],
            _ => throw new ArgumentException("Unknown command. Use 'pawlycat --help'.")
        };
        foreach (var option in values.Keys)
            if (option is not ("--tm-db" or "--tb-db") && !allowed.Contains(option, StringComparer.Ordinal))
                throw new ArgumentException($"Option '{option}' is not supported for '{name}'.");
        string Required(string option) => values.TryGetValue(option, out var value)
            ? value : throw new ArgumentException($"Missing required option '{option}'.");
        int Number(string option, int defaultValue, int minimum, int maximum)
        {
            if (!values.TryGetValue(option, out var text)) return defaultValue;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                || value < minimum || value > maximum)
                throw new ArgumentException($"Option '{option}' must be an integer between {minimum} and {maximum}.");
            return value;
        }
        T[]? JsonArray<T>(string option, bool required = false)
        {
            if (!values.TryGetValue(option, out var text))
            {
                if (required) throw new ArgumentException($"Missing required option '{option}'.");
                return null;
            }
            try { return JsonSerializer.Deserialize<T[]>(text, CommandJson.CreateOptions())
                    ?? throw new ArgumentException($"Option '{option}' must be a JSON array, not null."); }
            catch (JsonException) { throw new ArgumentException($"Option '{option}' must be a valid JSON array."); }
        }
        IReadOnlyList<string>? LibraryIds()
        {
            if (values.ContainsKey("--library") && values.ContainsKey("--libraries"))
                throw new ArgumentException("Use either --library or --libraries.");
            return values.TryGetValue("--library", out var id) ? [id] : JsonArray<string>("--libraries");
        }
        string ProjectId() => positional.Count == 4 && !values.ContainsKey("--project") ? positional[3]
            : positional.Count == 3 ? Required("--project") : throw new ArgumentException("Specify one project ID.");
        SegmentStatus? status = null;
        if (values.TryGetValue("--status", out var statusText))
        {
            if (!Enum.GetNames<SegmentStatus>().Contains(statusText, StringComparer.Ordinal))
                throw new ArgumentException("Status must be Draft, Translated or Confirmed.");
            status = Enum.Parse<SegmentStatus>(statusText);
        }
        object input = name switch
        {
            "project.list" when positional.Count == 2 => new ListProjectsInput(),
            "project.create" when positional.Count == 2 => new CreateProjectInput(
                Required("--name"), Required("--source"), Required("--target"), values.GetValueOrDefault("--desc"),
                JsonArray<ProjectTmMountInput>("--tm-mounts"), JsonArray<ProjectTbMountInput>("--tb-mounts")),
            "project.open" when positional.Count == 3 => new OpenProjectInput(positional[2]),
            "project.delete" when positional.Count == 3 => new DeleteProjectInput(positional[2]),
            "project.settings.get" when positional.Count is 3 or 4 => new GetProjectSettingsInput(ProjectId()),
            "project.settings.update" when positional.Count is 3 or 4 => new UpdateProjectSettingsInput(
                ProjectId(), Required("--name"), values.GetValueOrDefault("--desc"),
                JsonArray<ProjectTmMountInput>("--tm-mounts", true)!, JsonArray<ProjectTbMountInput>("--tb-mounts", true)!),
            "document.import" when positional.Count == 2 => new ImportDocumentInput(Required("--project"), Required("--file")),
            "document.list" when positional.Count == 2 => new ListDocumentsInput(Required("--project")),
            "document.export" when positional.Count == 3 => new ExportDocumentInput(positional[2], Required("--out")),
            "document.delete" when positional.Count == 3 => new DeleteDocumentInput(positional[2]),
            "segment.list" when positional.Count == 2 => new ListSegmentsInput(Required("--doc")),
            "segment.update" when positional.Count == 3 => new UpdateSegmentInput(positional[2], Required("--target"), status),
            "segment.confirm" when positional.Count == 3 => new ConfirmSegmentInput(positional[2], values.GetValueOrDefault("--target")),
            "tm.search" when positional.Count == 2 => new SearchTmInput(Required("--text"), Required("--source"), Required("--target"), Number("--min", 50, 0, 100), Number("--limit", 10, 1, 10000), values.GetValueOrDefault("--project"), LibraryIds()),
            "tm.list" when positional.Count == 2 => new ListTmInput(values.GetValueOrDefault("--source"), values.GetValueOrDefault("--target"), values.GetValueOrDefault("--query"), Number("--limit", 100, 1, 10000), values.GetValueOrDefault("--library")),
            "tm.add" when positional.Count == 2 => new UpsertTmInput(Required("--source"), Required("--target"), Required("--src-text"), Required("--tgt-text"), ProjectId: values.GetValueOrDefault("--project"), LibraryId: values.GetValueOrDefault("--library")),
            "tm.delete" when positional.Count == 3 => new DeleteTmInput(positional[2]),
            "tm.library.list" when positional.Count == 3 && positional[2] == "list" => new ListTmLibrariesInput(values.GetValueOrDefault("--query")),
            "tm.library.create" when positional.Count == 3 && positional[2] == "create" => new CreateTmLibraryInput(Required("--name"), values.GetValueOrDefault("--source"), values.GetValueOrDefault("--target"), values.GetValueOrDefault("--desc")),
            "tm.library.update" when positional.Count == 4 && positional[2] == "update" => new UpdateTmLibraryInput(positional[3], Required("--name"), values.GetValueOrDefault("--source"), values.GetValueOrDefault("--target"), values.GetValueOrDefault("--desc")),
            "tm.library.delete" when positional.Count == 4 && positional[2] == "delete" => new DeleteTmLibraryInput(positional[3]),
            "tm.library.export" when positional.Count == 4 && positional[2] == "export" => new ExportTmLibraryInput(positional[3], Required("--out")),
            "tm.library.import" when positional.Count == 3 && positional[2] == "import" => new ImportTmLibraryInput(Required("--file"), values.GetValueOrDefault("--name")),
            "tb.list" when positional.Count == 2 => new ListTbInput(values.GetValueOrDefault("--source"), values.GetValueOrDefault("--target"), values.GetValueOrDefault("--query"), Number("--limit", 200, 1, 10000), values.GetValueOrDefault("--library")),
            "tb.match" when positional.Count == 2 => new MatchTbInput(Required("--text"), Required("--source"), Required("--target"), Number("--limit", 50, 1, 10000), values.GetValueOrDefault("--project"), LibraryIds()),
            "tb.upsert" when positional.Count == 2 => new UpsertTbInput(Required("--source"), Required("--target"), Required("--src-term"), Required("--tgt-term"),
                values.GetValueOrDefault("--note"), values.ContainsKey("--case-sensitive"), values.GetValueOrDefault("--domain"), values.GetValueOrDefault("--project"), values.GetValueOrDefault("--library")),
            "tb.delete" when positional.Count == 3 => new DeleteTbInput(positional[2]),
            "tb.library.list" when positional.Count == 3 && positional[2] == "list" => new ListTbLibrariesInput(values.GetValueOrDefault("--query")),
            "tb.library.create" when positional.Count == 3 && positional[2] == "create" => new CreateTbLibraryInput(Required("--name"), values.GetValueOrDefault("--source"), values.GetValueOrDefault("--target"), values.GetValueOrDefault("--desc")),
            "tb.library.update" when positional.Count == 4 && positional[2] == "update" => new UpdateTbLibraryInput(positional[3], Required("--name"), values.GetValueOrDefault("--source"), values.GetValueOrDefault("--target"), values.GetValueOrDefault("--desc")),
            "tb.library.delete" when positional.Count == 4 && positional[2] == "delete" => new DeleteTbLibraryInput(positional[3]),
            "tb.library.export" when positional.Count == 4 && positional[2] == "export" => new ExportTbLibraryInput(positional[3], Required("--out")),
            "tb.library.import" when positional.Count == 3 && positional[2] == "import" => new ImportTbLibraryInput(Required("--file"), values.GetValueOrDefault("--name")),
            _ => throw new ArgumentException("Invalid positional arguments. Use 'pawlycat --help'.")
        };
        name = name switch { "document.import" => DocumentCommandNames.Import, "document.export" => DocumentCommandNames.Export, "tm.add" => TmCommandNames.Upsert, "project.settings.get" => ProjectCommandNames.GetSettings, "project.settings.update" => ProjectCommandNames.UpdateSettings, _ => name };
        return new(name, JsonSerializer.Serialize(input, input.GetType(), CommandJson.CreateOptions()), values.GetValueOrDefault("--db"), values.GetValueOrDefault("--tm-db"), values.GetValueOrDefault("--tb-db"));
    }

    private static Task WriteErrorAsync(CommandError commandError, bool json, TextWriter error, JsonSerializerOptions options) =>
        error.WriteLineAsync(json
            ? JsonSerializer.Serialize(CommandResult<object>.Fail(commandError.Code, commandError.Message), options)
            : $"{commandError.Code}: {commandError.Message}");

    private static async Task WriteHumanOutputAsync(string name, JsonElement data, TextWriter output, JsonSerializerOptions options)
    {
        if (name.StartsWith("tm.library.", StringComparison.Ordinal) || name.StartsWith("tb.library.", StringComparison.Ordinal)
            || name is ProjectCommandNames.GetSettings or ProjectCommandNames.UpdateSettings)
            await output.WriteLineAsync(JsonSerializer.Serialize(data, new JsonSerializerOptions(options) { WriteIndented = true }));
        else if (name.StartsWith("tm.", StringComparison.Ordinal))
        {
            if (name == TmCommandNames.Delete)
                await output.WriteLineAsync($"Deleted TM entry {data.GetProperty("id").GetString()}.");
            else if (name == TmCommandNames.Search)
            {
                var matches = data.Deserialize<TmMatchDto[]>(options)!;
                if (matches.Length == 0) await output.WriteLineAsync("No matches.");
                foreach (var match in matches) await output.WriteLineAsync($"{match.MatchPercent}%\t{TmLine(match.Entry)}");
            }
            else if (name == TmCommandNames.List)
            {
                var entries = data.Deserialize<TmEntryDto[]>(options)!;
                if (entries.Length == 0) await output.WriteLineAsync("No TM entries.");
                foreach (var entry in entries) await output.WriteLineAsync(TmLine(entry));
            }
            else await output.WriteLineAsync(TmLine(data.Deserialize<TmEntryDto>(options)!));
        }
        else if (name.StartsWith("tb.", StringComparison.Ordinal))
        {
            if (name == TbCommandNames.Delete)
                await output.WriteLineAsync($"Deleted TB entry {data.GetProperty("id").GetString()}.");
            else if (name == TbCommandNames.Match)
            {
                var matches = data.Deserialize<TbMatchDto[]>(options)!;
                if (matches.Length == 0) await output.WriteLineAsync("No matches.");
                foreach (var match in matches)
                    await output.WriteLineAsync($"{TbLine(match.Entry)}\tspans={string.Join(",", match.Spans.Select(span => $"{span.Start}:{span.Length}"))}");
            }
            else if (name == TbCommandNames.List)
            {
                var entries = data.Deserialize<TbEntryDto[]>(options)!;
                if (entries.Length == 0) await output.WriteLineAsync("No TB entries.");
                foreach (var entry in entries) await output.WriteLineAsync(TbLine(entry));
            }
            else await output.WriteLineAsync(TbLine(data.Deserialize<TbEntryDto>(options)!));
        }
        else if (name == ProjectCommandNames.List)
        {
            var projects = data.Deserialize<ProjectDto[]>(options)!;
            if (projects.Length == 0) await output.WriteLineAsync("No projects.");
            foreach (var project in projects)
                await output.WriteLineAsync($"{project.Id}\t{project.Name}\t{project.SourceLang} -> {project.TargetLang}");
        }
        else if (name == ProjectCommandNames.Delete)
            await output.WriteLineAsync($"Deleted project {data.GetProperty("id").GetString()}.");
        else if (name.StartsWith("document.", StringComparison.Ordinal) || name.StartsWith("segment.", StringComparison.Ordinal))
        {
            if (data.ValueKind == JsonValueKind.Array)
            {
                if (data.GetArrayLength() == 0) await output.WriteLineAsync("No items.");
                foreach (var item in data.EnumerateArray()) await WriteItemAsync(item, output);
            }
            else if (name is DocumentCommandNames.Import or DocumentCommandNames.ImportTxt)
                await WriteItemAsync(data.GetProperty("document"), output);
            else if (name is DocumentCommandNames.Export or DocumentCommandNames.ExportTxt)
                await output.WriteLineAsync($"Exported {data.GetProperty("exportedSegmentCount")} segments to {data.GetProperty("outputPath").GetString()}.");
            else if (name == DocumentCommandNames.Delete)
                await output.WriteLineAsync($"Deleted document {data.GetProperty("documentId").GetString()}.");
            else await WriteItemAsync(data, output);
        }
        else
        {
            var project = data.Deserialize<ProjectDto>(options)!;
            await output.WriteLineAsync($"{project.Id}\t{project.Name}\t{project.SourceLang} -> {project.TargetLang}");
        }
    }

    private static Task WriteItemAsync(JsonElement item, TextWriter output) => output.WriteLineAsync(
        item.TryGetProperty("sourceText", out var source)
            ? $"{item.GetProperty("id").GetString()}\t{item.GetProperty("seq")}\t{item.GetProperty("status").GetString()}\t{source.GetString()}\t{item.GetProperty("targetText").GetString()}"
            : $"{item.GetProperty("id").GetString()}\t{item.GetProperty("name").GetString()}\t{item.GetProperty("confirmedCount")}/{item.GetProperty("segmentCount")}");

    private static string TmLine(TmEntryDto entry) =>
        $"{entry.Id}\t{entry.SourceLang} -> {entry.TargetLang}\t{entry.SourceText}\t{entry.TargetText}\tuses={entry.UsageCount}";

    private static string TbLine(TbEntryDto entry) =>
        $"{entry.Id}\t{entry.SourceLang} -> {entry.TargetLang}\t{entry.SourceTerm}\t{entry.TargetTerm}\tcase-sensitive={entry.CaseSensitive}";

    private sealed record Request(string Name, string InputJson, string? DatabasePath, string? TmDatabasePath, string? TbDatabasePath);
}
