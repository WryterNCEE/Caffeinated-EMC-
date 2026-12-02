namespace Caffeinated.Core;

/// <summary>A test template that a standard defines, ready to bind to the setups and cal tables of the lab.</summary>
/// <param name="Title">What the menu shows.</param>
/// <param name="Description">What the template holds and what the lab must still decide, for the tooltip.</param>
public sealed record TemplatePreset(string Id, string Title, string Description, Func<TestTemplate> Build);

/// <summary>
/// Templates for the standards that the lab runs, each checked against the lab's own copy of the
/// standard (the edition is in <see cref="TestTemplate.Source"/>). Every one is created with
/// <see cref="TestTemplate.ReviewRequired"/> set. A person checks it against the test plan
/// (product standards let the plan decide the dwell, the faces tested and sometimes the level),
/// binds each band to a hardware setup and a cal table, and clears the flag. No text of any
/// standard is reproduced; there are only the numbers that a test needs, with the clause that
/// they come from.
///
/// Bands are divided where this rack changes amplifier (1 GHz) and where it stops (3 GHz), because
/// a band runs on one hardware setup. A lab with different hardware merges or moves them.
/// </summary>
public static class TemplatePresets
{
    private static readonly string[] FourSides =
    {
        "Front / V", "Front / H", "Right / V", "Right / H", "Back / V", "Back / H", "Left / V", "Left / H"
    };

    private static BandSegment Log(string name, double startHz, double stopHz, double stepPercent = 1.0) =>
        new() { Name = name, StartHz = startHz, StopHz = stopHz, StepPercent = stepPercent };

    private static BandSegment VerticalOnly(BandSegment s) { s.Polarisations = BandPolarisations.VerticalOnly; return s; }

    private static BandSegment Spots(string name, double? level, Modulation? modulation, params double[] mhz) => new()
    {
        Name = name,
        Stepping = FrequencyStepping.List,
        SpotFrequenciesHz = mhz.Select(m => m * 1e6).ToList(),
        StartHz = mhz.Min() * 1e6,
        StopHz = mhz.Max() * 1e6,
        TargetValue = level,
        Modulation = modulation
    };

