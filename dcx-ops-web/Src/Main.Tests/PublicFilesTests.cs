using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Main.Tests;

/// <summary>
/// The repository is public. Examples, tests, templates and documents use made-up names only: example domains, addresses that are reserved for
/// documentation, and no folder of a real person. What belongs to one config is found by dcx-ops-manager/tools/check-public.mjs.
/// </summary>
public sealed partial class PublicFilesTests
{
    private static readonly string[] Extensions = [".cs", ".ts", ".tsx", ".css", ".json", ".md", ".sh", ".cmd", ".mjs", ".txt", ""];
    private static readonly string[] Skipped = ["bin", "obj", "node_modules", "wwwroot", "TestResults"];

    /// <summary>Real sites that the app or its documents talk about.</summary>
    private static readonly HashSet<string> KnownSites = ["github.com", "docs.github.com", "gitlab.com", "www.w3.org", "api.telegram.org", "discord.com"];

    [Fact]
    public void ExamplesTestsAndTemplates_HoldNothingReal()
    {
        string root = RootFolder();
        IEnumerable<string> files = new[] { "dcx-ops-client/src", "dcx-ops-manager", "dcx-ops-web/Src/Main.Tests" }.SelectMany(folder => FilesBelow(Path.Combine(root, folder)))
            .Concat(Directory.GetFiles(Path.Combine(root, "config"), "example.*")).Append(Path.Combine(root, "README.md"));

        List<string> found = [];
        int count = 0;
        foreach (string file in files.Where(file => Extensions.Contains(Path.GetExtension(file))))
        {
            count++;
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                found.AddRange(FindReal(lines[i]).Select(text => $"{Path.GetRelativePath(root, file)}:{i + 1}: {text}"));
            }
        }

        Assert.True(count > 50, "The files of the repository were not found.");
        Assert.True(found.Count == 0, string.Join('\n', found));
    }

    [Fact]
    public void TheSearch_FindsWhatItShould()
    {
        // Put together here, because this file is searched too.
        string[] real = ["/Users/" + "jane/x", "/home/" + "jane", @"C:\Users\" + "Jane", "10.1." + "2.3", "https://shop." + "io/x", "root@db.shop." + "com"];
        Assert.All(real, text => Assert.Single(FindReal($"\"{text}\"")));
        Assert.Empty(FindReal("/Users/me /home/user/x 127.0.0.1 192.0.2.7 api.example.com a.example git@github.com:me/x.git System.Net.Http"));
    }

    private static IEnumerable<string> FindReal(string line)
    {
        line = Escapes().Replace(line, " ");
        return HomeFolder().Matches(line).Select(match => match.Value)
            .Concat(Address().Matches(line).Select(match => match.Value).Where(text => !DocumentationAddress().IsMatch(text)))
            .Concat(Domain().Matches(line).Select(match => match.Value).Where(text => !KnownSites.Contains(text) && !ExampleDomain().IsMatch(text)));
    }

    private static IEnumerable<string> FilesBelow(string folder) => Directory.GetFiles(folder)
        .Concat(Directory.GetDirectories(folder).Where(child => !Skipped.Contains(Path.GetFileName(child))).SelectMany(FilesBelow));

    private static string RootFolder([CallerFilePath] string here = "") => Path.GetFullPath("../../..", Path.GetDirectoryName(here)!);

    /// <summary>In a string of the code: the "n" of a line break is no part of the word behind it.</summary>
    [GeneratedRegex(@"(?<!\\)\\[nrt](?=[a-z])")]
    private static partial Regex Escapes();

    [GeneratedRegex(@"(?:/Users/|/home/|[A-Z]:[\\/]+Users[\\/]+)(?!me\b|you\b|user\b|x\b|My Name\b|Jürgen\b|J\$\()\w[\w.-]*")]
    private static partial Regex HomeFolder();

    [GeneratedRegex(@"(?<![\w.])\d{1,3}(?:\.\d{1,3}){3}(?![\w.]*\d)")]
    private static partial Regex Address();

    /// <summary>This PC, "all of them", and the ranges of RFC 5737.</summary>
    [GeneratedRegex(@"^(?:127\.|0\.0\.0\.0$|192\.0\.2\.|198\.51\.100\.|203\.0\.113\.)")]
    private static partial Regex DocumentationAddress();

    [GeneratedRegex(@"(?<![\w.-])(?:[a-z0-9-]+\.)+(?:com|net|org|io|cloud|studios?|games|tech)(?![\w-]|\.\w)")]
    private static partial Regex Domain();

    [GeneratedRegex(@"(?:^|\.)example\.(?:com|net|org)$")]
    private static partial Regex ExampleDomain();
}
