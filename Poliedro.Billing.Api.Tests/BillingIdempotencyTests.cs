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
using Poliedro.Billing.Domain.Resolution.DomainService;
using Poliedro.Billing.Domain.Resolution.Entities;
using Poliedro.Billing.Domain.Resolution.Enums;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.BillingEmissions;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.Context;

namespace Poliedro.Billing.Api.Tests;

public class BillingIdempotencyTests
{
    private static readonly IMapper Mapper =
        new MapperConfiguration(config => config.AddProfile(new BillingAutoMapper())).CreateMapper();

    [Fact]
    public async Task ReserveIsUniquePerInvoice()
    {
        await using var db = await TestDb.CreateAsync();
        var repository = new BillingEmissionStateRepository(db.Context);

        Assert.True(await repository.TryReserveAsync(State("key-1"), default));
        Assert.False(await repository.TryReserveAsync(State("key-1"), default));
        Assert.Equal(1, await db.Context.BillingEmissionStates.CountAsync());
    }

    [Fact]
    public async Task SuccessfulEmissionIsReplayedWithoutCallingProviderAgain()
    {
        await using var db = await TestDb.CreateAsync();
        var states = new BillingEmissionStateRepository(db.Context);

        var firstProvider = new SuccessProvider();
        var first = await BuildHandler(states, firstProvider)
            .Handle(Command(Invoice("3703")), default);

        Assert.True(first.Success);
        Assert.Equal(1, firstProvider.Calls);

        var secondProvider = new ThrowingProvider();
        var second = await BuildHandler(states, secondProvider)
            .Handle(Command(Invoice("3703")), default);

        Assert.True(second.Success);
        Assert.Equal(0, secondProvider.Calls);
        Assert.Equal("9001", second.Results!.Single().Data);
    }

    [Fact]
    public async Task AmbiguousProviderResultMarksUnknownAndDoesNotRetry()
    {
        await using var db = await TestDb.CreateAsync();
        var states = new BillingEmissionStateRepository(db.Context);

        var firstProvider = new AmbiguousProvider();
        var first = await BuildHandler(states, firstProvider)
            .Handle(Command(Invoice("3704")), default);

        Assert.Equal(409, first.StatusCode);
        Assert.False(first.Results!.Single().Status);

        var state = await db.Context.BillingEmissionStates.SingleAsync();
        Assert.Equal(BillingEmissionStatus.Unknown, state.Status);

        var secondProvider = new ThrowingProvider();
        var second = await BuildHandler(states, secondProvider)
            .Handle(Command(Invoice("3704")), default);

        Assert.Equal(409, second.StatusCode);
        Assert.Equal(0, secondProvider.Calls);
    }

    [Fact]
    public async Task DefinitiveFailureCanBeRetried()
    {
        await using var db = await TestDb.CreateAsync();
        var states = new BillingEmissionStateRepository(db.Context);

        var failedProvider = new FailedProvider();
        var first = await BuildHandler(states, failedProvider)
            .Handle(Command(Invoice("3705")), default);

        Assert.Equal(400, first.StatusCode);

        var failed = await db.Context.BillingEmissionStates.SingleAsync();
        Assert.Equal(BillingEmissionStatus.Failed, failed.Status);

        var successProvider = new SuccessProvider();
        var second = await BuildHandler(states, successProvider)
            .Handle(Command(Invoice("3705")), default);

        Assert.True(second.Success);
        Assert.Equal(1, successProvider.Calls);

        var retried = await db.Context.BillingEmissionStates.SingleAsync();
        Assert.Equal(BillingEmissionStatus.Success, retried.Status);
        Assert.Equal(2, retried.AttemptCount);
    }

    [Fact]
    public async Task StaleInProgressBecomesUnknownWithoutSending()
    {
        await using var db = await TestDb.CreateAsync();
        var states = new BillingEmissionStateRepository(db.Context);

        var now = DateTime.UtcNow;
        var domainInvoice = MapInvoice(Invoice("3706"));
        var key = BillingIdempotencyKey.ForInvoice(3, 4, 1, "FE", "3706");

        db.Context.BillingEmissionStates.Add(new BillingEmissionState
        {
            IdempotencyKey = key,
            CompanyId = 3,
            CompanyProviderId = 4,
            ProviderId = 9,
            ResolutionId = 1,
            DocumentType = "FE",
            Prefix = "FE",
            ClientNumber = "3706",
            RequestHash = BillingIdempotencyKey.RequestHash(domainInvoice),
            Status = BillingEmissionStatus.InProgress,
            AttemptCount = 1,
            CreatedAt = now.AddMinutes(-10),
            UpdatedAt = now.AddMinutes(-10)
        });
        await db.Context.SaveChangesAsync();

        var provider = new ThrowingProvider();
        var result = await BuildHandler(states, provider)
            .Handle(Command(Invoice("3706")), default);

        Assert.Equal(409, result.StatusCode);
        Assert.Equal(0, provider.Calls);

        var state = await db.Context.BillingEmissionStates.SingleAsync();
        Assert.Equal(BillingEmissionStatus.Unknown, state.Status);
    }

