using Poliedro.Billing.Domain.Billing;

namespace Poliedro.Billing.Domain.Billing.Ports;

public interface IBillingEmissionRepository
{
    Task RecordAsync(IReadOnlyCollection<BillingEmission> emissions, CancellationToken cancellationToken);
}
