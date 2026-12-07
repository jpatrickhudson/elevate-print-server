using Elevate.PrintAgent;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
var configuration = AgentConfiguration.Load();
builder.Services.AddWindowsService(options => options.ServiceName = "Elevate Print Agent");
builder.Services.AddSingleton(configuration);
builder.Services.AddHttpClient<PrintApiClient>();
builder.Services.AddHttpClient<DocumentPrinter>(client => client.Timeout = TimeSpan.FromMinutes(5))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false });
builder.Services.AddHostedService<PrintAgentWorker>();

await builder.Build().RunAsync();
