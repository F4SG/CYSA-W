using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cysa.Web.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Cysa.Api.Tests;

public sealed class GatewayTests
{
    [Fact]
    public void RechazaUpstreamsQueNoSonLoopback()
    {
        foreach (var invalid in new[] { "http://example.com:8080", "http://192.168.1.10:8088", "ftp://localhost:8088", "http://user:pass@localhost:8088", "http://localhost:8088/ruta" })
        {
            Assert.Throws<InvalidOperationException>(() => GatewayOptions.ParseLoopback(invalid, "Gateway:MonitoringUpstream"));
        }

        Assert.Equal("http://127.0.0.1:15183/", GatewayOptions.ParseLoopback("http://127.0.0.1:15183", "Gateway:MonitoringUpstream")?.AbsoluteUri);
        Assert.Equal("http://localhost:15184/", GatewayOptions.ParseLoopback("http://localhost:15184/", "Gateway:OperationUpstream")?.AbsoluteUri);
    }

    [Fact]
    public async Task EnrutaPanelSwaggerWebIIIMonitoreoYOperacionEnUnSoloPuerto()
    {
        var panelRoot = Path.Combine(Path.GetTempPath(), "cysa-gateway-panel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(panelRoot);
        await File.WriteAllTextAsync(Path.Combine(panelRoot, "index.html"), "<!doctype html><html><body>Panel Local</body></html>");
        await File.WriteAllTextAsync(Path.Combine(panelRoot, "config.json"), """{"apiBase":"/api"}""");

        try
        {
            var received = new List<(string Upstream, string Method, string PathAndQuery)>();
            var handler = new StubHandler((upstream, request) =>
            {
                received.Add((upstream, request.Method.Method, request.RequestUri!.PathAndQuery));
                var payload = JsonSerializer.Serialize(new { upstream, method = request.Method.Method, path = request.RequestUri.PathAndQuery });
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                if (upstream == "monitoring" && request.RequestUri.AbsolutePath == "/")
                {
                    response.Content = new StringContent("<!doctype html><html><body>Panel Upstream</body></html>", Encoding.UTF8, "text/html");
                    response.Headers.TryAddWithoutValidation("Content-Security-Policy", "default-src 'self'; connect-src 'self' http://localhost:18080");
                }
                return response;
            });

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:MonitoringUpstream"] = "http://127.0.0.1:15183",
                ["Gateway:OperationUpstream"] = "http://127.0.0.1:15184",
                ["Gateway:PanelRoot"] = panelRoot,
                ["Gateway:IdentityOrigin"] = "http://localhost:18080",
                ["Security:ProjectAuthority"] = "http://localhost:18080/realms/cysa"
            });
            builder.Services.AddSingleton<GatewayOptions>();
            builder.Services.AddHttpClient("gateway").ConfigurePrimaryHttpMessageHandler(() => handler);

            await using var app = builder.Build();
            app.UseMiddleware<GatewayMiddleware>();
            app.MapGet("/swagger/v1/swagger.json", () => Results.Ok(new { local = "swagger" }));
            app.MapGet("/demo", () => Results.Ok(new { local = "demo" }));
            app.MapGet("/health", () => Results.Ok(new { local = "health" }));
            app.MapGet("/api/intersecciones", () => Results.Ok(new { local = "webiii-intersecciones" }));
            app.MapGet("/api/reportes", () => Results.Ok(new { local = "webiii-reportes" }));
            app.MapGet("/api/usuarios", () => Results.Ok(new { local = "webiii-usuarios" }));
            app.MapGet("/api/estados-control", () => Results.Ok(new { local = "webiii-estados-control" }));

            await app.StartAsync();
            var client = app.GetTestClient();

            // 1. Panel en el mismo puerto
            var root = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, root.StatusCode);
            Assert.Contains("Panel Upstream", await root.Content.ReadAsStringAsync());
            Assert.Contains("http://localhost:18080", string.Join(" ", root.Headers.GetValues("Content-Security-Policy")));

            // 2. Swagger, Demo, Health y Web III permanecen locales en el mismo puerto
            Assert.Contains("swagger", await client.GetStringAsync("/swagger/v1/swagger.json"));
            Assert.Contains("demo", await client.GetStringAsync("/demo"));
            Assert.Contains("health", await client.GetStringAsync("/health"));
            Assert.Contains("webiii-intersecciones", await client.GetStringAsync("/api/intersecciones"));
            Assert.Contains("webiii-reportes", await client.GetStringAsync("/api/reportes"));
            Assert.Contains("webiii-estados-control", await client.GetStringAsync("/api/estados-control"));

