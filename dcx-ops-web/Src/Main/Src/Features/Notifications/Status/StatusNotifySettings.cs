using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Status;

namespace Main.Features.Notifications.Status;

/// <summary>Where the "notify" of an item is, and what the rules need to know from around it.</summary>
/// <param name="Project">Id of the project whose file it is in; null: the main file.</param>
/// <param name="Path">Names and keys down to the object that holds "notify".</param>
public sealed record NotifyPlace(string Id, string? Project, IReadOnlyList<string> Path, NotifyConfig? Notify)
{
    public NotifyConfig? CertificateNotify { get; init; }
    public bool HasCertificate { get; init; }
    public bool IsProduction { get; init; }

    /// <summary>Reached over the network, so it says nothing while this PC has none.</summary>
    public bool IsRemote { get; init; }

    /// <summary>For an endpoint: the host its environment runs on. When that one is down, it is the reason.</summary>
    public string? Host { get; init; }

    public bool IsOn => Notify is { Enabled: true };
}

/// <summary>Reads and changes the "notify" of everything on the status pages, whichever file it is in.</summary>
public sealed class StatusNotifySettings(IConfigStore configStore)
{
    /// <summary>By item id, in the order of the config.</summary>
    public static IReadOnlyDictionary<string, NotifyPlace> Read(AppConfig config)
    {
        var places = new Dictionary<string, NotifyPlace>();
        foreach (ProjectConfig project in config.Projects)
        {
            foreach (EnvironmentConfig environment in project.Environments)
            {
                foreach (EndpointConfig endpoint in environment.Endpoints)
                {
                    bool isHttp = endpoint.Kind == EEndpointKind.Http;
                    Add(new NotifyPlace(StatusItem.EndpointId(project.Id, environment.Name, endpoint.Name), project.Id, ["environments", environment.Name, "endpoints", endpoint.Name], endpoint.Notify)
                    {
                        CertificateNotify = endpoint.CertificateNotify,
                        HasCertificate = isHttp && endpoint.Url?.StartsWith("https:", StringComparison.OrdinalIgnoreCase) == true,
                        IsProduction = environment.Kind == EEnvironmentKind.Production,
                        IsRemote = !IsThisPc(isHttp ? HostIn(endpoint.Url) : endpoint.Address?[..Math.Max(0, endpoint.Address.LastIndexOf(':'))]),
                        Host = environment.IsLocal || config.IsLocalHost(environment.Host) ? null : environment.Host,
                    });
                }
            }

            foreach (ServiceConfig service in project.Services)
            {
                Add(new NotifyPlace(StatusItem.ServiceId(project.Id, service.Name), project.Id, ["services", service.Name], service.Notify));
            }
        }

        foreach (HostConfig host in config.Hosts.Where(host => host.Kind != EHostKind.Local))
        {
            Add(new NotifyPlace(StatusItem.HostId(host.Name), null, ["hosts", host.Name], host.Notify) { IsRemote = !IsThisPc(host.Address) });
        }

        foreach (MysqlTargetConfig target in config.MysqlTargets)
        {
            bool isRemote = config.IsLocalHost(target.Host) ? target.Mode == EMysqlMode.Direct && !IsThisPc(target.Address) : !IsThisPc(config.FindHost(target.Host)?.Address);
            Add(new NotifyPlace(StatusItem.DatabaseId(target.Name), null, ["mysqlTargets", target.Name], target.Notify) { IsRemote = isRemote });
        }

        if (config.S3 != null)
        {
            Add(new NotifyPlace(StatusItem.S3Id, null, ["s3"], config.S3.Notify) { IsRemote = !IsThisPc(HostIn(config.S3.Endpoint)) });
        }

        return places;

        void Add(NotifyPlace place) => places.TryAdd(place.Id, place);
    }

    /// <summary>All of it is written, or nothing.</summary>
    public void Save(StatusNotifyRequest request)
    {
        IReadOnlyDictionary<string, NotifyPlace> places = Read(configStore.Config);
        List<NotifyPlace> wanted = (request.Ids ?? []).Distinct().Select(id => places.GetValueOrDefault(id) ?? throw ApiException.NotFound($"\"{id}\" is not in the config, or cannot send messages.")).ToList();
        if (request.Part == ENotifyPart.Certificate)
        {
            wanted = wanted.Where(place => place.HasCertificate).ToList();
        }

        List<string> unknown = ConfigValidator.FindUnknownChannels(configStore.Config, request.Notify).ToList();
        if (request.Enabled == null && unknown.Count > 0)
        {
            throw ApiException.BadRequest($"There is no notification channel \"{unknown[0]}\".");
        }

        if (wanted.Count == 0)
        {
            return;
        }

        configStore.Edit(files =>
        {
            foreach (IGrouping<string?, NotifyPlace> file in wanted.GroupBy(place => place.Project))
            {
                string text = file.Key == null ? files.Main : files.GetProject(file.Key);
                foreach (IGrouping<string, NotifyPlace> part in file.GroupBy(place => place.Path[0]))
                {
                    JsonNode section = ConfigText.GetSection(text, part.Key) ?? throw Gone(part.First());
                    foreach (NotifyPlace place in part)
                    {
                        Set(Find(section, place), place, request);
                    }

                    text = ConfigText.SetSection(text, part.Key, section);
                }

                if (file.Key == null)
                {
                    files.Main = text;
                }
                else
                {
                    files.SetProject(file.Key, text);
                }
            }
        });
    }

    private static void Set(JsonObject entry, NotifyPlace place, StatusNotifyRequest request)
    {
        bool isCertificate = request.Part == ENotifyPart.Certificate;
        NotifyConfig? stored = isCertificate ? place.CertificateNotify : place.Notify;
        NotifyConfig? value = request.Enabled is { } enabled ? new NotifyConfig { Enabled = enabled, Channels = stored?.Channels } : request.Notify;
        // Off must be written down for a certificate: without an entry it follows the endpoint.
        value = isCertificate && value is { Enabled: false } ? new NotifyConfig() : NotifyConfig.Clean(value);
        if (!isCertificate && request.Enabled == false && place.CertificateNotify is { Enabled: true })
        {
            entry.Remove("certificateNotify"); // switched off for many at once means silence
        }

        string name = isCertificate ? "certificateNotify" : "notify";
        if (value == null)
        {
            entry.Remove(name);
        }
        else
        {
            entry[name] = JsonSerializer.SerializeToNode(value, AppJson.Options);
        }
    }

    /// <summary>The path has a list, then a name in it, and so on; "s3" is the object itself.</summary>
    private static JsonObject Find(JsonNode section, NotifyPlace place)
    {
        JsonNode? node = section;
        for (int i = 1; i < place.Path.Count; i++)
        {
            node = node switch
            {
                // Names of environments are the same in any case.
                JsonArray list => list.OfType<JsonObject>().FirstOrDefault(item => item["name"] is JsonValue name && name.TryGetValue(out string? text)
                    && text.Equals(place.Path[i], place.Path[i - 1] == "environments" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)),
                JsonObject entry => entry[place.Path[i]],
                _ => null,
            };
        }

        return node as JsonObject ?? throw Gone(place);
    }

    private static ApiException Gone(NotifyPlace place) => ApiException.Conflict($"{string.Join('/', place.Path)} is not in the file any more. Reload the page.");

    private static string? HostIn(string? url) => Uri.TryCreate(url, UriKind.Absolute, out Uri? address) ? address.Host : null;

    private static bool IsThisPc(string? host) =>
        host != null && (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? address) && IPAddress.IsLoopback(address)));
}
