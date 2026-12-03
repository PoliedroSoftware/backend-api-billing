namespace Poliedro.Billing.Domain.Billing;

/// <summary>
/// Estado persistente de una factura para garantizar idempotencia por factura.
/// Una fila por llave de idempotencia; se actualiza entre intentos.
/// </summary>
public sealed class BillingEmissionState
{
    public long Id { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public int CompanyId { get; set; }
    public int CompanyProviderId { get; set; }
    public int ProviderId { get; set; }
    public int ResolutionId { get; set; }
    public string DocumentType { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string ClientNumber { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public BillingEmissionStatus Status { get; set; }
    public int AttemptCount { get; set; } = 1;
    public string? Consecutive { get; set; }
    public string? DocumentKey { get; set; }
    public string? QrCode { get; set; }
    public int? ProviderCode { get; set; }
    public string? Message { get; set; }
    public string? RawResponse { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
