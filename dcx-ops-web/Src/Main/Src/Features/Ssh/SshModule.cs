using Main.Bootstrapper;
using Main.Core.Processes;
using Main.Features.Ssh.Alias;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

public sealed class SshModule : IFeatureModule
{
    public void AddServices(IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<ISshCommandBuilder, SshCommandBuilder>();
        services.AddSingleton<SshFolder>();
        services.AddSingleton<SshKeyService>();
        services.AddSingleton<SshHostSettings>();
        services.AddSingleton<SshSetupService>();
        services.AddSingleton<IShellEnvironmentReader, ShellEnvironmentReader>();
        services.AddSingleton<AliasService>();
        services.AddSingleton(new ToolDefinition("ssh-keyscan", "Reading a host's key before trusting it", "Comes with ssh.", [],
            [@"C:\Windows\System32\OpenSSH", @"C:\Program Files\Git\usr\bin"]));
    }
}
