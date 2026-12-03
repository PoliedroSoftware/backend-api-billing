using System.Text.Json;
using AutoMapper;
using Microsoft.Extensions.Configuration;
using Poliedro.Billing.Application.Billing.AutoMappers;
using Poliedro.Billing.Application.Billing.Dtos;
using Poliedro.Billing.Application.Billing.Services.Selectors.Plemsi;
using Poliedro.Billing.Domain.Billing;
using Poliedro.Billing.Domain.Billing.Ports;
using Poliedro.Billing.Domain.Common.Methods.Billing.Prepare.Plemsi.ElectronicBilling;
using Poliedro.Billing.Domain.CompanyProvider.Entities;
using Poliedro.Billing.Domain.Resolution.Entities;

public class BillingWithholdingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PlemsiRequestPreservesDecimalWithholdingAndLegacyTotals(bool withheld, bool summaryProvided)
    {
        var mapper = new MapperConfiguration(config => config.AddProfile<BillingAutoMapper>()).CreateMapper();
        var request = JsonSerializer.Deserialize<CreateBillingDTO>("""
            {"Number":"sample","CustomerEntity":{"IdentificationNumber":"222222222222","TypeOfPerson":3},
            "PaymentEntity":{"PaymentFormId":1,"PaymentMethodId":10},
            "ItemElectronicEntity":[{"InvoicedQuantity":1,"UnitPrice":936000,"PriceAmount":936000,
            "UnitPriceBeforeDiscount":936000,"BaseQuantity":1,"Description":"Example",
            "WithHoldingTaxTotal":[{"TaxId":6,"Percent":2.5,"TaxAmount":23400,"TaxableAmount":936000}]}]}
            """)!;
        if (!withheld)
            request = request with { ItemElectronicEntity = [request.ItemElectronicEntity![0] with { WithHoldingTaxTotal = null }] };
        if (summaryProvided)
            request = request with { AllHoldingsTaxTotalEntity = withheld ? [new(6, 23400, 2.5, 936000)] : [] };
        var invoice = mapper.Map<CreateBilling>(request);
        var provider = new PrepareBillingFE(new PrepareItemElectronic(), new GetAllTaxTotalsBilling(),
            new Sequence(), new CheckDigit(), mapper, new ConfigurationBuilder().Build());

        var result = Assert.Single(await provider.CreateInvoicesAsync([invoice],
            new DianResolutionEntity { FinalRange = 999, ExpirationDate = DateTime.Today.AddDays(1) },
            new CompanyProviderEntity(), CancellationToken.None));
        var output = Assert.IsType<SenderRequestFEDTO>(result.Output);
        Assert.Equal(936000, output.totalToPay);
        Assert.Equal(936000, output.invoiceBaseTotal);
        Assert.Equal(936000, output.invoiceTaxInclusiveTotal);
        Assert.Equal(withheld ? 0 : 936000, output.invoiceTaxExclusiveTotal);
        Assert.Equal(withheld ? 912600 : 936000, output.finalTotalToPay);
        var summary = Assert.Single(output.allHoldingsTaxTotals!);
        Assert.Equal(6, summary.tax_id);
        Assert.Equal(withheld ? 23400 : 0, summary.tax_amount);
        Assert.Equal(withheld ? 2.5 : 0, summary.percent);
        var line = Assert.Single(output.items);
        if (withheld)
        {
            Assert.Empty(line.tax_totals!);
            var tax = Assert.Single(line.with_holding_tax_total!);
            Assert.Equal(2.5, tax.percent);
            Assert.Equal(23400, tax.tax_amount);
        }
        else
        {
            Assert.Empty(line.with_holding_tax_total!);
            Assert.Equal(19, Assert.Single(line.tax_totals!).tax_id);
        }
    }

    private sealed class Sequence : IGetLastInvoiceBilling
    {
        public Task<int> GetLastInvoiceNumberAsync(DianResolutionEntity resolution,
            CompanyProviderEntity provider, CancellationToken cancellationToken) => Task.FromResult(10);
    }

    private sealed class CheckDigit : ICalculateCheckDigits
    {
        public Task<string> CalculateCheckDigit(string identification, CancellationToken cancellationToken) => Task.FromResult("0");
    }
}
