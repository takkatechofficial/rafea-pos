using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Rafea.Web;
using Rafea.Web.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var hostBase = builder.HostEnvironment.BaseAddress.TrimEnd('/');
var configApi = builder.Configuration["ApiBaseUrl"]?.TrimEnd('/');
var apiBase = hostBase.Contains("localhost:5173", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(configApi)
    ? configApi
    : hostBase;

builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(apiBase + "/") });
builder.Services.AddScoped<RafeaApiClient>();
builder.Services.AddScoped<PosStateService>();

await builder.Build().RunAsync();
