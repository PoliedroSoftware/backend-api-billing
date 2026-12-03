namespace Poliedro.Billing.Application.Billing.Dtos;

public record WIthHoldingTaxTotalDTO
(
    int TaxId,
        double Percent,
        double TaxAmount,
        double TaxableAmount
);
