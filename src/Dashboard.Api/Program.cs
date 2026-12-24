using Azure.Data.Tables;
using Azure.Monitor.OpenTelemetry.Exporter;
using Dashboard.Api.Auth;
using Dashboard.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

builder.Services.AddSingleton<ApiAuthGuard>();

var tableStorageConnectionString = Environment.GetEnvironmentVariable("TableStorageConnectionString");
if (!string.IsNullOrWhiteSpace(tableStorageConnectionString))
{
    var tableName = Environment.GetEnvironmentVariable("TableStorageTableName");
    if (string.IsNullOrWhiteSpace(tableName))
    {
        tableName = TableStorageUserItemsRepository.DefaultTableName;
    }

    builder.Services.AddSingleton(_ => new TableClient(tableStorageConnectionString, tableName));
    builder.Services.AddSingleton<IUserItemsRepository, TableStorageUserItemsRepository>();
}
else
{
    builder.Services.AddSingleton<IUserItemsRepository, InMemoryUserItemsRepository>();
}

if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING")))
{
    builder.Services.AddOpenTelemetry()
        .UseFunctionsWorkerDefaults()
        .UseAzureMonitorExporter();
}

builder.Build().Run();
