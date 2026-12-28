using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Core.Scheduling;
using Main.Core.Streams;
using Microsoft.Extensions.FileProviders;

namespace Main.Bootstrapper;

public static class AppCore
{
    public static void AddAppCore(this IServiceCollection services)
    {
        services.AddControllers().AddJsonOptions(options => AppJson.Apply(options.JsonSerializerOptions));

        services.AddSingleton<AppPaths>();
        services.AddSingleton<DataDirectoryLock>();
        services.AddSingleton<IConfigStore, ConfigStore>();

        services.AddSingleton<IToolResolver, ToolResolver>();
        foreach (ToolDefinition tool in KnownTools.All)
        {
            services.AddSingleton(tool);
        }

        services.AddSingleton<IProcessRunner, ProcessRunner>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<BackgroundScheduler>();
        services.AddSingleton<IBackgroundScheduler>(provider => provider.GetRequiredService<BackgroundScheduler>());
        services.AddHostedService(provider => provider.GetRequiredService<BackgroundScheduler>());

        services.AddSingleton<TailService>();
        services.AddSingleton<ITailService>(provider => provider.GetRequiredService<TailService>());
        services.AddSingleton<IStreamProvider>(provider => provider.GetRequiredService<TailService>());
        services.AddHostedService(provider => provider.GetRequiredService<TailService>());
    }

    public static void UseAppPipeline(this WebApplication app)
    {
        app.UseMiddleware<LocalOnlyMiddleware>();
        app.UseMiddleware<ApiExceptionMiddleware>();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

        string webRoot = app.Services.GetRequiredService<AppPaths>().WebRoot;
        Directory.CreateDirectory(webRoot);
        var files = new PhysicalFileProvider(webRoot);
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });

        app.UseRouting();
        app.MapControllers();
        app.MapStreamEndpoint();
        app.MapFeatureModules();

        app.Map("/api/{**path}", (string? path) => Results.Json(
            new ApiError($"No such endpoint: /api/{path}"), statusCode: StatusCodes.Status404NotFound));
        app.MapFallback(async context =>
        {
            // index.html must always be revalidated, otherwise a rebuilt client keeps loading old asset names.
            context.Response.Headers.CacheControl = "no-cache";
            IFileInfo index = files.GetFileInfo("index.html");
            if (index.Exists)
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.SendFileAsync(index);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsync("The client is not built yet. Run dcx-ops-manager/tools/run.sh (or run.cmd).");
        });
    }
}
