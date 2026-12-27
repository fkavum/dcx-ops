using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Jobs;
using Main.Features.RemoteSessions;

namespace Main.Features.Scripts;

/// <summary>Runs the scripts of the config: as a job on this PC, as a job over ssh, or in a screen session.</summary>
public sealed class ScriptService(IConfigStore configStore, IJobService jobs, RemoteSessionService sessions)
{
    public const string JobKind = "script";

    public ScriptPreview Preview(ScriptRequest request)
    {
        try
        {
            ScriptCommand command = Build(Find(request), request);
            return new ScriptPreview(command.Display, command.WorkingDirectory, null);
        }
        catch (ApiException e) when (e.Status == StatusCodes.Status400BadRequest)
        {
            return new ScriptPreview("", "", e.Message);
        }
    }

    public async Task<ScriptRun> RunAsync(ScriptRequest request)
    {
        Target target = Find(request);
        ScriptConfig script = target.Script;
        ScriptCommand command = Build(target, request);
        string? project = string.IsNullOrEmpty(request.Project) ? null : request.Project;
        if (script.Runner == EScriptRunner.Screen)
        {
            (JobInfo start, string session) = await sessions.StartAsync(script.Host, script.Id, project, script.Name, command);
            return new ScriptRun(start, start.State == Core.Streams.ERunState.Succeeded ? session : null);
        }

        ProcessSpec process = target.IsLocal
            ? command.ToProcess()
            : sessions.BashOn(script.Host, SessionScripts.Direct(command));
        JobInfo job = jobs.Start(new JobRequest(JobKind, target.IsLocal ? script.Name : $"{script.Name} on {script.Host}")
        {
            Project = project,
            Pipeline = process,
            CommandLine = $"{(target.IsLocal ? "" : $"{script.Host}: ")}cd {command.WorkingDirectory} && {command.Display}",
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
        ScriptConfig script = (project?.Scripts ?? config.General.Scripts).FirstOrDefault(script => script.Id == request.Script)
                              ?? throw ApiException.NotFound($"No script \"{request.Script}\" in the config.");
        return new Target(script, ConfigPaths.For(config, project, script.Host));
    }

    private static ScriptCommand Build(Target target, ScriptRequest request)
    {
        ScriptConfig script = target.Script;
        IReadOnlyList<string> args = ScriptArguments.Build(script, request.Args ?? []);
        if (!target.IsLocal)
        {
            return ScriptCommand.ForShell(script, target.Paths, args);
        }

        bool isWindows = OperatingSystem.IsWindows();
        ScriptCommand command = ScriptCommand.Local(script, target.Paths, args, isWindows);
        string file = ScriptCommand.IsBatchFile(command.Program) ? command.Program : command.Args[0];
        if (!File.Exists(file))
        {
            throw ApiException.BadRequest($"The script does not exist: {file}");
        }

        return script.Runner == EScriptRunner.Screen ? ScriptCommand.ForShell(script, target.Paths, args) : command;
    }

    private sealed record Target(ScriptConfig Script, ConfigPaths Paths)
    {
        public bool IsLocal => !Paths.IsRemote;
    }
}
