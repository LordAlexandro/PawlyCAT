using System.Text.Json;
using System.Xml;

namespace PawlyCAT.LibraryConverter;

public static class ConverterCommand
{
    private const string Help = """
        PawlyCAT TM/TB Converter

        pawlycat-tm-tb inspect <input> [options]
        pawlycat-tm-tb convert <input> --out <package> [options]

        Input: TMX or MultiTerm XML exported by Trados or memoQ.
        Output: .pawlytm.json (TMX) or .pawlytb.json (MultiTerm XML).
        The JSON report is written to standard output.

          --source <code> --target <code>    Select the input language direction.
          --output-source <code>             Map the source to a PawlyCAT project language.
          --output-target <code>             Map the target to a PawlyCAT project language.
          --resolutions <json>              Supply a JSON object of conflict IDs to exact target text.
          --allow-skips                     Approve omissions described in the report.
          --overwrite                       Replace an existing package on convert.

        Exit codes: 0 success, 1 error, 2 conversion needs review or has no entries, 130 cancelled.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args is ["--help"] or ["-h"])
        {
            await output.WriteLineAsync(Help).ConfigureAwait(false);
            return 0;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = Parse(args);
            var inputPath = Path.GetFullPath(request.Input);
            FileConversion.CheckInputExtension(inputPath);
            var resolutionsPath = request.Resolutions is null ? null : Path.GetFullPath(request.Resolutions);
            var resolutions = ReadResolutions(resolutionsPath);
            var outputPath = request.Output is null ? null : Path.GetFullPath(request.Output);
            if (outputPath is not null)
            {
                if (FileConversion.SamePath(outputPath, inputPath)
                    || (resolutionsPath is not null && FileConversion.SamePath(outputPath, resolutionsPath)))
                    throw new InvalidDataException("The output must be different from the input and the resolution file.");
            }
            var result = FileConversion.Prepare(inputPath, request.Pair, request.OutputSource, request.OutputTarget,
                resolutions, request.AllowSkips, cancellationToken);

            var wrote = false;
            if (outputPath is not null)
            {
                FileConversion.ValidateOutput(inputPath, outputPath, result.Format);
                if (result.Report.Status == "ready")
                {
                    await FileConversion.WriteAsync(inputPath, outputPath, request.Overwrite, result, cancellationToken).ConfigureAwait(false);
                    wrote = true;
                }
            }

            await output.WriteLineAsync(FileConversion.ReportJson(result.Report)).ConfigureAwait(false);
            return outputPath is null || wrote ? 0 : 2;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await error.WriteLineAsync("Conversion cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException
            or XmlException or JsonException or InvalidDataException or NotSupportedException)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static ConversionRequest Parse(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("inspect" or "convert") || string.IsNullOrWhiteSpace(args[1])
            || args[1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("Use inspect <input> or convert <input> --out <package>. See --help.");
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 2; index < args.Length; index++)
        {
            var option = args[index];
            if (options.ContainsKey(option))
                throw new ArgumentException($"Option {option} can only be supplied once.");
            if (option is "--allow-skips" or "--overwrite")
            {
                options.Add(option, null);
                continue;
            }
            if (option is not ("--source" or "--target" or "--output-source" or "--output-target" or "--resolutions" or "--out"))
                throw new ArgumentException($"Unknown option: {option}.");
            if (++index == args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Option {option} requires a value.");
            options.Add(option, args[index]);
        }

        var source = Language("--source");
        var target = Language("--target");
        if ((source is null) != (target is null) || (source is not null && source == target))
            throw new ArgumentException("Supply both --source and --target as different language codes.");
        var output = options.GetValueOrDefault("--out");
        var overwrite = options.ContainsKey("--overwrite");
        if (args[0] == "convert" && output is null)
            throw new ArgumentException("convert requires --out <package>.");
        if (args[0] == "inspect" && (output is not null || overwrite))
            throw new ArgumentException("--out and --overwrite are only supported by convert.");

        return new(args[1], source is not null ? new(source, target!) : null, Language("--output-source"),
            Language("--output-target"), options.GetValueOrDefault("--resolutions"), output, options.ContainsKey("--allow-skips"), overwrite);

        string? Language(string key) => options.GetValueOrDefault(key) is { } value
            ? LanguageCode.Normalize(value) ?? throw new ArgumentException($"Invalid language code for {key}: {value}.")
            : null;
    }

    private static Dictionary<string, string> ReadResolutions(string? path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (path is null)
            return result;
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (json.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The resolution file must be a JSON object of conflict IDs to exact target text.");
        foreach (var property in json.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String || !result.TryAdd(property.Name, property.Value.GetString()!))
                throw new InvalidDataException("Each conflict ID must occur once and have a string target.");
        }
        return result;
    }

    private sealed record ConversionRequest(string Input, LanguagePair? Pair, string? OutputSource, string? OutputTarget,
        string? Resolutions, string? Output, bool AllowSkips, bool Overwrite);
}
