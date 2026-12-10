#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using Wino.AI;
using Wino.Core.Domain;
using Wino.Mail.ViewModels.Helpers;
using Wino.Services.Interfaces;

namespace Wino.Mail.ViewModels.Suggestions;

/// <summary>A date and time read from typed text ("friday 9am", "tomorrow", "in 2 hours"), in local time.</summary>
public sealed record TypedTime(DateTime Local, string ValueText, string SourceText, float Confidence, bool IsPast)
{
    public SuggestionConfidenceBand Band => SmartSuggestionSource.GetBand(Confidence);
}

/// <summary>
/// The "Type a date or time" box of the snooze, send later and follow-up dialogs. The dialog's date and time pickers show
/// the result, so a sure time fills them at once (the AutoFill style) and no line repeats it; an unsure time is only
/// asked about, and a time that has passed is never filled. The text is analyzed 400 ms after the last key, a newer
/// text cancels the older one, and <see cref="ResolveNowAsync"/> reads it at once for Enter.
/// </summary>
public sealed partial class TypedTimeSuggestion : ObservableObject
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);

    // The NLU models learned dates inside sentences and often find nothing in a bare "tomorrow" or "in 2 hours"; framed
    // as a reminder they read it reliably in every pack language (checked 10 Dec 2026 on nlu-all). The frame never
    // reaches the user: entity offsets are moved back onto the typed text.
    private const string Frame = "Remind me ";

    private readonly ILocalAiService? _localAi;
    private readonly Func<Action, Task> _runOnUiThread;
    private readonly Func<TimeOnly> _defaultTime;

    private CancellationTokenSource? _pending;
    private string _text = string.Empty;

    public TypedTimeSuggestion(ILocalAiService? localAi, Func<Action, Task> runOnUiThread, Func<TimeOnly> defaultTime)
    {
        _localAi = localAi;
        _runOnUiThread = runOnUiThread ?? throw new ArgumentNullException(nameof(runOnUiThread));
        _defaultTime = defaultTime ?? throw new ArgumentNullException(nameof(defaultTime));
    }

    /// <summary>Raised on the UI thread with a sure time in the future: the head fills its pickers with it.</summary>
    public event EventHandler<TypedTime>? Resolved;

    /// <summary>The text no longer names a time: the head takes back what it filled.</summary>
    public event EventHandler? Cleared;

    /// <summary>False when the AI Features are off or not available; the head hides the box.</summary>
    public bool IsActive => _localAi is { IsAvailable: true };

    /// <summary>The latest reading of the text, sure or not; null when it names no time.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnsure))]
    [NotifyPropertyChangedFor(nameof(IsPast))]
    [NotifyPropertyChangedFor(nameof(Message))]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial TypedTime? Result { get; set; }

    /// <summary>The reading is unsure: the head offers it ("Did you mean …?") and fills only when it is picked.</summary>
    public bool IsUnsure => Result is { IsPast: false, Band: SuggestionConfidenceBand.Unsure };

    public bool IsPast => Result is { IsPast: true };

    /// <summary>The caption under the box: the question for an unsure time, or why a past time was not used.</summary>
    public string Message => Result switch
    {
        { IsPast: true } past => string.Format(CultureInfo.CurrentCulture, Translator.TypedTime_PastFormat, past.ValueText),
        { Band: SuggestionConfidenceBand.Unsure } unsure => string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_UnsureFormat, unsure.ValueText),
        _ => string.Empty
    };

    public bool HasMessage => Message.Length > 0;

    /// <summary>The box's text changed. Call on the UI thread.</summary>
    public void TextChanged(string? text)
    {
        _text = text ?? string.Empty;
        CancelPending();

        if (string.IsNullOrWhiteSpace(_text))
        {
            Show(null);
            return;
        }

        if (!IsActive)
            return;

        var pending = new CancellationTokenSource();
        _pending = pending;
        _ = ResolveAfterPauseAsync(_text, _defaultTime(), pending.Token);
    }

    /// <summary>Enter in the box: the text is read now. Returns the reading, which is also shown and, when sure, filled.</summary>
    public async Task<TypedTime?> ResolveNowAsync(string? text)
    {
        CancelPending();
        _text = text ?? string.Empty;

        if (!IsActive || string.IsNullOrWhiteSpace(_text))
            return null;

        var result = await ResolveAsync(_text, _defaultTime(), CancellationToken.None);
        await _runOnUiThread(() =>
        {
            if (string.Equals(text, _text, StringComparison.Ordinal))
                Show(result);
        });

        return result;
    }

    /// <summary>The unsure time was picked ("Did you mean …?"): it fills like a sure one.</summary>
    public void AcceptUnsure()
    {
        if (Result is { IsPast: false } result)
        {
            Result = result with { Confidence = 1f };
            Resolved?.Invoke(this, Result);
        }
    }

    /// <summary>
    /// What <paramref name="analysis"/> says about a moment: a date with its time, a date at <paramref name="defaultTime"/>,
    /// a time today (tomorrow when it already passed), or now plus a duration. Null when it names none.
    /// </summary>
    public static TypedTime? Resolve(string text, TextAnalysis analysis, AnalysisContext context, TimeOnly defaultTime)
    {
        var now = context.ReferenceLocal;
        var dateEntity = analysis.Entities.FirstOrDefault(static entity => entity.Value is DateValue or DateRangeValue);
        var timeEntity = analysis.Entities.FirstOrDefault(static entity => entity.Value is TimeValue { Time: not null })
                         ?? analysis.Entities.FirstOrDefault(static entity => entity.Value is TimeRangeValue);
        var durationEntity = analysis.Entities.FirstOrDefault(static entity => entity.Value is DurationValue { Duration.Ticks: > 0 });

        DateOnly? date = dateEntity?.Value switch
        {
            DateValue value => value.Date,
            DateRangeValue range => range.Start,
            _ => null
        };

        TimeOnly? time = timeEntity?.Value switch
        {
            TimeValue { RelativeOffset: { } offset } => TimeOnly.FromDateTime(now.Add(offset)),
            TimeValue value => SmartTextDetails.ResolveTime(value, date is not null, now),
            TimeRangeValue range => range.Start,
            _ => null
        };

        var used = new List<TextEntity>(3);
        DateTime local;

        if (timeEntity?.Value is TimeValue { RelativeOffset: { } relative } && date is null)
        {
            local = now.Add(relative);
            used.Add(timeEntity);
        }
        else if (date is DateOnly day)
        {
            local = day.ToDateTime(time ?? defaultTime);
            used.Add(dateEntity!);
            if (time is not null && timeEntity is not null)
                used.Add(timeEntity);
        }
        else if (time is TimeOnly onlyTime && timeEntity is not null)
        {
            local = DateOnly.FromDateTime(now).ToDateTime(onlyTime);
            if (local <= now)
                local = local.AddDays(1);

            used.Add(timeEntity);
        }
        else if (durationEntity?.Value is DurationValue duration)
        {
            local = now.Add(duration.Duration);
            used.Add(durationEntity);
        }
        else
        {
            return null;
        }

        local = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified);

        return new TypedTime(
            local,
            Format(local, now, context),
            SmartTextDetails.SourceOf(text, used),
            used.Min(static entity => entity.Confidence),
            local <= now);
    }

    private async Task ResolveAfterPauseAsync(string text, TimeOnly defaultTime, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TypingPause, cancellationToken).ConfigureAwait(false);
            var result = await ResolveAsync(text, defaultTime, cancellationToken).ConfigureAwait(false);

            await _runOnUiThread(() =>
            {
                if (!cancellationToken.IsCancellationRequested && string.Equals(text, _text, StringComparison.Ordinal))
                    Show(result);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading a typed date or time failed.");
        }
    }

    /// <summary><paramref name="defaultTime"/> is read on the UI thread before: the head reads it from a picker.</summary>
    private async Task<TypedTime?> ResolveAsync(string text, TimeOnly defaultTime, CancellationToken cancellationToken)
    {
        if (_localAi is not { } localAi)
            return null;

        var framed = await localAi.AnalyzeAsync(Frame + text, AnalyzerProfile.QuickAdd, cancellationToken).ConfigureAwait(false);
        var analysis = Unframe(framed);
        var result = Resolve(text, analysis, localAi.CreateContext(), defaultTime);
        return result is { Band: SuggestionConfidenceBand.Dropped } ? null : result;
    }

    /// <summary>Keeps the last reading while the same time is read again, so the caption never blinks between keys.</summary>
    private void Show(TypedTime? result)
    {
        var previous = Result;
        Result = result;

        if (result is null)
        {
            if (previous is not null)
                Cleared?.Invoke(this, EventArgs.Empty);

            return;
        }

        if (result.IsPast || result.Band != SuggestionConfidenceBand.Sure)
        {
            if (previous is { IsPast: false, Band: SuggestionConfidenceBand.Sure })
                Cleared?.Invoke(this, EventArgs.Empty);

            return;
        }

        if (previous is null || previous.Local != result.Local || previous.IsPast || previous.Band != SuggestionConfidenceBand.Sure)
            Resolved?.Invoke(this, result);
    }

    private static TextAnalysis Unframe(TextAnalysis framed)
    {
        var entities = new List<TextEntity>(framed.Entities.Count);
        foreach (var entity in framed.Entities)
        {
            if (entity.Start >= Frame.Length)
                entities.Add(entity with { Start = entity.Start - Frame.Length, End = entity.End - Frame.Length });
        }

        return framed with { Entities = entities, CleanTitle = null };
    }

    private static string Format(DateTime local, DateTime now, AnalysisContext context)
    {
        var culture = CultureInfo.CurrentCulture;
        var days = DateOnly.FromDateTime(local).DayNumber - DateOnly.FromDateTime(now).DayNumber;
        var day = days switch
        {
            0 => Translator.Today,
            1 => Translator.ToDoPage_DuePresetTomorrow,
            _ => $"{local.ToString("ddd", culture)}, {local.ToString("M", culture)}"
        };

        return $"{day}, {local.ToString(context.Uses24HourClock ? "HH:mm" : "h:mm tt", culture)}";
    }

    private void CancelPending()
    {
        var pending = Interlocked.Exchange(ref _pending, null);
        if (pending is null)
            return;

        pending.Cancel();
        pending.Dispose();
    }
}
