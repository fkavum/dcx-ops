using System.Globalization;
using System.Text;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Processes;

namespace Main.Features.Scripts;

/// <summary>Turns the values of the run form into the arguments of the script, and its secrets into environment variables.</summary>
public static class ScriptArguments
{
    /// <summary>More than any password or token, and little enough for the environment of every system.</summary>
    private const int MaxSecretBytes = 10_000;

    private static readonly IReadOnlyDictionary<string, ChoiceListConfig> NoLists = new Dictionary<string, ChoiceListConfig>();

    /// <summary>
    /// <paramref name="values"/>: argument name to text; "true"/"false" for a flag. A name that is missing uses the default from
    /// the config, an empty text passes nothing. Several values of one argument are on lines of their own.
    /// </summary>
    /// <param name="hosts">Those of the config, for arguments of the type host; without them every value of one is refused.</param>
    /// <param name="lists">Those of the project, for arguments with a list; without them such an argument is refused.</param>
    public static IReadOnlyList<string> Build(
        ScriptConfig script, IReadOnlyDictionary<string, string?> values, IReadOnlyList<HostConfig>? hosts = null, IReadOnlyDictionary<string, ChoiceListConfig>? lists = null)
    {
        string? unknown = values.Keys.FirstOrDefault(name => script.Args.All(arg => arg.Name != name));
        if (unknown != null)
        {
            throw ApiException.BadRequest($"{script.Name} has no argument \"{unknown}\".");
        }

        return script.Args.SelectMany(arg => BuildOne(script, arg, values, hosts ?? [], lists ?? NoLists)).ToList();
    }

    /// <summary>Variable to value, for the secrets that were entered. <see cref="Build"/> checks them too, and passes nothing for one.</summary>
    public static IReadOnlyDictionary<string, string> Secrets(ScriptConfig script, IReadOnlyDictionary<string, string?> values) => script.Args
        .Where(arg => arg.Type == EScriptArgType.Secret)
        .Select(arg => (arg.Variable, Value: CheckSecret(arg, values)))
        .Where(item => item.Value.Length > 0)
        .ToDictionary(item => item.Variable ?? throw ApiException.BadRequest($"{script.Name}: a secret has no variable."), item => item.Value);

    /// <summary>Every argument by itself, for the page that defines them: what it passes with these values, and with an example.</summary>
    public static IReadOnlyList<ArgumentPreview> Describe(
        ScriptConfig script, IReadOnlyDictionary<string, string?> values, IReadOnlyList<HostConfig>? hosts = null, IReadOnlyDictionary<string, ChoiceListConfig>? lists = null) => script.Args.Select(arg =>
    {
        hosts ??= [];
        lists ??= NoLists;
        if (arg.Type == EScriptArgType.Secret)
        {
            string set = $"{arg.Variable}={SecretMask.Mask}";
            return new ArgumentPreview(arg.Name, values.GetValueOrDefault(arg.Name) is { Length: > 0 } ? set : "", set, Text(() => BuildOne(script, arg, values, hosts, lists)).Problem);
        }

        // A label is never entered, so its example is not a value of the argument.
        string example = arg.Type == EScriptArgType.HostLabel ? Text(() => Fill(arg, ExampleOf(arg, hosts, lists))).Text
            : Text(() => BuildOne(script, arg, new Dictionary<string, string?> { [arg.Name] = ExampleOf(arg, hosts, lists) }, hosts, lists)).Text;
        (string text, string? problem) = Text(() => BuildOne(script, arg, values, hosts, lists));
        return new ArgumentPreview(arg.Name, text, example, problem);

        static (string Text, string? Problem) Text(Func<IEnumerable<string>> build)
        {
            try
            {
                return (ProcessSpec.DisplayArgs(build().ToList()), null);
            }
            catch (ApiException e)
            {
                return ("", e.Message);
            }
        }
    }).ToList();

    private static string ExampleOf(ScriptArgConfig arg, IReadOnlyList<HostConfig> hosts, IReadOnlyDictionary<string, ChoiceListConfig> lists) => arg.Type switch
    {
        EScriptArgType.Flag => "true",
        EScriptArgType.HostLabel => hosts.FirstOrDefault(host => host.Kind != EHostKind.Git && !string.IsNullOrEmpty(host.Label))?.Label ?? "prod",
        _ when !string.IsNullOrWhiteSpace(arg.Default) => arg.Default,
        EScriptArgType.Choice => string.Join('\n', arg.ChoicesOf(lists).Take(arg.Multiple ? 2 : 1)),
        EScriptArgType.Number => string.Create(CultureInfo.InvariantCulture, $"{arg.Min ?? arg.Max ?? 5}"),
        EScriptArgType.Extra => "one 'two words'",
        EScriptArgType.Host => arg.HostsOf(hosts).FirstOrDefault()?.Name ?? "",
        _ => arg.Multiple ? "one\ntwo words" : "two words",
    };

