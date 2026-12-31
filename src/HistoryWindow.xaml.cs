using System.Globalization;
using System.Windows;
using System.Windows.Input;
using NINA.Core.Utility;

namespace NinaEmptyFits;

public partial class HistoryWindow : Window {
    private readonly string databasePath;
    private bool loading;

    public HistoryWindow() {
        InitializeComponent();
        databasePath = FrameHistory.DefaultPath;
        DatabaseLocation.Text = databasePath;
    }

    private async void LoadHistory(object sender, RoutedEventArgs args) {
        try {
            int limit = await Task.Run(() => FrameHistory.GetDetailLimit(databasePath));
            RetentionBox.Text = limit.ToString(CultureInfo.CurrentCulture);
            RetentionBox.IsEnabled = RetentionButton.IsEnabled = true;
        } catch (Exception ex) {
            ShowError("Could not read the history limit.", ex);
            return;
        }
        await Refresh();
    }

    private async void SaveRetention(object sender, RoutedEventArgs args) {
        if (!int.TryParse(RetentionBox.Text, NumberStyles.Integer | NumberStyles.AllowThousands,
                CultureInfo.CurrentCulture, out int limit) || limit < 0) {
            ShowError("Enter a whole number of 0 or greater. Use 0 for unlimited history.");
            return;
        }
        RetentionButton.IsEnabled = false;
        try {
            long? currentCount = await Task.Run(() => FrameHistory.SetDetailLimit(databasePath, limit));
            if (currentCount.HasValue) {
                string message = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] The history contains " +
                    $"{currentCount.Value:N0} detailed records. With a limit of {limit:N0}, " +
                    "older details will roll into daily totals when the next frame is recorded. " +
                    "Save this limit?";
                if (MessageBox.Show(this, message, Title, MessageBoxButton.YesNo,
                        MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) {
                    return;
                }
                await Task.Run(() => FrameHistory.SetDetailLimit(databasePath, limit, confirmed: true));
            }
            Status.Text = limit == 0 ? "Unlimited history saved." :
                "History limit saved. It will take effect with the next recorded frame.";
        } catch (Exception ex) {
            ShowError("Could not save the history limit.", ex);
        } finally {
            RetentionButton.IsEnabled = true;
        }
    }

    private async void SearchClicked(object sender, RoutedEventArgs args) => await Refresh();

    private async void SearchKeyDown(object sender, KeyEventArgs args) {
        if (args.Key == Key.Enter) {
            args.Handled = true;
            await Refresh();
        }
    }

    private async Task Refresh() {
        if (loading) {
            return;
        }
        loading = true;
        SearchButton.IsEnabled = false;
        string search = SearchBox.Text.Trim();
        try {
            var results = await Task.Run(() =>
                (FrameHistory.Search(databasePath, search), FrameHistory.DailyTotals(databasePath)));
            Frames.ItemsSource = results.Item1;
            Totals.ItemsSource = results.Item2;
            Status.Text = results.Item1.Count == 0
                ? "No matching frame records."
                : $"Showing {results.Item1.Count} records. Search to narrow the results (up to 500 per search).";
        } catch (Exception ex) {
            ShowError("Could not read the FITS history.", ex);
        } finally {
            loading = false;
            SearchButton.IsEnabled = true;
        }
    }

    private void ShowError(string message, Exception? error = null) {
        if (error is not null) {
            Logger.Error($"[Empty FITS Guard] {message}", error);
        }
        Status.Text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [Empty FITS Guard] {message}";
    }
}
