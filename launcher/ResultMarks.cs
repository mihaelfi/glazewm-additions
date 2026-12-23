using System.Windows;
using System.Windows.Media;

namespace GlazeLauncher;

// A result's visual category can differ from the section that ranks it.
internal enum ResultTarget
{
    Other, App, Window, Tab, ExplorerTab, Favorite, Web, File, Folder, Path, Shortcut,
    Command, WindowsAction, Workspace, Project, WindowsSetting, LauncherSetting, Key,
    Clipboard, Calculation, Env, Plugin, Help, Info, RecentSearch, Process
}

internal sealed record ResultMark(string Label, DrawingImage Icon)
{
    internal static ResultTarget ForKind(ResultKind? kind) => kind switch
    {
        ResultKind.App => ResultTarget.App,
        ResultKind.Window => ResultTarget.Window,
        ResultKind.Tab => ResultTarget.Tab,
        ResultKind.ExplorerTab => ResultTarget.ExplorerTab,
        ResultKind.Favorite => ResultTarget.Favorite,
        ResultKind.File => ResultTarget.File,
        ResultKind.Path => ResultTarget.Path,
        ResultKind.Shortcut => ResultTarget.Shortcut,
        ResultKind.Command => ResultTarget.Command,
        ResultKind.Workspace => ResultTarget.Workspace,
        ResultKind.Setting => ResultTarget.WindowsSetting,
        ResultKind.Key => ResultTarget.Key,
        ResultKind.Clipboard => ResultTarget.Clipboard,
        ResultKind.Calculation => ResultTarget.Calculation,
        ResultKind.Env => ResultTarget.Env,
        ResultKind.RecentSearch => ResultTarget.RecentSearch,
        ResultKind.Process => ResultTarget.Process,
        { } k when PluginKinds.IsPlugin(k) => ResultTarget.Plugin,
        _ => ResultTarget.Other
    };

