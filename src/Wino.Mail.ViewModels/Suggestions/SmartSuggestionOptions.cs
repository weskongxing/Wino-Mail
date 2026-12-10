#nullable enable
using System;
using System.Collections.Generic;

namespace Wino.Mail.ViewModels.Suggestions;

/// <summary>How a page shows what the local model found in an input.</summary>
public enum SuggestionPresentation
{
    /// <summary>A line next to the input with Apply and Dismiss.</summary>
    Strip,

    /// <summary>A tip that points at the input after a longer pause.</summary>
    Tip,

    /// <summary>The page's own fields are filled at once, with a line that offers Undo.</summary>
    AutoFill
}

/// <summary>
/// One instance per app. A head that draws suggestions sets <see cref="HasPresenter"/>; without one no input is
/// analyzed and nothing is filled, so a head never changes a field the user cannot see being changed or undo.
/// </summary>
public sealed class SmartSuggestionOptions
{
    private readonly HashSet<Guid> _dismissedMails = [];

    public bool HasPresenter { get; init; }

    public SuggestionPresentation Presentation { get; set; } = SuggestionPresentation.AutoFill;

    /// <summary>The reader's suggestions for this message were dismissed; they stay away until the app closes.</summary>
    public void DismissForMail(Guid mailUniqueId)
    {
        lock (_dismissedMails)
            _dismissedMails.Add(mailUniqueId);
    }

    public bool IsDismissedForMail(Guid mailUniqueId)
    {
        lock (_dismissedMails)
            return _dismissedMails.Contains(mailUniqueId);
    }
}
