using AutoMapper;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Poliedro.Billing.Application.Billing.AutoMappers;
using Poliedro.Billing.Application.Billing.Idempotency;
using Poliedro.Billing.Application.Client.AutoMappers;
using Poliedro.Billing.Application.Common.Behaviors;
using Poliedro.Billing.Application.CompanyProvider.AutoMappers;
using Poliedro.Billing.Application.CustomersId.AutoMappers;
using Poliedro.Billing.Application.DianResolution.AutoMappers;
using Poliedro.Billing.Application.GetInvoice.AutoMappers;
using Poliedro.Billing.Application.Location.AutoMappers;

using Poliedro.Billing.Application.Server.AutoMappers;
using Poliedro.Billing.Application.SuccessInvoice.AutoMappers;
using System.Reflection;

namespace Poliedro.Billing.Application;

public static class DependencyInjectionService
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        #region Mappers
        var mapper = new MapperConfiguration(config =>
        {
            
            config.AddProfile(new ClientMapper());
            config.AddProfile(new CompanyProviderMapper());
            config.AddProfile(new ServerMapper());
            config.AddProfile(new DianResolutionMapper());
            config.AddProfile(new PaginationMapper());
            config.AddProfile(new SuccessInvoiceAutoMapper());
            config.AddProfile(new CustumersIdAutoMapper());
            config.AddProfile(new GetInvoiceMapper());
            config.AddProfile(new BillingAutoMapper());
            config.AddProfile(new MunicipalityMapper());

        });
        services.AddSingleton(mapper.CreateMapper());
        #endregion

        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly()));
        services.AddScoped(
            typeof(IPipelineBehavior<,>),
            typeof(ValidationBehaviour<,>)
        );

        // Fase 1: sin Redis; la unicidad en MySQL garantiza la idempotencia.
        services.TryAddSingleton<IBillingLock, NoopBillingLock>();

        return services;
    }
}