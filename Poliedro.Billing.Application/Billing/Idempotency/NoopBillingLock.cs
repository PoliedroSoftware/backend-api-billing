namespace Poliedro.Billing.Application.Billing.Idempotency;

/// <summary>
/// Implementación de fase 1: no bloquea. La idempotencia queda garantizada por
/// el índice único de <c>billing_emission_state</c>.
/// </summary>
public sealed class NoopBillingLock : IBillingLock
{
    public Task<BillingLockHandle?> TryAcquireAsync(
        string key,
        TimeSpan ttl,
        CancellationToken cancellationToken) =>
        Task.FromResult<BillingLockHandle?>(new BillingLockHandle(key, "noop"));

    public Task ReleaseAsync(BillingLockHandle handle, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
