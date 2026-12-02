using System.IO;
using System.Windows;
using System.Windows.Media;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App;

/// <summary>
/// Settings that belong to the PC of the operator and not to the data of the lab: the theme, the grid
/// defaults. CaffeinatedData/ui.settings.json — new fields are additions only, so an older file always loads.
/// </summary>
public sealed class AppSettings
{
    public int Schema { get; set; } = 1;

    /// <summary>"dark" (the default) or "light".</summary>
    public string Theme { get; set; } = "dark";

    // The defaults of the uniform-field grid. The program applies them to each new area.
    public int GridRows { get; set; } = 4;
    public int GridColumns { get; set; } = 4;
    /// <summary>The default is 0.5 m: IEC 61000-4-3 6.3.1 builds a uniform field area from 0.5 m squares. The value is adjustable; the program records any other spacing as a lab rule.</summary>
    public double GridSpacingCm { get; set; } = 50;

    /// <summary>The position of P01: TopRight (the sketch of the lab itself), TopLeft, BottomLeft, BottomRight.</summary>
    public GridNumbering GridNumbering { get; set; } = GridNumbering.TopRight;

    /// <summary>The operators of the lab as they should show on records (name or initials). The Operator box of the station bar offers them; the box also accepts a typed name.</summary>
    public List<string> Operators { get; set; } = new();

    /// <summary>The operator that was selected last on this PC. The program offers this operator again at start.</summary>
    public string LastOperator { get; set; } = "";
    /// <summary>The radiated template that was selected last on this PC (its Id): the program selects it again at the next start.</summary>
    public string LastRadiatedTemplateId { get; set; } = "";

    /// <summary>The test details that were entered last (EUT, job, criterion…). The program keeps them for the next run: the same EUT usually runs several templates (R-9).</summary>
    public RunDetails LastRunDetails { get; set; } = new();

    /// <summary>Where the main window was when Caffeinated EMC last closed on this PC (A-5); null = centred at the default size.</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>The station name on records if no radiated hardware setup gives one (a PC for emissions only).</summary>
    public string StationId { get; set; } = "";

    /// <summary>The reason for the data-folder fallback that the program already showed to the operator (A-2): the program does not show the notice again for this reason.</summary>
    public string DataFallbackShown { get; set; } = "";

    /// <summary>The EMI receiver that the Emissions window uses (a transport URI: visa://TCPIP0::&lt;ip&gt;::inst0::INSTR …); empty until the operator enters one.</summary>
    public string EmiReceiverAddress { get; set; } = "";

    /// <summary>
    /// The single tower address and the single turntable address of settings files from before the station named its
    /// channels. The program reads them one time into <see cref="EmiPositioners"/>, and does not use them after that.
    /// </summary>
    public string EmiTowerAddress { get; set; } = "visa://GPIB0::22::INSTR";
    public string EmiTurntableAddress { get; set; } = "visa://GPIB0::9::INSTR";

    /// <summary>
    /// The positioner channels of this station, each with the name that the lab gives it: a "3 m" and a "10 m" mast on
    /// GPIB 22 and 30, a turntable on GPIB 9. Templates select a channel by name. Null in a settings file from before: see
    /// <see cref="PositionerChannels"/>.
    /// </summary>
    public List<EmiPositionerChannel>? EmiPositioners { get; set; }

    /// <summary>The channels of the station; for a settings file from before, the two addresses of the file give one mast and one turntable.</summary>
    public List<EmiPositionerChannel> PositionerChannels() => EmiPositioners ??= new[]
    {
        EmiTowerAddress is { Length: > 0 } tower ? new EmiPositionerChannel { Name = "Mast", Address = tower } : null,
        EmiTurntableAddress is { Length: > 0 } turntable ? new EmiPositionerChannel { Name = "Turntable", IsTurntable = true, Address = turntable } : null,
    }.OfType<EmiPositionerChannel>().ToList();

    /// <summary>Where the Emissions window was last closed; null = centred.</summary>
    public WindowPlacement? EmissionsWindow { get; set; }

