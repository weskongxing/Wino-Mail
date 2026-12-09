using System.Globalization;
using System.Text.RegularExpressions;
using Wino.AI;

namespace Wino.Mail.Controls.Playground.Models;

/// <summary>
/// Deterministic sample data for the smart text box: a few English patterns stand in for the model so the chips can
/// be checked without one. It is not how Wino recognizes text.
/// </summary>
internal sealed partial class SampleTextAnalyzer : ITextAnalyzer
{
    public static SampleTextAnalyzer Instance { get; } = new();

    public static AnalysisContext CreateContext()
        => new(DateTime.Now, TimeZoneInfo.Local.Id, true, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek, new List<string> { "en-US" });

    public static string? FormatChip(TextEntity entity, AnalysisContext context) => entity.Value switch
    {
        DateValue date when date.Date == DateOnly.FromDateTime(context.ReferenceLocal) => "Today",
        DateValue date when date.Date == DateOnly.FromDateTime(context.ReferenceLocal).AddDays(1) => "Tomorrow",
        DateValue date => date.Date.ToString("ddd d MMM", CultureInfo.CurrentCulture),
        TimeValue { Time: { } time } => time.ToString(context.Uses24HourClock ? "HH:mm" : "h:mm tt", CultureInfo.CurrentCulture),
        RecurrenceValue => "Every Monday",
        _ when entity.Kind == EntityKind.Priority => "!! Important",
        _ => null
    };

    public async ValueTask<TextAnalysis> AnalyzeAsync(TextAnalysisRequest request, CancellationToken cancellationToken = default)
    {
        await Task.Delay(40, cancellationToken);

        var text = request.Text;
        var today = DateOnly.FromDateTime(request.Context.ReferenceLocal);
        var entities = new List<TextEntity>();

        foreach (Match match in DayPattern().Matches(text))
        {
            var date = match.Value.Equals("today", StringComparison.OrdinalIgnoreCase) ? today : today.AddDays(1);
            entities.Add(new TextEntity(match.Index, match.Index + match.Length, EntityKind.Date, match.Value, null, 0.97f, new DateValue(date, DateModifier.None, true, false)));
        }

        foreach (Match match in TimePattern().Matches(text))
        {
            var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
            var minute = match.Groups["minute"].Success ? int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture) : 0;
            var meridiem = match.Groups["meridiem"].Value;
            if (meridiem.Equals("pm", StringComparison.OrdinalIgnoreCase) && hour < 12)
                hour += 12;
            else if (meridiem.Equals("am", StringComparison.OrdinalIgnoreCase) && hour == 12)
                hour = 0;

            if (hour < 24 && minute < 60)
                entities.Add(new TextEntity(match.Index, match.Index + match.Length, EntityKind.Time, match.Value, null, 0.95f, new TimeValue(new TimeOnly(hour, minute), null, false)));
        }

        foreach (Match match in RecurrencePattern().Matches(text))
            entities.Add(new TextEntity(match.Index, match.Index + match.Length, EntityKind.Recurrence, match.Value, null, 0.93f, new RecurrenceValue("FREQ=WEEKLY;BYDAY=MO")));

        foreach (Match match in PriorityPattern().Matches(text))
            entities.Add(new TextEntity(match.Index, match.Index + match.Length, EntityKind.Priority, match.Value, null, 0.99f, null));

        entities.Sort((left, right) => left.Start.CompareTo(right.Start));
        var title = request.Profile == AnalyzerProfile.QuickAdd ? CleanTitle(text, entities) : null;
        return new TextAnalysis(entities.ToArray(), entities.Count > 0 ? TextIntent.Task : TextIntent.None, Array.Empty<TextSignal>(), title, entities.Count > 0 ? "sample" : string.Empty);
    }

    private static string CleanTitle(string text, List<TextEntity> entities)
    {
        var chars = text.ToCharArray();
        foreach (var entity in entities)
        {
            for (var i = entity.Start; i < entity.End; i++)
                chars[i] = ' ';
        }

        var words = new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 0 && words[^1] is "at" or "on" or "by")
            words.RemoveAt(words.Count - 1);

        return string.Join(' ', words);
    }

    [GeneratedRegex(@"\b(today|tomorrow)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DayPattern();

    [GeneratedRegex(@"\b(?<hour>\d{1,2})(:(?<minute>\d{2}))?\s*(?<meridiem>am|pm)\b|\b(?<hour>\d{1,2}):(?<minute>\d{2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex TimePattern();

    [GeneratedRegex(@"\bevery monday\b", RegexOptions.IgnoreCase)]
    private static partial Regex RecurrencePattern();

    [GeneratedRegex(@"!!")]
    private static partial Regex PriorityPattern();
}
