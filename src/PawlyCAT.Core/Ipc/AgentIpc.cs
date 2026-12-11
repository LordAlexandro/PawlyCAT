using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Ipc;

public sealed class AgentIpcServer : IAsyncDisposable
{
    public const string PipeEnvironmentVariable = "PAWLYCAT_AGENT_PIPE";
    public const string CapabilityEnvironmentVariable = "PAWLYCAT_AGENT_CAPABILITY";
    private readonly PawlyCATRuntime _runtime;
    private readonly Func<string, string, CancellationToken, Task<bool>> _approval;
    private readonly CancellationTokenSource _stop;
    private readonly HashSet<Guid> _seen = new();
    private readonly Task _loop;
    private readonly byte[] _secret;
    private readonly string? _pipeDirectory;

    public string PipeName { get; }
    public string Capability { get; }

    private AgentIpcServer(PawlyCATRuntime runtime, Func<string, string, CancellationToken, Task<bool>> approval, CancellationToken cancellationToken)
    {
        _runtime = runtime;
        _approval = approval;
        var name = "pawlycat-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        if (OperatingSystem.IsMacOS())
        {
            // .NET prefixes relative pipe names with TMPDIR. That can exceed macOS's Unix socket path limit.
            _pipeDirectory = Directory.CreateDirectory(Path.Combine("/tmp", name),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
        }
        PipeName = _pipeDirectory is null ? name : Path.Combine(_pipeDirectory, "ipc");
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _secret = RandomNumberGenerator.GetBytes(32);
        Capability = Convert.ToHexString(_secret);
        // Create the first instance before returning the endpoint to its owner.
        try
        {
            _loop = RunAsync(CreatePipe());
        }
        catch
        {
            ReleaseResources();
            throw;
        }
    }

    public static AgentIpcServer Start(PawlyCATRuntime runtime, Func<string, string, CancellationToken, Task<bool>> approval, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(approval);
        cancellationToken.ThrowIfCancellationRequested();
        return new(runtime, approval, cancellationToken);
    }

    private NamedPipeServerStream CreatePipe() => new(PipeName, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task RunAsync(NamedPipeServerStream first)
    {
        var pipe = first;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                using (pipe)
                {
                    await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    try { await HandleAsync(pipe).ConfigureAwait(false); }
                    catch (Exception) { /* Isolate failures to this connection. */ }
                }
                if (!_stop.IsCancellationRequested) pipe = CreatePipe();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally { pipe.Dispose(); }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe)
    {
        using var requestStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        requestStop.CancelAfter(AgentIpcProtocol.Timeout);
        var token = requestStop.Token;
        var request = JsonSerializer.Deserialize<AgentIpcProtocol.Request>(await AgentIpcProtocol.ReadAsync(pipe, token).ConfigureAwait(false), AgentIpcProtocol.Json);
        if (request is null || request.Version != 2 || request.Id is null || request.Id.Length != 32 || !Guid.TryParseExact(request.Id, "N", out var requestId)
            || request.Command is null || request.Command.Length is 0 or > 256 || request.Input is null || request.Capability is null)
            throw new JsonException();
        byte[] supplied;
        try { supplied = Convert.FromHexString(request.Capability); }
        catch (FormatException) { supplied = []; }
        if (supplied.Length != _secret.Length || !CryptographicOperations.FixedTimeEquals(supplied, _secret))
        {
            await AgentIpcProtocol.WriteAsync(pipe, new AgentIpcProtocol.Response(2, CommandResult<JsonElement?>.Fail("unauthorized", "Invalid capability.")), token).ConfigureAwait(false);
            return;
        }
        if (_seen.Count >= 10000 || !_seen.Add(requestId))
        {
            await AgentIpcProtocol.WriteAsync(pipe, new AgentIpcProtocol.Response(2, CommandResult<JsonElement?>.Fail("replay_rejected", "Request ID rejected.")), token).ConfigureAwait(false);
            return;
        }
        try
        {
            using var input = JsonDocument.Parse(request.Input);
            if (input.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        }
        catch (JsonException)
        {
            await AgentIpcProtocol.WriteAsync(pipe, new AgentIpcProtocol.Response(2,
                CommandResult<JsonElement?>.Fail("validation_error", "Input must be a JSON object.")), token).ConfigureAwait(false);
            return;
        }
        var metadata = _runtime.Commands.Commands.FirstOrDefault(c => c.Name == request.Command);
        CommandResult<JsonElement?> result;
        if (metadata is null)
            result = CommandResult<JsonElement?>.Fail("command_not_found", "Unknown command.");
        else
        {
            // The pending read detects disconnect and carries the post-approval acknowledgement.
            var disconnect = WatchClientAsync(pipe, requestStop, 32);
            try
            {
                if (metadata.Permission == CommandPermission.Write)
                {
                    bool approved;
                    try { approved = await _approval(request.Command, request.Input, token).WaitAsync(token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { approved = false; }
                    token.ThrowIfCancellationRequested();
                    if (!approved)
                    {
                        result = CommandResult<JsonElement?>.Fail("permission_denied", "Host approval was denied or unavailable.");
                        await AgentIpcProtocol.WriteAsync(pipe, new AgentIpcProtocol.Response(2, result), token).ConfigureAwait(false);
                        return;
                    }
                    var challenge = RandomNumberGenerator.GetBytes(32);
                    await AgentIpcProtocol.WriteAsync(pipe, new AgentIpcProtocol.Response(2, null, Convert.ToHexString(challenge)), token).ConfigureAwait(false);
                    var acknowledgement = await disconnect.ConfigureAwait(false);
                    if (acknowledgement is null || !CryptographicOperations.FixedTimeEquals(challenge, acknowledgement))
                        throw new IOException("Client acknowledgement missing.");
                    token.ThrowIfCancellationRequested();
                    disconnect = WatchClientAsync(pipe, requestStop, 1);
                }
                else if (metadata.Permission != CommandPermission.Read)
                {
                    result = CommandResult<JsonElement?>.Fail("permission_denied", "Unsupported command permission.");
                    await AgentIpcProtocol.WriteAsync(pipe, new AgentIpcProtocol.Response(2, result), token).ConfigureAwait(false);
                    return;
                }
                token.ThrowIfCancellationRequested();
                result = await _runtime.Commands.ExecuteJsonAsync(request.Command, request.Input, token).ConfigureAwait(false);
            }
            finally { requestStop.Cancel(); await disconnect.ConfigureAwait(false); }
        }
        // The operation token is cancelled to stop the disconnect watcher; use a separate bounded response token.
        using var responseStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        responseStop.CancelAfter(TimeSpan.FromSeconds(10));
        await AgentIpcProtocol.WriteAsync(pipe, new AgentIpcProtocol.Response(2, result), responseStop.Token).ConfigureAwait(false);
    }

    private static async Task<byte[]?> WatchClientAsync(Stream pipe, CancellationTokenSource stop, int size)
    {
        try
        {
            var buffer = new byte[size];
            await pipe.ReadExactlyAsync(buffer, stop.Token).ConfigureAwait(false);
            if (size == 32) return buffer;
            stop.Cancel();
        }
        catch (OperationCanceledException) { }
        catch (IOException) { stop.Cancel(); }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await _loop.ConfigureAwait(false); }
        finally { ReleaseResources(); }
    }

    private void ReleaseResources()
    {
        _stop.Dispose();
        CryptographicOperations.ZeroMemory(_secret);
        if (_pipeDirectory is null)
            return;

        try { Directory.Delete(_pipeDirectory); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public static class AgentIpcClient
{
    public static async Task<CommandResult<JsonElement?>> ExecuteAsync(string pipeName, string capability, string command, string inputJson, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AgentIpcProtocol.Timeout);
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            await pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);
        }
        var request = new AgentIpcProtocol.Request(2, Guid.NewGuid().ToString("N"), capability, command, inputJson);
        await AgentIpcProtocol.WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
        var response = JsonSerializer.Deserialize<AgentIpcProtocol.Response>(await AgentIpcProtocol.ReadAsync(pipe, timeout.Token).ConfigureAwait(false), AgentIpcProtocol.Json);
        if (response is { Version: 2, Challenge: not null, Result: null })
        {
            var challenge = Convert.FromHexString(response.Challenge);
            if (challenge.Length != 32) throw new JsonException("Invalid bridge challenge.");
            await pipe.WriteAsync(challenge, timeout.Token).ConfigureAwait(false);
            await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            response = JsonSerializer.Deserialize<AgentIpcProtocol.Response>(await AgentIpcProtocol.ReadAsync(pipe, timeout.Token).ConfigureAwait(false), AgentIpcProtocol.Json);
        }
        if (response is null || response.Version != 2 || response.Challenge is not null || response.Result is null ||
            (response.Result.Success ? response.Result.Error is not null : response.Result.Error is null))
            throw new JsonException("Invalid bridge response.");
        return response.Result;
    }
}

internal static class AgentIpcProtocol
{
    internal const int MaxBytes = 1024 * 1024;
    internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    internal static readonly JsonSerializerOptions Json = CommandJson.CreateOptions();
    internal sealed record Request(int Version, string Id, string Capability, string Command, string Input);
    internal sealed record Response(int Version, CommandResult<JsonElement?>? Result, string? Challenge = null);

    internal static async Task<byte[]> ReadAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size <= 0 || size > MaxBytes) throw new IOException("Invalid bridge frame size.");
        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }

    internal static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > MaxBytes) throw new IOException("Bridge frame exceeds size limit.");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
}
