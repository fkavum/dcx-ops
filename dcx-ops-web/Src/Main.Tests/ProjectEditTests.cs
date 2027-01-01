using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;
using Main.Features.Logs;
using Main.Features.Projects;
using Main.Features.Scripts;
using Main.Features.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Main.Tests;

/// <summary>Changing projects through HTTP, as the page does.</summary>
public sealed class ProjectEditTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public ProjectEditTests()
    {
        _app.WriteConfig($$"""
            { "projectsRoot": {{JsonSerializer.Serialize(_app.Root)}}, "ssh": { "dir": {{JsonSerializer.Serialize(_app.FakeSshDir())}} },
              "hosts": [ { "name": "far", "address": "far.example", "user": "me" }, { "name": "git", "kind": "git", "address": "g.example", "user": "git" } ],
              "general": { "rootPath": ".", "repos": [ { "folder": "tools", "url": "u" } ] },
              "mysqlTargets": [ { "name": "shop-dev", "mode": "container", "container": "m", "host": "far", "environment": "dev" } ],
              "projects": [ { "id": "shop" }, { "id": "other" } ] }
            """);
        _app.WriteProject("shop", """
            {
              // my notes
              "id": "shop", "name": "Shop", "rootPath": "shop", "later": 1,
              "environments": [ { "name": "local", "kind": "local" }, { "name": "dev", "kind": "development", "host": "far" } ],
              "services": [ { "name": "web", "later": 2, "environments": [ { "environment": "dev", "logSources": [ { "name": "docker", "container": "w" } ] } ] } ],
              "modes": [ { "id": "docker", "start": { "script": "up", "omitArgs": ["fast"] } } ],
              "stop": { "kind": "script", "script": "up" },
              "scripts": [ { "id": "up", "path": "up.sh", "service": "web", "env": { "TOKEN": "tk-1", "PLAIN": "p" }, "args": [ { "name": "fast", "type": "flag", "format": "--fast" } ] },
                           { "id": "deploy", "path": "/srv/deploy.sh", "environment": "dev" } ],
              "databases": [ "shop-dev" ], "sharedRepos": [ "tools" ]
            }
            """);
        _app.WriteProject("other", """{ "id": "other", "sharedRepos": [ "tools" ] }""");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in _app.Settings)
            {
                builder.UseSetting(key, value);
            }
        });
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _factory.Dispose();
        _app.Dispose();
    }

    private ProjectConfig Shop => _app.Config.Current.Config.FindProject("shop")!;
    private string ShopText => File.ReadAllText(_app.ProjectPath("shop"));

    private async Task<(HttpStatusCode Status, JsonObject Body)> SendAsync(string method, string path, string? json = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), "/api/" + path) { Content = json == null ? null : new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        HttpResponseMessage response = await _client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonNode.Parse(text) as JsonObject ?? []);
    }

    private async Task<JsonObject> OkAsync(string method, string path, string? json = null)
    {
        (HttpStatusCode status, JsonObject body) = await SendAsync(method, path, json);
        Assert.True(status == HttpStatusCode.OK, $"{method} {path}: {(int)status} {body.ToJsonString()}");
        return body;
    }

    /// <summary>The refused fields, as "field: message".</summary>
    private async Task<List<string>> RefusedAsync(string method, string path, string json, HttpStatusCode expected = HttpStatusCode.BadRequest)
    {
        string before = ShopText;
        (HttpStatusCode status, JsonObject body) = await SendAsync(method, path, json);
        Assert.True(status == expected, $"{method} {path}: {(int)status} {body.ToJsonString()}");
        Assert.Equal(before, ShopText);
        return (body["fields"] as JsonArray ?? []).Select(item => $"{item!["field"]}: {item["message"]}").ToList();
    }

    private async Task<List<string>> UsedByAsync(string path)
    {
        (HttpStatusCode status, JsonObject body) = await SendAsync("DELETE", path);
        Assert.Equal(HttpStatusCode.Conflict, status);
        return (body["usedBy"] as JsonArray ?? []).Select(item => item!.ToString()).ToList();
    }

    // ---- entries

    [Fact]
    public async Task AService_BringsItsNewModes_AllOrNothing()
    {
        const string modes = """ "newModes": [ { "id": "source", "name": "From source", "runsIn": "process" } ] """;
        string before = ShopText;

        // Nothing is saved while the form is only checked, or when the service itself is wrong.
        await OkAsync("POST", "projects/shop/services?validateOnly=true", $$"""{ "name": "api", {{modes}}, "start": [ { "mode": "source", "command": { "program": "run" } } ] }""");
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("POST", "projects/shop/services", $$"""{ "name": "api", {{modes}}, "start": [ { "mode": "source" } ] }""")).Status);
        Assert.Equal(before, ShopText);

        await OkAsync("POST", "projects/shop/services", $$"""{ "name": "api", {{modes}}, "start": [ { "mode": "source", "command": { "program": "run" } } ] }""");
        Assert.Equal(["docker", "source"], Shop.Modes.Select(mode => mode.Id));
        Assert.Equal("source", Shop.Services.Single(service => service.Name == "api").Start[0].Mode);
        Assert.DoesNotContain("newModes", ShopText);

        (HttpStatusCode status, JsonObject body) = await SendAsync("PUT", "projects/shop/services/web", $$"""{ {{modes}} }""");
        Assert.Equal((HttpStatusCode.BadRequest, "newModes[0].id"), (status, body["fields"]![0]!["field"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("POST", "projects/shop/environments", "Dev")]
    [InlineData("POST", "projects/shop/environments", "LOCAL")]
    [InlineData("PUT", "projects/shop/environments/dev", "Local")]
    public async Task AnEnvironment_WithTheNameOfAnotherInOtherLetters_IsTaken(string method, string path, string name)
    {
        (HttpStatusCode status, JsonObject body) = await SendAsync(method, path, $$"""{ "name": "{{name}}" }""");

        Assert.Equal((HttpStatusCode.Conflict, "name"), (status, body["fields"]![0]!["field"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Services_AreAddedChangedSortedAndRemoved()
    {
        JsonObject answer = await OkAsync("POST", "projects/shop/services", """{ "name": " api ", "description": "", "environments": [ { "environment": "local", "container": "api-c", "ports": [8080] } ] }""");
        Assert.True((bool)answer["saved"]!);
        Assert.Equal("api", answer["project"]!["services"]![1]!["name"]!.ToString());

        await OkAsync("PUT", "projects/shop/services/api", """{ "description": "The API" }""");
        Assert.Equal(("The API", "api-c"), (Shop.Services[1].Description, Shop.Services[1].Local.Container)); // what was not sent stays
        await OkAsync("PUT", "projects/shop/services/api/environments/local", """{ "container": null }""");
        Assert.Null(Shop.Services[1].Local.Container);

        await OkAsync("PUT", "projects/shop/services", """{ "order": ["api", "web"] }""");
        Assert.Equal(["api", "web"], Shop.Services.Select(service => service.Name));
        await RefusedAsync("PUT", "projects/shop/services", """{ "order": ["api"] }""", HttpStatusCode.Conflict);

        await OkAsync("DELETE", "projects/shop/services/api");
        Assert.Equal("web", Assert.Single(Shop.Services).Name);
        Assert.Contains("// my notes", ShopText);
        Assert.Contains("\"later\": 2", ShopText);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("PUT", "projects/shop/services/api", "{}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("POST", "projects/shop/nothing", "{}")).Status);
    }

    [Fact]
    public async Task Errors_NameTheField()
    {
        Assert.Equal(["ports: there is no field of this name"], await RefusedAsync("POST", "projects/shop/services", """{ "name": "x", "ports": [1] }"""));
        Assert.Equal(["environments[0].ports: must be a list of whole numbers"], await RefusedAsync("POST", "projects/shop/services", """{ "name": "x", "environments": [ { "environment": "local", "ports": ["a"] } ] }"""));
        Assert.Equal(["environments[0].ports[1]: 70000 is not a port"], await RefusedAsync("POST", "projects/shop/services", """{ "name": "x", "environments": [ { "environment": "local", "ports": [1, 70000] } ] }"""));
        Assert.Equal(["name: is already used"], await RefusedAsync("POST", "projects/shop/services", """{ "name": "web" }""", HttpStatusCode.Conflict));
        Assert.Equal(["name: enter a name"], await RefusedAsync("POST", "projects/shop/services", "{}"));
        Assert.Equal(["kind: must be one of local, development, staging, production, other"], await RefusedAsync("PUT", "projects/shop/environments/dev", """{ "kind": "red" }"""));
        Assert.Contains("host: host \"nowhere\" is not in hosts", await RefusedAsync("PUT", "projects/shop/environments/dev", """{ "host": "nowhere" }"""));
        Assert.Contains("host: \"git\" is a git server; nothing can run there", await RefusedAsync("PUT", "projects/shop/environments/dev", """{ "host": "git" }"""));
        Assert.Equal(["url: \"x\" is not an http or https address"], await RefusedAsync("POST", "projects/shop/environments/dev/endpoints", """{ "name": "api", "url": "x" }"""));
        Assert.Equal(["path: %DATE:HH%: a date may only hold yyyy, yy, MM, dd and the characters - _ ."],
            await RefusedAsync("POST", "projects/shop/services/web/environments/local/logSources", """{ "name": "f", "type": "file", "path": "%DATE:HH%.log" }"""));
        Assert.Equal(["command.program: enter a program, or a line for the shell"], await RefusedAsync("POST", "projects/shop/services/web/start", """{ "mode": "docker", "kind": "command" }"""));
        Assert.Equal(["mode: there is no mode \"x\" in this project"], await RefusedAsync("POST", "projects/shop/services/web/start", """{ "mode": "x", "command": { "shell": "true" } }"""));
        Assert.Equal(["args[0].choices: enter at least one choice", "args[1].default: must be at most 5", "args[2].format: must hold {value}, which stands for what is entered"],
            await RefusedAsync("PUT", "projects/shop/scripts/deploy", """
                { "args": [ { "name": "a", "type": "choice" }, { "name": "b", "type": "number", "max": 5, "default": "6" }, { "name": "c", "format": "--c" } ] }
                """));
    }

    [Fact]
    public async Task ValidateOnly_ChecksAndWritesNothing()
    {
        string before = ShopText;
        JsonObject answer = await OkAsync("POST", "projects/shop/services?validateOnly=true", """{ "name": "new" }""");
        Assert.False((bool)answer["saved"]!);
        Assert.Equal(2, answer["project"]!["services"]!.AsArray().Count);
        Assert.Equal(before, ShopText);
        await RefusedAsync("POST", "projects/shop/services?validateOnly=true", """{ "name": "a/b" }""");
    }

    [Fact]
    public async Task WhatWasWrongBefore_DoesNotBlockOtherChanges_ButItsOwnFormDoes()
    {
        _app.WriteProject("shop", ShopText.Replace("\"host\": \"far\"", "\"host\": \"elsewhere\"")); // from a PC with another name for it
        JsonObject answer = await OkAsync("POST", "projects/shop/services", """{ "name": "new" }""");
        Assert.Contains(answer["issues"]!.AsArray(), issue => issue!["path"]!.ToString() == "environments[1].host" && issue["severity"]!.ToString() == "reference");
        await OkAsync("PUT", "projects/shop/environments/dev", """{ "description": "d" }""");
        await RefusedAsync("PUT", "projects/shop/environments/dev", """{ "description": "e", "host": "elsewhere" }""");
        await OkAsync("PUT", "projects/shop/environments/dev", """{ "host": "far" }""");
    }

    // ---- environments

    [Fact]
    public async Task Local_CanBeChanged_NotRemovedOrRenamed()
    {
        await OkAsync("PUT", "projects/other/environments/local", """{ "color": "teal" }"""); // not in the file yet
        ProjectConfig other = _app.Config.Current.Config.FindProject("other")!;
        Assert.Equal(("local", "teal"), (Assert.Single(other.Environments).Name, other.Environments[0].Color));

        (HttpStatusCode status, JsonObject body) = await SendAsync("DELETE", "projects/shop/environments/local");
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("cannot", body["error"]!.ToString().Replace("not removed", "cannot"));
        Assert.Contains("keeps its name", Assert.Single(await RefusedAsync("PUT", "projects/shop/environments/local", """{ "name": "here" }""")));
        Assert.Contains("kind: ", Assert.Single(await RefusedAsync("PUT", "projects/shop/environments/local", """{ "kind": "production" }""")));
        Assert.Contains("host: ", Assert.Single(await RefusedAsync("PUT", "projects/shop/environments/local", """{ "host": "far" }""")));
        Assert.Contains("kind: ", Assert.Single(await RefusedAsync("PUT", "projects/shop/environments/dev", """{ "kind": "local" }""")));
    }

    [Fact]
    public async Task RenamingAnEnvironment_IsFollowed_AndRemovingOneInUseIsRefused()
    {
        Assert.Equal(["services/web", "scripts/deploy", "databases/shop-dev"], await UsedByAsync("projects/shop/environments/dev"));

        await OkAsync("PUT", "projects/shop/environments/dev", """{ "name": "test", "kind": "staging" }""");

        Assert.Equal(("test", "test"), (Shop.Services[0].Environments[0].Environment, Shop.Scripts[1].Environment));
        Assert.Equal("test", _app.Config.Current.Config.FindMysqlTarget("shop-dev")!.Environment);

        await OkAsync("POST", "projects/shop/environments", """{ "name": "prod", "kind": "production", "host": "far" }""");
        await RefusedAsync("PUT", "projects/shop/environments/prod", """{ "name": "test" }""", HttpStatusCode.Conflict);
        await OkAsync("DELETE", "projects/shop/environments/prod");
    }

    // ---- scripts

    [Fact]
    public async Task Scripts_KeepMaskedValues_AreCopied_AndFollowedByModes()
    {
        await OkAsync("PUT", "projects/shop/scripts/up", $$"""{ "id": "start", "env": { "TOKEN": "{{SecretMask.Mask}}", "NEW": "n" } }""");
        Assert.Equal(["NEW=n", "TOKEN=tk-1"], Shop.Scripts[0].Env.Select(item => $"{item.Key}={item.Value}").Order());
        Assert.Equal(("start", "start"), (Shop.Modes[0].Start!.Script, Shop.Stop!.Script));
        Assert.Contains("env: enter the value of \"X\"", await RefusedAsync("PUT", "projects/shop/scripts/start", $$"""{ "env": { "X": "{{SecretMask.Mask}}" } }"""));
        Assert.Equal(["modes/docker", "stop"], await UsedByAsync("projects/shop/scripts/start"));

        JsonObject answer = await OkAsync("POST", "projects/shop/scripts/start/duplicate", """{ "id": "copy", "name": "Copy" }""");
        Assert.Equal(["start", "copy", "deploy"], Shop.Scripts.Select(script => script.Id));
        Assert.Equal("tk-1", Shop.Scripts[1].Env["TOKEN"]);
        Assert.DoesNotContain("tk-1", answer.ToJsonString());

        await OkAsync("PUT", "projects/shop/scripts/start/args/fast", """{ "name": "quick" }""");
        Assert.Equal("quick", Shop.Modes[0].Start!.OmitArgs[0]);
        await OkAsync("POST", "projects/shop/scripts/start/args", """{ "name": "n", "type": "number", "min": 1, "format": "-n{value}", "required": true }""");
        await OkAsync("PUT", "projects/shop/scripts/start/args", """{ "order": ["n", "quick"] }""");
        Assert.Equal(["n", "quick"], Shop.Scripts[0].Args.Select(arg => arg.Name));
        await OkAsync("DELETE", "projects/shop/scripts/start/args/quick");
        Assert.Empty(Shop.Modes[0].Start!.OmitArgs);

        await OkAsync("DELETE", "projects/shop/stop");
        await OkAsync("PUT", "projects/shop/modes/docker", """{ "start": null }""");
        await OkAsync("DELETE", "projects/shop/scripts/start");
        Assert.Equal(["scripts/copy"], await UsedByAsync("projects/shop/services/web"));
        await OkAsync("PUT", "projects/shop/services/web", """{ "name": "www" }""");
        Assert.Equal("www", Shop.Scripts[0].Service);
    }

    [Fact]
    public async Task ScriptPreview_TakesAForm_AndEveryKindOfArgument()
    {
        File.WriteAllText(_app.PathOf("tool.sh"), "");
        const string draft = """
            { "id": "t", "path": "../tool.sh", "args": [ { "name": "text", "format": "--t={value}" }, { "name": "num", "type": "number", "min": 1, "max": 9.5, "default": "2" },
              { "name": "pick", "type": "choice", "choices": ["a", "b"], "default": "b" }, { "name": "on", "type": "flag", "format": "--on", "default": "true" },
              { "name": "always", "type": "fixed", "format": "--yes" }, { "name": "rest", "type": "extra" } ] }
            """;
        string Request(string args) => $$"""{ "project": "shop", "args": {{args}}, "draft": {{draft}} }""";

        JsonObject preview = await OkAsync("POST", "scripts/preview", Request("""{ "text": "x y", "rest": "'a b' c" }"""));
        Assert.Equal($"bash {_app.PathOf("tool.sh")} '--t=x y' 2 b --on --yes 'a b' c", preview["commandLine"]!.ToString());
        Assert.Contains("must be at most 9.5", (await OkAsync("POST", "scripts/preview", Request("""{ "num": "10" }""")))["problem"]!.ToString());
        Assert.Contains("is not a number", (await OkAsync("POST", "scripts/preview", Request("""{ "num": "1e3" }""")))["problem"]!.ToString());
        Assert.Contains("must be true or false", (await OkAsync("POST", "scripts/preview", """{ "project": "shop", "script": "up", "draft": { "confirm": "maybe" } }"""))["problem"]!.ToString());

        // A run takes nothing from the request but names and values.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("POST", "scripts/run", Request("{}"))).Status);
        JsonObject remote = await OkAsync("POST", "scripts/preview", """{ "project": "shop", "script": "deploy" }""");
        Assert.Equal(("far", "/srv"), (remote["host"]!.ToString(), remote["workingDirectory"]!.ToString()));
    }

    [Fact]
    public async Task ArgsSentAtOnce_KeepWhatModesRefersTo()
    {
        // A new name together with everything else; unknown fields of the stored argument stay.
        await OkAsync("PUT", "projects/shop/scripts/up", """{ "args": [ { "name": "all", "type": "fixed", "format": "--all" }, { "name": "quick", "was": "fast", "help": "h" } ] }""");
        Assert.Equal(["quick"], Shop.Modes[0].Start!.OmitArgs);
        Assert.Equal(("quick", "--fast", "h"), (Shop.Scripts[0].Args[1].Name, Shop.Scripts[0].Args[1].Format, Shop.Scripts[0].Args[1].Help));
        Assert.DoesNotContain("\"was\"", ShopText);

        // Two change names with each other, and one of them is removed later.
        await OkAsync("PUT", "projects/shop/modes/docker", """{ "start": { "omitArgs": ["quick", "all"] } }""");
        await OkAsync("PUT", "projects/shop/scripts/up", """{ "args": [ { "name": "quick", "was": "all" }, { "name": "all", "was": "quick" } ] }""");
        Assert.Equal(["all", "quick"], Shop.Modes[0].Start!.OmitArgs);
        Assert.Equal(["--all", "--fast"], Shop.Scripts[0].Args.Select(arg => arg.Format));
        await OkAsync("PUT", "projects/shop/scripts/up", """{ "args": [ { "name": "quick" } ] }""");
        Assert.Equal(["quick"], Shop.Modes[0].Start!.OmitArgs);

        Assert.Contains("was: there is no field of this name", await RefusedAsync("PUT", "projects/shop/scripts/up", """{ "was": "x" }"""));
    }

    [Fact]
    public async Task ScriptOrder_TakesNewGroups_InOneStep()
    {
        await OkAsync("PUT", "projects/shop/scripts", """{ "order": ["deploy", "up"], "groups": { "up": "Run", "deploy": "Release" } }""");
        Assert.Equal(["deploy Release", "up Run"], Shop.Scripts.Select(script => $"{script.Id} {script.Group}"));
        await OkAsync("PUT", "projects/shop/scripts", """{ "order": ["deploy", "up"], "groups": { "up": null } }""");
        Assert.Null(Shop.Scripts[1].Group);
        string before = ShopText;
        await OkAsync("PUT", "projects/shop/scripts", """{ "order": ["deploy", "up"], "groups": {} }""");
        Assert.Equal(before, ShopText);

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("PUT", "projects/shop/scripts", """{ "order": ["deploy", "up"], "groups": { "x": "Run" } }""")).Status);
        await RefusedAsync("PUT", "projects/shop/services", """{ "order": ["web"], "groups": { "web": "Run" } }""");
        await RefusedAsync("PUT", "projects/shop/scripts", """{ "order": ["deploy", "up"], "groups": 1 }""");
    }

    [Theory]
    [InlineData("""{ "name": "a", "type": "choice", "choices": ["x", " ", "x"] }""", "args[0].choices[1]: enter a value", "args[0].choices[2]: \"x\" is there twice")]
    [InlineData("""{ "name": "a", "type": "choice", "choices": ["x"], "choiceLabels": { "y": "Y" } }""", "args[0].choiceLabels: \"y\" is not one of the choices")]
    [InlineData("""{ "name": "a", "type": "choice", "choices": ["x"], "multiple": true, "default": "x\nz" }""", "args[0].default: \"z\" is not one of the choices")]
    [InlineData("""{ "name": "a", "type": "flag", "format": "--a", "multiple": true }""", "args[0].multiple: only for text, number and choice")]
    [InlineData("""{ "name": "a", "format": "--a 'b {value}" }""", "args[0].format: a quote is not closed")]
    [InlineData("""{ "name": "a", "type": "host", "format": "--a", "multiple": true }""", "args[0].format: must hold {value}, which stands for what is entered", "args[0].multiple: only for text, number and choice")]
    [InlineData("""{ "name": "a", "type": "host", "default": "nowhere" }""", "args[0].default: host \"nowhere\" is not in hosts")]
    [InlineData("""{ "name": "a", "type": "host", "default": "git" }""", "args[0].default: \"git\" is a git server; nothing can run there")]
    [InlineData("""{ "name": "a", "type": "host", "kinds": ["local"], "default": "far" }""", "args[0].default: \"far\" is a remote host, which cannot be chosen here")]
    [InlineData("""{ "name": "a", "type": "host", "kinds": ["remote", "git"] }""", "args[0].kinds: local or remote; nothing can run on a git server")]
    [InlineData("""{ "name": "a", "type": "host", "kinds": ["cloud"] }""", "args[0].kinds: must be a list of local and remote")]
    [InlineData("""{ "name": "a", "kinds": ["remote"] }""", "args[0].kinds: only for the type host")]
    [InlineData("""{ "name": "a", "type": "choice", "list": "nowhere" }""", "args[0].list: there is no list \"nowhere\" in this project")]
    [InlineData("""{ "name": "a", "type": "choice", "list": "x", "choices": ["y"] }""", "args[0].list: either a list of the project or choices of its own, not both")]
    [InlineData("""{ "name": "a", "type": "host", "list": "x" }""", "args[0].list: only for the type choice")]
    [InlineData("""{ "name": "a", "type": "secret", "variable": "A", "list": "x" }""", "args[0].list: only for the type choice")]
    [InlineData("""{ "name": "a", "type": "hostLabel" }""", "args[0].host: enter the name of the argument of the type host whose machine is meant")]
    [InlineData("""{ "name": "a", "type": "hostLabel", "host": "far" }""", "args[0].host: there is no argument \"far\" in this script")]
    [InlineData("""{ "name": "a", "type": "hostLabel", "host": "b" }, { "name": "b" }""", "args[0].host: the argument \"b\" is not of the type host")]
    [InlineData("""{ "name": "a", "type": "hostLabel", "host": "a" }""", "args[0].host: the argument \"a\" is not of the type host")]
    [InlineData("""{ "name": "b", "type": "host" }, { "name": "a", "type": "hostLabel", "host": "b", "format": "--a" }""", "args[1].format: must hold {value}, which stands for the label")]
    [InlineData("""{ "name": "b", "type": "host" }, { "name": "a", "type": "hostLabel", "host": "b", "default": "prod", "kinds": ["local"] }""", "args[1].kinds: only for the type host", "args[1].default: the label is that of the chosen machine, so it has no default")]
    [InlineData("""{ "name": "b", "type": "host", "host": "b" }""", "args[0].host: only for the type hostLabel")]
    [InlineData("""{ "name": "a", "type": "secret", "variable": "A", "host": "b" }""", "args[0].host: only for the type hostLabel")]
    [InlineData("""{ "name": "a", "type": "flag", "format": "--a", "multiline": true }""", "args[0].multiline: only for the type secret")]
    public async Task WrongArguments_AreRefusedAtTheirField(string arg, params string[] expected) =>
        Assert.Equal(expected, await RefusedAsync("POST", "projects/shop/scripts", $$"""{ "id": "n", "path": "n.sh", "args": [ {{arg}} ] }"""));

    [Fact]
    public async Task General_HasTheSameAddresses()
    {
        await OkAsync("POST", "general/scripts", """{ "id": "check", "path": "check.sh" }""");
        await OkAsync("POST", "general/scripts/check/args", """{ "name": "all", "type": "fixed", "format": "--all" }""");
        Assert.Equal("--all", _app.Config.Current.Config.General.Scripts[0].Args[0].Format);
        (_, JsonObject body) = await SendAsync("PUT", "general/scripts/check", """{ "environment": "dev" }""");
        Assert.Contains("belongs to no project", body["fields"]![0]!["message"]!.ToString());

        Assert.Equal(["projects/shop/sharedRepos", "projects/other/sharedRepos"], await UsedByAsync("general/repos/tools"));
        await OkAsync("PUT", "general/repos/tools", """{ "folder": "libs/tools" }""");
        Assert.Equal(["libs/tools"], Shop.SharedRepos);
        await OkAsync("PUT", "general/repos/libs%2Ftools", """{ "branch": "main" }""");
        Assert.Equal("main", _app.Config.Current.Config.General.Repos[0].Branch);
    }

    // ---- projects and their files

    [Fact]
    public async Task Projects_AreCreatedRenamedMovedAndRemoved()
    {
        await RefusedAsync("POST", "projects", """{ "id": "Not Good" }""");
        await RefusedAsync("POST", "projects", """{ "id": "shop" }""", HttpStatusCode.Conflict);
        await RefusedAsync("POST", "projects", """{ "id": "new", "file": "no-such-folder" }""");
        JsonObject created = await OkAsync("POST", "projects", """{ "id": "new", "name": "New one", "rootPath": "new" }""");
        Assert.Equal("local", created["project"]!["environments"]![0]!["name"]!.ToString());

        await OkAsync("PUT", "projects/new", """{ "id": "newer", "description": "d" }""");
        Assert.True(File.Exists(_app.ProjectPath("newer")));
        Assert.False(File.Exists(_app.ProjectPath("new")));
        Assert.Equal(["shop", "other", "newer"], _app.Config.Current.Config.Projects.Select(project => project.Id));
        await RefusedAsync("PUT", "projects/newer", """{ "id": "shop" }""", HttpStatusCode.Conflict);

        // Into its repository, back, and gone.
        Directory.CreateDirectory(_app.PathOf("new"));
        JsonObject moved = await OkAsync("PUT", "projects/newer/file", """{ "file": "new" }""");
        Assert.Equal(("repository", "new/dcx-ops.project.json", "ok"), (moved["file"]!["location"]!.ToString(), moved["file"]!["file"]!.ToString(), moved["file"]!["state"]!.ToString()));
        Assert.False(File.Exists(_app.ProjectPath("newer")));
        await OkAsync("PUT", "projects/newer", """{ "name": "In the repository" }""");
        Assert.Contains("In the repository", File.ReadAllText(_app.PathOf("new/dcx-ops.project.json")));

        await OkAsync("PUT", "projects/newer/file", """{ "file": null, "keepOld": true }""");
        Assert.True(File.Exists(_app.PathOf("new/dcx-ops.project.json")));
        await SendAsync("DELETE", "projects/newer");
        Assert.Null(_app.Config.Current.Config.FindProject("newer"));
        Assert.True(Directory.Exists(_app.PathOf("new")));
        Assert.Contains(Directory.GetFiles(_app.PathOf("backups")), file => Path.GetFileName(file).StartsWith("removed-project-newer."));

        // A colleague pulls the repository.
        JsonObject adopted = await OkAsync("POST", "projects", """{ "file": "new/dcx-ops.project.json", "useExisting": true }""");
        Assert.Equal(("newer", "In the repository"), (adopted["project"]!["id"]!.ToString(), adopted["project"]!["name"]!.ToString()));
        await SendAsync("DELETE", "projects/newer");
        Assert.True(File.Exists(_app.PathOf("new/dcx-ops.project.json"))); // it belongs to the others as well
    }

    [Fact]
    public async Task ProjectsList_ShowsWhatCannotBeRead_AndSorts()
    {
        _app.WriteProject("other", "{ broken");
        JsonArray list = (await _client.GetFromJsonAsync<JsonArray>("/api/projects"))!;
        Assert.Equal(["ok", "invalid"], list.Select(item => item!["file"]!["state"]!.ToString()));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync("GET", "projects/other")).Status);

        HttpResponseMessage sorted = await _client.PutAsJsonAsync("/api/projects", new { order = new[] { "other", "shop" } });
        Assert.Equal(HttpStatusCode.OK, sorted.StatusCode);
        Assert.Equal(["other", "shop"], _app.Config.Current.ProjectFiles.Select(file => file.Id));
    }

    [Fact]
    public async Task AProjectWhoseRepositoriesOthersNeed_IsNotJustRemoved()
    {
        await OkAsync("POST", "projects/shop/repos", """{ "folder": "shop", "url": "u" }""");
        await OkAsync("PUT", "projects/other", """{ "sharedRepos": ["tools", "shop"] }""");
        Assert.Equal(["projects/other/sharedRepos (shop)"], await UsedByAsync("projects/shop"));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("DELETE", "projects/shop?force=true")).Status);
    }

    [Fact]
    public async Task Hosts_AreFollowedIntoTheDefinitions()
    {
        const string form = """{ "name": "server", "kind": "remote", "address": "far.example", "port": 22, "user": "me" }""";
        await OkAsync("PUT", "ssh/hosts/far", form);
        Assert.Equal("server", Shop.FindEnvironment("dev")!.Host);
        Assert.Contains("projects/shop/environments/dev", await UsedByAsync("ssh/hosts/server"));
    }

    [Fact]
    public async Task AHostArgument_IsStored_Checked_AndFollowsItsHost()
    {
        File.WriteAllText(_app.PathOf("tool.sh"), "");
        const string box = """{ "name": "box", "kind": "remote", "address": "box.example", "port": 22, "user": "me" }""";
        await OkAsync("POST", "ssh/hosts", box);
        const string args = """ "args": [ { "name": "machine", "type": "host", "format": "--on={value}", "kinds": ["remote"], "default": "box" }, { "name": "note", "default": "box" } ] """;
        await OkAsync("POST", "projects/shop/scripts", $$"""{ "id": "tool", "path": "../tool.sh", {{args}} }""");
        await OkAsync("POST", "general/scripts", $$"""{ "id": "check", "path": "tool.sh", {{args}} }""");
        JsonNode stored = (await OkAsync("GET", "projects/shop"))["project"]!["scripts"]!.AsArray().Single(script => script!["id"]!.ToString() == "tool")!["args"]![0]!;
        Assert.Equal(("host", """["remote"]"""), (stored["type"]!.ToString(), stored["kinds"]!.ToJsonString()));

        // Checked for a run as for a preview.
        Assert.EndsWith("tool.sh --on=box box", (await OkAsync("POST", "scripts/preview", """{ "project": "shop", "script": "tool" }"""))["commandLine"]!.ToString());
        Assert.Equal("machine: host \"gone\" is not in hosts.", (await OkAsync("POST", "scripts/preview", """{ "project": "shop", "script": "tool", "args": { "machine": "gone" } }"""))["problem"]!.ToString());
        (HttpStatusCode status, JsonObject body) = await SendAsync("POST", "scripts/run", """{ "project": "shop", "script": "tool", "args": { "machine": "git" } }""");
        Assert.Equal((HttpStatusCode.BadRequest, "machine: \"git\" is a git server; nothing can run there."), (status, body["error"]!.ToString()));

        // The text of the other argument only happens to be the same.
        await OkAsync("PUT", "ssh/hosts/box", box.Replace("\"box\"", "\"lab\""));
        Assert.Equal(["lab", "box"], Shop.Scripts.Single(script => script.Id == "tool").Args.Select(arg => arg.Default));
        Assert.Equal(["lab", "box"], _app.Config.Current.Config.General.Scripts[0].Args.Select(arg => arg.Default));
        Assert.Equal(["general/scripts/check/args/machine", "projects/shop/scripts/tool/args/machine"], await UsedByAsync("ssh/hosts/lab"));

        // Written by hand: on the list of broken references.
        _app.WriteProject("other", """{ "id": "other", "scripts": [ { "id": "s", "path": "s.sh", "args": [ { "name": "m", "type": "host", "default": "gone" } ] } ] }""");
        Assert.Contains("projects/other/scripts/s/args/m: host \"gone\" is not in hosts", _app.Config.Current.Warnings);
    }

    [Fact]
    public async Task ALabelArgument_IsStored_AndFollowsItsArgument_NotAHostOfThatName()
    {
        File.WriteAllText(_app.PathOf("tool.sh"), "");
        // The argument is called as the host is.
        const string host = """{ "name": "far", "kind": "remote", "address": "far.example", "port": 22, "user": "me", "label": "prod" }""";
        await OkAsync("PUT", "ssh/hosts/far", host);
        await OkAsync("POST", "projects/shop/scripts", """
            { "id": "tool", "path": "../tool.sh", "args": [ { "name": "label", "type": "hostLabel", "host": "far", "format": "--labeled {value}" }, { "name": "far", "type": "host", "format": "--on={value}", "default": "far" } ] }
            """);
        Assert.EndsWith("tool.sh --labeled prod --on=far", await CommandAsync("{}"));
        Assert.EndsWith("tool.sh", await CommandAsync("""{ "far": "" }"""));

        await OkAsync("PUT", "ssh/hosts/far", host.Replace("\"far\"", "\"server\""));
        Assert.Equal(("far", "server"), (Label.Host, Shop.FindScript("tool")!.Args[1].Default));
        Assert.Equal("prod", _app.Config.Current.Config.FindHost("server")!.Label);
        Assert.EndsWith("tool.sh --labeled prod --on=server", await CommandAsync("{}"));
        Assert.DoesNotContain("projects/shop/scripts/tool/args/label", await UsedByAsync("ssh/hosts/server"));

        // A new name of the argument is followed, sent alone, among all, or together with what refers to it.
        await OkAsync("PUT", "projects/shop/scripts/tool/args/far", """{ "name": "machine" }""");
        Assert.Equal("machine", Label.Host);
        await OkAsync("PUT", "projects/shop/scripts/tool", """{ "args": [ { "name": "label" }, { "name": "target", "was": "machine" } ] }""");
        Assert.Equal("target", Label.Host);
        await OkAsync("PUT", "projects/shop/scripts/tool", """{ "args": [ { "name": "label", "host": "goal" }, { "name": "goal", "was": "target" } ] }""");
        Assert.Equal("goal", Label.Host);
        Assert.Equal(["scripts/tool/args/label"], await UsedByAsync("projects/shop/scripts/tool/args/goal"));

        // The label can be taken away at any time, also that of this PC be set.
        await OkAsync("PUT", "ssh/hosts/server/label", """{ "label": "" }""");
        Assert.EndsWith("tool.sh --on=server", await CommandAsync("{}"));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("PUT", "ssh/hosts/nobody/label", """{ "label": "x" }""")).Status);
        await OkAsync("PUT", "ssh/hosts/server/label", """{ "label": "dev" }""");
        Assert.Equal("dev", (await OkAsync("GET", "config"))["config"]!["hosts"]!.AsArray().Single(item => item!["name"]!.ToString() == "server")!["label"]!.ToString());

        // A draft, and one that was written by hand and names nothing.
        const string draft = """ "draft": { "args": [ { "name": "goal" }, { "name": "label", "format": "-l {value}" } ] } """;
        Assert.EndsWith("tool.sh --on=server -l dev", (await OkAsync("POST", "scripts/preview", $$"""{ "project": "shop", "script": "tool", {{draft}} }"""))["commandLine"]!.ToString());
        _app.WriteProject("other", """{ "id": "other", "scripts": [ { "id": "s", "path": "s.sh", "args": [ { "name": "l", "type": "hostLabel", "host": "gone" } ] } ] }""");
        Assert.Contains("projects/other/scripts/s/args/l: there is no argument \"gone\" in this script", _app.Config.Current.Warnings);

        async Task<string> CommandAsync(string args) =>
            (await OkAsync("POST", "scripts/preview", $$"""{ "project": "shop", "script": "tool", "args": {{args}} }"""))["commandLine"]!.ToString();
    }

    private ScriptArgConfig Label => Shop.FindScript("tool")!.Args.Single(arg => arg.Name == "label");

    [Fact]
    public async Task AStartWithoutTheMachine_HasNoLabelEither()
    {
        File.WriteAllText(_app.PathOf("up.sh"), "");
        Directory.CreateDirectory(_app.PathOf("shop"));
        await OkAsync("PUT", "ssh/hosts/far/label", """{ "label": "prod" }""");
        await OkAsync("PUT", "projects/shop/scripts/up", """
            { "path": "../up.sh", "args": [ { "name": "fast" }, { "name": "label", "type": "hostLabel", "host": "machine", "format": "--labeled={value}" }, { "name": "machine", "type": "host", "default": "far" } ] }
            """);
        JsonObject preview = await OkAsync("POST", "services/shop/preview", """{ "mode": "docker" }""");
        Assert.EndsWith("up.sh --labeled=prod far", preview["steps"]![0]!["commandLine"]!.ToString());

        // As for a launcher, which gets the arguments without the omitted ones.
        var commands = new ServiceCommands(_app.Config.Current.Config, Shop);
        Assert.Equal(["--labeled=prod", "far"], commands.Script(Shop.Scripts[0], null, ["fast"]).Args.Skip(1));
        Assert.Empty(commands.Script(Shop.Scripts[0], null, ["machine"]).Args.Skip(1));
    }

    [Fact]
    public async Task AList_IsDefinedOnce_AndCheckedWhereverItIsUsed()
    {
        File.WriteAllText(_app.PathOf("tool.sh"), "");
        const string list = """{ "label": "Machine kind", "choices": ["dev", "prod"], "choiceLabels": { "dev": "Development" } }""";
        await OkAsync("PUT", "projects/shop", $$"""{ "lists": { "kind": {{list}} } }""");
        await OkAsync("POST", "projects/shop/scripts", """
            { "id": "tool", "path": "../tool.sh", "args": [ { "name": "kind", "type": "choice", "list": "kind", "default": "dev" }, { "name": "only", "type": "choice", "list": "kind", "multiple": true, "default": "dev\nprod" } ] }
            """);

        // Kept as it was sent, and not filled in: the form of the editor sends back what it got.
        JsonNode script = (await OkAsync("GET", "projects/shop"))["project"]!["scripts"]!.AsArray().Single(item => item!["id"]!.ToString() == "tool")!;
        Assert.Equal(("kind", 0), (script["args"]![0]!["list"]!.ToString(), script["args"]![0]!["choices"]!.AsArray().Count));
        await OkAsync("PUT", "projects/shop/scripts/tool", """{ "args": [ { "name": "kind", "help": "which" }, { "name": "only" } ] }""");
        Assert.Equal(["kind", "kind"], Shop.FindScript("tool")!.Args.Select(arg => arg.List));

        Assert.EndsWith("tool.sh dev dev prod", (await OkAsync("POST", "scripts/preview", """{ "project": "shop", "script": "tool" }"""))["commandLine"]!.ToString());
        Assert.Equal("Machine kind: \"lab\" is not one of dev, prod.", (await OkAsync("POST", "scripts/preview", """{ "project": "shop", "script": "tool", "args": { "kind": "lab" } }"""))["problem"]!.ToString());
        (HttpStatusCode status, JsonObject body) = await SendAsync("POST", "scripts/run", """{ "project": "shop", "script": "tool", "args": { "kind": "lab" } }""");
        Assert.Equal((HttpStatusCode.BadRequest, "Machine kind: \"lab\" is not one of dev, prod."), (status, body["error"]!.ToString()));

        // A script that starts the project goes another way, with the same lists.
        ProcessSpec start = new ServiceCommands(_app.Config.Current.Config, Shop).Script(Shop.FindScript("tool")!, new Dictionary<string, string> { ["only"] = "prod" });
        Assert.Equal(["dev", "prod"], start.Args.TakeLast(2));

        // The default must be there, and a form that switches to choices of its own lets go of the list.
        Assert.Equal(["args[0].default: \"lab\" is not one of the choices"], await RefusedAsync("PUT", "projects/shop/scripts/tool", """{ "args": [ { "name": "kind", "default": "lab" } ] }"""));
        await OkAsync("PUT", "projects/shop/scripts/tool?validateOnly=true", """{ "args": [ { "name": "kind", "list": null, "choices": ["dev", "lab"] } ] }""");

        // General has no lists.
        (status, body) = await SendAsync("POST", "general/scripts", """{ "id": "g", "path": "tool.sh", "args": [ { "name": "a", "type": "choice", "list": "kind" } ] }""");
        Assert.Equal((HttpStatusCode.BadRequest, "args[0].list"), (status, body["fields"]![0]!["field"]!.ToString()));
        Assert.StartsWith("a script of General belongs to no project, so it has no lists", body["fields"]![0]!["message"]!.ToString());

        // Taken away or renamed while it is in use: refused through the API; by hand it is a problem that names script and argument.
        (status, body) = await SendAsync("PUT", "projects/shop", $$"""{ "lists": { "machine": {{list}} } }""");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("projects/shop/scripts/tool/args/kind: there is no list \"kind\" in this project", body["error"]!.ToString());
        File.WriteAllText(_app.ProjectPath("shop"), ShopText.Replace("\"lists\"", "\"listsBefore\""));
        Assert.Contains("projects/shop/scripts/tool/args/kind: there is no list \"kind\" in this project", _app.Config.Current.Warnings);
        Assert.Equal("kind: there is no list \"kind\" in this project.", (await OkAsync("POST", "scripts/preview", """{ "project": "shop", "script": "tool" }"""))["problem"]!.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("POST", "scripts/run", """{ "project": "shop", "script": "tool" }""")).Status);
    }

    [Theory]
    [InlineData(""" "x": { "choices": ["a"] } """)]
    [InlineData(""" "x": { "choices": [] } """, "lists.x.choices: enter at least one choice", "scripts[0].args[0].list: the list \"x\" has no choices")]
    [InlineData(""" "x": null """, "lists.x.choices: enter at least one choice", "scripts[0].args[0].list: the list \"x\" has no choices")]
    [InlineData(""" "x": { "choices": null, "choiceLabels": null } """, "lists.x.choices: enter at least one choice", "scripts[0].args[0].list: the list \"x\" has no choices")]
    [InlineData(""" "x": { "choices": ["a", "", "a"], "choiceLabels": { "b": "B" } } """, "lists.x.choices[1]: enter a value", "lists.x.choices[2]: \"a\" is there twice", "lists.x.choiceLabels: \"b\" is not one of the choices")]
    [InlineData(""" "x": { "choices": ["b"] }, "Not Good": { "choices": ["a"] } """, "lists.Not Good: the id of a list may only hold lowercase letters, digits and dashes", "scripts[0].args[0].default: \"a\" is not one of the choices")]
    public void ListsWrittenByHand_AreChecked(string lists, params string[] expected)
    {
        _app.WriteProject("other", $$"""{ "id": "other", "lists": { {{lists}} }, "scripts": [ { "id": "s", "path": "s.sh", "args": [ { "name": "a", "type": "choice", "list": "x", "default": "a" } ] } ] }""");
        Assert.Equal(EProjectFileState.Ok, _app.Config.Current.ProjectFiles.Single(file => file.Id == "other").State);
        Assert.Equal(expected, _app.Config.Current.Issues["other"].Select(issue => $"{issue.Path}: {issue.Message}"));
    }

    [Fact]
    public async Task Environments_AreSorted_AlsoWhenTheFileDoesNotNameLocal()
    {
        _app.WriteProject("other", """{ "id": "other", "environments": [ { "name": "dev" }, { "name": "prod" } ] }""");
        await OkAsync("PUT", "projects/other/environments", """{ "order": ["prod", "local", "dev"] }""");
        Assert.Equal(["prod", "local", "dev"], _app.Config.Current.Config.FindProject("other")!.Environments.Select(environment => environment.Name));
    }

    [Fact]
    public async Task Folders_ListFilesWhenAsked_AndAreMadeOnlyBelowTheProjectsRoot()
    {
        Directory.CreateDirectory(_app.PathOf("made/inside"));
        File.WriteAllText(_app.PathOf("made/a.log"), "");
        string path = Uri.EscapeDataString(_app.PathOf("made"));
        Assert.Empty((await _client.GetFromJsonAsync<JsonObject>($"/api/system/folders?path={path}"))!["files"]!.AsArray());
        Assert.Equal("a.log", (await _client.GetFromJsonAsync<JsonObject>($"/api/system/folders?path={path}&files=true"))!["files"]![0]!.ToString());

        await OkAsync("PUT", "config/projects-root", JsonSerializer.Serialize(new { path = _app.Root }));
        Assert.Equal(_app.PathOf("fresh/sub"), (await OkAsync("POST", "system/folders", """{ "path": "fresh/sub" }"""))["path"]!.ToString());
        Assert.True(Directory.Exists(_app.PathOf("fresh/sub")));
        foreach (string outside in new[] { "../outside", ".", "/outside", "~/outside" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("POST", "system/folders", JsonSerializer.Serialize(new { path = outside }))).Status);
        }
    }

    [Fact]
    public async Task Containers_OfAnUnknownHostAreNotFound_AndAProblemIsNoError()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("POST", "logs/containers", """{ "host": "nobody" }""")).Status);
        JsonObject far = await OkAsync("POST", "logs/containers", """{ "host": "far" }""");
        Assert.NotEqual("", far["problem"]!.ToString()); // its ssh is not set up here
        Assert.Equal([new ContainerEntry("a", "img", "Exited (0) 2 days ago"), new ContainerEntry("b", "nginx:1", "Up 2 hours")], ContainerList.Parse("b\tnginx:1\tUp 2 hours\na\timg\tExited (0) 2 days ago\n"));
    }
}
