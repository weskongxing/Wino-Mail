#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Wino.AI;
using Wino.Mail.ViewModels.Helpers;
using Wino.Services.Interfaces;

namespace Wino.Mail.ViewModels.Calendar;

/// <summary>
/// The quick event title box recognizes a date, a time or time range, a duration and a location in the title. They fill
/// the quick event on top of the selection the popup opened with; a value the user changed by hand is never overwritten.
/// </summary>
public partial class CalendarPageViewModel
{
    private QuickEventBaseline? _quickEventBaseline;
    private bool _isApplyingQuickEventDetails;
    private bool _quickEventTimesEdited;
    private bool _quickEventLocationEdited;
    private string? _quickEventAnalysisText;
    private TextAnalysis? _quickEventAnalysis;

    /// <summary>Wino's local models for the quick event title box; null where the head composes none.</summary>
    public ILocalAiService? LocalAi { get; }

    public AnalysisContext CreateAnalysisContext()
        => LocalAi?.CreateContext() ?? new AnalysisContext(DateTime.Now, TimeZoneInfo.Local.Id, true, DayOfWeek.Monday, new List<string> { CultureInfo.CurrentUICulture.Name });

    /// <summary>What the title box recognized in <paramref name="text"/>; fills the fields the user has not changed.</summary>
    public void ApplyQuickEventAnalysis(string text, TextAnalysis analysis)
    {
        _quickEventAnalysisText = text;
        _quickEventAnalysis = analysis;

        if (_quickEventBaseline is not { } baseline || SelectedQuickEventDate is null || CurrentSettings is null)
            return;

        var date = SmartTextDetails.First<DateValue>(analysis)?.Date ?? SmartTextDetails.First<DateRangeValue>(analysis)?.Start;
        var timeRange = SmartTextDetails.First<TimeRangeValue>(analysis);
        var time = analysis.Entities.Select(entity => entity.Value).OfType<TimeValue>().Select(value => value.Time).FirstOrDefault(value => value.HasValue);
        var duration = SmartTextDetails.First<DurationValue>(analysis)?.Duration;
        var location = analysis.Entities.FirstOrDefault(entity => entity.Kind == EntityKind.Location)?.Text;

        _isApplyingQuickEventDetails = true;
        try
        {
            var day = date?.ToDateTime(TimeOnly.MinValue) ?? baseline.Start.Date;

            if (!_quickEventTimesEdited)
                ApplyQuickEventTimes(baseline, day, timeRange, time, duration);
            else if (date is not null && SelectedQuickEventDate is DateTime current && current.Date != day)
                MoveQuickEventToDay(current, day);

            if (!_quickEventLocationEdited)
                Location = location ?? baseline.Location;
        }
        finally
        {
            _isApplyingQuickEventDetails = false;
        }
    }

    partial void OnLocationChanged(string value)
    {
        if (_quickEventBaseline is not null && !_isApplyingQuickEventDetails)
            _quickEventLocationEdited = true;
    }

    private void ApplyQuickEventTimes(QuickEventBaseline baseline, DateTime day, TimeRangeValue? timeRange, TimeOnly? time, TimeSpan? duration)
    {
        TimeSpan? start = timeRange?.Start.ToTimeSpan() ?? time?.ToTimeSpan();
        TimeSpan? length = null;

        if (timeRange is not null)
        {
            length = timeRange.End.ToTimeSpan() - timeRange.Start.ToTimeSpan();
            if (length <= TimeSpan.Zero)
                length += TimeSpan.FromDays(1);
        }
        else if (start is not null)
        {
            length = duration ?? (baseline.IsAllDay ? QuickEventDefaultDuration : baseline.Length);
        }
        else if (duration is not null && !baseline.IsAllDay)
        {
            start = baseline.Start.TimeOfDay;
            length = duration;
        }

        if (start is TimeSpan startTime && length is TimeSpan eventLength && eventLength > TimeSpan.Zero)
        {
            var startDate = day.Add(startTime);
            var endDate = startDate.Add(eventLength);
            SelectedQuickEventDate = startDate;
            SelectQuickEventTimeRange(startTime, endDate.TimeOfDay);
            SelectedQuickEventEndDate = endDate.Date;
            return;
        }

        // Nothing about the time was recognized: the selection the popup opened with, on the recognized day.
        SelectedQuickEventDate = day.Add(baseline.Start.TimeOfDay);
        if (baseline.IsAllDay)
        {
            IsAllDay = true;
        }
        else
        {
            IsAllDay = false;
            SelectedStartTimeString = baseline.StartTimeString;
            SelectedEndTimeString = baseline.EndTimeString;
        }

        SelectedQuickEventEndDate = baseline.EndDate is DateTime endDay ? day.Add(endDay.Date - baseline.Start.Date) : null;
    }

    private void MoveQuickEventToDay(DateTime current, DateTime day)
    {
        var shift = day - current.Date;
        SelectedQuickEventDate = current.Add(shift);
        if (SelectedQuickEventEndDate is DateTime endDate)
            SelectedQuickEventEndDate = endDate.Add(shift);
    }

    private void NoteQuickEventTimesEdited()
    {
        if (_quickEventBaseline is not null && !_isApplyingQuickEventDetails)
            _quickEventTimesEdited = true;
    }

    private void CaptureQuickEventBaseline()
    {
        if (SelectedQuickEventDate is not DateTime start)
            return;

        var length = !IsAllDay && QuickEventSelectionEnd is DateTime end && end > start ? end - start : QuickEventDefaultDuration;
        _quickEventBaseline = new QuickEventBaseline(start, SelectedQuickEventEndDate, IsAllDay, SelectedStartTimeString, SelectedEndTimeString, length, Location ?? string.Empty);
        _quickEventTimesEdited = false;
        _quickEventLocationEdited = false;

        if (_quickEventAnalysis is { } analysis && string.Equals(_quickEventAnalysisText, EventName, StringComparison.Ordinal))
            ApplyQuickEventAnalysis(EventName, analysis);
    }

    private void ForgetQuickEventDetails()
    {
        _quickEventBaseline = null;
        _quickEventTimesEdited = false;
        _quickEventLocationEdited = false;
    }

    /// <summary>The title without the recognized date, time and duration, while the analysis belongs to the current title.</summary>
    private string GetQuickEventTitle()
    {
        var title = EventName ?? string.Empty;
        if (_quickEventAnalysis is { } analysis && string.Equals(_quickEventAnalysisText, title, StringComparison.Ordinal))
            return SmartTextDetails.ResolveTitle(title, analysis);

        return title;
    }

    private sealed record QuickEventBaseline(
        DateTime Start,
        DateTime? EndDate,
        bool IsAllDay,
        string StartTimeString,
        string EndTimeString,
        TimeSpan Length,
        string Location);
}
