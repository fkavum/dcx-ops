using Main.Core.Common;
using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Jobs;

/// <summary>There is no "start" here on purpose: each feature has its own endpoint that builds the command.</summary>
[ApiController]
[Route("api/jobs")]
public sealed class JobsController(JobService jobs, JobEndNotices notices, JobCleanup cleanup) : ControllerBase
{
    [HttpGet]
    public IReadOnlyList<JobInfo> List(string? project, string? kind, bool? active, int limit = 200) =>
        jobs.List(new JobQuery(project, kind, active, limit));

    // Below: no id looks like "history".

    /// <summary>How much there is, the limits, and what they would remove now.</summary>
    [HttpGet("history")]
    public JobHistory History() => cleanup.Preview();

    /// <summary>The same for limits that are not saved. Changes nothing; a POST only because of its body.</summary>
    [HttpPost("history/preview")]
    public JobHistory PreviewHistory(JobHistoryConfig limits) => cleanup.Preview(limits);

    [HttpPut("history")]
    public JobHistory SaveHistory(JobHistoryConfig limits)
    {
        cleanup.Save(limits);
        return cleanup.Preview();
    }

    /// <summary>With the saved limits, now.</summary>
    [HttpPost("history/clean")]
    public CleanupResult Clean() => cleanup.CleanUp();

    [HttpGet("{id}")]
    public JobInfo Get(string id) => jobs.Get(id) ?? throw NoSuchJob(id);

    [HttpPost("{id}/cancel")]
    public async Task<JobInfo> Cancel(string id) => await jobs.CancelAsync(id) ?? throw NoSuchJob(id);

    /// <summary>Whether a message is sent when it ends.</summary>
    [HttpGet("{id}/notify")]
    public JobNotice GetNotice(string id) => notices.Get(id);

    [HttpPut("{id}/notify")]
    public JobNotice SetNotice(string id, JobNotice notice) => notices.Set(id, notice.Enabled);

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