    /// <summary>The program made the offer of desktop shortcuts on this PC (first start); the program does not make the offer again. Settings → Desktop shortcuts… is available at any time.</summary>
    public bool ShortcutsOffered { get; set; }

    /// <summary>The emissions template that was selected last in the Emissions window (its file name).</summary>
    public string LastEmissionsTemplate { get; set; } = "";

    /// <summary>Where the Conducted emissions window was last closed; null = centred.</summary>
    public WindowPlacement? ConductedWindow { get; set; }

    /// <summary>The conducted template that was selected last in the Conducted emissions window (its file name).</summary>
    public string LastConductedTemplate { get; set; } = "";

    /// <summary>The receiver of the Conducted emissions window: its address, and which of the simulated receiver and the real receiver was selected last.</summary>
    public string ConductedReceiverAddress { get; set; } = "";
    public string ConductedReceiverSource { get; set; } = "";

    /// <summary>How the Emissions window selects the final points: "Automatic", "Review" (the default) or "Manual".</summary>
    public string EmiPeakSelection { get; set; } = "Manual";

    /// <summary>In Review or Manual, ask for more final points after the finals of each scan (off: one selection for each scan).</summary>
    public bool EmiAskForMore { get; set; }

    /// <summary>The time that the real antenna boom takes to turn after the controller reports that the turn is complete, s: the run and the H/V buttons wait for this time (the SC110V of the lab answers P? immediately).</summary>
    public double EmiAntennaTurnS { get; set; } = 10;

    /// <summary>
    /// The speed setting of the controller (0 slowest … 3 fastest). The jogs of the Positioner tab use it, and a run uses it
    /// for an axis for which the template gives no speed; null = the controller as it is. The lab's list of 2026-10-23, item 14.
    /// </summary>
    public int? EmiMastSpeed { get; set; }
    public int? EmiTurntableSpeed { get; set; }

    /// <summary>
    /// How the emissions chart shows each limit line: its colour, and the label at its end and in the legend
    /// (Settings → Emissions; the lab's list of 2026-10-23, item 2). A line that is not in the list gets the palette of
    /// Caffeinated EMC itself, and its file name as the label.
    /// </summary>
    public List<EmiLimitStyle> EmiLimitStyles { get; set; } = new();

    /// <summary>The style that Settings keeps for a limit line, by its name; null if there is none.</summary>
    public EmiLimitStyle? LimitStyle(string name) => EmiLimitStyles.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The reports of the lab: heading and footer lines, and the named report templates of each kind (Settings → Reports).</summary>
    public ReportSettings Reports { get; set; } = new();

    /// <summary>The receiver source and the positioner source that the Emissions window used last ("Simulated MXE" / "MXE (VISA address)"; "Simulated SC99V" / "SC99V (GPIB)"), so that the chamber PC opens on its real instruments.</summary>
    public string EmiReceiverSource { get; set; } = "";
    public string EmiPositionerSource { get; set; } = "";

    public static string PathIn(CaffeinatedDataLayout data) => Path.Combine(data.Root, "ui.settings.json");

    public static AppSettings Load(CaffeinatedDataLayout data)
    {
        var path = PathIn(data);
        if (!File.Exists(path)) return new AppSettings();
        try { return JsonStore.Load<AppSettings>(path); }
        catch { return new AppSettings(); } // a corrupt settings file must not prevent the start of the app
    }

    public void Save(CaffeinatedDataLayout data) => JsonStore.Save(PathIn(data), this);

    /// <summary>
    /// Saves a preference where a failure must not stop the work of the operator (A-2): a run
    /// start, a closed dialog. The method traces the failure; the caller decides if it says more.
    /// </summary>
    public bool TrySave(CaffeinatedDataLayout data)
    {
        try
        {
            Save(data);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Caffeinated.Drivers.TransportTrace.Current?.Mark("settings.save.failed", ex.Message);
            return false;
        }
    }
}

