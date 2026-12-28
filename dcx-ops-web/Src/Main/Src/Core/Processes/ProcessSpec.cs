using System.Text;

namespace Main.Core.Processes;

/// <summary>One program with its arguments; no shell is involved, so nothing needs quoting.</summary>
/// <param name="Program">A tool name ("docker", resolved through <see cref="IToolResolver"/>) or an absolute path.</param>
public sealed record ProcessSpec(string Program, IReadOnlyList<string> Args)
{
    public ProcessSpec(string program, params string[] args) : this(program, (IReadOnlyList<string>)args)
    {
    }

    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// Added to the app's own environment; null removes a variable. Never shown in the command line, so this is
    /// the place for passwords (MYSQL_PWD).
    /// </summary>
    public IReadOnlyDictionary<string, string?> Env { get; init; } = new Dictionary<string, string?>();

    /// <summary>Sent to the program's input (UTF-8). Without it the input is empty, so a script that asks a question gets "end of file".</summary>
    public string? StdinText { get; init; }

    /// <summary>The command as a person would type it; <see cref="Env"/> and <see cref="StdinText"/> are left out.</summary>
    public string Display => DisplayArgs(Args.Prepend(Program));

    public static string DisplayArgs(IEnumerable<string> args) => string.Join(' ', args.Select(Quote));

    private static string Quote(string arg)
    {
        bool plain = arg.Length > 0 && arg.All(c => char.IsAsciiLetterOrDigit(c) || "-_./:=@%+,~\\".Contains(c));
        return plain ? arg : new StringBuilder("'").Append(arg.Replace("'", "'\\''")).Append('\'').ToString();
    }
}

/// <summary>
/// Programs connected like "a | b | c". Every stage's error output goes to the log, and the last stage's output too
/// unless <see cref="OutputFile"/> is set.
/// </summary>
public sealed record ProcessPipeline(IReadOnlyList<ProcessSpec> Stages)
{
    public ProcessPipeline(params ProcessSpec[] stages) : this((IReadOnlyList<ProcessSpec>)stages)
    {
    }

    /// <summary>Fed to the first stage, after its <see cref="ProcessSpec.StdinText"/> when that is set too.</summary>
    public string? InputFile { get; init; }

    /// <summary>Called often, with the number of bytes of <see cref="InputFile"/> read so far (before unzipping).</summary>
    public Action<long>? InputProgress { get; init; }

    /// <summary>Unzip <see cref="InputFile"/> on the way (done in-process, no gzip program needed).</summary>
    public bool GunzipInput { get; init; }

    /// <summary>
    /// Receives the last stage's output. Written as "&lt;file&gt;.part" and renamed only when the exit code is 0,
    /// so a file with the final name is always complete. An existing file is replaced.
    /// </summary>
    public string? OutputFile { get; init; }

    /// <summary>Gzip <see cref="OutputFile"/> on the way.</summary>
    public bool GzipOutput { get; init; }

    public string Display
    {
        get
        {
            string text = string.Join(" | ", Stages.Select(stage => stage.Display));
            if (InputFile != null)
            {
                text = GunzipInput ? $"gunzip -c {InputFile} | {text}" : $"{text} < {InputFile}";
            }

            return OutputFile == null ? text : $"{text}{(GzipOutput ? " | gzip" : "")} > {OutputFile}";
        }
    }

    public static implicit operator ProcessPipeline(ProcessSpec spec) => new(spec);
}