    public static IReadOnlyList<TemplatePreset> All { get; } = new TemplatePreset[]
    {
        new("iso-11452-2", "ISO 11452-2 — ALSE, AM 80 % peak-conserving",
            "AM 80 % 1 kHz with the calibrated level as the peak (ISO 11452-1 Annex C), 1 % steps, 2 s dwell, vertical from 80 MHz and " +
            "horizontal from 400 MHz (ISO 11452-2 8.1). " +
            "If the test plan specifies pulse, set a band to pulse. Calibrate with the ISO 11452-2 reference-point method.",
            () => new TestTemplate
            {
                Name = "ISO 11452-2 (new)",
                Standard = "ISO 11452-2",
                Source = "ISO 11452-1 4.5 (dwell at least 1 s), 4.6 Table 2 (steps), Annex C (constant peak); ISO 11452-2 for the ALSE. " +
                         "The level, the bands and the modulation are the test plan's.",
                DwellSeconds = 2.0,
                Modulation = Modulation.Iso11452Am(),
                // ISO 11452-2 8.1: vertical polarisation from 80 MHz, horizontal from 400 MHz
                Positions = new List<string> { "DUT / V", "DUT / H" },
                Segments =
                {
                    VerticalOnly(Log("80–400 MHz (vertical only)", 80e6, 400e6)),
                    Log("400–800 MHz", 400e6, 800e6),
                    Log("800–1000 MHz", 800e6, 1e9),
                    Log("1–2 GHz", 1e9, 2e9)
                }
            }),

        new("iec-60601-1-2-table4-professional", "IEC 60601-1-2 Table 4 — radiated, professional healthcare (3 V/m)",
            "80 MHz to 2.7 GHz, 3 V/m before modulation, AM 80 % 1 kHz, 1 % steps, four sides in both polarisations. " +
            "A device that receives RF is also tested at its reception frequency (Table 4 note b).",
            () => Iec60601Table4(3, "professional healthcare facility")),

        new("iec-60601-1-2-table4-home", "IEC 60601-1-2 Table 4 — radiated, home healthcare (10 V/m)",
            "80 MHz to 2.7 GHz, 10 V/m before modulation, AM 80 % 1 kHz, 1 % steps, four sides in both polarisations.",
            () => Iec60601Table4(10, "home healthcare environment")),

        new("iec-60601-1-2-table9", "IEC 60601-1-2 Table 9 — proximity fields from wireless equipment",
            "The 15 spot frequencies from 385 MHz to 5785 MHz, each with its own signal (18 Hz or 217 Hz pulse at 50 %, or FM) and level " +
            "(9, 27 or 28 V/m) at 0.3 m. The levels are above most scopes of accreditation, and the antenna must be near. Before you bind " +
            "the template, make sure that the rack can make these levels. You can replace FM at 450 MHz with an 18 Hz 50 % pulse (Table 9 note c).",
            Iec60601Table9),

        new("cispr-35-table1", "CISPR 35 / EN 55035 Table 1 — swept 80–1000 MHz and spot frequencies",
            "Item 1.2: 80 to 1000 MHz at 3 V/m, AM 80 % 1 kHz, 1 % steps. Item 1.3: 1800, 2600, 3500 and 5000 MHz at 3 V/m. " +
            "As an alternative, 4.2.2.1 permits 4 % steps at two times the level, if the report records this. For telephony equipment, the spot " +
            "frequencies of Clause 5 / Annex H are also necessary: add a band for them.",
            Cispr35Table1),

        new("iec-60945-10-4", "IEC 60945 10.4 — radiated, marine equipment (10 V/m, 400 Hz AM)",
            "80 MHz to 2 GHz at 10 V/m, AM 80 % at 400 Hz, antenna facing each of the four sides. A 3 s dwell with 1 % steps to 1 GHz and 0.3 % steps above 1 GHz " +
            "gives the sweep rate (1.5 × 10⁻³ decades/s to 1 GHz, 0.5 × 10⁻³ above).",
            Iec60945),

        new("iec-61000-6-1-table1", "IEC 61000-6-1 Table 1 — generic, residential (3 V/m to 6 GHz)",
            "Items 1.2 and 1.3: 80 to 1000 MHz and 1.4 to 6 GHz at 3 V/m, AM 80 % 1 kHz, 1 % steps per IEC 61000-4-3.",
            Iec61000_6_1)
    };

