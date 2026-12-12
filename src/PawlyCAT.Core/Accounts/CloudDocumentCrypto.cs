using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Accounts;

public static class CloudDocumentCrypto
{
    public const int MaximumBlobBytes = 50_000_000;
    public const int MaximumJsonBytes = 16_000_000;
    private const int MaximumStructureJsonBytes = 256 * 1024 * 1024;
    private const int SaltSize = 16, NonceSize = 12, TagSize = 16, Iterations = 600_000;
    internal const int HeaderSize = 4 + SaltSize + NonceSize + TagSize;
    internal static readonly JsonSerializerOptions SegmentJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter<SegmentStatus>(allowIntegerValues: false) }
    };

    public static bool IsValidPassword(string? password)
    {
        if (password is not { Length: <= 512 } || string.IsNullOrWhiteSpace(password)) return false;
        var remaining = password.AsSpan();
        var runes = 0;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out var consumed) != System.Buffers.OperationStatus.Done || ++runes > 256)
                return false;
            remaining = remaining[consumed..];
        }
        return runes >= 6;
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, string password, string accountId, string documentId, string part)
    {
        if (plaintext.Length is <= 0 or > MaximumBlobBytes - HeaderSize)
            throw new InvalidDataException("The document part has an invalid size.");
        var aad = AssociatedData(password, accountId, documentId, part);
        var result = new byte[HeaderSize + plaintext.Length];
        "PCD1"u8.CopyTo(result);
        var salt = result.AsSpan(4, SaltSize);
        var nonce = result.AsSpan(4 + SaltSize, NonceSize);
        var tag = result.AsSpan(4 + SaltSize + NonceSize, TagSize);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password, salt, key, Iterations, HashAlgorithmName.SHA256);
            using var cipher = new AesGcm(key, TagSize);
            cipher.Encrypt(nonce, plaintext, result.AsSpan(HeaderSize), tag, aad);
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> envelope, string password, string accountId, string documentId, string part)
    {
        if (envelope.Length is <= HeaderSize or > MaximumBlobBytes || !envelope.StartsWith("PCD1"u8))
            throw new InvalidDataException("The encrypted document part is not a supported PCD1 envelope.");
        var aad = AssociatedData(password, accountId, documentId, part);
        var result = new byte[envelope.Length - HeaderSize];
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password, envelope.Slice(4, SaltSize), key, Iterations, HashAlgorithmName.SHA256);
            using var cipher = new AesGcm(key, TagSize);
            cipher.Decrypt(envelope.Slice(4 + SaltSize, NonceSize), envelope[HeaderSize..],
                envelope.Slice(4 + SaltSize + NonceSize, TagSize), result, aad);
            return result;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(result);
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static byte[] PackStructure(string skeletonJson, byte[]? sourceBlob)
    {
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionLevel.Optimal, leaveOpen: true))
            JsonSerializer.Serialize(gzip, new Structure(1, skeletonJson, sourceBlob), SegmentJson);
        return result.ToArray();
    }

    public static (string SkeletonJson, byte[]? SourceBlob) UnpackStructure(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = gzip.Read(buffer)) > 0)
        {
            if (decoded.Length + count > MaximumStructureJsonBytes)
                throw new InvalidDataException("The document structure is too large after decompression.");
            decoded.Write(buffer, 0, count);
        }
        var result = JsonSerializer.Deserialize<Structure>(decoded.GetBuffer().AsSpan(0, (int)decoded.Length), SegmentJson);
        if (result is not { Version: 1, SkeletonJson: not null })
            throw new InvalidDataException("The downloaded document structure is invalid.");
        return (result.SkeletonJson, result.SourceBlobBase64);
    }

    public static byte[] PackSegments(IReadOnlyList<CloudSegmentRecord> segments) =>
        JsonSerializer.SerializeToUtf8Bytes(segments, SegmentJson);

    public static IReadOnlyList<CloudSegmentRecord> UnpackSegments(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaximumJsonBytes)
            throw new InvalidDataException("The document segments exceed the JSON size limit.");
        var result = JsonSerializer.Deserialize<CloudSegmentRecord[]>(bytes, SegmentJson);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var sequences = new HashSet<int>();
        if (result is null || result.Any(record => record is null || string.IsNullOrWhiteSpace(record.Id)
            || record.Seq <= 0 || record.SourceText is null || record.TargetText is null || record.UpdatedAt == default
            || !Enum.IsDefined(record.Status) || !ids.Add(record.Id) || !sequences.Add(record.Seq)))
            throw new InvalidDataException("The downloaded document segments are invalid.");
        return result;
    }

    public static byte[] BuildPcdcContainer(CloudDocumentUploadMeta meta, ReadOnlyMemory<byte> structureBytes,
        ReadOnlyMemory<byte> segmentsBytes)
    {
        var metadata = JsonSerializer.SerializeToUtf8Bytes(meta, SegmentJson);
        if (metadata.Length > 65_536 || structureBytes.Length == 0 ||
            (long)structureBytes.Length + segmentsBytes.Length > MaximumBlobBytes)
            throw new InvalidDataException("The document container exceeds the supported limits.");
        var result = new byte[16 + metadata.Length + structureBytes.Length + segmentsBytes.Length];
        "PCDC"u8.CopyTo(result);
        var offset = 4;
        foreach (var part in new ReadOnlyMemory<byte>[] { metadata, structureBytes, segmentsBytes })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset, 4), (uint)part.Length);
            part.Span.CopyTo(result.AsSpan(offset + 4));
            offset += 4 + part.Length;
        }
        return result;
    }

    private static byte[] AssociatedData(string password, string accountId, string documentId, string part)
    {
        if (!IsValidPassword(password))
            throw new ArgumentException("A secondary password of 6–256 characters is required.", nameof(password));
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        if (accountId.Contains('\0') || documentId.Contains('\0') || part is not ("structure" or "segments"))
            throw new ArgumentException("Invalid cloud document identity or part.");
        return Encoding.UTF8.GetBytes($"PawlyCAT document v1\0{accountId}\0{documentId}\0{part}");
    }

    private sealed record Structure(int Version, string SkeletonJson, byte[]? SourceBlobBase64);
}
