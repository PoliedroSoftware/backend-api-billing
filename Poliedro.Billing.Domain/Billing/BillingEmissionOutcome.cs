namespace Poliedro.Billing.Domain.Billing;

/// <summary>
/// Resultado final de un intento de emisión, listo para persistir en el estado.
/// </summary>
public sealed record BillingEmissionOutcome(
    BillingEmissionStatus Status,
    string? Consecutive,
    string? DocumentKey,
    string? QrCode,
    int? ProviderCode,
    string? Message,
    string? RawResponse);
