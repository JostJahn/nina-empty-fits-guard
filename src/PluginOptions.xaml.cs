using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NINA.Core.Enum;

namespace NinaEmptyFits;

public partial class PluginOptions : UserControl {
    private EmptyFitsPlugin? plugin;
    private HistoryWindow? history;

    public PluginOptions() {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => {
            if (IsLoaded) {
                Attach();
            }
        };
    }

    private void Attach() {
        Detach();
        plugin = DataContext as EmptyFitsPlugin;
        if (plugin is not null) {
            plugin.SettingsReloaded += Reload;
            ShowSettings();
        }
    }

    private void Detach() {
        if (plugin is not null) {
            plugin.SettingsReloaded -= Reload;
        }
        plugin = null;
    }

    private void Reload(object? sender, EventArgs args) =>
        Dispatcher.BeginInvoke(new Action(ShowSettings));

    private void ShowSettings() {
        if (plugin is null) {
            return;
        }
        Settings settings = plugin.CurrentSettings;
        EnabledCheck.IsChecked = settings.Enabled;
        ActionBox.SelectedIndex = (int)settings.Action;
        DestinationBox.Text = settings.Destination;
        DarkCheck.IsChecked = settings.MarkDark;
        StarCount.Text = settings.MinimumStars.ToString(CultureInfo.CurrentCulture);
        SensitivityBox.SelectedIndex = (int)settings.Sensitivity;
        NoiseBox.SelectedIndex = (int)settings.NoiseReduction;
        MinHfr.Text = settings.MinimumHfr.ToString(CultureInfo.CurrentCulture);
        MaxHfr.Text = settings.MaximumHfr.ToString(CultureInfo.CurrentCulture);
        Feedback.Text = "";
    }

    private void ActionChanged(object sender, SelectionChangedEventArgs args) {
        if (DestinationPanel is not null && DarkCheck is not null) {
            DestinationPanel.IsEnabled = DarkCheck.IsEnabled =
                ActionBox.SelectedIndex == (int)RejectionAction.Move;
        }
    }

    private void OpenHistory(object sender, RoutedEventArgs args) {
        if (history is not null) {
            history.Activate();
            return;
        }
        history = new HistoryWindow { Owner = Window.GetWindow(this) };
        history.Closed += (_, _) => history = null;
        history.Show();
    }

    private void Browse(object sender, RoutedEventArgs args) {
        var dialog = new OpenFolderDialog { Title = "Destination folder for rejected FITS files" };
        if (Path.IsPathFullyQualified(DestinationBox.Text)) {
            dialog.InitialDirectory = DestinationBox.Text;
        }
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) {
            DestinationBox.Text = dialog.FolderName;
        }
    }

    private void ApplySettings(object sender, RoutedEventArgs args) {
        if (plugin is null) {
            return;
        }
        if (!int.TryParse(StarCount.Text, out int starCount) ||
            !double.TryParse(MinHfr.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double minHfr) ||
            !double.TryParse(MaxHfr.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double maxHfr)) {
            ShowFeedback("Enter valid numbers for the minimum star count and HFR limits.", error: true);
            return;
        }
        var settings = new Settings(EnabledCheck.IsChecked == true,
            (RejectionAction)ActionBox.SelectedIndex, DestinationBox.Text.Trim(),
            DarkCheck.IsChecked == true, starCount, (StarSensitivityEnum)SensitivityBox.SelectedIndex,
            (NoiseReductionEnum)NoiseBox.SelectedIndex, minHfr, maxHfr);
        if (settings.Enabled && settings.Action == RejectionAction.Delete &&
            plugin.CurrentSettings is not { Enabled: true, Action: RejectionAction.Delete }) {
            string confirmation = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FITS LIGHT frames below the " +
                "minimum star count will be permanently deleted. Enable this setting?";
            if (MessageBox.Show(Window.GetWindow(this), confirmation, "Empty FITS Guard",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) {
                return;
            }
        }
        try {
            plugin.Apply(settings);
            ShowFeedback("Settings saved for the active N.I.N.A. profile.");
        } catch (Exception ex) when (ex is ArgumentException or IOException) {
            ShowFeedback(ex.Message, error: true);
        }
    }

    private void ShowFeedback(string message, bool error = false) {
        string prefix = error ? "[Empty FITS Guard] " : "";
        Feedback.Text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {prefix}{message}";
    }
}
