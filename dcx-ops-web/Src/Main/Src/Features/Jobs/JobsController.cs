using Main.Core.Common;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Jobs;

/// <summary>There is no "start" here on purpose: each feature has its own endpoint that builds the command.</summary>
[ApiController]
[Route("api/jobs")]
public sealed class JobsController(JobService jobs) : ControllerBase
{
    [HttpGet]
    public IReadOnlyList<JobInfo> List(string? project, string? kind, bool? active, int limit = 200) =>
        jobs.List(new JobQuery(project, kind, active, limit));

    [HttpGet("{id}")]
    public JobInfo Get(string id) => jobs.Get(id) ?? throw NoSuchJob(id);

    [HttpPost("{id}/cancel")]
    public async Task<JobInfo> Cancel(string id) => await jobs.CancelAsync(id) ?? throw NoSuchJob(id);

    [HttpGet("{id}/output")]
    public IActionResult Output(string id)
    {
        string path = jobs.GetOutputPath(id) ?? throw NoSuchJob(id);
        if (!System.IO.File.Exists(path))
        {
            throw ApiException.NotFound($"The output of job {id} is gone.");
        }

        // Its own handle: a running job still has the file open for writing.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return File(stream, "text/plain; charset=utf-8", $"{id}.log");
    }

    private static ApiException NoSuchJob(string id) => ApiException.NotFound($"No job {id}");
}
