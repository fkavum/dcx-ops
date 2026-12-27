using System.Text;
using System.Text.RegularExpressions;
using Main.Core.Common;

namespace Main.Features.Mysql.Viewer;

/// <summary>
/// Lets exactly one reading statement through: SELECT, WITH … SELECT, SHOW, DESCRIBE, EXPLAIN. The server's read-only transaction
/// refuses changes to data and tables by itself; this is for what it does not refuse (SET GLOBAL, FLUSH, RESET, KILL, INTO OUTFILE, a
/// CALL that commits first) and so that not everything hangs on one check. When in doubt it refuses: an odd column name can be put in `backticks`.
/// </summary>
public static partial class SqlGuard
{
    private const string Allowed = "The viewer is read-only: SELECT, WITH … SELECT, SHOW, DESCRIBE and EXPLAIN are allowed.";

    // Deliberately without looking at a digit or a dot in front: MySQL reads "1e1INTO" and "1.FOR UPDATE" as a number and a word.
    private const string Before = @"(?<![A-Za-z_$\u0080-\uFFFF])";
    private const string After = @"(?![A-Za-z0-9_$\u0080-\uFFFF])";

    [GeneratedRegex($@"{Before}INTO{After}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntoPattern();

    [GeneratedRegex($@"{Before}(FOR\s+(UPDATE|SHARE)|LOCK\s+IN\s+SHARE){After}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LockPattern();

    [GeneratedRegex("SET_VAR|MAX_EXECUTION_TIME|RESOURCE_GROUP", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HintPattern();

    private static readonly string[] LockFunctions = ["GET_LOCK", "RELEASE_LOCK", "RELEASE_ALL_LOCKS"];

    /// <summary>The statement to send: without comments (so MySQL cannot read them differently) and without the last semicolon.</summary>
    public static string Check(string? sql)
    {
        Scan scan = Read(sql ?? "");
        List<Token> tokens = scan.Tokens;
        if (tokens.Count == 0)
        {
            throw ApiException.BadRequest("There is no statement to run.");
        }

        if (IntoPattern().IsMatch(scan.Bare))
        {
            throw ApiException.BadRequest($"INTO is refused: it writes a file or a variable. {Allowed}");
        }

        if (LockPattern().IsMatch(scan.Bare))
        {
            throw ApiException.BadRequest($"FOR UPDATE, FOR SHARE and LOCK IN SHARE MODE are refused: they lock rows. {Allowed}");
        }

        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            // `GET_LOCK`(…) is the same function.
            if (tokens[i].Kind is EToken.Word or EToken.Name && tokens[i + 1].IsSymbol('(')
                && LockFunctions.Contains(tokens[i].Text, StringComparer.OrdinalIgnoreCase))
            {
                throw ApiException.BadRequest($"{tokens[i].Text.ToUpperInvariant()} is refused: other sessions may wait for that lock. {Allowed}");
            }
        }

        if (tokens[0].IsWord("SHOW"))
        {
            return scan.Text;
        }

        if (tokens[0].IsWord("EXPLAIN") || tokens[0].IsWord("DESCRIBE") || tokens[0].IsWord("DESC"))
        {
            CheckExplain(tokens);
        }
        else
        {
            CheckQuery(tokens, 0);
        }

        return scan.Text;
    }

    /// <summary>MySQL knows no other place for the verb, so whatever follows it belongs to the SELECT.</summary>
    private static void CheckQuery(List<Token> tokens, int at)
    {
        while (at < tokens.Count && tokens[at].IsSymbol('('))
        {
            at++;
        }

        if (at < tokens.Count && tokens[at].IsWord("WITH"))
        {
            CheckQuery(tokens, SkipCommonTables(tokens, at + 1));
        }
        else if (at >= tokens.Count || !tokens[at].IsWord("SELECT"))
        {
            throw Refuse(tokens, at);
        }
    }

    /// <summary>[RECURSIVE] name [(columns)] AS (query) [, …]</summary>
    private static int SkipCommonTables(List<Token> tokens, int at)
    {
        at += at < tokens.Count && tokens[at].IsWord("RECURSIVE") ? 1 : 0;
        while (true)
        {
            Expect(at < tokens.Count && tokens[at].Kind is EToken.Word or EToken.Name);
            at++;
            if (at < tokens.Count && tokens[at].IsSymbol('('))
            {
                at = SkipParentheses(at);
            }

            Expect(at < tokens.Count && tokens[at].IsWord("AS"));
            Expect(at + 1 < tokens.Count && tokens[at + 1].IsSymbol('('));
            at = SkipParentheses(at + 1);
            if (at >= tokens.Count || !tokens[at].IsSymbol(','))
            {
                return at;
            }

            at++;
        }

        int SkipParentheses(int from)
        {
            int depth = 0;
            for (int i = from; i < tokens.Count; i++)
            {
                depth += tokens[i].IsSymbol('(') ? 1 : tokens[i].IsSymbol(')') ? -1 : 0;
                if (depth == 0)
                {
                    return i + 1;
                }
            }

            throw ApiException.BadRequest("A closing parenthesis is missing.");
        }

        static void Expect(bool isAsExpected)
        {
            if (!isAsExpected)
            {
                throw ApiException.BadRequest("The WITH clause is not understood. Expected: WITH name AS (SELECT …) SELECT …");
            }
        }
    }

    private static void CheckExplain(List<Token> tokens)
    {
        int at = 1;
        while (at < tokens.Count)
        {
            if (tokens[at].IsWord("ANALYZE") || tokens[at].IsWord("EXTENDED") || tokens[at].IsWord("PARTITIONS"))
            {
                at++;
            }
            else if (tokens[at].IsWord("FORMAT") && at + 2 < tokens.Count && tokens[at + 1].IsSymbol('='))
            {
                at += 3;
            }
            else
            {
                break;
            }
        }

        if (at >= tokens.Count)
        {
            throw ApiException.BadRequest("Explain what? Expected a SELECT or the name of a table.");
        }

        if (tokens[at].IsSymbol('(') || tokens[at].IsWord("SELECT") || tokens[at].IsWord("WITH"))
        {
            CheckQuery(tokens, at);
            return;
        }

        if (tokens[at].IsWord("FOR") && at + 1 < tokens.Count && tokens[at + 1].IsWord("CONNECTION"))
        {
            return;
        }

        // A table and perhaps a column: [database.]table [column or pattern]
        bool isTable = IsName(at);
        at++;
        if (at < tokens.Count && tokens[at].IsSymbol('.'))
        {
            isTable = isTable && IsName(at + 1);
            at += 2;
        }

        if (at < tokens.Count && (IsName(at) || tokens[at].Kind == EToken.String))
        {
            at++;
        }

        if (!isTable || at != tokens.Count)
        {
            throw Refuse(tokens, 0);
        }

        bool IsName(int index) => index < tokens.Count && tokens[index].Kind is EToken.Word or EToken.Name;
    }

    private static ApiException Refuse(List<Token> tokens, int at)
    {
        string what = at < tokens.Count ? tokens[at].Text : "";
        return ApiException.BadRequest(what.Length is 0 or > 40 ? Allowed : $"\"{what}\" is refused here. {Allowed}");
    }

    private enum EToken
    {
        Word,

        /// <summary>In backticks.</summary>
        Name,
        String,
        Symbol,
    }

    private readonly record struct Token(EToken Kind, string Text)
    {
        public bool IsWord(string word) => Kind == EToken.Word && Text.Equals(word, StringComparison.OrdinalIgnoreCase);
        public bool IsSymbol(char symbol) => Kind == EToken.Symbol && Text[0] == symbol;
    }

    /// <param name="Text">Without comments.</param>
    /// <param name="Bare">The same with empty strings and names, to search for keywords.</param>
    private sealed record Scan(List<Token> Tokens, string Text, string Bare);

    /// <summary>
    /// Splits the text the way MySQL does. The session has neither ANSI_QUOTES nor NO_BACKSLASH_ESCAPES (see <see cref="MysqlSessions"/>),
    /// with which strings would end elsewhere.
    /// </summary>
    private static Scan Read(string sql)
    {
        List<Token> tokens = [];
        var text = new StringBuilder();
        var bare = new StringBuilder();
        int at = 0;
        int end = -1; // where the first semicolon is
        while (at < sql.Length)
        {
            char c = sql[at];
            char next = at + 1 < sql.Length ? sql[at + 1] : '\0';
            if (c == '\0')
            {
                throw ApiException.BadRequest("The statement has a NUL character.");
            }

            if (IsSpace(c))
            {
                Add(at + 1);
            }
            else if (c == '#' || (c == '-' && next == '-' && (at + 2 >= sql.Length || IsSpace(sql[at + 2]) || char.IsAscii(sql[at + 2]) && char.IsControl(sql[at + 2]))))
            {
                int line = sql.IndexOf('\n', at);
                at = line < 0 ? sql.Length : line;
                AddSpace("");
            }
            else if (c == '/' && next == '*')
            {
                ReadComment();
            }
            else if (c == ';')
            {
                end = end < 0 ? text.Length : end;
                Add(at + 1);
            }
            else
            {
                if (end >= 0)
                {
                    throw ApiException.BadRequest("Only one statement at a time.");
                }

                int start = at;
                if (c is '\'' or '"' or '`')
                {
                    int close = FindClosing(sql, at);
                    tokens.Add(new Token(c == '`' ? EToken.Name : EToken.String, c == '`' ? sql[(at + 1)..close].Replace("``", "`") : ""));
                    text.Append(sql, start, close + 1 - start);
                    bare.Append(c).Append(c);
                    at = close + 1;
                }
                else if (IsWord(c))
                {
                    while (at < sql.Length && IsWord(sql[at]))
                    {
                        at++;
                    }

                    tokens.Add(new Token(EToken.Word, sql[start..at]));
                    text.Append(sql, start, at - start);
                    bare.Append(sql, start, at - start);
                }
                else
                {
                    tokens.Add(new Token(EToken.Symbol, c.ToString()));
                    Add(at + 1);
                }
            }
        }

        return new Scan(tokens, (end < 0 ? text.ToString() : text.ToString(0, end)).Trim(), bare.ToString());

        void Add(int to)
        {
            text.Append(sql, at, to - at);
            bare.Append(sql, at, to - at);
            at = to;
        }

        void AddSpace(string comment)
        {
            // The line breaks stay, for the line numbers in the server's messages.
            string space = " " + new string('\n', comment.Count(c => c == '\n'));
            text.Append(space);
            bare.Append(space);
        }

        void ReadComment()
        {
            int close = sql.IndexOf("*/", at + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                throw ApiException.BadRequest("A comment is not closed.");
            }

            string comment = sql[at..(close + 2)];
            if (comment.StartsWith("/*!") || comment.StartsWith("/*M!", StringComparison.OrdinalIgnoreCase))
            {
                throw ApiException.BadRequest("/*! … */ is refused: MySQL runs what is in it.");
            }

            if (comment.StartsWith("/*+"))
            {
                if (HintPattern().IsMatch(comment))
                {
                    throw ApiException.BadRequest("This optimizer hint is refused: it changes the session or its time limit.");
                }

                text.Append(comment);
                bare.Append(' ');
            }
            else
            {
                AddSpace(comment);
            }

            at = close + 2;
        }
    }

    private static int FindClosing(string sql, int open)
    {
        char quote = sql[open];
        for (int i = open + 1; i < sql.Length; i++)
        {
            if (sql[i] == '\\' && quote != '`')
            {
                i++;
            }
            else if (sql[i] == quote)
            {
                if (i + 1 < sql.Length && sql[i + 1] == quote)
                {
                    i++; // doubled: one of them, inside
                }
                else
                {
                    return i;
                }
            }
        }

        throw ApiException.BadRequest(quote == '`' ? "A name in backticks is not closed." : "A string is not closed.");
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\v' or '\f' or '\r';

    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= '\u0080';
}
