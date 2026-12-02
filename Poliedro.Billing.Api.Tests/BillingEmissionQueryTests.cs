using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Poliedro.Billing.Api.Administration;
using Poliedro.Billing.Domain.Billing;
using Poliedro.Billing.Domain.Client.Entities;
using Poliedro.Billing.Infraestructure.Persistence.Mysql.Context;

namespace Poliedro.Billing.Api.Tests;

public class BillingEmissionQueryTests
{
    private const string AdminKey = "tttttttttttttttttttttttttttttttttttttttt";

    [Fact]
    public async Task EmissionsEndpointFiltersByClientAndHidesRawResponseByDefault()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseTestServer();
        builder.Services.Configure<BillingAdministrationOptions>(options =>
        {
            options.Enabled = true;
            options.ApiKey = AdminKey;
            options.LicenseUrl = "http://localhost/poliedro_billing/authorize/test?db=test";
        });
        builder.Services.AddDbContext<DataBaseContext>(options => options.UseSqlite(connection));
        await using var app = builder.Build();
        app.MapBillingAdministration();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DataBaseContext>();
            await db.Database.EnsureCreatedAsync();
            db.ClientBillingElectronic.Add(new ClientEntity
            {
                CompanyId = 1, Name = "Cliente", Nit = "NIT-1", Active = true
            });
            db.BillingEmissions.AddRange(
                Emission(1, 1, "3703", "39", true, "{\"success\":true}", new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)),
                Emission(1, 2, "3704", "40", false, "{\"success\":false}", new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc)),
                Emission(2, 1, "9999", "99", true, "otro cliente", new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        await app.StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await http.GetAsync("/api/v1/admin/clients/1/emissions")).StatusCode);

        http.DefaultRequestHeaders.Add("X-Billing-Admin-Key", AdminKey);
        Assert.Equal(HttpStatusCode.NotFound,
            (await http.GetAsync("/api/v1/admin/clients/999/emissions")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await http.GetAsync("/api/v1/admin/clients/1/emissions?from=2026-12-03&to=2026-12-01")).StatusCode);

        var all = await JsonAsync(http, "/api/v1/admin/clients/1/emissions");
        Assert.Equal(1, all.GetProperty("companyId").GetInt32());
        Assert.Equal(2, all.GetProperty("count").GetInt32());
        var rows = all.GetProperty("emissions");
        Assert.Equal("3704", rows[0].GetProperty("posNumber").GetString());
        Assert.Equal("3703", rows[1].GetProperty("posNumber").GetString());
        Assert.False(rows[0].TryGetProperty("rawResponse", out _));

        var withRaw = await JsonAsync(http, "/api/v1/admin/clients/1/emissions?includeRaw=true&limit=1");
        Assert.Equal(1, withRaw.GetProperty("count").GetInt32());
        Assert.Equal("{\"success\":false}",
            withRaw.GetProperty("emissions")[0].GetProperty("rawResponse").GetString());

        var byResolution = await JsonAsync(http, "/api/v1/admin/clients/1/emissions?resolutionId=1");
        Assert.Equal(1, byResolution.GetProperty("count").GetInt32());
        Assert.Equal("3703", byResolution.GetProperty("emissions")[0].GetProperty("posNumber").GetString());

        var byDate = await JsonAsync(http,
            "/api/v1/admin/clients/1/emissions?from=2026-12-02T00:00:00Z&to=2026-12-03T00:00:00Z");
        Assert.Equal(1, byDate.GetProperty("count").GetInt32());
        Assert.Equal("3704", byDate.GetProperty("emissions")[0].GetProperty("posNumber").GetString());

        await app.StopAsync();
    }

    private static BillingEmission Emission(int companyId, int resolutionId, string posNumber,
        string consecutive, bool success, string raw, DateTime emittedAt) => new()
    {
        CompanyId = companyId,
        CompanyProviderId = 1,
        ProviderId = 1,
        ResolutionId = resolutionId,
        DocumentType = "FE",
        Prefix = "FE",
        PosNumber = posNumber,
        Consecutive = consecutive,
        Success = success,
        Message = success ? "Emitida" : "Error",
        ProviderCode = success ? 201 : 422,
        RawResponse = raw,
        EmittedAt = emittedAt
    };

    private static async Task<JsonElement> JsonAsync(HttpClient http, string url)
    {
        var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
