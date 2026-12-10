#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Wino.AI;
using Wino.Core.Domain.Interfaces;

namespace Wino.Services.LocalAi;

/// <summary>
/// Wino.AI's services in a container of their own. <see cref="WinoAiOptions"/> needs the app data folder, which each host
/// fills in only after registration, so the container is built on first use from <see cref="IApplicationConfiguration"/>.
/// The language pack is read from <see cref="IPreferencesService.LocalAiLanguage"/> each time Wino.AI loads a model, so a
/// changed setting or display language takes effect with the next analysis.
/// </summary>
public sealed class WinoAiServices : IDisposable
{
    public const string ModelsFolderName = "Models";

    private readonly HttpClient _httpClient;
    private readonly ServiceProvider _provider;

    public WinoAiServices(IApplicationConfiguration configuration, IPreferencesService preferencesService)
    {
        _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("WinoMail-AI");

        var options = new WinoAiOptions
        {
            ModelsFolder = Path.Combine(configuration.ApplicationDataFolderPath, ModelsFolderName),
            HttpClient = _httpClient,
            Logger = new SerilogAiLogger(),
            ManifestUrl = WinoAiOptions.DefaultManifestUrl,
            ModelFolderOverrides = ReadModelFolderOverrides(),
            LanguagePackProvider = () => LocalAiLanguages.Resolve(preferencesService.LocalAiLanguage, preferencesService.CurrentLanguage)
        };

        _provider = new ServiceCollection().AddWinoAi(options).BuildServiceProvider();
    }

    public T Get<T>() where T : notnull => _provider.GetRequiredService<T>();

    public void Dispose()
    {
        _provider.Dispose();
        _httpClient.Dispose();
    }

    /// <summary>
    /// Debug builds read WINO_AI_MODEL_DIRS ("entities=C:\models\entities;search=...") to run pilot models from a folder
    /// before they are published. Release builds download published models only.
    /// </summary>
    private static Dictionary<string, string> ReadModelFolderOverrides()
    {
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
#if DEBUG
        var value = Environment.GetEnvironmentVariable("WINO_AI_MODEL_DIRS");
        if (string.IsNullOrWhiteSpace(value))
            return overrides;

        foreach (var entry in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf('=');
            if (separator > 0 && separator < entry.Length - 1)
                overrides[entry[..separator].Trim()] = entry[(separator + 1)..].Trim();
        }
#endif
        return overrides;
    }
}
