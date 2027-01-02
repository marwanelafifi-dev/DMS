namespace DMS.Api.Services;

// Validate the actual outbound destination, including for configuration saved before this policy.
internal sealed class AiProviderDestination(IConfiguration configuration) : DelegatingHandler
{
    internal const string AnthropicEndpoint = "https://api.anthropic.com/v1/messages";
    private const string OpenAiEndpoint = "https://api.openai.com/v1/chat/completions";

    internal static bool IsAllowed(string? provider, Uri? uri, IConfiguration configuration)
    {
        if (uri is not { IsAbsoluteUri: true } || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            return false;

        if (provider == AiChatSettingsService.AnthropicProvider)
            return uri.AbsoluteUri == AnthropicEndpoint;
        if (provider != AiChatSettingsService.OpenAiProvider)
            return false;
        if (uri.AbsoluteUri == OpenAiEndpoint) return true;

        // Only the server operator can approve a custom OpenAI-compatible destination.
        return AiChatSettingsService.NormalizeProvider(configuration["AiChat:Provider"]) != AiChatSettingsService.AnthropicProvider
            && Uri.TryCreate(configuration["AiChat:Endpoint"], UriKind.Absolute, out var approved)
            && uri.AbsoluteUri == approved.AbsoluteUri;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var provider = request.Headers.Contains("x-api-key")
            ? AiChatSettingsService.AnthropicProvider : AiChatSettingsService.OpenAiProvider;
        if (!IsAllowed(provider, request.RequestUri, configuration))
            throw new HttpRequestException("The AI provider destination is not approved by the server.");
        return base.SendAsync(request, cancellationToken);
    }
}
