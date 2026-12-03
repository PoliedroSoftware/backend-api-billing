using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Poliedro.Billing.Domain.Billing;

namespace Poliedro.Billing.Application.Billing.Idempotency;

/// <summary>
/// Construye la llave de idempotencia por factura y el hash del request.
/// No se recibe nada del cliente: todo se deriva del propio payload.
/// </summary>
public static class BillingIdempotencyKey
{
    /// <summary>
    /// Llave por factura: company + company provider + resolución + prefijo + número.
    /// El número se normaliza (trim) y el prefijo a mayúsculas.
    /// </summary>
    public static string ForInvoice(
        int companyId,
        int companyProviderId,
        int resolutionId,
        string? prefix,
        string number)
    {
        var raw = string.Join('|',
            companyId.ToString(CultureInfo.InvariantCulture),
            companyProviderId.ToString(CultureInfo.InvariantCulture),
            resolutionId.ToString(CultureInfo.InvariantCulture),
            NormalizePrefix(prefix),
            (number ?? string.Empty).Trim());

        return Sha256(raw);
    }

    /// <summary>
    /// Hash estable del contenido de la factura. Si llega la misma llave con otro
    /// contenido, se rechaza para no reutilizar un número con datos distintos.
    /// </summary>
    public static string RequestHash(CreateBilling invoice)
    {
        var identification = invoice.CustomerEntity?.IdentificationNumber ?? string.Empty;

        var raw = string.Join('|',
            (invoice.Number ?? string.Empty).Trim(),
            identification.Trim(),
            invoice.TotalToPay.ToString(CultureInfo.InvariantCulture),
            invoice.FinalTotalToPay.ToString(CultureInfo.InvariantCulture),
            invoice.Date.ToString("O", CultureInfo.InvariantCulture));

        return Sha256(raw);
    }

    public static string NormalizePrefix(string? prefix) =>
        (prefix ?? string.Empty).Trim().ToUpperInvariant();

    private static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
