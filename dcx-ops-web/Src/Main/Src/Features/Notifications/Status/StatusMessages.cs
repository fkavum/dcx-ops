using System.Globalization;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Status;

namespace Main.Features.Notifications.Status;

/// <summary>What a message about the status of something says. The title alone must be enough: a phone shows only that.</summary>
internal sealed class StatusMessages(AppConfig config, DateTime now, TimeZoneInfo zone)
{
    private const int NamesInTitle = 3;

    /// <summary>One item of a message.</summary>
    /// <param name="Since">When it began to fail.</param>
    public sealed record Line(StatusItem Item, EStatusState State, string Reason, DateTime Since, int Failures);

    /// <param name="cause">Of a group that has one: "host/box" or "docker"; null when each has its own reason.</param>
    /// <param name="causeReason">Why the cause itself does not work.</param>
    /// <param name="isReminder">It was told before.</param>
    public (string Title, IReadOnlyList<string> Lines) Down(IReadOnlyList<Line> items, string? cause, bool isBroken, string? causeReason, bool isReminder)
    {
        DateTime since = items.Min(item => item.Since);
        string still = isReminder ? "still " : "", forHow = isReminder ? $", for {Duration(now - since)}" : "";
        List<string> lines = [];
        string title;
        if (cause != null)
        {
            List<Line> others = items.Where(item => item.Item.Id != cause).ToList();
            title = $"{NameOf(cause)} {(isBroken ? $"is {still}down" : $"{still}has a problem")}{forHow}{(others.Count == 0 ? "" : $", which affects {Names(others.Select(item => NameOf(item.Item)))}")}";
            lines.Add(causeReason ?? items[0].Reason);
            if (others.Count > 0)
            {
                lines.Add("Affected:");
                lines.AddRange(others.Select(item => $"- {NameOf(item.Item)}"));
            }
        }
        else if (items.Count == 1)
        {
            Line item = items[0];
            title = $"{NameOf(item.Item)} {(item.State == EStatusState.Offline ? $"is {still}down" : $"{still}has a problem")}{forHow}";
            lines.Add(item.Reason);
        }
        else
        {
            title = $"{items.Count} things of {ProjectOf(items[0].Item)} {(items.All(item => item.State == EStatusState.Offline) ? $"are {still}down" : $"{still}have problems")}{forHow}: {Names(items.Select(item => ShortName(item.Item)))}";
            lines.AddRange(items.Select(item => $"- {ShortName(item.Item)}: {item.Reason}"));
        }

        lines.Add($"Since {Time(since)}, {Count(items.Max(item => item.Failures), "failed check")}.");
        if (items.Count == 1 && items[0].Item.Target.Length > 0)
        {
            lines.Add($"Checked with: {items[0].Item.Target}");
        }

        return (title, lines);
    }

    /// <param name="cause">What they were told with, when that is back too.</param>
    /// <param name="lastFailure">The last check that still failed.</param>
    /// <param name="stillDown">Told together with them, and not back yet.</param>
    public (string Title, IReadOnlyList<string> Lines) Recovered(IReadOnlyList<Line> items, string? cause, DateTime lastFailure, IReadOnlyList<StatusItem> stillDown)
    {
        DateTime since = items.Min(item => item.Since);
        string after = $"after {Duration(now - since)}";
        List<string> lines = [];
        string title;
        if (items.Count == 1)
        {
            title = $"{NameOf(items[0].Item)} is back {after}";
            lines.Add(items[0].Reason);
        }
        else if (cause != null)
        {
            title = $"{NameOf(cause)} is back {after}, with {Names(items.Where(item => item.Item.Id != cause).Select(item => NameOf(item.Item)))}";
        }
        else
        {
            bool sameProject = items.All(item => item.Item.Projects.Count == 1 && item.Item.Projects[0] == items[0].Item.Projects.FirstOrDefault());
            title = sameProject
                ? $"{items.Count} things of {ProjectOf(items[0].Item)} are back {after}: {Names(items.Select(item => ShortName(item.Item)))}"
                : $"{items.Count} things are back {after}: {Names(items.Select(item => NameOf(item.Item)))}";
        }

        if (items.Count > NamesInTitle)
        {
            lines.AddRange(items.Select(item => $"- {NameOf(item.Item)}"));
        }

        lines.Add($"It was down from {Time(since)} to {Time(now)}.");
        if (now - lastFailure > TimeSpan.FromMinutes(30))
        {
            lines.Add($"Nothing was checked between {Time(lastFailure)} and now, so it may have been back earlier.");
        }

        if (stillDown.Count > 0)
        {
            lines.Add("Still down:");
            lines.AddRange(stillDown.Select(item => $"- {NameOf(item)}"));
        }

        return (title, lines);
    }

