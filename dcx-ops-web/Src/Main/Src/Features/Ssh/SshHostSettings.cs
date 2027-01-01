using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.RemoteSessions;
using Main.Features.Ssh.Contracts;

namespace Main.Features.Ssh;

/// <summary>Adds, changes and removes the servers in the app config, and has the ssh config follow.</summary>
public sealed class SshHostSettings(IConfigStore configStore, SshFolder folder, RunNotices? runs = null)
{
    /// <param name="original">The host to change; null for a new one.</param>
    public async Task SaveAsync(string? original, HostForm form)
    {
        HostForm host = Clean(form);
        configStore.Edit(files =>
        {
            string text = files.Main;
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

            JsonNode? notify = form.Notify == null ? entry["notify"]?.DeepClone() : JsonSerializer.SerializeToNode(NotifyConfig.Clean(form.Notify), AppJson.Options);
            ConfigText.Merge(entry, host);
            if (notify != null)
            {
                entry["notify"] = notify;
            }

            files.Main = ConfigText.SetSection(text, "hosts", hosts);
            if (original != null && original != host.Name)
            {
                files.Main = Rename(files.Main, original, host.Name!);
                files.ChangeProjects((_, project) => Rename(project, original, host.Name!));
            }
        }, result =>
        {
            AppConfig config = result.Config;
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
        if (original != null)
        {
            runs?.RenameHost(original, host.Name!);
        }

        await folder.WriteConfigAsync();
    }

    /// <summary>Of any host, also of this PC: the one thing about it that can be changed here. The ssh config does not have it.</summary>
    /// <param name="label">Empty: none.</param>
    public void SetLabel(string name, string? label)
    {
        string? wanted = CleanLabel(label);
        configStore.Edit(files =>
        {
            JsonArray hosts = ConfigText.GetSection(files.Main, "hosts") as JsonArray ?? new JsonArray();
            JsonObject entry = Find(hosts, name) ?? throw NotThere(name);
            if (wanted == null)
            {
                entry.Remove("label");
            }
            else
            {
                entry["label"] = wanted;
            }

            files.Main = ConfigText.SetSection(files.Main, "hosts", hosts);
        });
    }

    public async Task RemoveAsync(string name)
    {
        configStore.Edit(files =>
        {
            JsonArray hosts = ConfigText.GetSection(files.Main, "hosts") as JsonArray ?? new JsonArray();
            JsonObject entry = Require(hosts, name);
            List<string> users = [..FindUsers(files.Main, name)];
            files.ChangeProjects((id, project) =>
            {
                users.AddRange(FindUsers(project, name).Select(where => $"projects/{id}/{where}"));
                return project;
            });
            if (users.Count > 0)
            {
                throw new ApiException(StatusCodes.Status409Conflict,
                    $"Host \"{name}\" is still used in the config by {string.Join(", ", users)}. Change or remove these first.") { UsedBy = users };
            }

            hosts.Remove(entry);
            files.Main = ConfigText.SetSection(files.Main, "hosts", hosts);
        });
        await folder.WriteConfigAsync();
    }

    // A host is named in every "host", and as the default of a script's argument of the type host. In an argument of the type hostLabel "host" is
    // the name of another argument, which may happen to be that of a host.

    private const string LabelType = "hostLabel";

    private static string Rename(string json, string from, string to) =>
        ConfigText.ReplaceValues(ConfigText.ReplaceValues(json, "host", from, to, exceptType: LabelType), "default", from, to, ofType: "host");

    private static IEnumerable<string> FindUsers(string json, string name) =>
        ConfigText.FindValues(json, "host", name, exceptType: LabelType).Concat(ConfigText.FindValues(json, "default", name, ofType: "host"));

    private static HostForm Clean(HostForm form)
    {
        var host = new HostForm(Text(form.Name), form.Kind, Text(form.SshAlias), Text(form.Address), form.Port == 0 ? 22 : form.Port, Text(form.User),
            Text(form.Key), Text(form.ProjectsRoot), Text(form.Description), Label: CleanLabel(form.Label));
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
    }

    private static string? CleanLabel(string? text)
    {
        string? label = Text(text);
        return HostConfig.FindLabelProblem(label) is { } problem ? throw ApiException.BadRequest($"{char.ToUpperInvariant(problem[0])}{problem[1..]}.") : label;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ApiException NotThere(string name) => ApiException.NotFound($"Host \"{name}\" is not in the config.");

    private static JsonObject? Find(JsonArray hosts, string name) =>
        hosts.OfType<JsonObject>().FirstOrDefault(host => host["name"]?.GetValue<string>() == name);

    private static JsonObject Require(JsonArray hosts, string name)
    {
        JsonObject host = Find(hosts, name) ?? throw NotThere(name);
        return string.Equals(host["kind"]?.GetValue<string>(), "local", StringComparison.OrdinalIgnoreCase)
            ? throw ApiException.BadRequest($"\"{name}\" is this PC; there is nothing to set up.")
            : host;
    }
}