    public static TemplatePreset? Find(string id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>Creates the template: always review-required, never bound to hardware.</summary>
    public static TestTemplate Create(TemplatePreset preset)
    {
        var t = preset.Build();
        t.ReviewRequired = true;
        return t;
    }

    private static TestTemplate Iec60601Table4(double level, string environment) => new()
    {
        Name = $"IEC 60601-1-2 Table 4 radiated {level:0} V/m (new)",
        Standard = "IEC 60601-1-2:2014",
        Source = $"IEC 60601-1-2:2014 (checked against EN 60601-1-2:2015) 8.9, Table 4, radiated RF EM fields, {environment}: " +
                 $"{level:0} V/m before modulation, 80 MHz to 2.7 GHz, 80 % AM at 1 kHz; method IEC 61000-4-3.",
        TargetValue = level,
        DwellSeconds = 1.0,
        Modulation = Modulation.Iec61000_4_3(),
        Positions = FourSides.ToList(),
        Segments =
        {
            Log("80–1000 MHz", 80e6, 1e9),
            Log("1–2.7 GHz", 1e9, 2.7e9)
        }
    };

    private static TestTemplate Iec60601Table9()
    {
        var p18 = Modulation.Pulse(18, 50);
        var p217 = Modulation.Pulse(217, 50);
        return new TestTemplate
        {
            Name = "IEC 60601-1-2 Table 9 proximity fields (new)",
            Standard = "IEC 60601-1-2:2014",
            Source = "IEC 60601-1-2:2014 (checked against EN 60601-1-2:2015) 8.10, Table 9: test frequency, modulation and immunity test " +
                     "level per row; pulse is a 50 % duty square wave (note b); FM may be replaced by 18 Hz 50 % pulse (note c); " +
                     "distance 0.3 m; method IEC 61000-4-3.",
            TargetValue = 28,
            DwellSeconds = 1.0,
            Modulation = p217,
            Positions = FourSides.ToList(),
            Segments =
            {
                Spots("385 MHz TETRA 400 — 18 Hz pulse, 27 V/m", 27, p18.Clone(), 385),
                Spots("450 MHz GMRS/FRS — FM ±5 kHz, 28 V/m", 28, Modulation.Fm(5000, 1000), 450),
                Spots("710–780 MHz LTE 13/17 — 217 Hz pulse, 9 V/m", 9, p217.Clone(), 710, 745, 780),
                Spots("810–930 MHz GSM/TETRA/CDMA — 18 Hz pulse, 28 V/m", 28, p18.Clone(), 810, 870, 930),
                Spots("1720–2450 MHz GSM/DECT/LTE/WLAN — 217 Hz pulse, 28 V/m", 28, p217.Clone(), 1720, 1845, 1970, 2450),
                Spots("5240–5785 MHz WLAN — 217 Hz pulse, 9 V/m", 9, p217.Clone(), 5240, 5500, 5785)
            }
        };
    }

    private static TestTemplate Cispr35Table1() => new()
    {
        Name = "CISPR 35 Table 1 radiated (new)",
        Standard = "CISPR 35:2016",
        Source = "CISPR 35 (checked against EN 55035:2017+A11:2020) Table 1 items 1.2 (80 to 1000 MHz, 3 V/m, swept) and 1.3 " +
                 "(1800, 2600, 3500, 5000 MHz ±1 %, 3 V/m, spot); 4.2.2.1: 80 % AM 1 kHz, dwell no longer than needed and not above 5 s, " +
                 "1 % steps preferred (4 % at twice the level allowed, recorded); 4.2.2.2: method IEC 61000-4-3.",
        TargetValue = 3,
        DwellSeconds = 1.0,
        Modulation = Modulation.Iec61000_4_3(),
        Positions = FourSides.ToList(),
        Segments =
        {
            Log("80–1000 MHz swept (1.2)", 80e6, 1e9),
            Spots("1800, 2600 MHz spot (1.3)", null, null, 1800, 2600),
            Spots("3500, 5000 MHz spot (1.3)", null, null, 3500, 5000)
        }
    };

    private static TestTemplate Iec60945() => new()
    {
        Name = "IEC 60945 10.4 radiated (new)",
        Standard = "IEC 60945:2002",
        Source = "IEC 60945:2002 (checked against EN 60945:2003) 10.4.2: IEC 61000-4-3 severity level 3 (10 V/m), 80 MHz to 2 GHz, " +
                 "AM 80 % ±10 % at 400 Hz ±10 %, antenna facing each of the four sides; sweep rate in the order of 1.5 × 10⁻³ decades/s " +
                 "(80 MHz to 1 GHz) and 0.5 × 10⁻³ decades/s (1 to 2 GHz): 3 s at 1 % and 3 s at 0.3 % meet them.",
        TargetValue = 10,
        DwellSeconds = 3.0,
        Modulation = new Modulation { Kind = "AM", DepthPercent = 80, RateHz = 400 },
        Positions = FourSides.ToList(),
        Segments =
        {
            Log("80–1000 MHz", 80e6, 1e9, 1.0),
            Log("1–2 GHz", 1e9, 2e9, 0.3)
        }
    };

    private static TestTemplate Iec61000_6_1() => new()
    {
        Name = "IEC 61000-6-1 Table 1 radiated (new)",
        Standard = "IEC 61000-6-1:2016",
        Source = "IEC 61000-6-1:2016 Table 1 items 1.2 (80 to 1000 MHz) and 1.3 (1.4 to 6.0 GHz): 3 V/m r.m.s. of the unmodulated " +
                 "carrier, 80 % AM (1 kHz); method IEC 61000-4-3.",
        TargetValue = 3,
        DwellSeconds = 1.0,
        Modulation = Modulation.Iec61000_4_3(),
        Positions = FourSides.ToList(),
        Segments =
        {
            Log("80–1000 MHz (1.2)", 80e6, 1e9),
            Log("1.4–3 GHz (1.3)", 1.4e9, 3e9),
            Log("3–6 GHz (1.3)", 3e9, 6e9)
        }
    };
}
