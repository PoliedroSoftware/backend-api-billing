namespace Poliedro.Billing.Domain.Billing;

/// <summary>
/// Estado actual de una factura dentro del proceso de emisión.
/// </summary>
public enum BillingEmissionStatus
{
    /// <summary>La factura fue reservada y puede estar en proceso de envío.</summary>
    InProgress = 0,

    /// <summary>El proveedor confirmó la emisión.</summary>
    Success = 1,

    /// <summary>El proveedor rechazó la emisión de forma definitiva.</summary>
    Failed = 2,

    /// <summary>No se pudo confirmar el resultado (timeout, conexión, 5xx). No se reintenta solo.</summary>
    Unknown = 3
}
