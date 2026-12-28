using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Scripts;

/// <param name="Project">Project id; empty = a script of the General tab.</param>
/// <param name="Args">
/// Argument name to value, "true"/"false" for a flag. A missing one uses its default. For the preview any text stands for a secret: it only
/// says whether there is one, so the page does not send it before the run.
/// </param>
/// <param name="Draft">For the preview and a test run: the fields of a form that is not saved, over those of the script if there is one.</param>
public sealed record ScriptRequest(string? Project, string? Script, Dictionary<string, string?>? Args, JsonObject? Draft = null)
{
    /// <summary>For a run in a screen session: whether to tell when it ends. Null: as the script says.</summary>
    public ENotifyEnd? Notify { get; init; }
}

/// <param name="Problem">Why it cannot run like this. The command is there all the same when only the script file is missing.</param>
public sealed record ScriptPreview(string CommandLine, string WorkingDirectory, string? Problem)
{
    /// <summary>Null for this PC.</summary>
    public string? Host { get; init; }

    public EScriptRunner Runner { get; init; }

    /// <summary>The problem again, for the fields of the draft it is about.</summary>
    public IReadOnlyList<FieldError> Fields { get; init; } = [];

    /// <summary>In the order of the script. Also there when the whole cannot run.</summary>
    public IReadOnlyList<ArgumentPreview> Arguments { get; init; } = [];
}

/// <param name="Text">What this argument adds to the command line with the values that were sent; empty for nothing.</param>
/// <param name="Example">The same with its default, or a made-up value.</param>
/// <param name="Problem">Why its value is refused.</param>
public sealed record ArgumentPreview(string Name, string Text, string Example, string? Problem);

/// <param name="Job">The run itself, or for the runner "screen" only its start.</param>
/// <param name="Session">The screen session, when one was started.</param>
public sealed record ScriptRun(JobInfo Job, string? Session);

[ApiController]
[Route("api/scripts")]
public sealed class ScriptsController(ScriptService scripts) : ControllerBase
{
    /// <summary>What "run" would do with these values. Runs nothing; a POST only because of its body.</summary>
    [HttpPost("preview")]
    public ScriptPreview Preview(ScriptRequest request) => scripts.Preview(request);

    [HttpPost("run")]
    public Task<ScriptRun> Run(ScriptRequest request) => scripts.RunAsync(request);

    /// <summary>Runs a script that is being written, before it is saved. The draft is checked as if it were saved now.</summary>
    [HttpPost("test-run")]
    public Task<ScriptRun> TestRun(ScriptRequest request) => scripts.TestRunAsync(request);
}
