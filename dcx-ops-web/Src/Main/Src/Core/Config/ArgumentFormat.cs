using System.Text;
using Main.Core.Common;

namespace Main.Core.Config;

/// <summary>How the <see cref="ScriptArgConfig.Format"/> of an argument becomes words of a command line.</summary>
public static class ArgumentFormat
{
    /// <summary>
    /// "--tag {value}" is two arguments, and quotes keep words together. A format without spaces is one argument as it is, whatever is in it.
    /// The value is filled in afterwards, so it never splits.
    /// </summary>
    public static IReadOnlyList<string> Words(string format) => format.Any(char.IsWhiteSpace) ? Split(format, "The format") : [format];

    /// <summary>Null when it can be split.</summary>
    public static string? FindProblem(string format)
    {
        try
        {
            _ = Words(format);
            return null;
        }
        catch (ApiException)
        {
            return "a quote is not closed";
        }
    }

    /// <summary>Splits like a shell does, with '…', "…" and \ but without expanding anything.</summary>
    public static IReadOnlyList<string> Split(string text, string label)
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
