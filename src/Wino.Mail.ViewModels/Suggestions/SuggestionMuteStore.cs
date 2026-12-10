#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Wino.AI;
using Wino.Core.Domain.Interfaces;

namespace Wino.Mail.ViewModels.Suggestions;

/// <summary>
/// The details the user asked never to be suggested again ("Don't suggest for 'friday'"). One key per profile, field and
/// folded source text, kept in one preference; the oldest key is dropped beyond <see cref="MaximumKeys"/>.
/// </summary>
public sealed class SuggestionMuteStore
{
    public const int MaximumKeys = 200;

    private const char Separator = '\n';

    private readonly IPreferencesService? _preferences;
    private readonly object _gate = new();
    private List<string>? _keys;

    public SuggestionMuteStore(IPreferencesService? preferences = null)
    {
        _preferences = preferences;
    }

    /// <summary>The key of a detail: the same words in another case, spacing or accents give the same key.</summary>
    public static string CreateKey(AnalyzerProfile profile, SuggestionField field, string sourceText)
    {
        var folded = Fold(sourceText);
        return folded.Length == 0 ? string.Empty : $"{profile}|{field}|{folded}";
    }

    public bool IsMuted(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return false;

        lock (_gate)
            return Keys.Contains(key, StringComparer.Ordinal);
    }

    public void Mute(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return;

        lock (_gate)
        {
            var keys = Keys;
            keys.Remove(key);
            keys.Add(key);

            if (keys.Count > MaximumKeys)
                keys.RemoveRange(0, keys.Count - MaximumKeys);

            Save(keys);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Keys.Clear();
            Save(Keys);
        }
    }

    private List<string> Keys
        => _keys ??= (_preferences?.SuggestionMuteKeys ?? string.Empty)
            .Split(Separator, StringSplitOptions.RemoveEmptyEntries)
            .ToList();

    private void Save(List<string> keys)
    {
        if (_preferences is not null)
            _preferences.SuggestionMuteKeys = string.Join(Separator, keys);
    }

    private static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;

        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsWhiteSpace(character) || character == '|')
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
                builder.Append(' ');

            pendingSpace = false;
            builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }
}