    [Fact]
    public async Task SameNumberWithDifferentDataIsRejected()
    {
        await using var db = await TestDb.CreateAsync();
        var states = new BillingEmissionStateRepository(db.Context);

        var first = await BuildHandler(states, new SuccessProvider())
            .Handle(Command(Invoice("3707", totalToPay: 100)), default);
        Assert.True(first.Success);

        var secondProvider = new SuccessProvider();
        var second = await BuildHandler(states, secondProvider)
            .Handle(Command(Invoice("3707", totalToPay: 200)), default);

        Assert.Equal(409, second.StatusCode);
        Assert.Equal(0, secondProvider.Calls);
    }

    [Fact]
    public async Task DuplicateInvoicesInSameBatchAreRejected()
    {
        await using var db = await TestDb.CreateAsync();
        var states = new BillingEmissionStateRepository(db.Context);

        var provider = new ThrowingProvider();
        var result = await BuildHandler(states, provider)
            .Handle(new CreateBillingCommand(1, [Invoice("3708"), Invoice("3708")]), default);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(0, provider.Calls);
    }

    private static CreateBillingHandler BuildHandler(
        IBillingEmissionStateRepository states,
        IBillingProvider provider) =>
        new(
            new ResolutionService(),
            new CompanyProviderService(),
            new ProviderFactory(provider),
            NullLogger<CreateBillingHandler>.Instance,
            new ClientService(),
            new LicenseAuthorizer(),
            new NoopFailureRepository(),
            new NoopEmissionRepository(),
            states,
            new NoopBillingLock(),
            Mapper);

    private static CreateBillingCommand Command(params CreateBillingDTO[] invoices) => new(1, invoices);

    private static Domain.Billing.CreateBilling MapInvoice(CreateBillingDTO invoice) =>
        Mapper.Map<Domain.Billing.CreateBilling>(invoice);

