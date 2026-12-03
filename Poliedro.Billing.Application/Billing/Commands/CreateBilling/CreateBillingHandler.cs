using AutoMapper;
using MediatR;
using Microsoft.Extensions.Logging;
using Poliedro.Billing.Application.Billing.Dtos;
using Poliedro.Billing.Application.Billing.Idempotency;
using Poliedro.Billing.Application.Billing.Ports;
using Poliedro.Billing.Application.Billing.Ports.Providers;
using Poliedro.Billing.Domain.Billing;
using Poliedro.Billing.Domain.Billing.Ports;
using Poliedro.Billing.Domain.Client.DomainService;
using Poliedro.Billing.Domain.CompanyProvider.DomainService;
using Poliedro.Billing.Domain.CompanyProvider.Entities;
using Poliedro.Billing.Domain.CompanyProvider.Enums;
using Poliedro.Billing.Domain.Resolution.DomainService;
using Poliedro.Billing.Domain.Resolution.Entities;

namespace Poliedro.Billing.Application.Billing.Commands.CreateBilling;

public class CreateBillingHandler(
    IDianResolutionGetByIdService _dianResolutionGetByIdService,
    ICompanyProviderGetByIdService _companyProviderGetByIdService,
    IBillingProviderFactory _billingProviderFactory,
    ILogger<CreateBillingHandler> _logger,
    IClientGetByIdService _clientGetByIdService,
    IBillingLicenseAuthorizer _licenseAuthorizer,
    IEmissionFailureRepository _emissionFailures,
    IBillingEmissionRepository _emissions,
    IBillingEmissionStateRepository _emissionStates,
    IBillingLock _billingLock,
    IMapper _mapper
    ) : IRequestHandler<CreateBillingCommand, CreateBillingCommandResult>
{
    private static readonly TimeSpan StaleReservation = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LockTtl = TimeSpan.FromSeconds(30);

    public async Task<CreateBillingCommandResult> Handle(CreateBillingCommand request, CancellationToken cancellationToken)
    {
        if (request.Invoices is null)
        {
            return CreateBillingCommandResult.BadRequest("El campo 'data' del cuerpo de la petición es obligatorio.");
        }

        var resolution = await _dianResolutionGetByIdService.GetByIdAsync(request.Id, cancellationToken);

        if (resolution is null || resolution.Value is null)
        {
            _logger.LogWarning("Resolución {ResolutionId} no encontrada.", request.Id);
            return CreateBillingCommandResult.NotFound($"No se encontró la resolución {request.Id}.");
        }

        DianResolutionEntity resolutionEntity = resolution.Value;

        var companyProvider = await _companyProviderGetByIdService.GetCompanyProviderByIdAsync(resolutionEntity.CompanyProviderId, cancellationToken);

        if (companyProvider is null)
        {
            _logger.LogWarning("Company provider {CompanyProviderId} de la resolución {ResolutionId} no encontrado.",
                resolutionEntity.CompanyProviderId, request.Id);
            return CreateBillingCommandResult.NotFound($"No se encontró el company provider {resolutionEntity.CompanyProviderId} de la resolución {request.Id}.");
        }

        var client = await _clientGetByIdService.GetByIdAsync(companyProvider.CompanyId, cancellationToken);
        if (!resolutionEntity.Active || companyProvider.Active != 1 || client.Value is not { Active: true })
            return new(false, 403, "El cliente, proveedor o resolución está inactivo.", null);

        var license = await _licenseAuthorizer.AuthorizeAsync(companyProvider.CompanyId, companyProvider.CompanyProviderId, cancellationToken);
        if (!license.Allowed)
            return new(false, 403, "La licencia de facturación no está habilitada: " + license.Code, null);

        if (string.IsNullOrWhiteSpace(companyProvider.ApiKey))
        {
            _logger.LogWarning("Company provider {CompanyProviderId} sin ApiKey configurada.",
                companyProvider.CompanyProviderId);
            return CreateBillingCommandResult.BadRequest($"El company provider {companyProvider.CompanyProviderId} no tiene una ApiKey configurada.");
        }

        var provider = _billingProviderFactory.Resolve(
            (ProviderType)companyProvider.ProviderId,
            resolutionEntity.ResolutionType);

        var invoices = _mapper.Map<List<Domain.Billing.CreateBilling>>(request.Invoices);

        if (invoices.Count == 0)
            return CreateBillingCommandResult.Ok([]);

        var plan = BuildPlan(invoices, companyProvider, resolutionEntity, out var planError);
        if (planError is not null)
            return CreateBillingCommandResult.BadRequest(planError);

        _logger.LogInformation("Iniciando emisión de {Count} facturas para la resolución {ResolutionId} (provider {ProviderId}).",
            plan.Count, request.Id, companyProvider.ProviderId);

        var results = new Dictionary<string, CreateBillingResultDTO>(StringComparer.Ordinal);
        var toSend = new List<PlannedInvoice>();
        var hasConflict = false;
        var hasFailure = false;

        // 1. Decidir por factura: replay, conflicto (en proceso / desconocido) o enviar.
        foreach (var item in plan)
        {
            var decision = await ReserveOrDescribeAsync(item, companyProvider, resolutionEntity, cancellationToken);

            if (decision.Result is not null)
                results[item.Key] = decision.Result;

            if (decision.ShouldSend)
                toSend.Add(item);
            else if (decision.IsConflict)
                hasConflict = true;
        }

        // 2. Enviar solo las facturas que no estaban resueltas.
        if (toSend.Count > 0)
        {
            ProviderBillingResult? providerResult = null;

            try
            {
                providerResult = await provider.ProcessAsync(
                    toSend.Select(x => x.Invoice),
                    resolutionEntity,
                    companyProvider,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error crítico enviando facturas para la resolución {ResolutionId}.",
                    resolutionEntity.ResolutionId);
            }

            if (providerResult is null)
            {
                foreach (var item in toSend)
                {
                    await CompleteStateAsync(item.Key, new BillingEmissionOutcome(
                        BillingEmissionStatus.Unknown, null, null, null, null,
                        "No se pudo confirmar el envío al proveedor; requiere revisión.", null), cancellationToken);

                    results[item.Key] = ConflictResult(item.Invoice.Number,
                        "No se pudo confirmar el envío al proveedor; requiere revisión.");
                    hasConflict = true;
                }
            }
            else
            {
                var byNumber = IndexResults(providerResult.Results);

                foreach (var item in toSend)
                {
                    var number = item.ClientNumber;

                    if (!byNumber.TryGetValue(number, out var result))
                    {
                        await CompleteStateAsync(item.Key, new BillingEmissionOutcome(
                            BillingEmissionStatus.Unknown, null, null, null, null,
                            "El proveedor no confirmó esta factura; requiere revisión.", null), cancellationToken);

                        results[item.Key] = ConflictResult(item.Invoice.Number,
                            "El proveedor no confirmó esta factura; requiere revisión.");
                        hasConflict = true;
                        continue;
                    }

                    var status = Classify(result);
                    await CompleteStateAsync(item.Key, ToOutcome(result, status), cancellationToken);

                    results[item.Key] = ToDto(result);

                    if (status == BillingEmissionStatus.Failed)
                        hasFailure = true;
                    else if (status == BillingEmissionStatus.Unknown)
                        hasConflict = true;
                }

                await RecordEmissionsAsync(providerResult, companyProvider, resolutionEntity, cancellationToken);
            }
        }

        var ordered = plan
            .Select(item => results.TryGetValue(item.Key, out var result)
                ? result
                : new CreateBillingResultDTO
                {
                    Status = false,
                    Message = "La factura no se procesó.",
                    Data = item.Invoice.Number
                })
            .ToList();

        if (hasConflict)
            return CreateBillingCommandResult.Conflict(ordered);

        if (hasFailure)
            return new CreateBillingCommandResult(false, 400, "Una o más facturas fallaron.", ordered);

        return CreateBillingCommandResult.Ok(ordered);
    }

    private static List<PlannedInvoice> BuildPlan(
        IReadOnlyList<Domain.Billing.CreateBilling> invoices,
        CompanyProviderEntity companyProvider,
        DianResolutionEntity resolution,
        out string? error)
    {
        var plan = new List<PlannedInvoice>(invoices.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        error = null;

        foreach (var invoice in invoices)
        {
            var prefix = invoice.Prefix ?? resolution.Prefix;

            var key = BillingIdempotencyKey.ForInvoice(
                companyProvider.CompanyId,
                companyProvider.CompanyProviderId,
                resolution.ResolutionId,
                prefix,
                invoice.Number);

            if (!seen.Add(key))
            {
                error = $"La factura {invoice.Number} está duplicada en el lote.";
                return [];
            }

            plan.Add(new PlannedInvoice(
                invoice,
                key,
                BillingIdempotencyKey.RequestHash(invoice),
                BillingIdempotencyKey.NormalizePrefix(prefix),
                invoice.Number.Trim()));
        }

        return plan;
    }

    /// <summary>
    /// Decide qué hacer con una factura: reproducir un resultado previo, reportar
    /// un conflicto (en proceso / desconocido) o reservarla para enviarla.
    /// </summary>
    private async Task<InvoiceDecision> ReserveOrDescribeAsync(
        PlannedInvoice item,
        CompanyProviderEntity companyProvider,
        DianResolutionEntity resolution,
        CancellationToken cancellationToken)
    {
        var lockHandle = await _billingLock.TryAcquireAsync(
            $"billing:invoice:{item.Key}", LockTtl, cancellationToken);

        if (lockHandle is null)
            return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                "La factura está siendo procesada por otra solicitud."));

        var handle = lockHandle.Value;

        try
        {
            var state = await _emissionStates.GetByKeyAsync(item.Key, cancellationToken);

            if (state is null)
            {
                var now = DateTime.UtcNow;

                var reserved = await _emissionStates.TryReserveAsync(new BillingEmissionState
                {
                    IdempotencyKey = item.Key,
                    CompanyId = companyProvider.CompanyId,
                    CompanyProviderId = companyProvider.CompanyProviderId,
                    ProviderId = companyProvider.ProviderId,
                    ResolutionId = resolution.ResolutionId,
                    DocumentType = resolution.ResolutionType.ToString(),
                    Prefix = item.Prefix,
                    ClientNumber = item.ClientNumber,
                    RequestHash = item.RequestHash,
                    Status = BillingEmissionStatus.InProgress,
                    AttemptCount = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                }, cancellationToken);

                if (reserved)
                    return InvoiceDecision.Send();

                // Otra solicitud reservó primero: releer el estado ganador.
                state = await _emissionStates.GetByKeyAsync(item.Key, cancellationToken);

                if (state is null)
                    return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                        "No se pudo reservar la factura; reintente."));
            }

            if (!string.Equals(state.RequestHash, item.RequestHash, StringComparison.Ordinal))
                return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                    "Ya existe una factura con el mismo número pero con datos distintos."));

            switch (state.Status)
            {
                case BillingEmissionStatus.Success:
                    return InvoiceDecision.Replay(new CreateBillingResultDTO
                    {
                        Status = true,
                        Message = state.Message ?? "Factura ya emitida.",
                        Data = state.Consecutive
                    });

                case BillingEmissionStatus.Unknown:
                    return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                        state.Message ?? "La emisión no se pudo confirmar; requiere revisión manual."));

                case BillingEmissionStatus.InProgress:
                    if (state.UpdatedAt < DateTime.UtcNow - StaleReservation)
                    {
                        await _emissionStates.TryMarkStaleAsync(
                            item.Key, DateTime.UtcNow - StaleReservation, cancellationToken);

                        return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                            "Reserva vencida: no se pudo confirmar el envío; requiere revisión manual."));
                    }

                    return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                        "La factura está siendo procesada por otra solicitud."));

                case BillingEmissionStatus.Failed:
                    if (await _emissionStates.TryReopenAsync(item.Key, item.RequestHash, cancellationToken))
                        return InvoiceDecision.Send();

                    return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                        "No se pudo reintentar la factura; reintente en unos segundos."));
            }

            return InvoiceDecision.Conflict(ConflictResult(item.Invoice.Number,
                "Estado de factura desconocido."));
        }
        finally
        {
            await _billingLock.ReleaseAsync(handle, cancellationToken);
        }
    }

    private async Task CompleteStateAsync(
        string idempotencyKey,
        BillingEmissionOutcome outcome,
        CancellationToken cancellationToken)
    {
        try
        {
            await _emissionStates.CompleteAsync(idempotencyKey, outcome, cancellationToken);
        }
        catch (Exception ex)
        {
            // No se pierde la respuesta del proveedor: el estado quedará InProgress
            // y se resolverá como UNKNOWN al vencer la reserva (nunca se reenvía solo).
            _logger.LogError(ex,
                "No se pudo actualizar el estado de idempotencia de la factura {Key}.",
                idempotencyKey);
        }
    }

    private static Dictionary<string, BillingResultItem> IndexResults(IEnumerable<BillingResultItem> results)
    {
        var index = new Dictionary<string, BillingResultItem>(StringComparer.Ordinal);

        foreach (var result in results)
        {
            var key = (result.PosNumber ?? result.InvoiceNumber ?? string.Empty).Trim();
            if (key.Length == 0)
                continue;

            index[key] = result;
        }

        return index;
    }

    private static BillingEmissionStatus Classify(BillingResultItem item)
    {
        if (item.Success)
            return BillingEmissionStatus.Success;

        return item.IsAmbiguous
            ? BillingEmissionStatus.Unknown
            : BillingEmissionStatus.Failed;
    }

    private static BillingEmissionOutcome ToOutcome(BillingResultItem item, BillingEmissionStatus status) =>
        new(
            status,
            item.Consecutive ?? item.InvoiceNumber,
            item.DocumentKey,
            item.QrCode,
            item.ProviderCode,
            item.Message,
            item.RawResponse);

    private static CreateBillingResultDTO ToDto(BillingResultItem item) => new()
    {
        Status = item.Success,
        Message = item.Message ?? string.Empty,
        Data = item.InvoiceNumber
    };

    private static CreateBillingResultDTO ConflictResult(string? number, string message) => new()
    {
        Status = false,
        Message = message,
        Data = number
    };

    /// <summary>
    /// Persiste todas las emisiones (exitosas y fallidas) en la base central.
    /// Un fallo de persistencia no debe alterar el resultado de la emisión:
    /// la factura ya pudo haberse emitido en el proveedor.
    /// </summary>
    private async Task RecordEmissionsAsync(
        ProviderBillingResult result,
        CompanyProviderEntity companyProvider,
        DianResolutionEntity resolution,
        CancellationToken cancellationToken)
    {
        var emissions = result.Results
            .Select(item => new BillingEmission
            {
                CompanyId = companyProvider.CompanyId,
                CompanyProviderId = companyProvider.CompanyProviderId,
                ProviderId = companyProvider.ProviderId,
                ResolutionId = resolution.ResolutionId,
                DocumentType = resolution.ResolutionType.ToString(),
                Prefix = resolution.Prefix ?? "",
                PosNumber = item.PosNumber ?? item.InvoiceNumber ?? "",
                Consecutive = item.Consecutive,
                DocumentKey = item.DocumentKey,
                QrCode = item.QrCode,
                Success = item.Success,
                Message = item.Message,
                ProviderCode = item.ProviderCode,
                RawResponse = item.RawResponse,
                EmittedAt = DateTime.UtcNow
            })
            .ToList();

        if (emissions.Count == 0)
        {
            return;
        }

        try
        {
            await _emissions.RecordAsync(emissions, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "No se pudo guardar el registro de emisiones para la resolución {ResolutionId}.",
                resolution.ResolutionId);
        }
    }

    public Task RecordFailureAsync(int companyId, string? clientName, DianResolutionEntity resolution,
    Domain.Billing.CreateBilling invoice, string? reason, CancellationToken cancellationToken) =>
    _emissionFailures.RecordAsync(new EmissionFailure
    {
        CompanyId = companyId,
        ResolutionId = resolution.ResolutionId,
        ClientName = string.IsNullOrWhiteSpace(clientName) ? "Cliente sin nombre" : clientName[..Math.Min(clientName.Length, 200)],
        InvoiceNumber = invoice.Number[..Math.Min(invoice.Number.Length, 100)],
        Prefix = (invoice.Prefix ?? resolution.Prefix ?? "")[..Math.Min((invoice.Prefix ?? resolution.Prefix ?? "").Length, 30)],
        DocumentType = resolution.ResolutionType.ToString()[..Math.Min(resolution.ResolutionType.ToString().Length, 20)],
        Reason = SafeReason(reason),
        FailedAt = DateTime.UtcNow
    }, cancellationToken);


    private static string SafeReason(string? reason)
    {
        var value = string.IsNullOrWhiteSpace(reason) ? "El proveedor no informó el motivo." : reason.Trim();
        return value.Length <= 2000 ? value : value[..2000];
    }

    private sealed record PlannedInvoice(
        Domain.Billing.CreateBilling Invoice,
        string Key,
        string RequestHash,
        string Prefix,
        string ClientNumber);

    private readonly record struct InvoiceDecision(
        bool ShouldSend,
        bool IsConflict,
        CreateBillingResultDTO? Result)
    {
        public static InvoiceDecision Send() => new(true, false, null);

        public static InvoiceDecision Replay(CreateBillingResultDTO result) =>
            new(false, false, result);

        public static InvoiceDecision Conflict(CreateBillingResultDTO result) =>
            new(false, true, result);
    }
}
