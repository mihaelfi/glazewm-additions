using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>The settings window's Open with page: the user's apps per file type.</summary>
public partial class SettingsWindow
{
    // ==================================== Open with ====================================

    private static OpenWithRule Copy(OpenWithRule r) => new()
    {
        Name = r.Name, Exe = r.Exe, Arguments = r.Arguments, Extensions = [.. r.Extensions], Enter = r.Enter, Unknown = r.Unknown,
    };

    private static string Types(OpenWithRule r) => r.Extensions.Count == 0 ? "no file types yet" : string.Join(" ", r.Extensions);

    private void LoadRules(int? select)
    {
        _loading = true;
        int wanted = select ?? RuleList.SelectedIndex;
        _rules = _settings.Current.OpenWith.Select(Copy).ToList();
        RuleList.ItemsSource = _rules.Select(r => new Row(r.Name,
            $"{Types(r)}  ·  {(File.Exists(r.Exe) ? r.Exe : "not found: " + r.Exe)}", r.Enter ? "↵ Enter" : null)).ToList();
        RuleList.Visibility = _rules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RuleEmpty.Visibility = _rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RuleList.SelectedIndex = _rules.Count == 0 ? -1 : Math.Clamp(wanted, 0, _rules.Count - 1);
        SolutionIdes.IsChecked = _settings.Current.OpenWithSolutionIdes;
        _loading = false;
        ShowRule();
    }

    private void SolutionIdes_Click(object sender, RoutedEventArgs e) =>
        SaveToggle(SolutionIdes, (s, on) => s.OpenWithSolutionIdes = on, RuleStatus);

    private OpenWithRule? SelectedRule => RuleList.SelectedIndex is >= 0 and var i && i < _rules.Count ? _rules[i] : null;

    private void RuleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) ShowRule();
    }

    private void ShowRule()
    {
        var rule = SelectedRule;
        RuleEditor.Visibility = rule is null ? Visibility.Collapsed : Visibility.Visible;
        RemoveRule.IsEnabled = rule is not null;
        RuleUp.IsEnabled = RuleList.SelectedIndex > 0;
        RuleDown.IsEnabled = rule is not null && RuleList.SelectedIndex < _rules.Count - 1;
        if (rule is null) return;
        _loading = true;
        RuleName.Text = rule.Name;
        RuleExe.Text = rule.Exe;
        RuleArgs.Text = rule.Arguments;
        RuleExts.Text = string.Join(", ", rule.Extensions);
        RuleEnter.IsChecked = rule.Enter;
        _loading = false;
    }

    /// <summary>Saves the whole list as shown; refused while settings.json has a JSON error.</summary>
    private bool SaveRules(string done)
    {
        int selected = RuleList.SelectedIndex;
        bool saved = _settings.Update(s => s.OpenWith = _rules.Select(Copy).ToList());
        RuleStatus.Text = saved ? done : "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json, at the bottom left).";
        LoadRules(selected);
        return saved;
    }

    private void RuleField_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitRule();

    private void RuleEnter_Click(object sender, RoutedEventArgs e) => CommitRule();

    private void CommitRule()
    {
        if (_loading || SelectedRule is not { } rule) return;
        var exe = RuleExe.Text.Trim().Trim('"');
        var notes = new List<string>();
        if (exe.Length == 0)
        {
            RuleStatus.Text = "A program is needed; the old one is kept.";
            RuleExe.Text = rule.Exe;
            exe = rule.Exe;
        }
        else if (!File.Exists(exe)) notes.Add($"{exe} doesn't exist (yet)");

        var types = new List<string>();
        foreach (var part in RuleExts.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (OpenWithRule.NormalizeExtension(part) is { } ext) { if (!types.Contains(ext)) types.Add(ext); }
            else notes.Add($"“{part}” isn't a file type");
        }
        var name = RuleName.Text.Trim();
        var updated = new OpenWithRule
        {
            Name = name.Length > 0 ? name : Path.GetFileNameWithoutExtension(exe),
            Exe = exe,
            Arguments = RuleArgs.Text.Trim().Length == 0 ? OpenWithRule.DefaultArguments : RuleArgs.Text.Trim(),
            Extensions = types,
            Enter = RuleEnter.IsChecked == true,
            Unknown = rule.Unknown,
        };
        if (updated.Name == rule.Name && updated.Exe == rule.Exe && updated.Arguments == rule.Arguments
            && updated.Enter == rule.Enter && updated.Extensions.SequenceEqual(rule.Extensions))
        {
            if (notes.Count > 0) RuleStatus.Text = string.Join("; ", notes) + ".";
            return;
        }
        if (updated.Enter && updated.Extensions.Count == 0) notes.Add("add file types for Enter to apply");
        _rules[RuleList.SelectedIndex] = updated;
        SaveRules(notes.Count > 0 ? "Saved. " + string.Join("; ", notes) + "." : $"Saved {updated.Name}.");
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the program",
            Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        if (dialog.ShowDialog(this) != true) return;
        var exe = dialog.FileName;
        string name = Path.GetFileNameWithoutExtension(exe);
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
            var described = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
            if (!string.IsNullOrWhiteSpace(described) && described.Length <= 40) name = described.Trim();
        }
        catch (Exception) { }
        _rules.Add(new OpenWithRule { Name = name, Exe = exe });
        if (SaveRules($"Added {name}. Now type the file types it should open."))
        {
            RuleList.SelectedIndex = _rules.Count - 1;
            RuleExts.Focus();
        }
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRule is not { } rule) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the program",
            Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            FileName = rule.Exe,
            InitialDirectory = Path.GetDirectoryName(rule.Exe) is { } d && Directory.Exists(d) ? d : "",
        };
        if (dialog.ShowDialog(this) != true) return;
        RuleExe.Text = dialog.FileName;
        CommitRule();
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRule is not { } rule) return;
        _rules.RemoveAt(RuleList.SelectedIndex);
        SaveRules($"Removed {rule.Name}.");
    }

    private void RuleUp_Click(object sender, RoutedEventArgs e) => MoveRule(-1);
    private void RuleDown_Click(object sender, RoutedEventArgs e) => MoveRule(1);

    private void MoveRule(int delta)
    {
        int i = RuleList.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _rules.Count) return;
        (_rules[i], _rules[j]) = (_rules[j], _rules[i]);
        RuleList.SelectedIndex = j; // SaveRules keeps the selection
        SaveRules("Order saved.");
    }
}
