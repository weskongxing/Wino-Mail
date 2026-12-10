#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Wino.Mail.ViewModels.Suggestions;

/// <summary>The field of a page that one suggested detail fills. Date and time are always one <see cref="When"/>.</summary>
public enum SuggestionField
{
    Title,
    When,
    Repeat,
    Location,
    Priority
}

/// <summary>How a page shows what the local model found in an input.</summary>
public enum SuggestionPresentation
{
    /// <summary>A line next to the input with Apply and Dismiss (Debug only).</summary>
    Strip,

    /// <summary>A tip that points at the input after a longer pause (Debug only).</summary>
    Tip,

    /// <summary>Sure details are filled at once, with a line that offers Undo.</summary>
    AutoFill,

    /// <summary>A popup opens after a pause; nothing is filled until it is approved (Debug only).</summary>
    Review,

    /// <summary>Sure details are filled at once and shown on one quiet line; the line opens the review popup and Esc takes them back.</summary>
    Preview
}

/// <summary>How sure the model is of a detail: below <see cref="SmartSuggestionSource.MinimumConfidence"/> it is dropped.</summary>
public enum SuggestionConfidenceBand
{
    Dropped,
    Unsure,
    Sure
}

/// <summary>
/// One detail for one field of the page. <paramref name="Label"/> names the field ("Due date"), <paramref name="ValueText"/>
/// is what it becomes ("Tomorrow, 20:00"), <paramref name="SourceText"/> is the typed text it was read from.
/// <paramref name="MuteKey"/> comes from <see cref="SuggestionMuteStore.CreateKey"/>; empty for a detail that cannot be muted.
/// </summary>
public sealed record SuggestionItem(
    SuggestionField Field,
    string Label,
    string ValueText,
    string SourceText,
    float Confidence,
    string MuteKey)
{
    public SuggestionConfidenceBand Band => SmartSuggestionSource.GetBand(Confidence);
}

/// <summary>
/// What a ViewModel proposes for one input: the details per field. <paramref name="Signature"/> names the proposed change,
/// so the same change is offered once and a dismissed one stays dismissed while the text around it is edited.
/// <paramref name="Apply"/> fills the given fields on the UI thread and returns the action that takes them back.
/// </summary>
public sealed record SmartSuggestionProposal(
    string Signature,
    List<SuggestionItem> Items,
    Func<IReadOnlySet<SuggestionField>, Action> Apply)
{
    /// <summary>A proposal whose signature is built from its items.</summary>
    public static SmartSuggestionProposal Create(List<SuggestionItem> items, Func<IReadOnlySet<SuggestionField>, Action> apply)
        => new(SignatureOf(items), items, apply);

    public static string SignatureOf(IEnumerable<SuggestionItem> items)
        => string.Join("\u001F", items.Select(static item => $"{item.Field}={item.ValueText}"));
}
