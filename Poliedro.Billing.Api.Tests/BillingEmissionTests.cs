using AutoMapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Poliedro.Billing.Application.Billing.AutoMappers;
using Poliedro.Billing.Application.Billing.Commands.CreateBilling;
using Poliedro.Billing.Application.Billing.Dtos;
using Poliedro.Billing.Application.Billing.Idempotency;
using Poliedro.Billing.Application.Billing.Ports;
using Poliedro.Billing.Application.Billing.Ports.Providers;
using Poliedro.Billing.Domain.Billing;
using Poliedro.Billing.Domain.Billing.Ports;
using Poliedro.Billing.Domain.Client.DomainService;
using Poliedro.Billing.Domain.Client.Entities;
using Poliedro.Billing.Domain.Common.Results;
using Poliedro.Billing.Domain.Common.Results.Errors;
using Poliedro.Billing.Domain.CompanyProvider.DomainService;
using Poliedro.Billing.Domain.CompanyProvider.Entities;
using Poliedro.Billing.Domain.CompanyProvider.Enums;
using Poliedro.Billing.Domain.Resolution.DomainService;
using Poliedro.Billing.Domain.Resolution.Entities;
using Poliedro.Billing.Domain.Resolution.Enums;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.BillingEmissions;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.Context;

namespace Poliedro.Billing.Api.Tests;

public class BillingEmissionTests
{
    private static readonly IMapper Mapper =
        new MapperConfiguration(config => config.AddProfile(new BillingAutoMapper())).CreateMapper();

    [Fact]
    public async Task RepositoryPersistsEmissionRowsWithNormalizedAndRawData()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<DataBaseContext>()
            .UseSqlite(connection)
            .Options;

        await using var db = new DataBaseContext(options);
        await db.Database.EnsureCreatedAsync();

