using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Mysql.Viewer;

namespace Main.Features.Mysql;

/// <summary>A target as the page sends it. A password that comes back masked, or not at all, means the stored one.</summary>
/// <param name="Projects">Ids of the projects that list it.</param>
/// <param name="Environment">Empty: chosen from the host.</param>
/// <param name="Server">Empty: chosen from the container or the address.</param>
public sealed record TargetForm(
    string? Name, List<string>? Projects, string? Environment, EMysqlMode Mode, string? Host, string? Container, string? Address, int Port,
    string? Database, string? User, string? Password, bool Protected, string? Server = null);

/// <param name="Original">The stored target this form belongs to; null for a new one.</param>
public sealed record TestTargetRequest(string? Original, TargetForm Form);

public sealed record TargetCheck(string Name, bool Ok, string Message);

/// <summary>Adds, changes, removes and tries entries of "mysqlTargets".</summary>
public sealed class TargetSettings(IConfigStore configStore, MysqlInspector inspector, MysqlCommands commands, MysqlSessions sessions, IProcessRunner runner)
{
    private const string Section = "mysqlTargets";

    /// <summary>What the file gets: a null removes the field, the names are those of <see cref="MysqlTargetConfig"/>.</summary>
    private sealed record Entry(
        string Name, string? Environment, string? Server, EMysqlMode Mode, string? Host, string? Container, string? Address, int? Port, string Database, string User, string? Password, bool Protected);

    /// <param name="original">The target to change; null for a new one.</param>
    public void Save(string? original, TargetForm form)
    {
        configStore.Update(text =>
        {
            JsonArray targets = ConfigText.GetSection(text, Section) as JsonArray ?? [];
            string name = (form.Name ?? "").Trim();
            if (name != original && Find(targets, name) != null)
            {
                throw ApiException.Conflict($"There is already a target \"{name}\".");
            }

            JsonObject? stored = original == null ? null : Find(targets, original) ?? throw ApiException.NotFound($"There is no mysql target \"{original}\" in the config file.");
            MysqlTargetConfig target = Complete(form, stored?["password"]?.GetValue<string>());
            if (stored == null)
            {
                targets.Add(stored = []);
            }

            bool isDirect = target.Mode == EMysqlMode.Direct;
            ConfigText.Merge(stored, new Entry(target.Name, target.Environment, target.Server, target.Mode, target.Host, target.Container, isDirect ? target.Address : null, isDirect ? target.Port : null,
                target.Database, target.User, target.Password, target.Protected));
            text = ConfigText.SetSection(text, Section, targets);
            return SetProjects(text, original, target.Name, (form.Projects ?? []).ToHashSet());
        });
    }

    public void Remove(string name) => configStore.Update(text =>
    {
        JsonArray targets = ConfigText.GetSection(text, Section) as JsonArray ?? [];
        targets.Remove(Find(targets, name) ?? throw ApiException.NotFound($"There is no mysql target \"{name}\" in the config file."));
        return SetProjects(ConfigText.SetSection(text, Section, targets), name, name, []);
    });

    /// <summary>With the values of the form, which need not be saved. Reads only. The viewer and the dumps get to the server in different ways, so both are tried.</summary>
    public async Task<IReadOnlyList<TargetCheck>> TestAsync(TestTargetRequest request, CancellationToken cancellationToken)
    {
        MysqlTargetConfig target = Complete(request.Form, request.Original == null ? null : configStore.Config.FindMysqlTarget(request.Original)?.Password);
        List<TargetCheck> checks = [];
        var watch = Stopwatch.StartNew();
        try
        {
            (string version, bool exists) = await sessions.ReadAsync(target, new SessionLimits(TimeSpan.FromSeconds(10), 10), async session =>
            {
                await session.ReadValueAsync("SELECT 1");
                return (await session.ReadValueAsync("SELECT VERSION()") ?? "",
                    await session.ReadValueAsync("SELECT schema_name FROM information_schema.schemata WHERE schema_name = @db", null, ("@db", target.Database)) != null);
            }, cancellationToken);
            checks.Add(new TargetCheck("Browse", true, string.Create(CultureInfo.InvariantCulture, $"MySQL {version}, login and query work ({watch.ElapsedMilliseconds} ms)")));
            checks.Add(new TargetCheck("Database", exists, exists ? $"{target.Database} is there" : $"There is no database {target.Database} on this server, or the login may not see it"));
        }
        catch (ApiException e)
        {
            checks.Add(new TargetCheck("Browse", false, e.Message));
        }

        try
        {
            inspector.RequireTools(target);
            CapturedResult result = await runner.CaptureAsync(commands.Query(target, "SELECT 1"), TimeSpan.FromSeconds(20), cancellationToken);
            checks.Add(new TargetCheck("Dump and restore", result.Succeeded, result.Succeeded ? "The mysql tools reach the server" : MysqlInspector.ExplainOutput(target,
                result.TimedOut ? "no answer within 20 seconds" : result.StdErr.Trim() is { Length: > 0 } error ? error : $"exit code {result.ExitCode}")));
        }
        catch (ApiException e)
        {
            checks.Add(new TargetCheck("Dump and restore", false, e.Message));
        }

        return checks;
    }

