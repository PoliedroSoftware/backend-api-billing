using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.Context;

namespace Poliedro.Billing.Api.Endpoints.v1.Client;

public static class ClientEmissionEndpoints
{
    public static RouteGroupBuilder MapClientEmissionEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/{id:int}/emissions", GetEmissions)
            .WithName("GetClientEmissions")
            .WithTags("Client")
            .WithSummary("Get client billing emissions")
            .WithDescription("Retrieves billing emissions registered for a client. Raw provider responses are omitted unless includeRaw=true.")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return group;
    }

    private static async Task<IResult> GetEmissions(int id, int? resolutionId, DateTime? from, DateTime? to,
        int? limit, bool? includeRaw, DataBaseContext db, CancellationToken ct)
    {
        if (!await db.ClientBillingElectronic.AsNoTracking().AnyAsync(c => c.CompanyId == id, ct))
            return Results.NotFound();

        if (from.HasValue && to.HasValue && from > to)
            return Results.BadRequest(new { message = "El rango de fechas es inválido." });

        var take = Math.Clamp(limit ?? 100, 1, 500);
        var query = db.BillingEmissions.AsNoTracking().Where(e => e.CompanyId == id);
        if (resolutionId.HasValue) query = query.Where(e => e.ResolutionId == resolutionId.Value);
        if (from.HasValue) query = query.Where(e => e.EmittedAt >= from.Value);
        if (to.HasValue) query = query.Where(e => e.EmittedAt <= to.Value);

        var rows = await query
            .OrderByDescending(e => e.EmittedAt).ThenByDescending(e => e.Id).Take(take)
            .Select(e => new EmissionResponse(
                e.Id, e.ResolutionId, e.DocumentType, e.Prefix, e.PosNumber, e.Consecutive,
                e.DocumentKey, e.QrCode, e.Success, e.Message, e.ProviderId, e.ProviderCode,
                e.EmittedAt, includeRaw == true ? e.RawResponse : null))
            .ToListAsync(ct);

        return Results.Ok(new { companyId = id, count = rows.Count, emissions = rows });
    }

    // RawResponse se omite del JSON salvo petición explícita: es pesado y contiene datos del comprador.
    public sealed record EmissionResponse(
        long Id, int ResolutionId, string DocumentType, string Prefix, string PosNumber,
        string? Consecutive, string? DocumentKey, string? QrCode, bool Success, string? Message,
        int ProviderId, int? ProviderCode, DateTime EmittedAt,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RawResponse);
}