            // 3. Monitoreo FastAPI S1 va al upstream de monitoreo
            Assert.Contains("\"upstream\":\"monitoring\"", await client.GetStringAsync("/api/conteos?limit=10"));
            Assert.Contains("\"upstream\":\"monitoring\"", await client.GetStringAsync("/api/reportes/conteos?desde=2026-01-01T00:00:00Z&hasta=2026-01-02T00:00:00Z"));
            Assert.Contains("\"upstream\":\"monitoring\"", await client.GetStringAsync("/api/estados"));
            Assert.Contains("\"upstream\":\"monitoring\"", await client.GetStringAsync("/api/inventario"));

            // 4. Operación S2 va al upstream de operación (incluyendo /api/operacion/estados sin colisión con /api/estados)
            Assert.Contains("\"upstream\":\"operation\"", await client.GetStringAsync("/api/operacion/planes"));
            Assert.Contains("\"upstream\":\"operation\"", await client.GetStringAsync("/api/operacion/estados"));
            Assert.Contains("\"upstream\":\"operation\"", await client.GetStringAsync("/api/banco/arduino"));

            // 5. /api/usuarios se desambigua por emisor JWT y método PATCH
            var demoToken = BuildUnsignedTestJwt("cysa-demo-local");
            using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/usuarios?pagina=1"))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", demoToken);
                var res = await client.SendAsync(req);
                Assert.Contains("webiii-usuarios", await res.Content.ReadAsStringAsync());
            }

            var keycloakToken = BuildUnsignedTestJwt("http://localhost:18080/realms/cysa");
            using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/usuarios?offset=0&limit=25"))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", keycloakToken);
                var res = await client.SendAsync(req);
                Assert.Contains("\"upstream\":\"monitoring\"", await res.Content.ReadAsStringAsync());
            }

            using (var req = new HttpRequestMessage(HttpMethod.Patch, "/api/usuarios/abc"))
            {
                req.Content = new StringContent("""{"role":"operador","enabled":true}""", Encoding.UTF8, "application/json");
                var res = await client.SendAsync(req);
                Assert.Contains("\"upstream\":\"monitoring\"", await res.Content.ReadAsStringAsync());
            }
        }
        finally
        {
            Directory.Delete(panelRoot, true);
        }
    }

    [Fact]
    public async Task SirvePanelLocalConCspCuandoDockerNoEstaIniciado()
    {
        var panelRoot = Path.Combine(Path.GetTempPath(), "cysa-gateway-fallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(panelRoot);
        await File.WriteAllTextAsync(Path.Combine(panelRoot, "index.html"), "<!doctype html><html><body>Panel Fallback</body></html>");

        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:MonitoringUpstream"] = "http://127.0.0.1:15183",
                ["Gateway:PanelRoot"] = panelRoot,
                ["Gateway:IdentityOrigin"] = "http://localhost:18080"
            });
            builder.Services.AddSingleton<GatewayOptions>();
            builder.Services.AddHttpClient("gateway").ConfigurePrimaryHttpMessageHandler(() =>
                new FailingHandler());

            await using var app = builder.Build();
            app.UseMiddleware<GatewayMiddleware>();
            app.MapGet("/swagger/v1/swagger.json", () => Results.Ok(new { local = "swagger" }));

            await app.StartAsync();
            var client = app.GetTestClient();

            var panel = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, panel.StatusCode);
            Assert.Contains("Panel Fallback", await panel.Content.ReadAsStringAsync());
            Assert.Contains("http://localhost:18080", string.Join(" ", panel.Headers.GetValues("Content-Security-Policy")));

            var swagger = await client.GetAsync("/swagger/v1/swagger.json");
            Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);

            var unavailable = await client.GetAsync("/api/conteos");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        }
        finally
        {
            Directory.Delete(panelRoot, true);
        }
    }

    static string BuildUnsignedTestJwt(string issuer)
    {
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: "cysa-api",
            claims: [new Claim("sub", "tester")],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    sealed class StubHandler(Func<string, HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var upstream = request.RequestUri?.Port switch
            {
                15183 => "monitoring",
                15184 => "operation",
                _ => "unknown"
            };
            return Task.FromResult(responder(upstream, request));
        }
    }

    sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Upstream detenido");
    }
}
