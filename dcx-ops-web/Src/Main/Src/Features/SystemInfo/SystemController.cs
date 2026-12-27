using System.Runtime.InteropServices;
using Main.Core.Common;
using Main.Core.Processes;
using Main.Core.Streams;
using Main.Features.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.SystemInfo;

public sealed record SystemInfoResponse(string Os, string DataDir, bool SelfTest);

public sealed record SelfTestRequest(int Seconds = 5, bool Fail = false);

[ApiController]
[Route("api/system")]
public sealed class SystemController(
    AppPaths paths, IToolResolver tools, IJobService jobs, ITailService tails, IHostEnvironment environment) : ControllerBase
{
    [HttpGet("info")]
    public SystemInfoResponse Info() => new(RuntimeInformation.OSDescription, paths.DataDir, environment.IsDevelopment());

    [HttpGet("tools")]
    public Task<IReadOnlyList<ToolInfo>> Tools(CancellationToken cancellationToken) => tools.DescribeAllAsync(cancellationToken);

    /// <summary>A harmless job that counts seconds, to try the job engine. Development only.</summary>
    [HttpPost("self-test/job")]
    public JobInfo SelfTestJob(SelfTestRequest request)
    {
        return jobs.Start(new JobRequest("self-test", $"Self test ({request.Seconds}s)") { Pipeline = Counter(request) });
    }

    [HttpPost("self-test/tail")]
    public TailInfo SelfTestTail(SelfTestRequest request)
    {
        return tails.Start(new TailRequest("Self test tail") { Pipeline = Counter(request) });
    }

    private ProcessSpec Counter(SelfTestRequest request)
    {
        if (!environment.IsDevelopment())
        {
            throw ApiException.NotFound("The self test is only there in development mode.");
        }

        const string script = """
            for ((i = 1; i <= $1; i++)); do
              printf '\033[32mtick\033[0m %s of %s\n' "$i" "$1"
              sleep 1
            done
            echo "this line goes to stderr" >&2
            exit "$2"
            """;
        return new ProcessSpec("bash", "-c", script, "self-test", Math.Clamp(request.Seconds, 1, 3600).ToString(), request.Fail ? "3" : "0");
    }
}
