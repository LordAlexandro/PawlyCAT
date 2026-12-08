using System.Text;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Documents;

internal sealed record TxtLine(int? Seq, string Prefix, string Suffix, string Ending);
internal sealed record TxtSkeleton(bool HasBom, IReadOnlyList<TxtLine> Lines);
internal sealed record ParsedTxt(TxtSkeleton Skeleton, string LineEnding, IReadOnlyList<string> Sources);

internal static class TxtDocumentCodec
{
    public static ParsedTxt Parse(byte[] bytes, CancellationToken cancellationToken)
    {
        var hasBom = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF });
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0)); }
        catch (DecoderFallbackException) { throw new CommandException("invalid_encoding", "TXT files must use valid UTF-8 encoding."); }
        var lines = new List<TxtLine>();
        var sources = new List<string>();
        string? preferredEnding = null;
        var start = 0;
        while (start < text.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
            var content = text[start..end];
            var ending = end == text.Length ? "" : text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? "\r\n" : text[end].ToString();
            if (ending == "\r") throw new CommandException("unsupported_line_ending", "TXT files must use LF or CRLF line endings.");
            if (ending.Length > 0) preferredEnding ??= ending;
            var left = 0;
            while (left < content.Length && char.IsWhiteSpace(content[left])) left++;
            if (left == content.Length) lines.Add(new(null, content, "", ending));
            else
            {
                var right = content.Length;
                while (right > left && char.IsWhiteSpace(content[right - 1])) right--;
                sources.Add(content[left..right]);
                lines.Add(new(sources.Count, content[..left], content[right..], ending));
            }
            start = end + ending.Length;
        }
        return new(new(hasBom, lines), preferredEnding ?? "\n", sources);
    }
}
