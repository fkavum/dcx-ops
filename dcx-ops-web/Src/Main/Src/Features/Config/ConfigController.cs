using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Config;

public sealed record ConfigResponse(
    EConfigStatus Status, string Path, string ExamplePath, string? Error, IReadOnlyList<string> Warnings, AppConfig Config, IReadOnlyList<ProjectFile> ProjectFiles);

public sealed record ProjectsRootRequest(string Path);

[ApiController]
[Route("api/config")]
public sealed class ConfigController(IConfigStore configStore, AppPaths paths) : ControllerBase
{
    /// <summary>Always answers, also without a config file; secrets are masked.</summary>
    [HttpGet]
    public JsonResult Get()
    {
        ConfigSnapshot snapshot = configStore.Current;
        var response = new ConfigResponse(
            snapshot.Status, paths.ConfigFile, paths.ExampleConfigFile, snapshot.Error, snapshot.Warnings, snapshot.Config, snapshot.ProjectFiles);
        return new JsonResult(response, SecretMask.JsonOptions);
    }

    /// <summary>What was made of a config of an earlier version; empty when that never happened.</summary>
    [HttpGet("conversion")]
    public ConversionReport? GetConversion() => configStore.LastConversion;

    [HttpGet("paths")]
    public PathReport GetPaths() => PathReporter.Create(configStore.Config);

    /// <summary>What would be found under another projects root. Changes nothing.</summary>
    [HttpPost("paths/preview")]
    public PathReport PreviewPaths(ProjectsRootRequest request)
    {
        // The snapshot is shared, so the changed value goes into a copy of the outer object only.
        AppConfig config = configStore.Config;
        string root = request.Path.Trim();
        string? problem = PathReporter.FindRootProblem(root);
        return problem != null
            ? new PathReport(root, problem, [])
            : PathReporter.Create(new AppConfig { ProjectsRoot = root, Hosts = config.Hosts, Projects = config.Projects, General = config.General });
    }

    [HttpPut("projects-root")]
    public PathReport SetProjectsRoot(ProjectsRootRequest request)
    {
        string root = request.Path.Trim();
        if (PathReporter.FindRootProblem(root) is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }

        return PathReporter.Create(configStore.Update(text => ConfigText.SetSection(text, "projectsRoot", JsonValue.Create(root)!)));
    }
}
