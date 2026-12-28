using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Projects;

/// <summary>
/// Below a project the address is the place in its file: /api/projects/shop/services/web/environments/prod/logSources/docker. POST to a list
/// adds, PUT to an entry changes the fields that are sent, DELETE removes, PUT {"order": […]} to a list sorts it. With ?validateOnly=true
/// everything is checked and nothing is written.
/// </summary>
[ApiController]
[Route("api/projects")]
public sealed class ProjectsController(ProjectCatalog catalog, ProjectEditor editor) : ControllerBase
{
    [HttpGet]
    public IReadOnlyList<ProjectListEntry> List() => catalog.List();

    [HttpGet("{id}")]
    public JsonResult Get(string id) => ProjectPlaces.Masked(editor.Get(id));

    [HttpPost]
    public JsonResult Create(CreateProjectRequest request, bool validateOnly) => ProjectPlaces.Masked(catalog.Create(request, validateOnly));

    [HttpPut]
    public IReadOnlyList<ProjectListEntry> Sort(OrderRequest request) => catalog.Sort(request.Order);

    [HttpPut("{id}")]
    public JsonResult Update(string id, JsonObject form, bool validateOnly) => ProjectPlaces.Masked(editor.Update(id, [], form, validateOnly));

    [HttpDelete("{id}")]
    public IReadOnlyList<ProjectListEntry> Remove(string id, bool? keepFile, bool force, bool validateOnly)
    {
        catalog.Remove(id, keepFile, force, validateOnly);
        return catalog.List();
    }

    /// <summary>Moves the definition between the config folder and a repository.</summary>
    [HttpPut("{id}/file")]
    public JsonResult Move(string id, MoveProjectRequest request, bool validateOnly) => ProjectPlaces.Masked(catalog.Move(id, request, validateOnly));

    [HttpPost("{id}/{**path}")]
    public JsonResult AddTo(string id, string path, JsonObject form, bool validateOnly) => ProjectPlaces.Post(editor, id, path, form, validateOnly);

    [HttpPut("{id}/{**path}")]
    public JsonResult UpdateAt(string id, string path, JsonObject form, bool validateOnly) => ProjectPlaces.Put(editor, id, path, form, validateOnly);

    [HttpDelete("{id}/{**path}")]
    public JsonResult RemoveAt(string id, string path, bool validateOnly) => ProjectPlaces.Masked(editor.Remove(id, ProjectPlaces.Split(path), validateOnly));
}

/// <summary>The scripts and repositories that belong to no project, with the same addresses: /api/general/scripts/build/args.</summary>
[ApiController]
[Route("api/general")]
public sealed class GeneralController(ProjectEditor editor) : ControllerBase
{
    [HttpGet]
    public JsonResult Get() => ProjectPlaces.Masked(editor.Get(null));

    [HttpPut]
    public JsonResult Update(JsonObject form, bool validateOnly) => ProjectPlaces.Masked(editor.Update(null, [], form, validateOnly));

    [HttpPost("{**path}")]
    public JsonResult AddTo(string path, JsonObject form, bool validateOnly) => ProjectPlaces.Post(editor, null, path, form, validateOnly);

    [HttpPut("{**path}")]
    public JsonResult UpdateAt(string path, JsonObject form, bool validateOnly) => ProjectPlaces.Put(editor, null, path, form, validateOnly);

    [HttpDelete("{**path}")]
    public JsonResult RemoveAt(string path, bool validateOnly) => ProjectPlaces.Masked(editor.Remove(null, ProjectPlaces.Split(path), validateOnly));
}

/// <summary>What both controllers do with an address.</summary>
internal static class ProjectPlaces
{
    private const string Duplicate = "duplicate";

    public static JsonResult Masked(ProjectAnswer answer) => new(answer, SecretMask.JsonOptions);

    /// <summary>ASP.NET has decoded everything but the slash, which a repository folder can hold.</summary>
    public static List<string> Split(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase)).ToList();

    public static JsonResult Post(ProjectEditor editor, string? project, string path, JsonObject form, bool validateOnly)
    {
        List<string> parts = Split(path);
        return Masked(parts.Count % 2 == 1 && parts.Count > 1 && parts[^1] == Duplicate
            ? editor.Duplicate(project, parts[..^1], form, validateOnly)
            : editor.Add(project, parts, form, validateOnly));
    }

    public static JsonResult Put(ProjectEditor editor, string? project, string path, JsonObject form, bool validateOnly)
    {
        List<string> parts = Split(path);
        return Masked(form["order"] is JsonArray order && form.All(field => field.Key is "order" or "groups")
            ? editor.Sort(project, parts, Read<List<string>>(order)!, Read<Dictionary<string, string?>>(form["groups"]), validateOnly)
            : editor.Update(project, parts, form, validateOnly));

        static T? Read<T>(JsonNode? node) where T : class
        {
            try
            {
                return node?.Deserialize<T>(AppJson.Options);
            }
            catch (JsonException e)
            {
                throw ApiException.BadRequest($"The order cannot be read: {e.Message}");
            }
        }
    }
}
