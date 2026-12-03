using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Poliedro.Billing.Application.Billing.Ports;
using Poliedro.Billing.Application.Billing.Ports.Providers.Plemsi;
using Poliedro.Billing.Domain.CompanyProvider.Entities;
using Poliedro.Billing.Domain.Resolution.Entities;
using System.Net.Http.Headers;
using System.Text;

namespace Poliedro.Billing.Infraestructure.External.Provider.Provider.Plemsi.Senders;

/// <summary>
/// Implementación de ISenderPlemsi para facturas FE (Factura Electrónica) en Plemsi.
/// Maneja el envío de una factura a Plemsi y la normalización de la respuesta.
/// </summary>
public class PlemsiFESender : ISenderPlemsi
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<PlemsiFESender> _logger;

    public PlemsiFESender(
        IHttpClientFactory httpClientFactory,
        IConfiguration config,
        ILogger<PlemsiFESender> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    public async Task<BillingResultItem> SendAsync(
        object invoice,
        DianResolutionEntity resolution,
        CompanyProviderEntity company,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient();

        try
        {
            _logger.LogInformation("Enviando factura FE a Plemsi");

            // Obtener la URL según ambiente
            var isProd = bool.Parse(_config["Enviroment:Production"] ?? "false");
            var url = isProd
                ? _config["ApiPlemsi:FEUrl"]
                : _config["ApiPlemsiQa:FEUrl"];

            if (string.IsNullOrWhiteSpace(url))
            {
                throw new InvalidOperationException("URL de Plemsi FE no configurada");
            }

            // Serializar factura
            var jsonContent = JsonConvert.SerializeObject(invoice);
            var stringContent = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            // Crear request con autenticación
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = stringContent
            };
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", company.ApiKey);

            // Enviar a Plemsi
            using var response = await client.SendAsync(httpRequest, cancellationToken);
            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Respuesta fallida de Plemsi FE. Status: {Status}. Contenido: {Content}",
                    response.StatusCode, responseContent);

                var statusCode = (int)response.StatusCode;
                var ambiguous = statusCode is 408 or 429 || statusCode >= 500;

                return new BillingResultItem
                {
                    InvoiceNumber = ExtractInvoiceNumber(invoice),
                    Success = false,
                    Message = $"Error HTTP {response.StatusCode}: {responseContent}",
                    RawResponse = responseContent,
                    IsAmbiguous = ambiguous
                };
            }

            return NormalizePlemsiResponse(responseContent, invoice);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error enviando factura FE a Plemsi");

            return new BillingResultItem
            {
                InvoiceNumber = ExtractInvoiceNumber(invoice),
                Success = false,
                Message = $"Error de conexión: {ex.Message}",
                IsAmbiguous = true
            };
        }
    }

    /// <summary>
    /// Normaliza la respuesta de Plemsi a un único BillingResultItem.
    /// </summary>
    private BillingResultItem NormalizePlemsiResponse(string responseContent, object invoice)
    {
        try
        {
            var response = JsonConvert.DeserializeObject<PlemsiEmissionResponse>(responseContent);

            if (response is null)
            {
                _logger.LogWarning("Respuesta de Plemsi vacía o inválida");
                return new BillingResultItem
                {
                    InvoiceNumber = ExtractInvoiceNumber(invoice),
                    Success = false,
                    Message = "Respuesta desconocida de Plemsi",
                    RawResponse = responseContent,
                    IsAmbiguous = true
                };
            }

            var errorMsg = ExtractError(response.Er) ?? response.Info;

            return new BillingResultItem
            {
                InvoiceNumber = ExtractInvoiceNumber(invoice),
                Success = response.Success,
                Message = response.Success
                    ? $"CUDE: {response.Data?.Cude}, QR: {response.Data?.QrCode}"
                    : errorMsg ?? "Error desconocido de Plemsi",
                DocumentKey = response.Data?.Cude,
                QrCode = response.Data?.QrCode,
                ProviderCode = response.Code,
                RawResponse = responseContent
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error normalizando respuesta de Plemsi FE");

            return new BillingResultItem
            {
                InvoiceNumber = ExtractInvoiceNumber(invoice),
                Success = false,
                Message = $"Error procesando respuesta: {ex.Message}",
                RawResponse = responseContent,
                IsAmbiguous = true
            };
        }
    }

    /// <summary>
    /// Extrae el mensaje de error de la respuesta de Plemsi, sin importar
    /// si llega como objeto, lista o texto.
    /// </summary>
    private static string? ExtractError(JToken? error)
    {
        if (error is null || error.Type == JTokenType.Null || error.Type == JTokenType.Undefined)
        {
            return null;
        }

        if (error is JObject errorObject)
        {
            return errorObject["message_error"]?.ToString()
                ?? errorObject["message"]?.ToString()
                ?? errorObject["error"]?.ToString()
                ?? errorObject.ToString(Formatting.None);
        }

        if (error is JArray errorArray)
        {
            var messages = errorArray
                .Select(item => item.ToString(Formatting.None))
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .ToList();

            return messages.Count > 0 ? string.Join("; ", messages) : null;
        }

        return error.ToString();
    }

    /// <summary>
    /// Extrae el número de factura del objeto.
    /// </summary>
    private static string? ExtractInvoiceNumber(object invoice)
    {
        try
        {
            var prop = invoice.GetType().GetProperty("number");
            return prop?.GetValue(invoice)?.ToString();
        }
        catch
        {
            return "Desconocido";
        }
    }

    private sealed class PlemsiEmissionResponse
    {
        [JsonProperty("code")]
        public int Code { get; set; }

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("info")]
        public string? Info { get; set; }

        [JsonProperty("data")]
        public PlemsiEmissionData? Data { get; set; }

        [JsonProperty("ER")]
        public JToken? Er { get; set; }
    }

    private sealed class PlemsiEmissionData
    {
        [JsonProperty("cude")]
        public string? Cude { get; set; }

        [JsonProperty("QRCode")]
        public string? QrCode { get; set; }

        [JsonProperty("techProviderDefaultFootNote")]
        public string? FootNote { get; set; }
    }
}
