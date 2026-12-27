using System.Net;
using Main.Bootstrapper;
using Main.Core.Common;
using Microsoft.AspNetCore.Connections;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory, // appsettings.json, whatever folder the app is started from
});

// Loopback only, always: this process runs scripts on the developer's PC.
int port = builder.Configuration.GetValue("DCX_OPS_PORT", AppPaths.DefaultPort);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, port));

builder.Services.AddAppCore();
builder.Services.AddFeatureModules(builder.Environment);

var app = builder.Build();

try
{
    // Before anything is touched: a second instance on the same data folder stops here.
    app.Services.GetRequiredService<DataDirectoryLock>().Acquire();
    app.UseAppPipeline();
    app.Run();
}
catch (DataDirectoryInUseException e)
{
    Fail(e.Message);
}
catch (IOException e) when (e.InnerException is AddressInUseException)
{
    Fail($"Port {port} is already in use. DCX Ops may already be running: http://localhost:{port}");
}

return;

static void Fail(string message)
{
    Console.Error.WriteLine(message);
    Environment.ExitCode = 1;
}

public partial class Program;
