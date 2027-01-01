using Main.Core.Common;
using Main.Features.Ssh.Alias;
using Main.Features.Ssh.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Ssh;

[ApiController]
[Route("api/ssh")]
public sealed class SshController(SshSetupService setup, SshKeyService keys, SshHostSettings hosts, SshFolder folder, AliasService alias) : ControllerBase
{
    [HttpGet]
    public SshStatus Get() => setup.GetStatus();

    [HttpPost("config")]
    public Task<SshStatus> WriteConfig() => After(folder.WriteConfigAsync());

    // ---- keys

    [HttpPost("keys/generate")]
    public Task<SshStatus> GenerateKey(KeyNameRequest request) => After(keys.GenerateAsync(request.Name));

    [HttpPost("keys/import")]
    public Task<SshStatus> ImportKey(AddKeyRequest request) => After(keys.ImportAsync(request));

    [HttpPost("keys/{name}/rename")]
    public Task<SshStatus> RenameKey(string name, KeyNameRequest request) => After(keys.RenameAsync(name, request.Name));

    [HttpPost("keys/{name}/default")]
    public Task<SshStatus> SetDefaultKey(string name) => After(keys.SetDefaultAsync(name));

    [HttpPost("keys/{name}/export")]
    public ExportKeyResult ExportKey(string name, ExportKeyRequest request) => keys.Export(name, request);

    [HttpDelete("keys/{name}")]
    public Task<SshStatus> DeleteKey(string name) => After(keys.DeleteAsync(name));

    // ---- hosts

    [HttpPost("hosts")]
    public Task<SshStatus> AddHost(HostForm request) => After(hosts.SaveAsync(null, request));

    [HttpPut("hosts/{name}")]
    public Task<SshStatus> ChangeHost(string name, HostForm request) => After(hosts.SaveAsync(name, request));

    /// <summary>For this PC, too, which has no other settings.</summary>
    [HttpPut("hosts/{name}/label")]
    public SshStatus SetHostLabel(string name, HostLabelRequest request)
    {
        hosts.SetLabel(name, request.Label);
        return setup.GetStatus();
    }

    [HttpDelete("hosts/{name}")]
    public Task<SshStatus> RemoveHost(string name) => After(hosts.RemoveAsync(name));

    [HttpPost("hosts/{name}/scan")]
    public Task<HostScan> Scan(string name) => setup.ScanAsync(name);

    [HttpPost("hosts/{name}/trust")]
    public Task<SshStatus> Trust(string name, TrustRequest request) => After(setup.TrustAsync(name, request.Fingerprints));

    [HttpPost("hosts/{name}/install")]
    public Task<SshResult> Install(string name) => setup.InstallKeyAsync(name);

    [HttpPost("hosts/{name}/test")]
    public Task<SshResult> Test(string name) => setup.TestAsync(name);

    // ---- terminal alias

    [HttpGet("alias")]
    public Task<AliasStatus> GetAlias() => alias.GetStatusAsync();

    /// <summary>What setting it would change; without shells, what removing it would.</summary>
    [HttpGet("alias/plan")]
    public Task<AliasPlan> PlanAlias([FromQuery] AliasRequest request) => alias.PlanAsync(request);

    [HttpPut("alias")]
    public Task<AliasStatus> SetAlias(AliasRequest request) => request.Shells is { Count: > 0 }
        ? alias.ApplyAsync(request)
        : throw ApiException.BadRequest("Choose at least one shell.");

    [HttpDelete("alias")]
    public Task<AliasStatus> RemoveAlias() => alias.ApplyAsync(new AliasRequest(null, false, []));

    private async Task<SshStatus> After(Task change)
    {
        await change;
        return setup.GetStatus();
    }
}
