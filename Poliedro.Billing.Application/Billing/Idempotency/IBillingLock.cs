namespace Poliedro.Billing.Application.Billing.Idempotency;

public readonly record struct BillingLockHandle(string Key, string Token);

/// <summary>
/// Cerrojo distribuido por factura. En fase 1 se usa la implementación no-op:
/// la unicidad en MySQL es la garantía real. En fase 2 se reemplaza por Redis.
/// </summary>
public interface IBillingLock
{
    Task<BillingLockHandle?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken cancellationToken);

    Task ReleaseAsync(BillingLockHandle handle, CancellationToken cancellationToken);
}
