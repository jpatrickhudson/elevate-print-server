using Elevate.PrintAgent;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
var configuration = AgentConfiguration.Load();
builder.Services.AddWindowsService(options => options.ServiceName = "Elevate Print Agent");
builder.Services.AddSingleton(configuration);
builder.Services.AddHttpClient<PrintApiClient>();
builder.Services.AddHttpClient<DocumentPrinter>();
builder.Services.AddHostedService<PrintAgentWorker>();

await builder.Build().RunAsync();
