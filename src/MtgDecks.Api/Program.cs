using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using MtgDecks.Api;
using Microsoft.OpenApi;
using MtgDecks.Api.Endpoints;
using MtgDecks.Api.Hosting;
using MtgDecks.Infrastructure;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    // Esquema Bearer do app mobile (ADR 0010), para o Scalar e os geradores de cliente conhecerem o token.
    document.Components ??= new OpenApiComponents();
    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "accessToken de POST /api/auth/token. O web usa o cookie de sessão.",
    };
    return Task.CompletedTask;
}));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<CardCatalogUnavailableHandler>();
// Enums no JSON como texto em camelCase ("commander", "sideboard"), também no OpenAPI.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddAuthRateLimiting(builder.Configuration);
builder.Services.AddCardRateLimiting(builder.Configuration);
builder.Services.AddReverseProxySupport(builder.Configuration);
builder.Services.AddPersistentDataProtection(builder.Configuration);

if (builder.Environment.IsDevelopment())
{
    // Em dev a API roda em http://localhost:5080. Chrome e Firefox aceitam cookie Secure em localhost sem HTTPS,
    // o Safari não: em Development o cookie só é Secure quando a requisição é HTTPS. Fora dele, sempre Secure.
    builder.Services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
        options => options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
}

var app = builder.Build();

// Antes de tudo: o IP e o esquema reais do cliente, vindos do proxy reverso (ADR 0011). O limite de requisições
// por IP e a autenticação dependem deles.
app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(); // documentação interativa em /scalar
}

app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthEndpoints();
app.MapAuthEndpoints();
app.MapCardEndpoints();
app.MapDeckEndpoints();
app.MapCommunityEndpoints();
app.MapTokenEndpoints();

app.Run();

/// <summary>Exposto para os testes de integração (WebApplicationFactory).</summary>
public partial class Program;
