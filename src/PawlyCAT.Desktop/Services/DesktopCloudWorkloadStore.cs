using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PawlyCAT.Core.Accounts;

namespace PawlyCAT.Desktop.Services;

internal sealed class DesktopCloudWorkloadStore(string dataDirectory)
{
    public CloudWorkloadSnapshot Effective(string accountId, CloudWorkloadSnapshot device)
    {
        var path = GetPath(accountId);
        using var file = File.Exists(path) ? File.OpenRead(path) : null;
        if (file is null)
            return device;

        var restored = JsonSerializer.Deserialize<RestoredWorkload>(file);
        if (restored?.Snapshot is not { WordCount: >= 0, SegmentCount: >= 0 } snapshot ||
            restored.DeviceWords < 0 || restored.DeviceSegments < 0)
            throw new InvalidDataException("The local cloud workload snapshot is invalid.");
        var words = Math.Max(0, device.WordCount - restored.DeviceWords);
        var segments = Math.Max(0, device.SegmentCount - restored.DeviceSegments);
        return new(words != 0 || segments != 0 ? device.CapturedAt : snapshot.CapturedAt,
            checked(snapshot.WordCount + words), checked(snapshot.SegmentCount + segments));
    }

    public void Restore(string accountId, CloudWorkloadSnapshot cloud, CloudWorkloadSnapshot device)
    {
        var path = GetPath(accountId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new RestoredWorkload(cloud, device.WordCount, device.SegmentCount));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string GetPath(string accountId) => Path.Combine(dataDirectory, "cloud-workload",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountId))) + ".json");

    private sealed record RestoredWorkload(CloudWorkloadSnapshot Snapshot, long DeviceWords, long DeviceSegments);
}
