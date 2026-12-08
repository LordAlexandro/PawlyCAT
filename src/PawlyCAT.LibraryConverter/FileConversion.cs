using System.Text.Encodings.Web;
using System.Text.Json;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.LibraryConverter;

internal static class FileConversion
{
    private static readonly JsonSerializerOptions PackageOptions = CommandJson.CreateOptions();
    private static readonly JsonSerializerOptions ReportOptions = new(PackageOptions)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static ConversionResult Prepare(string inputPath, LanguagePair? pair, string? outputSource, string? outputTarget,
        IReadOnlyDictionary<string, string> resolutions, bool allowSkips, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckInputExtension(inputPath);
        using var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Conversion.Prepare(input, Path.GetFileName(inputPath), pair, outputSource, outputTarget, resolutions, allowSkips, token);
    }

    internal static string OutputExtension(ResourceFormat format) =>
        format == ResourceFormat.Tmx ? ".pawlytm.json" : ".pawlytb.json";

    internal static void ValidateOutput(string inputPath, string outputPath, ResourceFormat format)
    {
        var extension = OutputExtension(format);
        if (!outputPath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The output package must end in {extension}.");
        if (SamePath(inputPath, outputPath))
            throw new InvalidDataException("The output must be different from the input file.");
    }

    internal static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static async Task WriteAsync(string inputPath, string outputPath, bool overwrite, ConversionResult result, CancellationToken token)
    {
        outputPath = Path.GetFullPath(outputPath);
        ValidateOutput(inputPath, outputPath, result.Format);
        if (result.Report.Status is not ("ready" or "written"))
            throw new InvalidDataException("The conversion needs review before the package can be written.");
        await PackageWriter.WriteAsync(outputPath, overwrite, Path.GetFileNameWithoutExtension(inputPath), result, PackageOptions, token)
            .ConfigureAwait(false);
        result.Report.Status = "written";
        result.Report.OutputPath = outputPath;
    }

    internal static string ReportJson(ConversionReport report) => JsonSerializer.Serialize(report, ReportOptions);

    internal static void CheckInputExtension(string path)
    {
        var guidance = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".sdltm" => "Export this translation memory to TMX in Trados Studio first.",
            ".sdltb" => "Export this termbase using the default export definition in Trados MultiTerm first.",
            ".mtm" => "Export this translation memory to TMX in memoQ first.",
            ".mtb" => "Export this termbase as MultiTerm XML in memoQ first.",
            ".xdt" => "Use the exported MultiTerm XML containing the entries. An XDT file contains the termbase definition.",
            _ => null
        };
        if (guidance is not null)
            throw new InvalidDataException(guidance);
    }
}
