using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Transfer;

[ApiController]
[Route("api/transfer")]
public sealed class TransferController(ExportService export, ImportService import) : ControllerBase
{
    /// <summary>
    /// Kestrel's own limit is 30 MB. Room for the longest text that is taken (<see cref="ImportService.MaxLength"/>), which grows when it is
    /// packed into the request: every quote and line break takes two characters there.
    /// </summary>
    private const int MaxRequest = 50 * 1024 * 1024;

    [HttpGet("export")]
    public async Task<ExportSummary> Summary(bool withoutSshKeys = false, bool withoutS3 = false, bool withoutNotifications = false) =>
        ExportService.Summarize(await export.CreateAsync(withoutSshKeys, withoutS3, withoutNotifications));

    [HttpPost("export")]
    public Task<ExportResult> Export(ExportRequest request) => export.WriteAsync(request);

    /// <summary>The same file as text, to download, show or copy in the browser. A POST, so that no other web page can ask for it.</summary>
    [HttpPost("export/text")]
    public async Task<ExportText> Text(bool withoutSshKeys = false, bool withoutS3 = false, bool withoutNotifications = false) =>
        new((await export.CreateAsync(withoutSshKeys, withoutS3, withoutNotifications)).ToJson());

    [HttpPost("import/preview")]
    [RequestSizeLimit(MaxRequest)]
    public Task<ImportPreview> Preview(ImportRequest request) => import.PreviewAsync(request);

    [HttpPost("import")]
    [RequestSizeLimit(MaxRequest)]
    public Task<ImportResult> Import(ImportRequest request) => import.ApplyAsync(request);
}
