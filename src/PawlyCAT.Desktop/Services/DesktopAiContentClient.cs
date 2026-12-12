using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Views;

namespace PawlyCAT.Desktop.Services;

internal sealed class DesktopAiConsentDeclinedException() : InvalidOperationException(Loc.T("Loc.Data.AiDeclined"));

internal sealed class DesktopAiContentClient : ILlmClient
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    public static DesktopAiContentClient Shared { get; } = new();

    private readonly OpenAiCompatibleLlmClient _llm = new(Client);
    private readonly SemaphoreSlim _approval = new(1, 1);
    private Approval? _approved;

    private sealed record Approval(string Address, string Model);

    internal static bool IsAllowedEndpoint(Uri? endpoint) => endpoint is not null &&
        string.IsNullOrEmpty(endpoint.UserInfo) && string.IsNullOrEmpty(endpoint.Query) &&
        string.IsNullOrEmpty(endpoint.Fragment) && (endpoint.Scheme == Uri.UriSchemeHttps ||
            (endpoint.IsLoopback && endpoint.Scheme == Uri.UriSchemeHttp));

    internal bool HasConfirmation(string baseUrl, string model)
    {
        var endpoint = OpenAiCompatibleLlmClient.BuildChatCompletionsUri(baseUrl);
        return IsAllowedEndpoint(endpoint) && (endpoint!.IsLoopback ||
            Volatile.Read(ref _approved) == new Approval(endpoint.AbsoluteUri, model));
    }

    internal void Revoke() => Volatile.Write(ref _approved, null);

    public async Task<bool> ConfirmAsync(AgentLlmOptions options, CancellationToken cancellationToken = default)
    {
        if (ClientNetworkAccess.IsOffline)
            throw new InvalidOperationException(Loc.T("Loc.Update.OfflineModeHint"));
        var endpoint = OpenAiCompatibleLlmClient.BuildChatCompletionsUri(options.BaseUrl);
        if (!IsAllowedEndpoint(endpoint))
            throw new InvalidOperationException(Loc.T("Loc.Data.AiAddressInvalid"));

        if (endpoint!.IsLoopback)
            return true;

        var target = new Approval(endpoint.AbsoluteUri, options.Model);
        await _approval.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _approved) == target)
                return true;

            var confirmed = await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                    return false;
                var owner = desktop.Windows.FirstOrDefault(window => window.IsActive && window.IsVisible) ?? desktop.MainWindow;
                return owner is { IsVisible: true } && await DesktopPrivacyDialog.ShowAsync(owner,
                    Loc.T("Loc.Data.AiTitle"), Loc.F("Loc.Data.AiBody", endpoint.Host, endpoint.AbsoluteUri, options.Model),
                    Loc.T("Loc.Data.AiAllow"));
            });

            cancellationToken.ThrowIfCancellationRequested();
            if (confirmed)
                Volatile.Write(ref _approved, target);
            return confirmed;
        }
        finally
        {
            _approval.Release();
        }
    }

    public async Task<LlmCompletionResult> StreamCompletionAsync(AgentLlmOptions options,
        IReadOnlyList<AgentMessage> messages, IReadOnlyList<AgentToolDefinition> tools, Action<string>? onTextDelta,
        CancellationToken cancellationToken = default)
    {
        if (!await ConfirmAsync(options, cancellationToken).ConfigureAwait(false))
            throw new DesktopAiConsentDeclinedException();

        return await _llm.StreamCompletionAsync(options, messages, tools, onTextDelta, cancellationToken).ConfigureAwait(false);
    }
}
