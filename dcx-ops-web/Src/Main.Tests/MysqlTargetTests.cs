using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Mysql;
using Main.Features.Mysql.Viewer;
using Main.Features.Ssh;

namespace Main.Tests;

/// <summary>Changing "mysqlTargets" from the page, and the SQL of the viewer.</summary>
public sealed class MysqlTargetTests : IDisposable
{
    private const string Json =
        """
        {
          // mine
          "hosts": [ { "name": "prod", "kind": "remote", "address": "a.example.com", "user": "me" }, { "name": "git", "kind": "git", "address": "g", "user": "git" } ],
          "projects": [ /* p */ { "id": "shop" }, { "id": "blog" } ],
          "mysqlTargets": [
            { "name": "a", "mode": "container", "container": "db", "database": "shop", "password": " secret ", "later": true },
            { "name": "shop-prod", "mode": "direct", "host": "prod", "address": "192.0.2.5", "port": 3307, "database": "shop", "password": "p2", "protected": true, "environment": "Live" }
          ]
        }
        """;

    private static readonly TargetForm Form = new("a", ["shop"], "", EMysqlMode.Container, "", " db2 ", "ignored", 1, "shop", "root", SecretMask.Mask, false);

    private readonly TestApp _app = new();
    private readonly MysqlInspector _inspector;
    private readonly TargetSettings _settings;

    public MysqlTargetTests()
    {
        var ssh = new SshCommandBuilder(_app.Config);
        var commands = new MysqlCommands(ssh);
        _inspector = new MysqlInspector(_app.Config, commands, _app.Runner, _app.Tools, ssh);
        _settings = new TargetSettings(_app.Config, _inspector, commands, new MysqlSessions(_app.Config, ssh, _app.Runner), _app.Runner);
        _app.WriteConfig(Json, asItIs: true);
        _app.WriteProject("shop", """{ "id": "shop", "later": 1, "databases": [ "a", "shop-prod" ] }""");
        _app.WriteProject("blog", """{ "id": "blog" }""");
    }

    public void Dispose() => _app.Dispose();

    private AppConfig Config => _app.Config.Current.Config;
    private string Text => File.ReadAllText(_app.Paths.ConfigFile);

    [Fact]
    public void Change_KeepsThePassword_UnknownFields_AndTheRestOfTheFile()
    {
        _settings.Save("a", Form);

        MysqlTargetConfig target = Config.FindMysqlTarget("a")!;
        Assert.Equal((" secret ", "db2", "root"), (target.Password, target.Container, target.User));
        Assert.Contains("\"later\": true", Text);
        Assert.Contains("// mine", Text);
        Assert.Contains("/* p */", Text); // the same projects: that section is not written
        Assert.DoesNotContain("ignored", Text);
        Assert.DoesNotContain(SecretMask.Mask, Text);

        _settings.Save("a", Form with { Password = null });
        Assert.Equal(" secret ", Config.FindMysqlTarget("a")!.Password);
        _settings.Save("a", Form with { Password = "new " });
        Assert.Equal("new ", Config.FindMysqlTarget("a")!.Password);
        _settings.Save("a", Form with { Password = "" });
        Assert.Equal("", Config.FindMysqlTarget("a")!.Password);
    }

    [Fact]
    public void Rename_And_Projects_Follow()
    {
        _settings.Save("a", Form with { Name = "b", Projects = ["blog", "shop"] });
        Assert.Equal(["b", "shop-prod"], Config.FindProject("shop")!.Databases);
        Assert.Equal(["b"], Config.FindProject("blog")!.Databases);
        Assert.Contains("\"later\": 1", File.ReadAllText(_app.ProjectPath("shop")));
        Assert.Equal(" secret ", Config.FindMysqlTarget("b")!.Password);

        _settings.Save("b", Form with { Name = "b", Projects = [] });
        Assert.Equal(["shop-prod"], Config.FindProject("shop")!.Databases);
        Assert.Empty(Config.FindProject("blog")!.Databases);
    }

