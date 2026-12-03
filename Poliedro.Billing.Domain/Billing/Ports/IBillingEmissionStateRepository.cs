using Poliedro.Billing.Domain.Billing;

namespace Poliedro.Billing.Domain.Billing.Ports;

/// <summary>
/// Persistencia del estado de idempotencia por factura.
/// La llave única es la garantía de que una factura no se emite dos veces.
/// </summary>
public interface IBillingEmissionStateRepository
{
    Task<BillingEmissionState?> GetByKeyAsync(string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>
    /// Inserta la reserva en estado <see cref="BillingEmissionStatus.InProgress"/>.
    /// Devuelve <c>false</c> si la llave ya existe (otra solicitud ganó la carrera).
    /// </summary>
    Task<bool> TryReserveAsync(BillingEmissionState state, CancellationToken cancellationToken);

    /// <summary>
    /// Guarda el resultado final del intento (SUCCESS, FAILED o UNKNOWN).
    /// </summary>
    Task CompleteAsync(string idempotencyKey, BillingEmissionOutcome outcome, CancellationToken cancellationToken);

    /// <summary>
    /// Si la reserva sigue en <see cref="BillingEmissionStatus.InProgress"/> y es anterior al corte,
    /// la pasa a <see cref="BillingEmissionStatus.Unknown"/> para que no se reenvíe a ciegas.
    /// </summary>
    Task<bool> TryMarkStaleAsync(string idempotencyKey, DateTime cutoffUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Reabre una factura en <see cref="BillingEmissionStatus.Failed"/> para un nuevo intento.
    /// Solo aplica si el hash del request coincide.
    /// </summary>
    Task<bool> TryReopenAsync(string idempotencyKey, string requestHash, CancellationToken cancellationToken);
}
