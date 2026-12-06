using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.StaticFiles;

namespace Cysa.Web.Api;

public sealed class GatewayOptions
{
    public Uri? MonitoringUpstream { get; }
    public Uri? OperationUpstream { get; }
    public string? PanelRoot { get; }
    public string? IdentityOrigin { get; }
    public string? ProjectAuthority { get; }

    public GatewayOptions(IConfiguration configuration)
    {
        MonitoringUpstream = ParseLoopback(configuration["Gateway:MonitoringUpstream"], "Gateway:MonitoringUpstream");
        OperationUpstream = ParseLoopback(configuration["Gateway:OperationUpstream"], "Gateway:OperationUpstream");
        var root = configuration["Gateway:PanelRoot"];
        PanelRoot = string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root);
        IdentityOrigin = ParseOrigin(configuration["Gateway:IdentityOrigin"]);
        ProjectAuthority = configuration["Security:ProjectAuthority"];
    }

    public static Uri? ParseLoopback(string? raw, string settingName)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || uri.AbsolutePath is not ("/" or "")
            || !IsLoopbackHost(uri.Host))
            throw new InvalidOperationException($"{settingName} solo admite direcciones locales loopback.");
        return new Uri(uri.GetLeftPart(UriPartial.Authority), UriKind.Absolute);
    }

    static string? ParseOrigin(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !IsLoopbackHost(uri.Host))
            return null;
        return uri.GetLeftPart(UriPartial.Authority);
    }

    static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
}

public sealed class GatewayMiddleware(RequestDelegate next, GatewayOptions options, IHttpClientFactory httpClientFactory)
{
    static readonly FileExtensionContentTypeProvider ContentTypes = new();
    static readonly HashSet<string> SkippedRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Proxy-Connection", "TE", "Trailer"
    };
    static readonly HashSet<string> SkippedResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Proxy-Connection", "TE", "Trailer", "Server"
    };

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;

        if (IsLocalWebRoute(path))
        {
            await next(context);
            return;
        }

        if (IsOperationRoute(path))
        {
            if (options.OperationUpstream is null)
            {
                await next(context);
                return;
            }
            await ProxyAsync(context, options.OperationUpstream, "El servicio de operación S2 no está disponible.");
            return;
        }

        if (IsMonitoringRoute(context))
        {
            if (options.MonitoringUpstream is null)
            {
                await next(context);
                return;
            }
            await ProxyAsync(context, options.MonitoringUpstream, "El servicio de monitoreo no está disponible.");
            return;
        }

        if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        // Rutas del Panel CYSA en el mismo puerto unificado (/, /index.html, /config.json, assets y /runtime/*).
        if (options.MonitoringUpstream is not null)
        {
            if (await TryProxyAsync(context, options.MonitoringUpstream))
                return;
        }

        if (options.PanelRoot is not null && await TryServePanelFileAsync(context, options.PanelRoot))
            return;

        await next(context);
    }

    static bool IsLocalWebRoute(PathString path) =>
        path.StartsWithSegments("/swagger", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/swagger-demo.js", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/demo", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/demo.html", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/demo.css", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/demo.js", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/resource-catalog.json", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/proyecto", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/health", StringComparison.OrdinalIgnoreCase);

    static bool IsOperationRoute(PathString path) =>
        path.StartsWithSegments("/api/operacion", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/api/banco", StringComparison.OrdinalIgnoreCase);

    bool IsMonitoringRoute(HttpContext context)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api/conteos", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/reportes/conteos", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/estados", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/inventario", StringComparison.OrdinalIgnoreCase))
            return true;

        if (path.StartsWithSegments("/api/usuarios", StringComparison.OrdinalIgnoreCase))
        {
            if (HttpMethods.IsPatch(context.Request.Method))
                return true;
            if (!string.IsNullOrWhiteSpace(options.ProjectAuthority)
                && HasIssuer(context.Request.Headers.Authorization.ToString(), options.ProjectAuthority))
                return true;
        }

        return false;
    }

    static bool HasIssuer(string authorizationHeader, string expectedIssuer)
    {
        if (!authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;
        var token = authorizationHeader[7..].Trim();
        if (token.Length == 0) return false;
        try
        {
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
            return string.Equals(jwt.Issuer, expectedIssuer, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or Microsoft.IdentityModel.Tokens.SecurityTokenException)
        {
            return false;
        }
    }

    async Task ProxyAsync(HttpContext context, Uri upstream, string unavailableMessage)
    {
        if (!await TryProxyAsync(context, upstream))
            await Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: unavailableMessage).ExecuteAsync(context);
    }

    async Task<bool> TryProxyAsync(HttpContext context, Uri upstream)
    {
        var target = new Uri(upstream, context.Request.Path.Value + context.Request.QueryString.Value);
        using var outgoing = new HttpRequestMessage(new HttpMethod(context.Request.Method), target);

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsTrace(context.Request.Method))
        {
            if (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                outgoing.Content = new StreamContent(context.Request.Body);
        }

        foreach (var header in context.Request.Headers)
        {
            if (SkippedRequestHeaders.Contains(header.Key)) continue;
            if (!outgoing.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && outgoing.Content is not null)
                outgoing.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }

        HttpResponseMessage incoming;
        try
        {
            var client = httpClientFactory.CreateClient("gateway");
            incoming = await client.SendAsync(outgoing, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            return false;
        }

        using (incoming)
        {
            context.Response.StatusCode = (int)incoming.StatusCode;
            foreach (var header in incoming.Headers)
            {
                if (!SkippedResponseHeaders.Contains(header.Key))
                    context.Response.Headers[header.Key] = header.Value.ToArray();
            }
            foreach (var header in incoming.Content.Headers)
            {
                if (!SkippedResponseHeaders.Contains(header.Key))
                    context.Response.Headers[header.Key] = header.Value.ToArray();
            }
            await incoming.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            return true;
        }
    }

    async Task<bool> TryServePanelFileAsync(HttpContext context, string panelRoot)
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            return false;

        var rawPath = context.Request.Path.Value ?? "/";
        var relative = rawPath == "/" ? "index.html" : rawPath.TrimStart('/');
        if (relative.Contains("..", StringComparison.Ordinal) || relative.Contains('\\', StringComparison.Ordinal))
            return false;

        var fullRoot = panelRoot.EndsWith(Path.DirectorySeparatorChar) ? panelRoot : panelRoot + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(panelRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            return false;

        var contentType = ContentTypes.TryGetContentType(fullPath, out var detected) ? detected : "application/octet-stream";
        context.Response.ContentType = contentType;
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        var identity = options.IdentityOrigin ?? "http://localhost:8080";
        context.Response.Headers["Content-Security-Policy"] =
            $"default-src 'self'; object-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self' {identity}; img-src 'self' data:; frame-ancestors 'none'; base-uri 'self'; form-action 'self' {identity}";

        if (HttpMethods.IsGet(context.Request.Method))
            await context.Response.SendFileAsync(fullPath, context.RequestAborted);
        return true;
    }
}
