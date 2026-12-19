using System.Windows;

namespace GlazeLauncher;

public partial class SettingsWindow
{
    private int _statisticsRequest;

    private void OpenStatistics_Click(object sender, RoutedEventArgs e) => ShowPage("statistics");
    private void OpenDiagnostics_Click(object sender, RoutedEventArgs e) => ShowSetting("RankingDiagnostics");
    private void RefreshStatistics_Click(object sender, RoutedEventArgs e) => _ = LoadStatisticsAsync();

    private async Task LoadStatisticsAsync()
    {
        int request = ++_statisticsRequest;
        StatisticsStatus.Text = "Reading local picks…";
        StatisticsBody.Visibility = Visibility.Collapsed;
        try
        {
            var s = await Task.Run(() => RankingSummary.Create(_usage?.ReadPicks() ?? []));
            if (request != _statisticsRequest) return;
            var options = _settings.Current.Search;
            bool collecting = options.LearnFromPicks && options.RankingDiagnostics;
            string state = collecting ? "Diagnostics on" : "Diagnostics off";
            if (s.Total == 0)
            {
                StatisticsStatus.Text = collecting
                    ? "Diagnostics on. Make a selection in the launcher, then refresh to see your first results."
                    : "No recorded picks. Turn on learning and ranking diagnostics in Search & ranking to start collecting local statistics.";
                return;
            }
            StatisticsStatus.Text = $"{state}   ·   {s.Total:N0} recorded picks   ·   {s.Period}";
            StatisticsBody.DataContext = s;
            TypedBreakdown.Text = $"{s.Typed.Known:N0} ranked   ·   {s.Typed.Breakdown}";
            ExtraCharacters.Text = $"Average characters entered after the result took first place and stayed there, including pastes ({s.Settled:N0} picks).";
            LeaderChanges.Visibility = s.Paired > 0 ? Visibility.Visible : Visibility.Collapsed;
            ComparisonSummary.Text = s.Paired == 0 ? "No paired searches yet."
                : $"{s.Paired:N0} compared   ·   {s.Higher:N0} higher with learning   ·   {s.Same:N0} unchanged   ·   {s.Lower:N0} lower";
            ComparisonDetail.Text = s.Paired == 0
                ? "Only new typed picks with diagnostics on can show both orders."
                : $"With learning, {RankCounts.Rate(s.LearnedFirst, s.Paired)} came first and {RankCounts.Rate(s.LearnedThree, s.Paired)} made the top 3. " +
                  $"With the same candidates and pins but learning off, {RankCounts.Rate(s.LegacyFirst, s.Paired)} came first, " +
                  $"{RankCounts.Rate(s.LegacyThree, s.Paired)} made the top 3 and {s.Outside:N0} fell outside the list.";
            EmptyBreakdown.Text = $"{s.Empty.Known:N0} ranked   ·   {s.Empty.Breakdown}";
            StatisticsBody.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Error("ranking statistics", ex);
            if (request == _statisticsRequest) StatisticsStatus.Text = "Could not read the local pick log. Try Refresh.";
        }
    }
}
