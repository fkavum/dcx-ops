using System.Text;
using Main.Core.Common;
using Main.Core.Config;

namespace Main.Features.Scripts;

/// <summary>Turns the values of the run form into the arguments of the script.</summary>
public static class ScriptArguments
{
    /// <summary>
    /// <paramref name="values"/>: argument name to text; "true"/"false" for a flag. A name that is missing uses the default from
    /// the config, an empty text passes nothing.
    /// </summary>
    public static IReadOnlyList<string> Build(ScriptConfig script, IReadOnlyDictionary<string, string?> values)
    {
        string? unknown = values.Keys.FirstOrDefault(name => script.Args.All(arg => arg.Name != name));
        if (unknown != null)
        {
            throw ApiException.BadRequest($"{script.Name} has no argument \"{unknown}\".");
        }

        return script.Args.SelectMany(arg => BuildOne(arg, values)).ToList();
    }

    private static IEnumerable<string> BuildOne(ScriptArgConfig arg, IReadOnlyDictionary<string, string?> values)
    {
        if (arg.Type == EScriptArgType.Fixed)
        {
            return [arg.Format];
        }

        string label = arg.Label ?? arg.Name;
        string value = (values.TryGetValue(arg.Name, out string? given) && given != null ? given : arg.Default ?? "").Trim();
        if (value.Any(char.IsControl))
        {
            throw ApiException.BadRequest($"{label}: line breaks and control characters are not allowed.");
        }

        if (arg.Type == EScriptArgType.Flag)
        {
            return value switch
            {
                "true" => [arg.Format],
                "false" or "" => [],
                _ => throw ApiException.BadRequest($"{label}: must be true or false."),
            };
        }

        if (value.Length == 0)
        {
            return arg.Required ? throw ApiException.BadRequest($"{label} is required.") : [];
        }

        if (arg.Type == EScriptArgType.Choice && !arg.Choices.Contains(value))
        {
            throw ApiException.BadRequest($"{label}: \"{value}\" is not one of {string.Join(", ", arg.Choices)}.");
        }

        IReadOnlyList<string> words = arg.Type == EScriptArgType.Extra ? SplitWords(value, label) : [value];
        return words.Select(word => arg.Format.Replace("{value}", word));
    }

    /// <summary>Splits like a shell does, with '…', "…" and \ but without expanding anything.</summary>
    public static IReadOnlyList<string> SplitWords(string text, string label = "Arguments")
    {
        List<string> words = [];
        StringBuilder? word = null;
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == quote)
            {
                quote = '\0';
            }
            else if (c == '\\' && quote != '\'' && i + 1 < text.Length && (quote == '\0' || text[i + 1] is '"' or '\\'))
            {
                (word ??= new StringBuilder()).Append(text[++i]);
            }
            else if (quote == '\0' && (c is '\'' or '"'))
            {
                quote = c;
                word ??= new StringBuilder(); // '' is a word too
            }
            else if (quote == '\0' && char.IsWhiteSpace(c))
            {
                if (word != null)
                {
                    words.Add(word.ToString());
                    word = null;
                }
            }
            else
            {
                (word ??= new StringBuilder()).Append(c);
            }
        }

        if (quote != '\0')
        {
            throw ApiException.BadRequest($"{label}: a {quote} is not closed.");
        }

        if (word != null)
        {
            words.Add(word.ToString());
        }

        return words;
    }
}
