#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Wino.AI;
using Wino.Core.Domain;
using Wino.Core.Domain.Models.Tasks;

namespace Wino.Mail.ViewModels.Helpers;

/// <summary>
/// What a quick add box recognized, read the same way by every page and head: the chip labels and the title without
/// the recognized details. The Wino.AI analysis itself is never shown verbatim.
/// </summary>
public static class SmartTextDetails
{
    private static readonly HashSet<EntityKind> TitleKinds =
    [
        EntityKind.Date, EntityKind.Time, EntityKind.DateRange, EntityKind.TimeRange,
        EntityKind.Duration, EntityKind.Recurrence, EntityKind.Priority
    ];

    /// <summary>The label of a recognized detail, or null to show the recognized text itself.</summary>
    public static string? FormatChip(TextEntity entity, AnalysisContext context)
    {
        var culture = CultureInfo.CurrentCulture;
        return entity.Value switch
        {
            DateValue date => FormatDate(date.Date, context, culture),
            TimeValue { Time: { } time } => FormatTime(time, context, culture),
            DateRangeValue range => $"{FormatDate(range.Start, context, culture)} – {FormatDate(range.End, context, culture)}",
            TimeRangeValue range => $"{FormatTime(range.Start, context, culture)} – {FormatTime(range.End, context, culture)}",
            DurationValue duration => FormatDuration(duration.Duration),
            RecurrenceValue recurrence => TaskRecurrenceRule.Describe(recurrence.RRule, culture),
            _ when entity.Kind == EntityKind.Priority => Translator.ToDoPage_Important,
            _ => null
        };
    }

    /// <summary>
    /// The title to save: the model's clean title, or the text without the recognized dates, times, durations,
    /// recurrence and priority when a removed chip cleared it, or the raw text when nothing was recognized.
    /// </summary>
    public static string ResolveTitle(string text, TextAnalysis analysis)
    {
        var raw = (text ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(analysis.CleanTitle))
            return analysis.CleanTitle.Trim();

        var spans = analysis.Entities.Where(entity => TitleKinds.Contains(entity.Kind)).OrderByDescending(entity => entity.Start).ToList();
        if (spans.Count == 0 || text is null)
            return raw;

        var builder = new StringBuilder(text);
        foreach (var span in spans)
        {
            if (span.Start >= 0 && span.End <= builder.Length && span.End > span.Start)
                builder.Remove(span.Start, span.End - span.Start);
        }

        var title = string.Join(' ', builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', ',', ';', ':', '-', '.');
        return string.IsNullOrWhiteSpace(title) ? raw : title;
    }

    /// <summary>
    /// The task fields a quick add text sets, limited to what the list's provider stores: Google Tasks keeps a due day
    /// only, so it gets no time, recurrence or importance. A time or recurrence without a date falls on the reference day.
    /// </summary>
    public static QuickAddTaskFields ReadTaskFields(string text, TextAnalysis analysis, TaskCapabilities capabilities, DateTime referenceLocal)
    {
        var date = First<DateValue>(analysis)?.Date ?? First<DateRangeValue>(analysis)?.Start;
        var time = analysis.Entities.Select(entity => entity.Value).OfType<TimeValue>().Select(value => value.Time).FirstOrDefault(value => value.HasValue)
            ?? First<TimeRangeValue>(analysis)?.Start;
        var recurrence = capabilities.SupportsRecurrence ? TaskFields.NormalizeRecurrence(First<RecurrenceValue>(analysis)?.RRule) : null;
        var dueTime = capabilities.SupportsReminder ? time : null;

        if (date is null && (dueTime is not null || recurrence is not null))
            date = DateOnly.FromDateTime(referenceLocal);

        return new QuickAddTaskFields(
            ResolveTitle(text, analysis),
            date?.ToDateTime(TimeOnly.MinValue),
            dueTime,
            recurrence,
            capabilities.SupportsImportance && Has(analysis, EntityKind.Priority));
    }

    /// <summary>
    /// What a quick add text will set on the task, as one line: "Title: Pay rent · Due date: Tomorrow, 20:00 · Repeat:
    /// Every month · Important". Null when the text sets nothing. <paramref name="includeDue"/> is false when the user
    /// already picked a due date, which wins.
    /// </summary>
    public static string? DescribeTaskFields(string text, QuickAddTaskFields fields, AnalysisContext context, bool includeDue)
    {
        var culture = CultureInfo.CurrentCulture;
        var parts = new List<string>(4);

        if (includeDue && fields.DueDate is DateTime dueDate)
        {
            var due = FormatDate(DateOnly.FromDateTime(dueDate), context, culture);
            if (fields.DueTime is TimeOnly dueTime)
                due = $"{due}, {FormatTime(dueTime, context, culture)}";

            parts.Add(Label(Translator.ToDoPage_DueDate, due));
        }

        if (fields.Recurrence is not null)
            parts.Add(Label(Translator.ToDoPage_Repeat, TaskRecurrenceRule.Describe(fields.Recurrence, culture)));

        if (fields.IsImportant)
            parts.Add(Translator.ToDoPage_Important);

        if (parts.Count == 0)
            return null;

        if (!string.Equals(fields.Title, (text ?? string.Empty).Trim(), StringComparison.Ordinal))
            parts.Insert(0, Label(Translator.SmartSuggestion_Title, fields.Title));

        return Join(parts);
    }

    public static string Label(string name, string value)
        => string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_LabeledFormat, name, value);

    public static string Join(IEnumerable<string> parts) => string.Join(" · ", parts);

    /// <summary>The lowest confidence among the recognized details of the given kinds; 0 when there is none.</summary>
    public static float Confidence(TextAnalysis analysis, params EntityKind[] kinds)
    {
        var confidences = analysis.Entities.Where(entity => kinds.Contains(entity.Kind)).Select(entity => entity.Confidence).ToList();
        return confidences.Count == 0 ? 0 : confidences.Min();
    }

    /// <summary>The value of the first recognized detail of a kind that has one.</summary>
    public static T? First<T>(TextAnalysis analysis) where T : EntityValue
        => analysis.Entities.Select(entity => entity.Value).OfType<T>().FirstOrDefault();

    public static bool Has(TextAnalysis analysis, EntityKind kind)
        => analysis.Entities.Any(entity => entity.Kind == kind);

    private static string FormatDate(DateOnly date, AnalysisContext context, CultureInfo culture)
    {
        var days = date.DayNumber - DateOnly.FromDateTime(context.ReferenceLocal).DayNumber;
        if (days == 0)
            return Translator.Today;

        if (days == 1)
            return Translator.ToDoPage_DuePresetTomorrow;

        var value = date.ToDateTime(TimeOnly.MinValue);
        return $"{value.ToString("ddd", culture)}, {value.ToString("M", culture)}";
    }

    private static string FormatTime(TimeOnly time, AnalysisContext context, CultureInfo culture)
        => time.ToString(context.Uses24HourClock ? "HH:mm" : "h:mm tt", culture);

    private static string FormatDuration(TimeSpan duration)
    {
        var hours = (int)duration.TotalHours;
        var minutes = duration.Minutes;
        if (hours == 0)
            return $"{minutes} min";

        return minutes == 0 ? $"{hours} h" : $"{hours} h {minutes} min";
    }
}

/// <summary>The fields a quick add text sets on a new task. <see cref="DueTime"/> becomes the reminder.</summary>
public sealed record QuickAddTaskFields(string Title, DateTime? DueDate, TimeOnly? DueTime, string? Recurrence, bool IsImportant);
