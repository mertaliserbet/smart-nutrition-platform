using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabReportAvailability(LabConsentPolicy policy, ILabDocumentStorage storage,
    ILabDocumentScanner scanner, IConfiguration configuration)
{
    internal bool SharingEnabled => configuration.GetValue<bool>("Relationships:Sharing:LabReportsEnabled");

    internal async Task<LabReportCapabilitiesResponse> ReadAsync(CancellationToken token)
    {
        var ready = await CanWriteAsync(token);
        return new(policy.Current, policy.IsSynthetic, policy.IsSynthetic ? LabConsentPolicy.LegacySyntheticVersion : null,
            ready, ready, ready && SharingEnabled);
    }

    private async Task<bool> CanWriteAsync(CancellationToken token) =>
        policy.Available && storage.IsConfigured && (policy.IsSynthetic ||
            await storage.IsReadyForRealDataAsync(token) && await scanner.IsReadyAsync(token));

    internal async Task RequireWriteAsync(CancellationToken token, bool sharing = false)
    {
        if (sharing && !SharingEnabled || !await CanWriteAsync(token)) throw new ResourceOperationException(422);
    }
}