        var repository = new BillingEmissionRepository(db);
        await repository.RecordAsync(
        [
            new BillingEmission
            {
                CompanyId = 3,
                CompanyProviderId = 4,
                ProviderId = 1,
                ResolutionId = 1,
                DocumentType = "FE",
                Prefix = "FE",
                PosNumber = "3703",
                Consecutive = "39",
                DocumentKey = "cude-123",
                QrCode = "qr-data",
                Success = true,
                Message = "Emitida",
                ProviderCode = 201,
                RawResponse = "{\"success\":true}",
                EmittedAt = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc)
            },
            new BillingEmission
            {
                CompanyId = 3,
                CompanyProviderId = 4,
                ProviderId = 1,
                ResolutionId = 1,
                DocumentType = "FE",
                Prefix = "FE",
                PosNumber = "3704",
                Success = false,
                Message = "Error DIAN",
                ProviderCode = 422,
                RawResponse = "{\"success\":false}",
                EmittedAt = new DateTime(2026, 12, 2, 10, 1, 0, DateTimeKind.Utc)
            }
        ], default);

        var rows = await db.BillingEmissions.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, rows.Count);

        var emitted = rows[0];
        Assert.Equal(3, emitted.CompanyId);
        Assert.Equal(4, emitted.CompanyProviderId);
        Assert.Equal(1, emitted.ProviderId);
        Assert.Equal("FE", emitted.Prefix);
        Assert.Equal("3703", emitted.PosNumber);
        Assert.Equal("39", emitted.Consecutive);
        Assert.Equal("cude-123", emitted.DocumentKey);
        Assert.Equal("qr-data", emitted.QrCode);
        Assert.True(emitted.Success);
        Assert.Equal(201, emitted.ProviderCode);
        Assert.Equal("{\"success\":true}", emitted.RawResponse);

        Assert.False(rows[1].Success);
        Assert.Equal("Error DIAN", rows[1].Message);
        Assert.Equal("{\"success\":false}", rows[1].RawResponse);
    }

    [Fact]
    public async Task HandlerRecordsOneRowPerResultWithEmissionContext()
    {
        var repository = new CapturingEmissionRepository();
        var handler = BuildHandler(repository, new SuccessfulProvider());

        var result = await handler.Handle(new CreateBillingCommand(1, []), default);

        Assert.True(result.Success);
        Assert.Equal(2, repository.Emissions.Count);

        var emitted = repository.Emissions[0];
        Assert.Equal(3, emitted.CompanyId);
        Assert.Equal(4, emitted.CompanyProviderId);
        Assert.Equal(9, emitted.ProviderId);
        Assert.Equal(1, emitted.ResolutionId);
        Assert.Equal("FE", emitted.DocumentType);
        Assert.Equal("FE", emitted.Prefix);
        Assert.Equal("3703", emitted.PosNumber);
        Assert.Equal("39", emitted.Consecutive);
        Assert.Equal("cude-123", emitted.DocumentKey);
        Assert.Equal("qr-data", emitted.QrCode);
        Assert.True(emitted.Success);
        Assert.Equal(201, emitted.ProviderCode);
        Assert.Equal("{\"success\":true}", emitted.RawResponse);

        var failed = repository.Emissions[1];
        Assert.Equal("3704", failed.PosNumber);
        Assert.False(failed.Success);
        Assert.Equal(422, failed.ProviderCode);
    }

    [Fact]
    public async Task PersistenceFailureDoesNotChangeEmissionResult()
    {
        var handler = BuildHandler(new ThrowingEmissionRepository(), new SuccessfulProvider());

        var result = await handler.Handle(new CreateBillingCommand(1, []), default);

        Assert.True(result.Success);
        Assert.Equal(2, result.Results!.Count());
    }

    private static CreateBillingHandler BuildHandler(
        IBillingEmissionRepository emissions,
        IBillingProvider provider) =>
        new(
            new ResolutionService(),
            new CompanyProviderService(),
            new ProviderFactory(provider),
            NullLogger<CreateBillingHandler>.Instance,
            new ClientService(),
            new LicenseAuthorizer(),
            new NoopFailureRepository(),
            emissions,
            new NoopEmissionStateRepository(),
            new NoopBillingLock(),
            Mapper);

    private sealed class NoopEmissionStateRepository : IBillingEmissionStateRepository
    {
        public Task<BillingEmissionState?> GetByKeyAsync(string idempotencyKey, CancellationToken cancellationToken)
            => Task.FromResult<BillingEmissionState?>(null);

        public Task<bool> TryReserveAsync(BillingEmissionState state, CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task CompleteAsync(string idempotencyKey, BillingEmissionOutcome outcome, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<bool> TryMarkStaleAsync(string idempotencyKey, DateTime cutoffUtc, CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<bool> TryReopenAsync(string idempotencyKey, string requestHash, CancellationToken cancellationToken)
            => Task.FromResult(false);
    }

    private sealed class CapturingEmissionRepository : IBillingEmissionRepository
    {
        public List<BillingEmission> Emissions { get; } = [];

        public Task RecordAsync(IReadOnlyCollection<BillingEmission> emissions, CancellationToken cancellationToken)
        {
            Emissions.AddRange(emissions);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingEmissionRepository : IBillingEmissionRepository
    {
        public Task RecordAsync(IReadOnlyCollection<BillingEmission> emissions, CancellationToken cancellationToken)
            => throw new InvalidOperationException("database down");
    }

    private sealed class SuccessfulProvider : IBillingProvider
    {
        public bool CanHandle(ProviderType providerType, ResolutionType resolutionType) => true;

        public Task<ProviderBillingResult> ProcessAsync(
            IEnumerable<Poliedro.Billing.Domain.Billing.CreateBilling> invoices,
            DianResolutionEntity dianResolutionEntity,
            CompanyProviderEntity companyProviderEntity,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderBillingResult
            {
                Success = true,
                Results =
                [
                    new BillingResultItem
                    {
                        InvoiceNumber = "39",
                        PosNumber = "3703",
                        Consecutive = "39",
                        Success = true,
                        Message = "Emitida",
                        DocumentKey = "cude-123",
                        QrCode = "qr-data",
                        ProviderCode = 201,
                        RawResponse = "{\"success\":true}"
                    },
                    new BillingResultItem
                    {
                        InvoiceNumber = "40",
                        PosNumber = "3704",
                        Consecutive = "40",
                        Success = false,
                        Message = "Error DIAN",
                        ProviderCode = 422,
                        RawResponse = "{\"success\":false}"
                    }
                ]
            });
    }

    private sealed class ProviderFactory(IBillingProvider provider) : IBillingProviderFactory
    {
        public IBillingProvider Resolve(ProviderType providerType, ResolutionType resolutionType) => provider;
    }

    private sealed class ResolutionService : IDianResolutionGetByIdService
    {
        public Task<Result<DianResolutionEntity, Error>> GetByIdAsync(int id, CancellationToken cancellationToken)
            => Task.FromResult<Result<DianResolutionEntity, Error>>(new DianResolutionEntity
            {
                ResolutionId = id,
                CompanyProviderId = 4,
                Active = true,
                Prefix = "FE",
                ResolutionType = ResolutionType.FE
            });
    }

    private sealed class CompanyProviderService : ICompanyProviderGetByIdService
    {
        public Task<CompanyProviderEntity> GetCompanyProviderByIdAsync(int id, CancellationToken cancellationToken)
            => Task.FromResult(new CompanyProviderEntity
            {
                CompanyProviderId = id,
                CompanyId = 3,
                ProviderId = 9,
                Active = 1,
                ApiKey = "unused"
            });
    }

    private sealed class ClientService : IClientGetByIdService
    {
        public Task<Result<ClientEntity, Error>> GetByIdAsync(int id, CancellationToken cancellationToken)
            => Task.FromResult<Result<ClientEntity, Error>>(new ClientEntity { CompanyId = id, Active = true });
    }

    private sealed class LicenseAuthorizer : IBillingLicenseAuthorizer
    {
        public Task<BillingLicenseDecision> AuthorizeAsync(int companyId, int companyProviderId, CancellationToken cancellationToken)
            => Task.FromResult(new BillingLicenseDecision(true, "active"));
    }

    private sealed class NoopFailureRepository : IEmissionFailureRepository
    {
        public Task RecordAsync(EmissionFailure failure, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
