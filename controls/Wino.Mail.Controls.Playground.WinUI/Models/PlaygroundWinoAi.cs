using Microsoft.Extensions.DependencyInjection;
using Wino.AI;

namespace Wino.Mail.Controls.Playground.Models;

/// <summary>
/// The real Wino.AI runtime for the playground, on local models only (no downloads): a model folder from
/// WINO_AI_MODEL_DIRS ("entities=C:\models\entities") or %LOCALAPPDATA%\WinoAI\Models. Without a model it returns nothing.
/// </summary>
internal static class PlaygroundWinoAi
{
    private static readonly Lazy<ServiceProvider> Provider = new(Create);

    public static ITextAnalyzer TextAnalyzer => Provider.Value.GetRequiredService<ITextAnalyzer>();

    public static string Describe()
    {
        var runtime = Provider.Value.GetRequiredService<IAiRuntime>();
        return $"Runtime: {runtime.State}{(runtime.StateReason is { } reason ? $" ({reason})" : string.Empty)}; entities model: {runtime.GetModelState(AiModelIds.Entities)}";
    }

    private static ServiceProvider Create()
    {
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in (Environment.GetEnvironmentVariable("WINO_AI_MODEL_DIRS") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf('=');
            if (separator > 0)
                overrides[entry[..separator]] = entry[(separator + 1)..];
        }

        var options = new WinoAiOptions
        {
            ModelsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinoAI", "Models"),
            ModelFolderOverrides = overrides
        };

        return new ServiceCollection().AddWinoAi(options).BuildServiceProvider();
    }
}