    private MysqlTargetConfig Complete(TargetForm form, string? storedPassword)
    {
        AppConfig config = configStore.Config;
        string? host = Text(form.Host);
        var target = new MysqlTargetConfig
        {
            Name = Text(form.Name) ?? throw ApiException.BadRequest("Give the target a name."),
            Environment = Text(form.Environment),
            Server = Text(form.Server) is { } server ? MysqlNames.CheckServer(server) : null,
            Mode = form.Mode,
            Host = config.IsLocalHost(host) ? null : host,
            Container = form.Mode == EMysqlMode.Container ? Text(form.Container) ?? throw ApiException.BadRequest("Which container?") : null,
            Address = form.Mode == EMysqlMode.Direct ? Text(form.Address) ?? throw ApiException.BadRequest("Which address?") : "",
            Port = form.Port,
            Database = MysqlNames.CheckDatabase(Text(form.Database) ?? throw ApiException.BadRequest("Which database?")),
            User = Text(form.User) ?? throw ApiException.BadRequest("Which user?"),
            // Not trimmed: a password may start or end with a space.
            Password = form.Password is null or SecretMask.Mask ? storedPassword : form.Password,
            Protected = form.Protected,
        };
        if (target.Name.Any(c => char.IsControl(c) || c is '/' or '\\') || target.Environment?.Any(char.IsControl) == true)
        {
            throw ApiException.BadRequest("Names cannot hold slashes or line breaks.");
        }

        if (target.User.Any(char.IsControl) || target.User[0] == '-')
        {
            throw ApiException.BadRequest($"\"{target.User}\" cannot be a user.");
        }

        if (MysqlSessions.FindProblem(target) is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }

        if (target.Host != null && config.FindHost(target.Host) is not { Kind: EHostKind.Remote })
        {
            throw ApiException.BadRequest($"\"{target.Host}\" is not a server on General / Hosts / SSH.");
        }

        if ((form.Projects ?? []).FirstOrDefault(id => config.FindProject(id) == null) is { } unknown)
        {
            throw ApiException.BadRequest($"There is no project \"{unknown}\".");
        }

        return target;

        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>The projects name their targets in "databases". That section is only written when something in it changes.</summary>
    private static string SetProjects(string text, string? oldName, string newName, HashSet<string> ids)
    {
        if (ConfigText.GetSection(text, "projects") is not JsonArray projects)
        {
            return text;
        }

        string before = projects.ToJsonString();
        foreach (JsonObject project in projects.OfType<JsonObject>())
        {
            bool isWanted = ids.Contains(project["id"]?.GetValue<string>() ?? "");
            List<string> names = (project["databases"] as JsonArray ?? []).Select(item => item!.GetValue<string>()).ToList();
            List<string> changed = names.Select(name => name == oldName ? newName : name).Where(name => name != newName || isWanted).Distinct().ToList();
            if (isWanted && !changed.Contains(newName))
            {
                changed.Add(newName);
            }

            if (!changed.SequenceEqual(names))
            {
                project["databases"] = new JsonArray(changed.Select(name => (JsonNode)name).ToArray());
            }
        }

        return projects.ToJsonString() == before ? text : ConfigText.SetSection(text, "projects", projects);
    }

    private static JsonObject? Find(JsonArray targets, string name) => targets.OfType<JsonObject>().FirstOrDefault(target => target["name"]?.GetValue<string>() == name);
}
