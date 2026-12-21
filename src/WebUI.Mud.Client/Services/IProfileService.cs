namespace VeloTime.WebUI.Mud.Client.Services;

public interface IProfileService
{
    Task<string> GetUsernameAsync(CancellationToken ct = default);
    Task<IEnumerable<LinkedAccountView>> GetLinkedAccountsAsync(CancellationToken cancellationToken = default);
    Task<string> GetLinkAccountAsync(string RedirectUri, string Provider, CancellationToken cancellation = default);
    Task DeleteLinkedAccountAsync(string Provider, CancellationToken cancellationToken = default);
    /// <summary>The rider's AI assistant connection (Account, Security, "Connected assistants").</summary>
    Task<AssistantConnectionView> GetAssistantConnectionAsync(CancellationToken cancellationToken = default);
    /// <summary>Withdraws the approval and ends every assistant sign-in, long-lived ones included.</summary>
    Task DisconnectAssistantsAsync(CancellationToken cancellationToken = default);
}
