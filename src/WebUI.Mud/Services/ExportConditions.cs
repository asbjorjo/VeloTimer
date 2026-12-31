using VeloTime.WebUI.Mud.Client.Conditions;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Reads the conditions during a session for an activity file (api/export-contract.md "Conditions"), with the signed-in
/// user's token. The temperature is extra: when it can't be read the file is made without it, for downloads and sends alike.
/// </summary>
internal static class ExportConditions
{
    public static async Task<Contracts.RiderSessionConditionsDTO?> ReadAsync(IRiderConditionsService? conditions, Guid? riderId,
        Guid sessionId, ILogger logger, CancellationToken cancellationToken)
    {
        if (conditions is null) return null;
        try
        {
            return await conditions.GetSessionAsync(riderId, sessionId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Conditions for session {SessionId} could not be read; exporting it without a temperature", sessionId);
            return null;
        }
    }
}
