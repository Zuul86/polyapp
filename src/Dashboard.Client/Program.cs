using Dashboard.Client;
using Dashboard.Client.Auth;
using Dashboard.Client.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var hostBaseUri = new Uri(builder.HostEnvironment.BaseAddress);

var googleAuthOptions = new GoogleAuthOptions();
builder.Configuration.GetSection(GoogleAuthOptions.SectionName).Bind(googleAuthOptions);
googleAuthOptions.IsDevFallbackActive = googleAuthOptions.ResolveUseDevFallback(builder.HostEnvironment.BaseAddress);
builder.Services.AddSingleton(googleAuthOptions);

EdgeAuthSessionDto? initialSession = null;
if (!googleAuthOptions.IsDevFallbackActive)
{
    var sessionHttpClient = new HttpClient { BaseAddress = hostBaseUri };
    initialSession = await EdgeSessionAuthStateProvider.FetchSessionAsync(sessionHttpClient, googleAuthOptions.SessionEndpoint);
    builder.Services.AddSingleton(sp => new EdgeSessionAuthStateProvider(sessionHttpClient, googleAuthOptions, initialSession));
    builder.Services.AddSingleton<AuthenticationStateProvider>(sp => sp.GetRequiredService<EdgeSessionAuthStateProvider>());
}
else
{
    builder.Services.AddSingleton<DevAuthStateProvider>();
    builder.Services.AddSingleton<AuthenticationStateProvider>(sp => sp.GetRequiredService<DevAuthStateProvider>());
}

var apiBaseUrl = builder.Configuration["ApiBaseUrl"];
var useStaticFallbackMode = builder.Configuration.GetValue<bool>("UseStaticFallbackMode");
var edgeApiProxyEnabled = initialSession?.ApiProxyEnabled == true;
var clientOptions = DashboardClientOptions.Resolve(
    apiBaseUrl,
    builder.HostEnvironment.BaseAddress,
    useStaticFallbackMode,
    edgeApiProxyEnabled);

var resolvedApiUri = edgeApiProxyEnabled || (!string.IsNullOrWhiteSpace(apiBaseUrl) && apiBaseUrl.TrimStart().StartsWith('/'))
    ? hostBaseUri
    : !string.IsNullOrWhiteSpace(apiBaseUrl)
        ? new Uri(apiBaseUrl.TrimEnd('/') + "/")
        : hostBaseUri;

builder.Services.AddSingleton(clientOptions);
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = resolvedApiUri });
builder.Services.AddScoped<ILocalFallbackStore, BrowserLocalFallbackStore>();
builder.Services.AddScoped<DashboardApiClient>();
builder.Services.AddScoped<ITokenGeneratorJsInterop, TokenGeneratorJsInterop>();
builder.Services.AddScoped<IThemeService, ThemeService>();

builder.Services.AddAuthorizationCore(options =>
{
    options.AddPolicy(GoogleAuthOptions.AllowedUserPolicy, policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireRole(GoogleAuthOptions.AllowedUserRole);
    });
});

await builder.Build().RunAsync();
