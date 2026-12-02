using Poliedro.Billing.Domain.Billing;
using Poliedro.Billing.Domain.Billing.Ports;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.Context;

namespace Poliedro.Billing.Infraestructure.Persistence.Mysql.BillingEmissions;

public sealed class BillingEmissionRepository(DataBaseContext db) : IBillingEmissionRepository
{
    public async Task RecordAsync(IReadOnlyCollection<BillingEmission> emissions, CancellationToken cancellationToken)
    {
        if (emissions.Count == 0)
        {
            return;
        }

        db.BillingEmissions.AddRange(emissions);
        await db.SaveChangesAsync(cancellationToken);
    }
}
