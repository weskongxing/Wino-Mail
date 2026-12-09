using System.Text;
using Microsoft.UI.Xaml.Controls;
using Wino.AI;
using Wino.Mail.Controls.Playground.Models;

namespace Wino.Mail.Controls.Playground.Pages;

public sealed partial class SmartTextBoxPage : Page
{
    public SmartTextBoxPage()
    {
        InitializeComponent();
        SmartBox.ContextProvider = SampleTextAnalyzer.CreateContext;
        SmartBox.ChipLabelProvider = SampleTextAnalyzer.FormatChip;
        UseAnalyzer(0);
        ShowAnalysis();
    }

    private void AnalyzerChoiceChanged(object sender, SelectionChangedEventArgs e) => UseAnalyzer(AnalyzerChoice.SelectedIndex);

    private void UseAnalyzer(int index)
    {
        SmartBox.Analyzer = index switch
        {
            0 => SampleTextAnalyzer.Instance,
            1 => PlaygroundWinoAi.TextAnalyzer,
            _ => null
        };

        RuntimeStateText.Text = index == 1 ? PlaygroundWinoAi.Describe() : string.Empty;
    }

    private void SmartBoxAnalysisChanged(object? sender, EventArgs e)
    {
        ShowAnalysis();
        if (AnalyzerChoice.SelectedIndex == 1)
            RuntimeStateText.Text = PlaygroundWinoAi.Describe();
    }

    private void ShowAnalysis()
    {
        var analysis = SmartBox.Analysis;
        var builder = new StringBuilder();
        builder.AppendLine($"Text: \"{SmartBox.AnalyzedText}\"");
        builder.AppendLine($"Clean title: {analysis.CleanTitle ?? "(none)"}");
        builder.AppendLine($"Intent: {analysis.Intent}   Model: {(string.IsNullOrEmpty(analysis.ModelVersion) ? "(none)" : analysis.ModelVersion)}");
        builder.AppendLine($"Dismissed: {(SmartBox.DismissedKinds.Count == 0 ? "(none)" : string.Join(", ", SmartBox.DismissedKinds))}");
        foreach (var entity in analysis.Entities)
            builder.AppendLine($"  {entity.Kind} [{entity.Start}, {entity.End}) \"{entity.Text}\" {entity.Confidence:0.00} {entity.Value}");

        AnalysisText.Text = builder.ToString();
    }
}
