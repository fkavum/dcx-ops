using Main.Features.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Scripts;

/// <param name="Project">Project id; empty = a script of the General tab.</param>
/// <param name="Args">Argument name to value, "true"/"false" for a flag. A missing one uses its default.</param>
public sealed record ScriptRequest(string? Project, string Script, Dictionary<string, string?>? Args);

/// <param name="Problem">Why it cannot run like this; the rest is empty then.</param>
public sealed record ScriptPreview(string CommandLine, string WorkingDirectory, string? Problem);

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
}