    public (string Title, IReadOnlyList<string> Lines) Certificate(IReadOnlyList<(StatusItem Item, DateTime Ends, int Days)> items)
    {
        int days = items.Min(item => item.Days);
        string left = days <= 0 ? "in less than a day" : $"in {Count(days, "day")}";
        string title = items.Count == 1
            ? $"The certificate of {items[0].Item.Title} ({ProjectOf(items[0].Item)} {items[0].Item.Environment}) ends {left}"
            : $"{items.Count} certificates of {ProjectOf(items[0].Item)} end soon, the first {left}: {Names(items.Select(item => ShortName(item.Item)))}";
        List<string> lines = items.Select(item => $"{(items.Count == 1 ? "It" : $"- {ShortName(item.Item)}:")} ends on {Time(item.Ends)}. {item.Item.Target}").ToList();
        lines.Add("After that, browsers and apps refuse the connection. Certificates are usually renewed by the server itself: look there why that does not work.");
        return (title, lines);
    }

    // ---- words

    private string NameOf(string cause) => cause == StatusWatch.DockerCause ? "Docker on this PC" : $"Host {cause[(cause.IndexOf('/') + 1)..]}";

    /// <summary>"api of Shop prod", "web of Shop on this PC", "Database shop-db", "Host box", "S3".</summary>
    public string NameOf(StatusItem item) => item.Group switch
    {
        EStatusGroup.Endpoint => $"{item.Title} of {ProjectOf(item)} {item.Environment}",
        EStatusGroup.Service => $"{item.Title} of {ProjectOf(item)} on this PC",
        EStatusGroup.Database => $"Database {item.Title}",
        EStatusGroup.Host => $"Host {item.Title}",
        _ => item.Title,
    };

    /// <summary>Next to others of the same project.</summary>
    private string ShortName(StatusItem item) => item.Group switch
    {
        EStatusGroup.Endpoint => $"{item.Title} ({item.Environment})",
        EStatusGroup.Service => $"{item.Title} (this PC)",
        _ => NameOf(item),
    };

    private string ProjectOf(StatusItem item) => item.Projects.Count == 0 ? "no project" : config.FindProject(item.Projects[0])?.Name is { Length: > 0 } name ? name : item.Projects[0];

    private static string Names(IEnumerable<string> names)
    {
        List<string> all = names.ToList();
        return all.Count <= NamesInTitle + 1 ? string.Join(", ", all) : $"{string.Join(", ", all.Take(NamesInTitle))} and {all.Count - NamesInTitle} more";
    }

    /// <summary>"14:05" today, else "Tue 2 Jun, 14:05", in the time of this PC.</summary>
    private string Time(DateTime utc)
    {
        DateTime local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone), today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), zone);
        string format = local.Date == today.Date ? "HH:mm" : local.Year == today.Year ? "ddd d MMM, HH:mm" : "d MMM yyyy, HH:mm";
        return local.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>"40 seconds", "12 minutes", "3 hours and 5 minutes", "2 days and 4 hours".</summary>
    internal static string Duration(TimeSpan time)
    {
        if (time < TimeSpan.FromMinutes(1))
        {
            return Count(Math.Max(1, (int)time.TotalSeconds), "second");
        }

        int minutes = (int)Math.Round(time.TotalMinutes);
        return minutes < 60 ? Count(minutes, "minute")
            : minutes < 60 * 24 ? Join(Count(minutes / 60, "hour"), minutes % 60, "minute")
            : Join(Count(minutes / 60 / 24, "day"), minutes / 60 % 24, "hour");

        static string Join(string first, int rest, string unit) => rest == 0 ? first : $"{first} and {Count(rest, unit)}";
    }

    private static string Count(int number, string unit) => $"{number} {unit}{(number == 1 ? "" : "s")}";
}
