using Main.Bootstrapper;
using Main.Core.Scheduling;
using Main.Core.Streams;

namespace Main.Features.Jobs;

public sealed class JobsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<JobService>();
        services.AddSingleton<IJobService>(provider => provider.GetRequiredService<JobService>());
        services.AddSingleton<IStreamProvider>(provider => provider.GetRequiredService<JobService>());
        services.AddSingleton<JobEndNotices>();
        services.AddSingleton<JobCleanup>();
        services.AddSingleton<IBackgroundTaskSource, JobCleanupTask>();
        services.AddHostedService(provider => provider.GetRequiredService<JobService>());
    }
}
