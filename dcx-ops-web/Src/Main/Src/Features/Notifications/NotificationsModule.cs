using Main.Bootstrapper;
using Main.Features.Notifications.Status;

namespace Main.Features.Notifications;

public sealed class NotificationsModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        // Not from IHttpClientFactory: that one logs every address, and the tokens are in them.
        services.AddSingleton(_ => new ChannelSender(new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(15) }));
        services.AddSingleton<NotificationLog>();
        services.AddSingleton<NotificationMutes>();
        services.AddSingleton(provider => ActivatorUtilities.CreateInstance<Notifier>(provider));
        services.AddSingleton<INotifier>(provider => provider.GetRequiredService<Notifier>());
        services.AddHostedService(provider => provider.GetRequiredService<Notifier>());
        services.AddSingleton<NotificationSettings>();

        services.AddSingleton<IConnectivity, Connectivity>();
        services.AddSingleton<StatusNotifySettings>();
        services.AddSingleton<StatusWatch>();
        services.AddHostedService(provider => provider.GetRequiredService<StatusWatch>());
    }
}
