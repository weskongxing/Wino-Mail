#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Wino.AI;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;

namespace Wino.Mail.ViewModels.Suggestions;

public enum ReaderSuggestionKind
{
    AddToCalendar,
    CreateTask,
    CopyCode
}

/// <summary>One action the reader offers for what the local model found in the shown message.</summary>
public sealed record ReaderSuggestion(
    ReaderSuggestionKind Kind,
    string Label,
    WinoIconGlyph Glyph,
    DateTime Start = default,
    DateTime End = default,
    bool IsAllDay = false,
    string? Code = null);

public static class ReaderSuggestionBuilder
{
    /// <summary>A reader action creates something, so it takes only details the model is sure of.</summary>
    public const float MinimumConfidence = SmartSuggestionSource.SureConfidence;

    /// <summary>A wrong code is worse than none.</summary>
    public const float MinimumCodeConfidence = 0.9f;

    /// <summary>
    /// The actions for a message: a meeting request with a day becomes Add to calendar, a deadline (or a promise in a
    /// message the user sent) becomes a task due that day, a one-time code becomes Copy code. Days before
    /// <paramref name="today"/> offer nothing, and an invitation keeps its own card.
    /// </summary>
    public static List<ReaderSuggestion> Build(TextAnalysis analysis, DateOnly today, bool isSentByUser, bool hasInvitation)
    {
        ArgumentNullException.ThrowIfNull(analysis);

        var suggestions = new List<ReaderSuggestion>(3);
        var culture = CultureInfo.CurrentCulture;
        var sure = analysis.Entities.Where(static entity => entity.Confidence >= MinimumConfidence).ToList();
        var dates = sure.Select(static entity => entity.Value).OfType<DateValue>().Where(value => value.Date >= today).ToList();

        if (!hasInvitation && analysis.Signals.Contains(TextSignal.MeetingRequest) && dates.FirstOrDefault() is { } meetingDay)
        {
            var range = sure.Select(static entity => entity.Value).OfType<TimeRangeValue>().FirstOrDefault();
            var time = range?.Start ?? sure.Select(static entity => entity.Value).OfType<TimeValue>().Select(static value => value.Time).FirstOrDefault(static value => value.HasValue);
            var isAllDay = time is null;
            var start = meetingDay.Date.ToDateTime(time ?? TimeOnly.MinValue);
            var end = isAllDay ? start.AddDays(1)
                : range is not null && range.End > range.Start ? meetingDay.Date.ToDateTime(range.End)
                : start.AddHours(1);

            suggestions.Add(new ReaderSuggestion(
                ReaderSuggestionKind.AddToCalendar,
                string.Format(culture, Translator.ReaderSuggestion_AddToCalendarFormat, FormatDay(start, isAllDay, culture)),
                WinoIconGlyph.CalendarAdd,
                start,
                end,
                isAllDay));
        }

        var hasDueSignal = analysis.Signals.Contains(TextSignal.Deadline) || (isSentByUser && analysis.Signals.Contains(TextSignal.Commitment));
        var dueDay = dates.FirstOrDefault(static value => value.Modifier is DateModifier.By or DateModifier.Before or DateModifier.Until) ?? dates.FirstOrDefault();

        if (hasDueSignal && dueDay is not null)
        {
            var due = dueDay.Date.ToDateTime(TimeOnly.MinValue);

            suggestions.Add(new ReaderSuggestion(
                ReaderSuggestionKind.CreateTask,
                string.Format(culture, Translator.ReaderSuggestion_CreateTaskFormat, FormatDay(due, isAllDay: true, culture)),
                WinoIconGlyph.TaskList,
                due,
                due,
                IsAllDay: true));
        }

        var code = analysis.Entities
            .Where(static entity => entity.Confidence >= MinimumCodeConfidence)
            .Select(static entity => entity.Value)
            .OfType<CodeValue>()
            .FirstOrDefault(static value => value.Kind == CodeKind.Otp && !string.IsNullOrWhiteSpace(value.Code));

        if (code is not null)
        {
            suggestions.Add(new ReaderSuggestion(
                ReaderSuggestionKind.CopyCode,
                string.Format(culture, Translator.ReaderSuggestion_CopyCodeFormat, code.Code),
                WinoIconGlyph.Copy,
                Code: code.Code));
        }

        return suggestions;
    }

    private static string FormatDay(DateTime value, bool isAllDay, CultureInfo culture)
    {
        var day = $"{value.ToString("ddd", culture)}, {value.ToString("M", culture)}";

        return isAllDay ? day : $"{day}, {value.ToString("t", culture)}";
    }
}