/// <summary>The appearance of one limit line on the emissions chart: a colour (a name such as Violet, or #RRGGBB; "" = the palette) and a label ("" = the line's file name).</summary>
public sealed class EmiLimitStyle
{
    public string Name { get; set; } = "";
    public string Colour { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>One positioner channel of the station: its name ("3 m"), a mast or the turntable, and its address.</summary>
public sealed class EmiPositionerChannel
{
    public string Name { get; set; } = "";
    public bool IsTurntable { get; set; }
    /// <summary>visa://GPIB0::22::INSTR, or only the GPIB number.</summary>
    public string Address { get; set; } = "";

    /// <summary>
    /// The travel of a mast, m (that of the equipment: the masts of the lab travel 1–5.6 m). It is the hard bound of each
    /// move of the mast: the range of a template only makes it narrower. Null = 1–4 m, which a station has until it gives
    /// a different value. Not used for a turntable.
    /// </summary>
    public double? TravelMinM { get; set; }
    public double? TravelMaxM { get; set; }
}

/// <summary>The restored bounds of the main window (device-independent pixels), and if it was maximised.</summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized)
{
    /// <summary>This much of the window, as a minimum, must be on a screen. If not, the program puts the window back in the middle.</summary>
    public const double MinVisible = 160;

    /// <summary>
    /// Where the window opens (roadmap A-5): the saved position if a sufficient part of the window is on
    /// the screens as they are now. If not, the window is centred in the work area. A new window is never
    /// larger than the work area. The window is never larger than all the screens together, and its title
    /// bar is never above the top edge.
    /// </summary>
    public static WindowPlacement Fit(WindowPlacement? saved, Rect virtualScreen, Rect workArea, Size defaultSize, Size minSize)
    {
        WindowPlacement Centred(double w, double h)
        {
            w = Math.Max(minSize.Width, Math.Min(w, workArea.Width));
            h = Math.Max(minSize.Height, Math.Min(h, workArea.Height));
            return new WindowPlacement(workArea.Left + (workArea.Width - w) / 2, workArea.Top + (workArea.Height - h) / 2, w, h, false);
        }

        if (saved is null || !double.IsFinite(saved.Left) || !double.IsFinite(saved.Top) ||
            !(saved.Width > 0) || !(saved.Height > 0))
            return Centred(defaultSize.Width, defaultSize.Height);

        var width = Math.Max(minSize.Width, Math.Min(saved.Width, virtualScreen.Width));
        var height = Math.Max(minSize.Height, Math.Min(saved.Height, virtualScreen.Height));
        var bounds = new Rect(saved.Left, saved.Top, width, height);
        var onScreen = Rect.Intersect(bounds, virtualScreen);
        // A monitor that was disconnected, a resolution that decreased: put the window where the operator can see it.
        if (onScreen.IsEmpty || onScreen.Width < MinVisible || onScreen.Height < MinVisible)
            return Centred(saved.Width, saved.Height) with { Maximized = saved.Maximized };

        var top = Math.Max(virtualScreen.Top, Math.Min(saved.Top, virtualScreen.Bottom - MinVisible));
        return new WindowPlacement(saved.Left, top, width, height, saved.Maximized);
    }
}

/// <summary>Swaps the token dictionary (index 0 of the merged dictionaries of the application) so that each DynamicResource follows.</summary>
public static class ThemeManager
{
    public static string Current { get; private set; } = "dark";

    /// <summary>Raised after the swap of the token dictionary; hand-drawn controls paint again on this event.</summary>
    public static event Action? Changed;

    /// <summary>A token brush by key, for code that draws and does not bind. The brush is frozen; if there is no such token, the result is a visible colour.</summary>
    public static Brush BrushOf(string key, Color fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        var s = new SolidColorBrush(fallback); s.Freeze(); return s;
    }

    public static void Apply(string theme)
    {
        var name = theme.Equals("light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        var app = Application.Current;
        if (app is null) return;
        var merged = app.Resources.MergedDictionaries;
        var tokens = new ResourceDictionary { Source = new Uri($"Themes/Tokens.{name}.xaml", UriKind.Relative) };
        if (merged.Count > 0) merged[0] = tokens; else merged.Insert(0, tokens);
        Current = name.ToLowerInvariant();
        Changed?.Invoke();
    }
}
