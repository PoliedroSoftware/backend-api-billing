namespace Poliedro.Billing.Domain.Billing;

/// <summary>
/// Registro central de una emisión enviada a un proveedor. Guarda tanto la
/// respuesta normalizada (común a todos los proveedores) como la respuesta
/// cruda recibida (antes de normalizar) para auditoría.
/// </summary>
public sealed class BillingEmission
{
    public long Id { get; set; }
    public int CompanyId { get; set; }
    public int CompanyProviderId { get; set; }
    public int ProviderId { get; set; }
    public int ResolutionId { get; set; }
    public string DocumentType { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string PosNumber { get; set; } = "";
    public string? Consecutive { get; set; }
    public string? DocumentKey { get; set; }
    public string? QrCode { get; set; }
    public bool Success { get; set; }
    public string? Message { get; set; }
    public int? ProviderCode { get; set; }
    public string? RawResponse { get; set; }
    public DateTime EmittedAt { get; set; }
}
