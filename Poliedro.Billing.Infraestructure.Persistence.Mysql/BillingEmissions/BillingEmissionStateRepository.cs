using Microsoft.EntityFrameworkCore;
using Poliedro.Billing.Domain.Billing;
using Poliedro.Billing.Domain.Billing.Ports;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.Context;

namespace Poliedro.Billing.Infraestructure.Persistence.Mysql.BillingEmissions;

public sealed class BillingEmissionStateRepository(DataBaseContext db) : IBillingEmissionStateRepository
{
    public Task<BillingEmissionState?> GetByKeyAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        db.BillingEmissionStates
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);

    public async Task<bool> TryReserveAsync(BillingEmissionState state, CancellationToken cancellationToken)
    {
        db.BillingEmissionStates.Add(state);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // Si la llave ya existe, otra solicitud ganó la carrera.
            // Si la consulta también falla (BD caída), la excepción se propaga y
            // el handler aborta el envío para no perder trazabilidad.
            var alreadyExists = await db.BillingEmissionStates
                .AsNoTracking()
                .AnyAsync(x => x.IdempotencyKey == state.IdempotencyKey, cancellationToken);

            if (!alreadyExists)
            {
                throw;
            }

            db.Entry(state).State = EntityState.Detached;
            return false;
        }
    }

    public async Task CompleteAsync(
        string idempotencyKey,
        BillingEmissionOutcome outcome,
        CancellationToken cancellationToken)
    {
        var state = await db.BillingEmissionStates
            .FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);

        if (state is null)
        {
            return;
        }

        state.Status = outcome.Status;
        state.Consecutive = outcome.Consecutive;
        state.DocumentKey = outcome.DocumentKey;
        state.QrCode = outcome.QrCode;
        state.ProviderCode = outcome.ProviderCode;
        state.Message = outcome.Message;
        state.RawResponse = outcome.RawResponse;
        state.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TryMarkStaleAsync(
        string idempotencyKey,
        DateTime cutoffUtc,
        CancellationToken cancellationToken)
    {
        var state = await db.BillingEmissionStates
            .FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);

        if (state is null
            || state.Status != BillingEmissionStatus.InProgress
            || state.UpdatedAt >= cutoffUtc)
        {
            return false;
        }

        state.Status = BillingEmissionStatus.Unknown;
        state.Message = "Reserva vencida: no se pudo confirmar el envío; requiere revisión manual.";
        state.UpdatedAt = DateTime.UtcNow;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    public async Task<bool> TryReopenAsync(
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var state = await db.BillingEmissionStates
            .FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);

        if (state is null
            || state.Status != BillingEmissionStatus.Failed
            || !string.Equals(state.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return false;
        }

        state.Status = BillingEmissionStatus.InProgress;
        state.AttemptCount += 1;
        state.Consecutive = null;
        state.DocumentKey = null;
        state.QrCode = null;
        state.ProviderCode = null;
        state.Message = null;
        state.RawResponse = null;
        state.UpdatedAt = DateTime.UtcNow;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }
}
