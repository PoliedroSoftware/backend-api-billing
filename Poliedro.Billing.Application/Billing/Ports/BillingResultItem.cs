namespace Poliedro.Billing.Application.Billing.Ports;

public record BillingResultItem
{
    public string? InvoiceNumber { get; init; }
    public string? PosNumber { get; init; }
    public string? Consecutive { get; init; }
    public bool Success { get; init; }
    public string? Message { get; init; }
    public string? DocumentKey { get; init; }
    public string? QrCode { get; init; }
    public int? ProviderCode { get; init; }
    public string? RawResponse { get; init; }

    /// <summary>
    /// El proveedor no confirmó el resultado (timeout, conexión, 5xx). No se debe
    /// reintentar automáticamente: la factura pudo haberse emitido.
    /// </summary>
    public bool IsAmbiguous { get; init; }
}
