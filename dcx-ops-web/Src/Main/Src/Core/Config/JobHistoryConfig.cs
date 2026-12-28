namespace Main.Core.Config;

/// <summary>How much of the job history is kept. What is over any of the limits goes, the oldest first.</summary>
public sealed class JobHistoryConfig
{
    /// <summary>Since a job ended.</summary>
    public int Days { get; set; } = 30;

    public int MaxJobs { get; set; } = 2000;

    /// <summary>Of all job folders together; that is nearly only their output.</summary>
    public int MaxMegabytes { get; set; } = 1024;

    /// <summary>Null when it can be used.</summary>
    public string? FindProblem() =>
        Days is < 1 or > 3650 ? "Jobs can be kept for 1 to 3650 days."
        : MaxJobs is < 1 or > 100_000 ? "The number of jobs must be between 1 and 100000."
        : MaxMegabytes is < 1 or > 1_000_000 ? "The size must be between 1 and 1000000 MB."
        : null;
}
