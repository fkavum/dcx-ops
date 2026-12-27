using Microsoft.AspNetCore.Mvc;

namespace Main.Features.S3;

[ApiController]
[Route("api/s3")]
public sealed class S3Controller(S3Settings settings) : ControllerBase
{
    [HttpPut]
    public S3Status Save(S3Form request) => settings.Save(request);

    /// <summary>With the values of the form; writes, reads and deletes one small object under the prefix.</summary>
    [HttpPost("test")]
    public Task<S3TestResult> Test(S3Form request, CancellationToken cancellationToken) => settings.TestAsync(request, cancellationToken);
}