    // One frozen vector per category. The transparent square keeps thin glyphs aligned and easy to hover.
    private static ResultMark Make(string label, uint rgb, string path)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 12, 12));
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            dc.DrawGeometry(brush, null, Geometry.Parse(path));
        }
        var icon = new DrawingImage(drawing);
        icon.Freeze();
        return new(label, icon);
    }

    private const uint Violet = 0xC3A5FF, Blue = 0x74CDFF, Mint = 0x60DFB6, Gold = 0xFFD179,
        Peach = 0xFFAC86, Rose = 0xF5A7CE, Ice = 0xB4CFF6;

    private static readonly Dictionary<ResultTarget, ResultMark> Marks = new()
    {
        [ResultTarget.App] = Make("Application", Violet,
            "M0,0 h5 v5 h-5 Z M7,0 h5 v5 h-5 Z M0,7 h5 v5 h-5 Z M7,7 h5 v5 h-5 Z"),
        [ResultTarget.Window] = Make("Window", Blue, "M0,1 H12 V11 H0 Z M1,4 H11 V10 H1 Z"),
        [ResultTarget.Tab] = Make("Browser tab", Mint,
            "M0,9 Q1.5,9 2,5 L2.5,3 Q3,2 4,2 H8 Q9,2 9.5,3 L10,5 Q10.5,9 12,9 V11 H0 Z"),
        [ResultTarget.ExplorerTab] = Make("Explorer tab", Gold,
            "M0,10 H1 L3,2 H9 L11,10 H12 V11 H0 Z M3,9 H9 L8,5 H4 Z"),
        [ResultTarget.Favorite] = Make("Browser favorite", Gold,
            "M6,0 L7.8,4 12,4.5 8.8,7.4 9.6,11.8 6,9.5 2.4,11.8 3.2,7.4 0,4.5 4.2,4 Z"),
        [ResultTarget.Web] = Make("Web", Mint,
            "M6,0 A6,6 0 0 1 6,12 A6,6 0 0 1 6,0 Z M5,1.5 Q4,3 4,5.4 H8 Q8,3 7,1.5 Z M4,6.6 Q4,9 5,10.5 H7 Q8,9 8,6.6 Z M3.5,2 Q1.5,3 1.4,5.4 H2.8 Z M8.5,2 Q10.5,3 10.6,5.4 H9.2 Z M1.4,6.6 Q1.5,9 3.5,10 L2.8,6.6 Z M10.6,6.6 Q10.5,9 8.5,10 L9.2,6.6 Z"),
        [ResultTarget.File] = Make("File", Ice, "M1,0 H7 L11,4 V12 H1 Z M7,1.5 V4 H9.5 Z M3,6 H9 V7 H3 Z M3,9 H8 V10 H3 Z"),
        [ResultTarget.Folder] = Make("Folder", Gold, "M0,1 H5 L7,3 H12 V11 H0 Z M1,4 H11 V5 H1 Z"),
        [ResultTarget.Path] = Make("Path", Gold, "M0,2 H2 L6,6 2,10 H0 L4,6 Z M6,2 H8 L12,6 8,10 H6 L10,6 Z"),
        [ResultTarget.Shortcut] = Make("Shortcut", Violet, "M0,11 V8 Q0,4 6,4 V1 L12,6 6,11 V8 Q2,7 0,11 Z"),
        [ResultTarget.Command] = Make("Command", Peach, "M0,2 L1.5,1 6.5,6 1.5,11 0,10 4,6 Z M6,9 H12 V11 H6 Z"),
        [ResultTarget.WindowsAction] = Make("Windows action", Peach, "M6,0 H10 L7,5 H11 L3,12 5,7 H1 Z"),
        [ResultTarget.Workspace] = Make("Workspace", Blue, "M0,1 H5 V11 H0 Z M7,1 H12 V5 H7 Z M7,7 H12 V11 H7 Z"),
        [ResultTarget.Project] = Make("Project", Violet,
            "M0,3 H3 V1 H9 V3 H12 V11 H0 Z M4,2 H8 V3 H4 Z M1,6 H5 V7 H1 Z M7,6 H11 V7 H7 Z"),
        [ResultTarget.WindowsSetting] = Make("Windows setting", Blue,
            "M0,2 L5,1.3 V5.5 H0 Z M6.2,1.2 L12,0 V5.5 H6.2 Z M0,6.6 H5 V10.7 L0,10 Z M6.2,6.6 H12 V12 L6.2,10.8 Z"),
        [ResultTarget.LauncherSetting] = Make("Launcher setting", Violet,
            "M0,2 H2 V1 H5 V2 H12 V4 H5 V5 H2 V4 H0 Z M0,8 H7 V7 H10 V8 H12 V10 H10 V11 H7 V10 H0 Z"),
        [ResultTarget.Key] = Make("Keyboard shortcut", Ice,
            "M0,1 H12 V11 H0 Z M1,3 H3 V5 H1 Z M5,3 H7 V5 H5 Z M9,3 H11 V5 H9 Z M2,7 H10 V9 H2 Z"),
        [ResultTarget.Clipboard] = Make("Clipboard", Rose,
            "M1,2 H4 V0 H8 V2 H11 V12 H1 Z M2.5,3.5 H4 V5 H8 V3.5 H9.5 V10.5 H2.5 Z"),
        [ResultTarget.Calculation] = Make("Calculator", Mint,
            "M0,2 H2 V0 H4 V2 H6 V4 H4 V6 H2 V4 H0 Z M7,2 H12 V4 H7 Z M1,8 H11 V9.5 H1 Z M1,10.5 H11 V12 H1 Z"),
        [ResultTarget.Env] = Make("Environment variable", Mint,
            "M9,0 H11 L3,12 H1 Z M0,1 H4 V5 H0 Z M1,2 H3 V4 H1 Z M8,7 H12 V11 H8 Z M9,8 H11 V10 H9 Z"),
        [ResultTarget.Plugin] = Make("Plugin", Rose, "M3,0 H5 V3 H7 V0 H9 V3 H11 V5 H10 V7 L7,10 V12 H5 V10 L2,7 V5 H1 V3 H3 Z"),
        [ResultTarget.Process] = Make("Process", Peach,
            "M0,1 H12 V11 H0 Z M1,2 V10 H11 V2 Z M2,7 H4 L5,4 7,9 8,6 H10 V7 H8.6 L7,11 5,6 4.6,8 H2 Z"),
        [ResultTarget.Help] = Make("Help", Blue,
            "M2,4 Q2,0 6,0 Q10,0 10,3 Q10,5 8,6 L7,7 V8 H5 V6 L7,4.5 Q9,2 6,2 Q4,2 4,4 Z M5,10 H7 V12 H5 Z"),
        [ResultTarget.Info] = Make("Information", Ice, "M5,0 H7 V2 H5 Z M3,4 H7 V10 H9 V12 H3 V10 H5 V6 H3 Z"),
        // A clock face (a ring with hands): a search typed before.
        [ResultTarget.RecentSearch] = Make("Recent search", Peach,
            "M6,0 A6,6 0 0 1 6,12 A6,6 0 0 1 6,0 Z M6,1.5 A4.5,4.5 0 0 1 6,10.5 A4.5,4.5 0 0 1 6,1.5 Z M5.25,3 H6.75 V5.6 L8.6,7.4 7.5,8.5 5.25,6.25 Z")
    };

    internal static ResultMark? For(ResultTarget target) => Marks.GetValueOrDefault(target);
}