    private static IEnumerable<string> BuildOne(
        ScriptConfig script, ScriptArgConfig arg, IReadOnlyDictionary<string, string?> values, IReadOnlyList<HostConfig> hosts, IReadOnlyDictionary<string, ChoiceListConfig> lists)
    {
        if (arg.Type == EScriptArgType.Fixed)
        {
            return ArgumentFormat.Words(arg.Format);
        }

        if (arg.Type == EScriptArgType.Secret)
        {
            CheckSecret(arg, values);
            return [];
        }

        if (arg.Type == EScriptArgType.HostLabel)
        {
            return BuildHostLabel(script, arg, values, hosts);
        }

        string label = arg.LabelOf(lists);
        if (ProjectValidator.FindListProblem(arg, lists) is { } broken)
        {
            throw ApiException.BadRequest($"{label}: {broken}.");
        }

        string value = ValueOf(arg, values);
        if (arg.Multiple)
        {
            return BuildSeveral(arg, label, arg.SplitValues(value), hosts, lists);
        }

        CheckText(label, value);

        if (arg.Type == EScriptArgType.Flag)
        {
            return value switch
            {
                "true" => ArgumentFormat.Words(arg.Format),
                "false" or "" => [],
                _ => throw ApiException.BadRequest($"{label}: must be true or false."),
            };
        }

        if (value.Length == 0)
        {
            return arg.Required ? throw ApiException.BadRequest($"{label} is required.") : [];
        }

        CheckValue(arg, label, value, hosts, lists);
        IReadOnlyList<string> words = arg.Type == EScriptArgType.Extra ? ArgumentFormat.Split(value, label) : [value];
        return words.SelectMany(word => Fill(arg, word));
    }

    /// <summary>What was entered, or the default; "" for none.</summary>
    private static string ValueOf(ScriptArgConfig arg, IReadOnlyDictionary<string, string?> values) =>
        (values.TryGetValue(arg.Name, out string? given) && given != null ? given : arg.Default ?? "").Trim();

    /// <summary>The label of the machine chosen in another argument. A machine that cannot be chosen there is refused by that argument, not here.</summary>
    private static IEnumerable<string> BuildHostLabel(ScriptConfig script, ScriptArgConfig arg, IReadOnlyDictionary<string, string?> values, IReadOnlyList<HostConfig> hosts)
    {
        string label = arg.Label ?? arg.Name;
        if (ProjectValidator.FindMachineProblem(script, arg) is { } broken)
        {
            throw ApiException.BadRequest($"{label}: {broken}.");
        }

        ScriptArgConfig machine = script.Args.First(other => other.Name == arg.Host);
        string name = ValueOf(machine, values);
        if (machine.HostsOf(hosts).FirstOrDefault(host => host.Name == name) is not { } host || string.IsNullOrEmpty(host.Label))
        {
            return [];
        }

        // Written by hand. Not left out: the script would take the machine for one without a label.
        return HostConfig.FindLabelProblem(host.Label) is { } unusable ? throw ApiException.BadRequest($"{label}: host \"{name}\": {unusable}.") : Fill(arg, host.Label);
    }

    /// <summary>The value exactly as it was entered, "" for none. No message holds it.</summary>
    private static string CheckSecret(ScriptArgConfig arg, IReadOnlyDictionary<string, string?> values)
    {
        string label = arg.Label ?? arg.Name;
        string value = values.GetValueOrDefault(arg.Name) ?? "";
        if (!arg.Multiline)
        {
            CheckText(label, value);
        }
        else if (value.Any(letter => char.IsControl(letter) && letter is not ('\n' or '\r' or '\t')))
        {
            // Among them is the zero byte, which no variable can hold and which ends a value on its way into screen.
            throw ApiException.BadRequest($"{label}: control characters other than line breaks and tabs are not allowed. Is it a text file?");
        }

        if (value.Length == 0 && arg.Required)
        {
            throw ApiException.BadRequest($"{label} is required.");
        }

        return Encoding.UTF8.GetByteCount(value) <= MaxSecretBytes ? value : throw ApiException.BadRequest($"{label}: at most {MaxSecretBytes} characters.");
    }

    /// <summary>One argument with all values, or the argument again for each.</summary>
    private static IEnumerable<string> BuildSeveral(ScriptArgConfig arg, string label, IReadOnlyList<string> values, IReadOnlyList<HostConfig> hosts, IReadOnlyDictionary<string, ChoiceListConfig> lists)
    {
        foreach (string value in values)
        {
            CheckText(label, value);
            CheckValue(arg, label, value, hosts, lists);
        }

        if (values.Count == 0)
        {
            return arg.Required ? throw ApiException.BadRequest($"{label} is required.") : [];
        }

        return string.IsNullOrEmpty(arg.Separator) ? values.SelectMany(value => Fill(arg, value)) : Fill(arg, string.Join(arg.Separator, values));
    }

    private static IEnumerable<string> Fill(ScriptArgConfig arg, string value) =>
        ArgumentFormat.Words(arg.Format).Select(word => word.Replace(ScriptArgConfig.ValueToken, value));

    private static void CheckText(string label, string value)
    {
        if (value.Any(char.IsControl))
        {
            throw ApiException.BadRequest($"{label}: line breaks and control characters are not allowed.");
        }
    }

    private static void CheckValue(ScriptArgConfig arg, string label, string value, IReadOnlyList<HostConfig> hosts, IReadOnlyDictionary<string, ChoiceListConfig> lists)
    {
        if (arg.Type == EScriptArgType.Choice && !arg.ChoicesOf(lists).Contains(value))
        {
            throw ApiException.BadRequest($"{label}: \"{value}\" is not one of {string.Join(", ", arg.ChoicesOf(lists))}.");
        }

        if (arg.Type == EScriptArgType.Number && ProjectValidator.FindNumberProblem(arg, value) is { } problem)
        {
            throw ApiException.BadRequest($"{label}: {problem}.");
        }

        if (arg.Type == EScriptArgType.Host && ProjectValidator.FindHostProblem(arg, hosts, value) is { } unusable)
        {
            throw ApiException.BadRequest($"{label}: {unusable}.");
        }
    }
}
