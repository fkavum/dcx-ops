using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Jobs;
using Main.Features.Projects;
using Main.Features.RemoteSessions;

namespace Main.Features.Scripts;

/// <summary>Runs the scripts of the config: as a job on this PC, as a job over ssh, or in a screen session.</summary>
public sealed class ScriptService(IConfigStore configStore, IJobService jobs, RemoteSessionService sessions, ProjectEditor editor)
{
    public const string JobKind = "script";

    public ScriptPreview Preview(ScriptRequest request)
    {
        IReadOnlyList<ArgumentPreview> arguments = [];
        try
        {
            Target target = Find(request);
            arguments = ScriptArguments.Describe(target.Script, request.Args ?? [], target.Hosts, target.Lists);
            ScriptCommand command = Build(target, request, out FieldError? missing);
            return new ScriptPreview(command.Display, command.WorkingDirectory, missing?.Message)
            {
                Host = target.IsLocal ? null : target.Host, Runner = target.Script.Runner, Arguments = arguments, Fields = missing == null ? [] : [missing],
            };
        }
        catch (ApiException e) when (e.Status == StatusCodes.Status400BadRequest)
        {
            return new ScriptPreview("", "", e.Message) { Fields = e.Fields ?? [], Arguments = arguments };
        }
    }

    /// <summary>Only what is in the config runs, never something the request brings along.</summary>
    public Task<ScriptRun> RunAsync(ScriptRequest request) => StartAsync(request with { Draft = null }, "");

    /// <summary>
    /// The draft of the editor, in the same way. It has to pass the checks of saving it, and allows nothing that saving and running it does not.
    /// </summary>
    public Task<ScriptRun> TestRunAsync(ScriptRequest request)
    {
        JsonObject draft = request.Draft ?? throw ApiException.BadRequest("A test run needs a draft.");
        string? project = string.IsNullOrEmpty(request.Project) ? null : request.Project;
        _ = string.IsNullOrEmpty(request.Script)
            ? editor.Add(project, ["scripts"], draft, validateOnly: true)
            : editor.Update(project, ["scripts", request.Script], draft, validateOnly: true);
        return StartAsync(request, "Test: ");
    }

    private async Task<ScriptRun> StartAsync(ScriptRequest request, string titlePrefix)
    {
        Target target = Find(request);
        ScriptConfig script = target.Script;
        string title = titlePrefix + script.Name;
        ScriptCommand command = Build(target, request, out FieldError? missing);
        if (missing != null)
        {
            throw new ApiException(StatusCodes.Status400BadRequest, missing.Message) { Fields = [missing] };
        }

        string? project = string.IsNullOrEmpty(request.Project) ? null : request.Project;
        if (script.Runner == EScriptRunner.Screen)
        {
            (JobInfo start, string session) = await sessions.StartAsync(target.Host, script.Id, project, title, command, request.Notify ?? script.NotifyEnd);
            return new ScriptRun(start, start.State == Core.Streams.ERunState.Succeeded ? session : null);
        }

        ProcessSpec process = target.IsLocal
            ? command.ToProcess()
            : sessions.BashOn(target.Host, SessionScripts.Direct(command));
        JobInfo job = jobs.Start(new JobRequest(JobKind, target.IsLocal ? title : $"{title} on {target.Host}")
        {
            Project = project,
            Pipeline = process,
            CommandLine = $"{(target.IsLocal ? "" : $"{target.Host}: ")}cd {command.WorkingDirectory} && {command.Display}",
            Meta = new Dictionary<string, string> { ["script"] = script.Id },
        });
        return new ScriptRun(job, null);
    }

    private Target Find(ScriptRequest request)
    {
        AppConfig config = configStore.Config;
        ProjectConfig? project = string.IsNullOrEmpty(request.Project)
            ? null
            : config.FindProject(request.Project) ?? throw ApiException.NotFound($"No project \"{request.Project}\" in the config.");
        ScriptConfig script = request.Draft == null
            ? (project?.Scripts ?? config.General.Scripts).FirstOrDefault(script => script.Id == request.Script) ?? throw ApiException.NotFound($"No script \"{request.Script}\" in the config.")
            : editor.DraftScript(project?.Id, request.Script, request.Draft);
        string? host = config.HostOf(project, script);
        return new Target(script, ConfigPaths.For(config, project, host), host, config.Hosts, project?.Lists ?? []);
    }

    /// <param name="missing">The script file, when it is not there. On another host nobody looks.</param>
    private static ScriptCommand Build(Target target, ScriptRequest request, out FieldError? missing)
    {
        missing = null;
        ScriptConfig script = target.Script;
        IReadOnlyList<string> args = ScriptArguments.Build(script, request.Args ?? [], target.Hosts, target.Lists);
        IReadOnlyDictionary<string, string> secrets = ScriptArguments.Secrets(script, request.Args ?? []);
        if (!target.IsLocal)
        {
            return ScriptCommand.ForShell(script, target.Paths, args) with { Secrets = secrets };
        }

        bool isWindows = OperatingSystem.IsWindows();
        ScriptCommand command = ScriptCommand.Local(script, target.Paths, args, isWindows) with { Secrets = secrets };
        string file = ScriptCommand.IsBatchFile(command.Program) ? command.Program : command.Args[0];
        if (!File.Exists(file))
        {
            missing = new FieldError(isWindows && !string.IsNullOrEmpty(script.WindowsPath) ? "windowsPath" : "path", "", $"The script does not exist: {file}");
        }

        return script.Runner == EScriptRunner.Screen ? ScriptCommand.ForShell(script, target.Paths, args) with { Secrets = secrets } : command;
    }

    private sealed record Target(ScriptConfig Script, ConfigPaths Paths, string? Host, IReadOnlyList<HostConfig> Hosts, IReadOnlyDictionary<string, ChoiceListConfig> Lists)
    {
        public bool IsLocal => !Paths.IsRemote;
    }
}
