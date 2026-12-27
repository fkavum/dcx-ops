using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

/// <summary>Adds, changes and removes the servers in the app config, and has the ssh config follow.</summary>
public sealed class SshHostSettings(IConfigStore configStore, SshFolder folder)
{
    /// <param name="original">The host to change; null for a new one.</param>
    public async Task SaveAsync(string? original, HostForm form)
    {
        HostForm host = Clean(form);
        configStore.Update(text =>
        {
            JsonArray hosts = ConfigText.GetSection(text, "hosts") as JsonArray ?? new JsonArray();
            if (host.Name != original && Find(hosts, host.Name!) != null)
            {
                throw ApiException.Conflict($"There is already a host \"{host.Name}\".");
            }

            JsonObject entry;
            if (original == null)
            {
                hosts.Add(entry = new JsonObject());
            }
            else
            {
                entry = Require(hosts, original);
            }

            ConfigText.Merge(entry, host);
            text = ConfigText.SetSection(text, "hosts", hosts);
            return original == null || original == host.Name ? text : ConfigText.ReplaceValues(text, "host", original, host.Name!);
        }, config =>
        {
            HostConfig saved = config.FindHost(host.Name)!;
            if (SshHosts.FindProblem(config, saved) is { } problem)
            {
                throw ApiException.BadRequest($"{host.Name}: {problem}");
            }

            if (saved.Key != null)
            {
                SshFolder.RequireKey(SshHome.Of(config), saved.Key);
            }
        });
        await folder.WriteConfigAsync();
    }

    public async Task RemoveAsync(string name)
    {
        configStore.Update(text =>
        {
            JsonArray hosts = ConfigText.GetSection(text, "hosts") as JsonArray ?? new JsonArray();
            JsonObject entry = Require(hosts, name);
            IReadOnlyList<string> users = ConfigText.FindValues(text, "host", name);
            if (users.Count > 0)
            {
                throw ApiException.Conflict($"Host \"{name}\" is still used in the config by {string.Join(", ", users)}. Change or remove these first.");
            }

            hosts.Remove(entry);
            return ConfigText.SetSection(text, "hosts", hosts);
        });
        await folder.WriteConfigAsync();
    }

    private static HostForm Clean(HostForm form)
    {
        var host = new HostForm(Text(form.Name), form.Kind, Text(form.SshAlias), Text(form.Address), form.Port == 0 ? 22 : form.Port, Text(form.User),
            Text(form.Key), Text(form.ProjectsRoot), Text(form.Description));
        if (host.Name == null)
        {
            throw ApiException.BadRequest("Give the host a name.");
        }

        if (host.Name.Any(c => char.IsControl(c) || c is '/' or '\\'))
        {
            throw ApiException.BadRequest("A host name cannot hold slashes or line breaks.");
        }

        if (host.Kind == EHostKind.Local)
        {
            throw ApiException.BadRequest("This PC needs no entry of its own.");
        }

        if (host.ProjectsRoot != null && !ConfigPaths.IsAbsoluteOnHost(host.ProjectsRoot))
        {
            throw ApiException.BadRequest("The projects root on the host must start with / or ~/");
        }

        return host with { SshAlias = host.SshAlias == host.Name ? null : host.SshAlias };

        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static JsonObject? Find(JsonArray hosts, string name) =>
        hosts.OfType<JsonObject>().FirstOrDefault(host => host["name"]?.GetValue<string>() == name);

    private static JsonObject Require(JsonArray hosts, string name)
    {
        JsonObject host = Find(hosts, name) ?? throw ApiException.NotFound($"Host \"{name}\" is not in the config.");
        return string.Equals(host["kind"]?.GetValue<string>(), "local", StringComparison.OrdinalIgnoreCase)
            ? throw ApiException.BadRequest($"\"{name}\" is this PC; there is nothing to set up.")
            : host;
    }
}
