using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Poliedro.Billing.Domain.Billing.Ports;
using Poliedro.Billing.Domain.Common.Methods.Billing.Sender.Plemsi;
using Poliedro.Billing.Domain.FERetail.Entity;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Poliedro.Billing.Infraestructure.External.Plemsi.Adapter.Billing.Selectors.Plemsi;
public class BillingSenderFE(
    IConfiguration config,
    IGetLastInvoiceBilling _getLastInvoiceBilling,
    IHttpClientFactory _httpClientFactory
    ) : IBillingSender
{
    public async Task<List<ApiResponseFERetailPos>> SendAsync(PlemsiInvoiceRequest request, CancellationToken cancellationToken)
    {
        var responses = new List<ApiResponseFERetailPos>();

        using var client = _httpClientFactory.CreateClient();

        foreach (var invoice in request.Invoices)
        {
            try
            {
                SenderRequestFEDTO? senderRequestDTO = invoice as SenderRequestFEDTO;

                int LastNumber = await _getLastInvoiceBilling.GetLastInvoiceNumberAsync(request.DianResolutionEntity, request.CompanyProviderEntity, cancellationToken);

                if (senderRequestDTO.number < LastNumber)
                {
                    senderRequestDTO.number = LastNumber;
                }

               var jsonContent = JsonConvert.SerializeObject(invoice);
               var stringContent = new StringContent(jsonContent, Encoding.UTF8, "application/json");

                var url = bool.Parse(config["Enviroment:Production"]!)
                ? config["ApiPlemsi:FEUrl"]
                : config["ApiPlemsiQa:FEUrl"];

                var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = stringContent
                };
                httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.CompanyProviderEntity.ApiKey);

                var response = await client.SendAsync(httpRequest, cancellationToken);
                var content = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var rejection = ReadDianRejection(content);
                    if (rejection is not null)
                        responses.Add(rejection);
                    else
                        Console.WriteLine($"[ERROR] Envio FE fallido. HTTP {(int)response.StatusCode}.");
                    continue;
                }

                var responseApi = JsonConvert.DeserializeObject<ApiResponseFERetailPos>(content);
                if (responseApi is null) { 
                    Console.WriteLine($"[ERROR] No se pudo deserializar la respuesta: {content}");
                continue;
                }

                responses.Add(responseApi);

            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERROR] Excepción procesando factura: {ex.Message}");
                continue;
            }
        }
        return responses;

    }

    private static ApiResponseFERetailPos? ReadDianRejection(string content)
    {
        JObject body;
        try
        {
            body = JObject.Parse(content);
        }
        catch (JsonReaderException)
        {
            return null;
        }

        if (body["data"] is not JObject data ||
            data["IsValid"]?.ToString().Equals("false", StringComparison.OrdinalIgnoreCase) != true ||
            data["StatusCode"]?.ToString() != "99")
            return null;

        var rules = Regex.Matches(data["ErrorMessage"]?.ToString() ?? "",
                @"Regla:\s*([A-Z]{3}\d{2}[a-z]?),\s*Rechazo:")
            .Select(match => match.Groups[1].Value).Distinct().Take(10).ToArray();
        return new ApiResponseFERetailPos
        {
            Code = 99,
            Success = false,
            Info = rules.Length == 0 ? "La DIAN rechazó el documento por errores de validación."
                : $"La DIAN rechazó el documento. Reglas: {string.Join(", ", rules)}."
        };
    }

}
