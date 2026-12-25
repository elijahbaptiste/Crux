using System.IO;
using System.Windows;

namespace CruxDesk;

public partial class MainWindow {
  int _fitRound;

  EstimateHost Estimates() =>
    new(
      () => Effective(),
      () => PcReader.Read(_values, _engine.Status != Engine.State.Off, App.Data),
      ApplyFix
    );

  void ApplyFix(Fix fix) {
    foreach (var change in fix.Changes) {
      _values[change.Key] = change.To;
    }
    FillSettings();
    SavePrefs();
    UpdateStatus();
  }

  void WireFitButton() {
    FitButton.Click += async (_, _) => {
      string model = _values["model"];
      var shape = await Task.Run(() => ModelReader.LocalModel(model));
      new EstimateWindow(Estimates(), model, ModelReader.Bytes(model), shape) {
        Owner = this,
      }.Show();
    };
  }

  async void ShowFit() {
    int round = ++_fitRound;
    var values = Effective();
    string model = values.GetValueOrDefault("model", "");
    if (Engines.Of(values) == Family.External || model == "" || !File.Exists(model)) {
      FitPanel.Visibility = Visibility.Collapsed;
      return;
    }
    try {
      var shape = await Task.Run(() => ModelReader.LocalModel(model));
      if (round != _fitRound) {
        return;
      }
      var pc = PcReader.Read(values, _engine.Status != Engine.State.Off, App.Data);
      var estimate = Estimate.Of(new(model, ModelReader.Bytes(model), shape, values), pc);
      FitText.Text = estimate.Use is { } use
        ? $"{estimate.Headline}: about {use.GpuGiB:0.0} GB on the card and "
          + $"{use.RamGiB:0.0} GB of memory (estimated)."
        : estimate.Headline + ".";
      FitPanel.Visibility = Visibility.Visible;
    } catch (Exception) {
      FitPanel.Visibility = Visibility.Collapsed;
    }
  }
}
