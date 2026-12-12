using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PawlyCAT.Core.Updates;

/// <summary>Builds and reconstructs deltas for the signed PawlyCAT macOS bundle layout.</summary>
public static class MacBundleDelta
{
    private static ReadOnlySpan<byte> Magic => "PWCMDLT1"u8;
    private const string MacOsDirectory = "Contents/MacOS";
    private const string ResourcesDirectory = "Contents/Resources";
    private const string SignatureDirectory = "Contents/_CodeSignature";
    private const int DigestLength = 32;
    private const int MaxEntries = 4096;
    private const int MaxPathLength = 512;
    private const long MaxBundleBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxPatchBytes = MaxBundleBytes + 64 * 1024 * 1024;
    private const int MaxOperations = 1_000_000;
    private const int MinChunk = 4 * 1024;
    private const int MaxChunk = 64 * 1024;
    private const ulong ChunkMask = (1 << 14) - 1;
    private const int MaxLiteral = 1024 * 1024;
    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode DataMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
        UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode ExecutableMode = DataMode | UnixFileMode.UserExecute |
        UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
    private static readonly ulong[] ChunkTable = CreateChunkTable();

    private const byte DirectoryEntry = 0;
    private const byte FileEntry = 1;
    private const byte CopyBlock = 0;
    private const byte RawLiteral = 1;
    private const byte BrotliLiteral = 2;

    private sealed record Entry(string Path, byte Kind, long Length = 0, byte[]? Digest = null);
    private readonly record struct Block(ushort File, long Offset, int Length);