    private static BillingEmissionState State(string key) => new()
    {
        IdempotencyKey = key,
        CompanyId = 3,
        CompanyProviderId = 4,
        ProviderId = 9,
        ResolutionId = 1,
        DocumentType = "FE",
        Prefix = "FE",
        ClientNumber = "3703",
        RequestHash = "hash",
        Status = BillingEmissionStatus.InProgress,
        AttemptCount = 1,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static CreateBillingDTO Invoice(string number = "3703", double totalToPay = 100) => new(
        Date: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        Time: new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
        SendToEmail: null,
        SoftwareManufacturer: null,
        PayPointInfo: null,
        Number: number,
        Prefix: "FE",
        TransactionDate: null,
        OrderReference: null,
        SendEmail: null,
        Attachment1: null,
        Attachment2: null,
        CustomerEntity: new CustomerBillingDTO(
            IdentificationNumber: "900123456",
            TypeOfPerson: 1,
            MultipleResolution: null,
            ApiKey: null,
            Dv: null,
            Profit: null,
            Name: "Cliente Prueba",
            Phone: null,
            Address: null,
            Email: "cliente@example.com",
            MerchantRegistration: null,
            City: null,
            State: null,
            Country: null,
            TypeDocumentIdentificationId: 6,
            TypeOrganizationId: 1,
            TypeLiabilityId: 1,
            MunicipalityId: null,
            MunicipalityCode: null,
            TypeRegimeId: null),
        PaymentEntity: null,
        GeneralAllowanceEntity: null,
        ItemElectronicEntity: null,
        Resolution: null,
        ResolutionText: null,
        HeadNote: null,
        FootNote: null,
        Notes: null,
        TotalBeforeTax: null,
        DiscountAmountByInvoice: null,
        DiscountType: null,
        AllowanceTotal: 0,
        InvoiceBaseTotal: totalToPay,
        InvoiceTaxExclusiveTotal: totalToPay,
        InvoiceTaxInclusiveTotal: totalToPay,
        TotalToPay: totalToPay,
        AllTaxTotalEntity: null,
        AllHoldingsTaxTotalEntity: null,
        FinalTotalToPay: totalToPay);

    private sealed class TestDb : IAsyncDisposable
    {
        private TestDb(SqliteConnection connection, DataBaseContext context)
        {
            Connection = connection;
            Context = context;
        }

        public SqliteConnection Connection { get; }
        public DataBaseContext Context { get; }

        public static async Task<TestDb> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            var options = new DbContextOptionsBuilder<DataBaseContext>()
                .UseSqlite(connection)
                .Options;

            var context = new DataBaseContext(options);
            await context.Database.EnsureCreatedAsync();

            return new TestDb(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    private class ResolutionService : IDianResolutionGetByIdService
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

    private class CompanyProviderService : ICompanyProviderGetByIdService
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

    private class ClientService : IClientGetByIdService
    {
        public Task<Result<ClientEntity, Error>> GetByIdAsync(int id, CancellationToken cancellationToken)
            => Task.FromResult<Result<ClientEntity, Error>>(new ClientEntity { CompanyId = id, Active = true });
    }

    private class LicenseAuthorizer : IBillingLicenseAuthorizer
    {
        public Task<BillingLicenseDecision> AuthorizeAsync(
            int companyId,
            int companyProviderId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new BillingLicenseDecision(true, "active"));
    }

    private class NoopFailureRepository : IEmissionFailureRepository
    {
        public Task RecordAsync(EmissionFailure failure, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private class NoopEmissionRepository : IBillingEmissionRepository
    {
        public Task RecordAsync(IReadOnlyCollection<BillingEmission> emissions, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private class ProviderFactory(IBillingProvider provider) : IBillingProviderFactory
    {
        public IBillingProvider Resolve(
            Poliedro.Billing.Domain.CompanyProvider.Enums.ProviderType providerType,
            ResolutionType resolutionType) => provider;
    }

    private abstract class RecordingProvider : IBillingProvider
    {
        public int Calls { get; protected set; }

        public bool CanHandle(
            Poliedro.Billing.Domain.CompanyProvider.Enums.ProviderType providerType,
            ResolutionType resolutionType) => true;

        public abstract Task<ProviderBillingResult> ProcessAsync(
            IEnumerable<Domain.Billing.CreateBilling> invoices,
            DianResolutionEntity dianResolutionEntity,
            CompanyProviderEntity companyProviderEntity,
            CancellationToken cancellationToken);
    }

    private sealed class SuccessProvider : RecordingProvider
    {
        public override Task<ProviderBillingResult> ProcessAsync(
            IEnumerable<Domain.Billing.CreateBilling> invoices,
            DianResolutionEntity dianResolutionEntity,
            CompanyProviderEntity companyProviderEntity,
            CancellationToken cancellationToken)
        {
            Calls++;

            var results = invoices.Select(invoice => new BillingResultItem
            {
                InvoiceNumber = "9001",
                PosNumber = invoice.Number,
                Consecutive = "9001",
                Success = true,
                Message = "Emitida",
                DocumentKey = "cude-9001",
                ProviderCode = 201,
                RawResponse = "{\"success\":true}"
            }).ToList();

            return Task.FromResult(new ProviderBillingResult
            {
                Success = true,
                Message = "ok",
                Results = results
            });
        }
    }

    private sealed class FailedProvider : RecordingProvider
    {
        public override Task<ProviderBillingResult> ProcessAsync(
            IEnumerable<Domain.Billing.CreateBilling> invoices,
            DianResolutionEntity dianResolutionEntity,
            CompanyProviderEntity companyProviderEntity,
            CancellationToken cancellationToken)
        {
            Calls++;

            var results = invoices.Select(invoice => new BillingResultItem
            {
                InvoiceNumber = invoice.Number,
                PosNumber = invoice.Number,
                Success = false,
                Message = "Rechazo DIAN",
                ProviderCode = 422,
                RawResponse = "{\"success\":false}"
            }).ToList();

            return Task.FromResult(new ProviderBillingResult
            {
                Success = false,
                Message = "Rechazo DIAN",
                Results = results
            });
        }
    }

    private sealed class AmbiguousProvider : RecordingProvider
    {
        public override Task<ProviderBillingResult> ProcessAsync(
            IEnumerable<Domain.Billing.CreateBilling> invoices,
            DianResolutionEntity dianResolutionEntity,
            CompanyProviderEntity companyProviderEntity,
            CancellationToken cancellationToken)
        {
            Calls++;

            var results = invoices.Select(invoice => new BillingResultItem
            {
                InvoiceNumber = invoice.Number,
                PosNumber = invoice.Number,
                Success = false,
                Message = "Error de conexión: timeout",
                IsAmbiguous = true
            }).ToList();

            return Task.FromResult(new ProviderBillingResult
            {
                Success = false,
                Message = "timeout",
                Results = results
            });
        }
    }

    private sealed class ThrowingProvider : RecordingProvider
    {
        public override Task<ProviderBillingResult> ProcessAsync(
            IEnumerable<Domain.Billing.CreateBilling> invoices,
            DianResolutionEntity dianResolutionEntity,
            CompanyProviderEntity companyProviderEntity,
            CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("provider down");
        }
    }
}