    [Fact]
    public void Add_And_Remove()
    {
        _settings.Save(null, new TargetForm("shop-dev", ["shop"], null, EMysqlMode.Direct, "prod", null, "db.example.com", 3306, "shop", "me", "x", false));
        TargetInfo added = _inspector.List().Single(target => target.Name == "shop-dev");
        Assert.Equal(("prod", "db.example.com:3306 from prod"), (added.Environment, added.Where));
        Assert.Equal(["a", "shop-prod", "shop-dev"], Config.FindProject("shop")!.Databases);

        _settings.Remove("shop-dev");
        Assert.Null(Config.FindMysqlTarget("shop-dev"));
        Assert.Equal(["a", "shop-prod"], Config.FindProject("shop")!.Databases);
        Assert.Equal(404, Assert.Throws<ApiException>(() => _settings.Remove("shop-dev")).Status);
    }

    [Fact]
    public void BadForms_ChangeNothing()
    {
        foreach (TargetForm bad in new[]
                 {
                     Form with { Name = " " }, Form with { Name = "x/y" }, Form with { Container = null }, Form with { Container = "-v" }, Form with { Container = "a b" }, Form with { Database = "" },
                     Form with { Database = "mysql" }, Form with { User = "" }, Form with { Host = "nope" }, Form with { Host = "git" }, Form with { Projects = ["nope"] },
                     Form with { Mode = EMysqlMode.Direct, Address = "a;b", Port = 3306 }, Form with { Mode = EMysqlMode.Direct, Address = "a", Port = 0 }, Form with { Mode = EMysqlMode.Direct, Address = "" },
                 })
        {
            Assert.Equal(400, Assert.Throws<ApiException>(() => _settings.Save("a", bad)).Status);
        }

        Assert.Equal(409, Assert.Throws<ApiException>(() => _settings.Save(null, Form)).Status);
        Assert.Equal(409, Assert.Throws<ApiException>(() => _settings.Save("a", Form with { Name = "shop-prod" })).Status);
        Assert.Equal(404, Assert.Throws<ApiException>(() => _settings.Save("nope", Form with { Name = "z" })).Status);
        Assert.Equal(Json, Text);
    }

    [Fact]
    public void Environment_IsTheFieldOrElseTheHost()
    {
        Assert.Equal(["local", "Live"], _inspector.List().Select(target => target.Environment));
        _settings.Save("a", Form with { Environment = "dev" });
        Assert.Equal("dev", _inspector.List()[0].Environment);
        Assert.Equal("prod", _inspector.EnvironmentOf(new MysqlTargetConfig { Host = "prod" }));
    }

    // ---- the viewer's SQL

    private static ViewerColumn Column(string name, string type, string key = "") => new(name, type, true, null, "", key, null, null, null);

    [Fact]
    public void Query_QuotesNames_AndPassesValuesAsParameters()
    {
        ViewerColumn[] columns = [Column("id", "int", "PRI"), Column("or`der by", "varchar(9)"), Column("select", "json"), Column("b", "longblob")];
        TableQuery query = TableQuery.Rows(
            new RowsRequest("d`b", "a b", -5, null, "or`der by", true, [new("or`der by", EFilterOperator.Contains, "5%_\\"), new("select", EFilterOperator.NotEqual, "1"), new("b", EFilterOperator.Equal, "0xfF")]), columns, 11);

        Assert.Equal(
            "SELECT t.`id` AS `id`, t.`or``der by` AS `or``der by`, LEFT(t.`select`, 16000) AS `select`, LEFT(t.`b`, 16000) AS `b`, CHAR_LENGTH(t.`select`), LENGTH(t.`b`) FROM `d``b`.`a b` AS t"
            + " WHERE t.`or``der by` LIKE @p0 AND CAST(t.`select` AS CHAR) <> @p1 AND t.`b` = @p2 ORDER BY t.`or``der by` DESC, t.`id` LIMIT 11 OFFSET 0", query.Sql);
        Assert.Equal(["%5\\%\\_\\\\%", "1", new byte[] { 255 }], query.Parameters.Select(parameter => parameter.Value));
        Assert.Equal(400, Assert.Throws<ApiException>(() => TableQuery.Rows(new RowsRequest("d", "t", Sort: "nope"), columns, 1)).Status);
        Assert.Throws<ApiException>(() => TableQuery.Quote(new string('x', 65)));
    }

    [Fact]
    public void RemoteTargets_AreReachedThroughTheAppsSsh() // what runs there is the same script as in a local container
    {
        string script = MysqlBridge.ScriptFor("192.0.2.5", "3307");
        Assert.StartsWith("exec 3<>\"/dev/tcp/192.0.2.5/3307\"", script);
        Assert.DoesNotContain("'", script);
    }
}
