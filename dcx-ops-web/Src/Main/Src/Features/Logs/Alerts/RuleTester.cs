using System.Text.Json;
using System.Text.RegularExpressions;
using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Projects;

namespace Main.Features.Logs.Alerts;

/// <summary>Tries a rule that need not be saved on lines that are there already, with the same code that watches.</summary>
public sealed class RuleTester(IConfigStore configStore, LogHistory history)
{
    private const int MaxLines = 2000, MaxShown = 2000;

    public async Task<TriedRule> TryAsync(TryRuleRequest request, CancellationToken cancellationToken)
    {
        LogAlertConfig rule = Read(request);
        var matcher = new LineMatcher(rule);
        List<(string Text, DateTime? Time)> lines;
        if (request.Lines != null)
        {
            lines = request.Lines.Take(MaxLines).Select(line => (LogText.Clean(line), (DateTime?)null)).ToList();
        }
        else
        {
            LogPlace place = LogPlace.Find(configStore.Config, request.Project, request.Service ?? "", request.Environment, request.Source ?? "");
            try
            {
                LogPart part = await history.ReadAsync(place, null, Math.Clamp(request.Last, 1, MaxLines), cancellationToken);
                lines = part.Lines.Select(line => LogText.StampOf(line) is { } stamp
                    ? (LogText.Clean(line[(LogText.StampLength + 1)..]), LogText.TimeOf(stamp)) : (LogText.Clean(line), (DateTime?)null)).ToList();
            }
            catch (ApiException e)
            {
                return new TriedRule(e.Message, [], 0, 0, null, "");
            }
        }

        var counter = new AlertCounter(rule.Count, TimeSpan.FromMinutes(rule.WithinMinutes), TimeSpan.FromMinutes(rule.CooldownMinutes));
        List<TriedLine> tried = [];
        int matches = 0, ignored = 0, alerts = 0;
        bool hasTimes = lines.Count > 0 && lines.All(line => line.Time != null);
        try
        {
            foreach ((string text, DateTime? time) in lines)
            {
                (int Index, int Length)? found = matcher.Find(text, out bool isIgnored);
                // Too long for the page: the part with the match.
                string shown = text.Length <= MaxShown ? text : LogText.Cut(text, MaxShown, found?.Index ?? 0);
                int start = found == null ? 0 : text.Length <= MaxShown ? found.Value.Index : Math.Max(0, shown.IndexOf(text.AsSpan(found.Value.Index, Math.Min(found.Value.Length, 50)).ToString(), StringComparison.Ordinal));
                tried.Add(new TriedLine(shown, found != null && !isIgnored, isIgnored, start, Math.Min(found?.Length ?? 0, shown.Length - start)));
                if (time != null && counter.FindDue(time.Value) != null)
                {
                    alerts++;
                }

                if (found != null && !isIgnored)
                {
                    matches++;
                    alerts += time != null && counter.Add(time.Value).Kind == EHit.Alert ? 1 : 0;
                }
                else if (isIgnored)
                {
                    ignored++;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new TriedRule("This expression takes too long for one of these lines. A rule like that is switched off after a few of them.", [], 0, 0, null, "");
        }

        int? messages = hasTimes ? alerts : matches < rule.Count ? 0 : rule.Count == 1 ? 1 : null;
        return new TriedRule(null, tried, matches, ignored, messages, Describe(rule, lines.Count, matches, messages, hasTimes));
    }

    private static string Describe(LogAlertConfig rule, int lines, int matches, int? messages, bool hasTimes) => 0 switch
    {
        _ when lines == 0 => "There are no lines yet.",
        _ when matches == 0 => "No message: nothing matches.",
        _ when matches < rule.Count => $"No message: it takes {rule.Count} lines within {rule.WithinMinutes} min.",
        _ when hasTimes => messages == 0 ? $"No message: never {rule.Count} lines within {rule.WithinMinutes} min."
            : messages == 1 ? "One message, by the times of these lines." : $"{messages} messages, by the times of these lines, with the silence of {rule.CooldownMinutes} min between them.",
        _ when rule.Count == 1 => $"There would have been a message at the first of them, and then at most one every {rule.CooldownMinutes} min.",
        _ => $"There would have been a message, if {rule.Count} of them came within {rule.WithinMinutes} min: these lines have no time that could tell.",
    };

    private static LogAlertConfig Read(TryRuleRequest request)
    {
        var forms = new FormMerger();
        LogAlertConfig rule = forms.Merge(typeof(LogAlertConfig), request.Rule, null).Deserialize<LogAlertConfig>(AppJson.Options)!;
        List<FieldError> errors = [..forms.Errors];
        Check("pattern", string.IsNullOrEmpty(rule.Pattern) ? "enter what to look for" : LogPattern.FindProblem(rule.Pattern, rule.Regex, rule.MatchCase));
        Check("ignore", string.IsNullOrEmpty(rule.Ignore) ? null : LogPattern.FindProblem(rule.Ignore, rule.Regex, rule.MatchCase));
        Check("count", rule.Count < 1 ? "at least 1" : null);
        Check("withinMinutes", rule.WithinMinutes < 1 ? "at least 1" : null);
        Check("cooldownMinutes", rule.CooldownMinutes < 1 ? "at least 1" : null);
        return errors.Count == 0 ? rule : throw ProjectEditor.Refused(errors.ToArray());

        void Check(string field, string? problem)
        {
            if (problem != null)
            {
                errors.Add(new FieldError(field, "", problem));
            }
        }
    }
}