    public static void Create(string oldApp, string newApp, string patchPath)
    {
        oldApp = BundlePath(oldApp);
        newApp = BundlePath(newApp);
        patchPath = Path.GetFullPath(patchPath);
        EnsureOutside(oldApp, patchPath);
        EnsureOutside(newApp, patchPath);
        EnsureMissing(patchPath);

        var oldEntries = ReadInventory(oldApp);
        var newEntries = ReadInventory(newApp);
        var index = new Dictionary<string, Block>(StringComparer.Ordinal);
        for (ushort file = 0; file < oldEntries.Length; file++)
        {
            var entry = oldEntries[file];
            if (entry.Kind != FileEntry)
                continue;

            ushort fileIndex = file;
            VisitChunks(oldApp, entry, (offset, chunk) =>
                index.TryAdd(BlockKey(chunk), new Block(fileIndex, offset, chunk.Length)));
        }

        string work = CreateWorkDirectory(patchPath);
        string temporaryPatch = Path.Combine(work, "delta");
        try
        {
            using (var stream = new FileStream(temporaryPatch, FileMode.CreateNew))
            using (var writer = new BinaryWriter(stream))
            {
                // Header: magic, base inventory digest, target inventory digest, target entry count.
                writer.Write(Magic);
                writer.Write(InventoryDigest(oldEntries));
                writer.Write(InventoryDigest(newEntries));
                writer.Write(newEntries.Length);
                var blocks = new BlockWriter(writer);
                foreach (var entry in newEntries)
                {
                    WriteEntry(writer, entry);
                    if (entry.Kind != FileEntry)
                        continue;

                    VisitChunks(newApp, entry, (_, chunk) =>
                    {
                        if (index.TryGetValue(BlockKey(chunk), out var match) && match.Length == chunk.Length)
                            blocks.WriteCopy(match);
                        else
                            blocks.AppendLiteral(chunk);
                    });
                    blocks.FlushLiteral();
                }
            }
            File.Move(temporaryPatch, patchPath);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    public static void Apply(string oldApp, string patchPath, string destinationApp)
    {
        oldApp = BundlePath(oldApp);
        patchPath = Path.GetFullPath(patchPath);
        destinationApp = BundlePath(destinationApp);
        EnsureOutside(oldApp, destinationApp);
        EnsureMissing(destinationApp);
        if (IsDirectory(patchPath))
            throw new InvalidDataException("The macOS bundle delta must be a regular file.");

        using var stream = File.OpenRead(patchPath);
        using var reader = new BinaryReader(stream);
        if (stream.Length > MaxPatchBytes || !ReadBytes(reader, Magic.Length).AsSpan().SequenceEqual(Magic))
            throw new InvalidDataException("The macOS bundle delta header is invalid.");

        var baseEntries = ReadInventory(oldApp);
        CheckDigest(ReadBytes(reader, DigestLength), InventoryDigest(baseEntries), "base bundle");
        var targetDigest = ReadBytes(reader, DigestLength);
        int targetCount = BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(reader, sizeof(int)));
        if (targetCount is < 1 or > MaxEntries)
            throw new InvalidDataException("The macOS bundle delta entry count is invalid.");

        string work = CreateWorkDirectory(destinationApp);
        string candidate = Path.Combine(work, "candidate");
        try
        {
            Directory.CreateDirectory(candidate);
            SetMode(candidate, executable: true);
            var entries = new Entry[targetCount];
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var directories = new HashSet<string>(StringComparer.Ordinal) { "" };
            long totalLength = 0;
            using var blocks = new BlockReader(reader, oldApp, baseEntries);
            for (int i = 0; i < entries.Length; i++)
            {
                Entry entry = ReadEntry(reader, ref totalLength);
                string parent = Parent(entry.Path);
                if (!paths.Add(entry.Path) || !directories.Contains(parent) ||
                    (i > 0 && StringComparer.Ordinal.Compare(entries[i - 1].Path, entry.Path) >= 0))
                    throw new InvalidDataException("The macOS bundle delta tree is invalid.");

                entries[i] = entry;
                string output = Path.Combine(candidate, entry.Path);
                if (entry.Kind == DirectoryEntry)
                {
                    Directory.CreateDirectory(output);
                    SetMode(output, executable: true);
                    directories.Add(entry.Path);
                }
                else
                {
                    blocks.Reconstruct(entry, output);
                    SetMode(output, executable: parent == MacOsDirectory);
                }
            }

            CheckDigest(targetDigest, InventoryDigest(entries), "target bundle");
            if (stream.Position != stream.Length)
                throw new InvalidDataException("The macOS bundle delta has trailing data.");

            EnsureMissing(destinationApp);
            Directory.Move(candidate, destinationApp);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("The macOS bundle delta is truncated.", exception);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static Entry[] ReadInventory(string app)
    {
        _ = CheckedPath(app, "");
        var entries = new List<Entry>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new Stack<string>();
        directories.Push(app);
        long totalLength = 0;
        while (directories.TryPop(out string? directory))
        {
            foreach (var fullPath in Directory.EnumerateFileSystemEntries(directory))
            {
                if (entries.Count == MaxEntries)
                    throw new InvalidDataException("The macOS bundle contains too many entries.");

                string path = Path.GetRelativePath(app, fullPath).Replace(Path.DirectorySeparatorChar, '/');
                bool isDirectory = IsDirectory(fullPath);
                byte kind = isDirectory ? DirectoryEntry : FileEntry;
                ValidateEntryPath(path, kind);
                if (!paths.Add(path))
                    throw new InvalidDataException("The macOS bundle contains duplicate paths.");

                if (isDirectory)
                {
                    directories.Push(fullPath);
                    entries.Add(new Entry(path, kind));
                }
                else
                {
                    using var file = File.OpenRead(CheckedPath(app, path));
                    long length = file.Length;
                    AddLength(length, ref totalLength);
                    byte[] digest = SHA256.HashData(file);
                    if (file.Position != length)
                        throw new InvalidDataException("The macOS bundle changed while reading it.");
                    entries.Add(new Entry(path, kind, length, digest));
                }
            }
        }

        if (entries.Count == 0)
            throw new InvalidDataException("The macOS bundle is empty.");
        return entries.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    private static string Parent(string path) => path[..Math.Max(0, path.LastIndexOf('/'))];

    private static void ValidateEntryPath(string path, byte kind)
    {
        if (kind is not (DirectoryEntry or FileEntry) || path.Length is < 1 or > MaxPathLength)
            throw new InvalidDataException("The macOS bundle entry is invalid.");

        foreach (string part in path.Split('/'))
        {
            if (part.Length is < 1 or > 255 || part.EndsWith('.') ||
                part.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')) ||
                IsReservedName(part))
                throw new InvalidDataException("The macOS bundle entry path is invalid.");
        }

        string parent = Parent(path);
        bool inResources = parent == ResourcesDirectory || parent.StartsWith(ResourcesDirectory + "/", StringComparison.Ordinal);
        bool valid = kind == DirectoryEntry
            ? path is "Contents" or MacOsDirectory or ResourcesDirectory or SignatureDirectory || inResources
            : path is "Contents/Info.plist" or "Contents/_CodeSignature/CodeResources" || parent == MacOsDirectory || inResources;
        if (!valid)
            throw new InvalidDataException("The macOS bundle entry is outside the supported layout.");
    }

    private static bool IsReservedName(string part)
    {
        string stem = part.Split('.', 2)[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '0' and <= '9');
    }

    private static void AddLength(long length, ref long total)
    {
        if (length < 0 || length > MaxBundleBytes - total)
            throw new InvalidDataException("The macOS bundle exceeds the delta size limit.");
        total += length;
    }

    private static void WriteEntry(BinaryWriter writer, Entry entry)
    {
        writer.Write(entry.Kind);
        writer.Write((ushort)entry.Path.Length);
        foreach (char character in entry.Path)
            writer.Write((byte)character);
        if (entry.Kind == FileEntry)
        {
            writer.Write(entry.Length);
            writer.Write(entry.Digest!);
        }
    }

    private static Entry ReadEntry(BinaryReader reader, ref long total)
    {
        byte kind = reader.ReadByte();
        int pathLength = reader.ReadUInt16();
        if (pathLength is < 1 or > MaxPathLength)
            throw new InvalidDataException("The macOS bundle delta path length is invalid.");
        string path = System.Text.Encoding.Latin1.GetString(ReadBytes(reader, pathLength));
        ValidateEntryPath(path, kind);
        if (kind == DirectoryEntry)
            return new Entry(path, kind);

        long length = reader.ReadInt64();
        AddLength(length, ref total);
        return new Entry(path, kind, length, ReadBytes(reader, DigestLength));
    }

    private static byte[] ReadBytes(BinaryReader reader, int length)
    {
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new InvalidDataException("The macOS bundle delta is truncated.");
        return bytes;
    }

    private static byte[] InventoryDigest(Entry[] entries)
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write(entries.Length);
        foreach (var entry in entries)
            WriteEntry(writer, entry);
        return SHA256.HashData(memory.GetBuffer().AsSpan(0, (int)memory.Length));
    }

    private static void CheckDigest(byte[] expected, byte[] actual, string content)
    {
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
            throw new InvalidDataException($"The macOS delta {content} hash does not match.");
    }

    private static string BlockKey(ReadOnlySpan<byte> chunk)
    {
        Span<byte> digest = stackalloc byte[DigestLength];
        SHA256.HashData(chunk, digest);
        return Convert.ToHexString(digest);
    }

    private delegate void ChunkVisitor(long offset, ReadOnlySpan<byte> chunk);

    private static void VisitChunks(string app, Entry entry, ChunkVisitor visit)
    {
        using var file = File.OpenRead(CheckedPath(app, entry.Path));
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var input = new byte[256 * 1024];
        var chunk = new byte[MaxChunk];
        long offset = 0;
        int size = 0;
        ulong fingerprint = 0;
        int count;
        while ((count = file.Read(input)) > 0)
        {
            if (offset + size + count > entry.Length)
                throw new InvalidDataException("The macOS bundle changed while creating the delta.");

            digest.AppendData(input.AsSpan(0, count));
            for (int i = 0; i < count; i++)
            {
                byte value = input[i];
                chunk[size++] = value;
                fingerprint = unchecked((fingerprint << 1) + ChunkTable[value]);
                if (size < MaxChunk && (size < MinChunk || (fingerprint & ChunkMask) != 0))
                    continue;

                visit(offset, chunk.AsSpan(0, size));
                offset += size;
                size = 0;
                fingerprint = 0;
            }
        }

        if (offset + size != entry.Length)
            throw new InvalidDataException("The macOS bundle changed while creating the delta.");
        CheckDigest(entry.Digest!, digest.GetHashAndReset(), "input file");
        if (size > 0)
            visit(offset, chunk.AsSpan(0, size));
    }

    private static ulong[] CreateChunkTable()
    {
        // SplitMix64 supplies a stable table for the content-defined gear hash.
        var table = new ulong[256];
        ulong state = 0;
        for (int i = 0; i < table.Length; i++)
        {
            unchecked
            {
                state += 0x9e3779b97f4a7c15UL;
                ulong value = (state ^ (state >> 30)) * 0xbf58476d1ce4e5b9UL;
                value = (value ^ (value >> 27)) * 0x94d049bb133111ebUL;
                table[i] = value ^ (value >> 31);
            }
        }
        return table;
    }

    private sealed class BlockWriter(BinaryWriter writer)
    {
        private readonly byte[] literal = new byte[MaxLiteral];
        private readonly byte[] compressed = new byte[MaxLiteral];
        private int literalLength;

        public void WriteCopy(Block block)
        {
            FlushLiteral();
            writer.Write(CopyBlock);
            writer.Write(block.File);
            writer.Write(block.Offset);
            writer.Write(block.Length);
        }

        public void AppendLiteral(ReadOnlySpan<byte> chunk)
        {
            if (literalLength + chunk.Length > MaxLiteral)
                FlushLiteral();
            chunk.CopyTo(literal.AsSpan(literalLength));
            literalLength += chunk.Length;
        }

        public void FlushLiteral()
        {
            if (literalLength == 0)
                return;

            var bytes = literal.AsSpan(0, literalLength);
            if (BrotliEncoder.TryCompress(bytes, compressed, out int length, quality: 5, window: 20) &&
                length + sizeof(int) < literalLength)
            {
                writer.Write(BrotliLiteral);
                writer.Write(literalLength);
                writer.Write(length);
                writer.Write(compressed.AsSpan(0, length));
            }
            else
            {
                writer.Write(RawLiteral);
                writer.Write(literalLength);
                writer.Write(bytes);
            }
            literalLength = 0;
        }
    }

    private sealed class BlockReader(BinaryReader reader, string app, Entry[] entries) : IDisposable
    {
        private readonly byte[] buffer = new byte[MaxLiteral];
        private readonly byte[] compressed = new byte[MaxLiteral];
        private FileStream? source;
        private int sourceIndex = -1;
        private int operations;

        public void Reconstruct(Entry entry, string output)
        {
            using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long remaining = entry.Length;
            while (remaining > 0)
            {
                if (++operations > MaxOperations)
                    throw new InvalidDataException("The macOS bundle delta contains too many operations.");

                byte operation = reader.ReadByte();
                int length = operation switch
                {
                    CopyBlock => ReadCopy(remaining),
                    RawLiteral => ReadLiteral(remaining, useBrotli: false),
                    BrotliLiteral => ReadLiteral(remaining, useBrotli: true),
                    _ => throw new InvalidDataException("The macOS bundle delta operation is invalid.")
                };
                var bytes = buffer.AsSpan(0, length);
                file.Write(bytes);
                digest.AppendData(bytes);
                remaining -= length;
            }
            CheckDigest(entry.Digest!, digest.GetHashAndReset(), "reconstructed file");
        }

        private int ReadCopy(long remaining)
        {
            int index = reader.ReadUInt16();
            long offset = reader.ReadInt64();
            int length = reader.ReadInt32();
            if (index >= entries.Length || entries[index].Kind != FileEntry ||
                length is < 1 or > MaxChunk || length > remaining || offset < 0 || offset > entries[index].Length - length)
                throw new InvalidDataException("The macOS bundle delta source block is invalid.");

            if (sourceIndex != index)
            {
                source?.Dispose();
                source = File.OpenRead(CheckedPath(app, entries[index].Path));
                sourceIndex = index;
            }
            source!.Position = offset;
            source.ReadExactly(buffer.AsSpan(0, length));
            return length;
        }

        private int ReadLiteral(long remaining, bool useBrotli)
        {
            int length = reader.ReadInt32();
            if (length is < 1 or > MaxLiteral || length > remaining)
                throw new InvalidDataException("The macOS bundle delta literal length is invalid.");

            if (!useBrotli)
            {
                reader.BaseStream.ReadExactly(buffer.AsSpan(0, length));
                return length;
            }

            int compressedLength = reader.ReadInt32();
            if (compressedLength is < 1 or > MaxLiteral)
                throw new InvalidDataException("The macOS bundle delta compressed length is invalid.");

            var input = compressed.AsSpan(0, compressedLength);
            reader.BaseStream.ReadExactly(input);
            using var decoder = new BrotliDecoder();
            if (decoder.Decompress(input, buffer.AsSpan(0, length), out int consumed, out int written) != OperationStatus.Done ||
                consumed != compressedLength || written != length)
                throw new InvalidDataException("The macOS bundle delta Brotli data is invalid.");
            return length;
        }

        public void Dispose() => source?.Dispose();
    }

    private static string BundlePath(string path)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Path.GetExtension(fullPath).Equals(".app", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The macOS bundle path must end in .app.");
        return fullPath;
    }

    private static string CheckedPath(string root, string path)
    {
        if (!IsDirectory(root))
            throw new InvalidDataException("The macOS bundle root must be a directory.");
        if (path.Length == 0)
            return root;

        string fullPath = root;
        string[] parts = path.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            fullPath = Path.Combine(fullPath, parts[i]);
            if (IsDirectory(fullPath) != (i < parts.Length - 1))
                throw new InvalidDataException("The macOS bundle entry type changed.");
        }
        return fullPath;
    }

    private static bool IsDirectory(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            // The macOS object type distinguishes regular files from links, devices and pipes.
            const uint objectTypeAttribute = 0x00000008;
            const uint noFollow = 0x00000001;
            var attributes = new MacAttributes { BitmapCount = 5, Common = objectTypeAttribute };
            if (GetMacAttributes(path, ref attributes, out var result, (nuint)Marshal.SizeOf<MacObjectType>(), noFollow) != 0 ||
                result.Type is not (1 or 2))
                throw new InvalidDataException("The macOS bundle must contain only directories and regular files.");
            return result.Type == 2;
        }

        var flags = File.GetAttributes(path);
        if ((flags & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new InvalidDataException("The macOS bundle must contain only directories and regular files.");
        return (flags & FileAttributes.Directory) != 0;
    }

    private static void EnsureOutside(string root, string output)
    {
        // Common macOS volumes and Windows filesystems both resolve case aliases.
        if (output.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The macOS bundle delta output must be outside its inputs.");
    }

    private static void EnsureMissing(string path)
    {
        if (Path.Exists(path) || new FileInfo(path).LinkTarget is not null)
            throw new IOException("The macOS bundle delta destination already exists.");
    }

    private static string CreateWorkDirectory(string destination)
    {
        string work = Path.Combine(Path.GetDirectoryName(destination)!, ".pawlycat-delta-" + Guid.NewGuid().ToString("N"));
        return OperatingSystem.IsWindows()
            ? Directory.CreateDirectory(work).FullName
            : Directory.CreateDirectory(work, PrivateMode).FullName;
    }

    private static void SetMode(string path, bool executable)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, executable ? ExecutableMode : DataMode);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacAttributes
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint Common;
        public uint Volume;
        public uint Directory;
        public uint File;
        public uint Fork;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacObjectType
    {
        public uint Length;
        public uint Type;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getattrlist")]
    private static extern int GetMacAttributes([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        ref MacAttributes attributes, out MacObjectType result, nuint resultLength, nuint options);
}
