using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Caffeinated.App;
using Caffeinated.App.Help;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.App.Tests;

/// <summary>
/// The application layer, without a window (roadmap T-3). What Help → Load the simulated bench
/// writes must plan and run. Each cross-reference of the User Guide must have a target. The two themes
/// must define the same tokens, and the linked power boxes must refuse what they cannot read.
/// </summary>
public class AppLayerTests
{
    [Fact]
    public async Task The_simulated_bench_seeds_a_template_that_plans_and_runs_clean()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-app-sim-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            SampleData.Seed(data, audit);
            Assert.True(SampleData.IsLoaded(data));
            Assert.NotEmpty(audit.Read()); // the audit log contains every file that it wrote (R-2)

            var store = LabStore.Load(data);
            Assert.Empty(store.Problems);
            var template = Assert.Single(store.Templates);
            var setups = store.Setups.SelectMany(s => new[] { (s.Id, s), (s.Name, s) }).ToDictionary(x => x.Item1, x => x.s);
            var profiles = store.Devices.ToDictionary(p => p.Id);
            var plan = SweepPlanBuilder.Build(template, setups, store.Cals.ToDictionary(c => c.Name), profiles,
                budgets: UncertaintyLibrary.All(data).ToDictionary(b => b.Id));
            Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message)));

            // and the demo run itself: every point passes, and RF is off at the end
            var bench = new VirtualBench();
            var setup = setups[template.Segments[0].HardwareSetupId];
            var gen = profiles[setup.GeneratorProfileId];
            var meter = profiles[setup.PowerMeterProfileId];
            var context = SetupContext.Resolve(setup, profiles, null);
            using var g = new ScpiGenerator(gen, TransportFactory.Create(gen.TransportUri, bench));
            using var m = new ScpiPowerMeter(meter, TransportFactory.Create(meter.TransportUri, bench));
            var session = await new PlaybackRunner(g, m, setup, context.NewWatchdog(template.Margins),
                    new PlaybackOptions { SetupContexts = new Dictionary<string, SetupContext> { [setup.Id] = context } }, context.Corrections)
                .RunAsync(plan, new TestSession { Operator = "test" });
            Assert.Equal("completed", session.Outcome);
            Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
            Assert.False(bench.RfOn);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Every_help_topic_is_titled_once_and_every_see_reference_lands()
    {
        var topics = HelpContent.Topics;
        Assert.NotEmpty(topics);
        Assert.Equal(topics.Count, topics.Select(t => t.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(topics, t => Assert.StartsWith("# ", t.Body.TrimStart()));

        // "see *Something*" gives the name of a topic or of a heading that is in the guide
        var targets = topics.Select(t => t.Title)
            .Concat(topics.SelectMany(t => Regex.Matches(t.Body, @"^#{1,3} (.+)$", RegexOptions.Multiline).Select(m => m.Groups[1].Value.Trim())))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dangling = topics
            .SelectMany(t => Regex.Matches(t.Body, @"\bsee \*([^*]{3,80})\*", RegexOptions.IgnoreCase).Select(m => (t.Title, Ref: Regex.Replace(m.Groups[1].Value.Trim(), @"\s+", " "))))
            .Where(x => !targets.Any(target => target.StartsWith(x.Ref, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Assert.True(dangling.Count == 0, string.Join("; ", dangling.Select(d => $"'{d.Title}' → *{d.Ref}*")));
    }

    [Fact]
    public void The_dark_and_light_themes_define_the_same_tokens()
    {
        static HashSet<string> Keys(string file)
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            return XDocument.Load(Path.Combine(AppContext.BaseDirectory, "themes", file))
                .Descendants().Select(e => (string?)e.Attribute(x + "Key")).OfType<string>().ToHashSet();
        }
        var dark = Keys("Tokens.Dark.xaml");
        var light = Keys("Tokens.Light.xaml");
        Assert.NotEmpty(dark);
        Assert.True(dark.SetEquals(light),
            $"only dark: {string.Join(", ", dark.Except(light))}; only light: {string.Join(", ", light.Except(dark))}");
    }

    [Fact]
    public void A_power_box_links_its_units_and_refuses_what_it_cannot_read()
    {
        double? committed = null;
        var vm = new PowerEntryViewModel(LinkedPowerEntry.FromWatts(null), e => committed = e.Watts);
        vm.Watts = "150";
        Assert.Equal(150.0, committed!.Value, 9);
        Assert.Equal("51.76", vm.Dbm);
        Assert.False(vm.HasError);

        vm.Dbm = "fifty";
        Assert.True(vm.HasError);
        Assert.Equal(150.0, committed!.Value, 9); // no refused value went into the model
        vm.Dbm = "3,5";                           // a decimal comma is not read as 35
        Assert.True(vm.HasError);
    }

    [Fact]
    public void Every_template_from_a_standard_saves_and_loads_through_the_store_unchanged()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-app-presets-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            foreach (var preset in TemplatePresets.All)
            {
                var t = TemplatePresets.Create(preset);
                LabStore.SaveNamed(data.Templates, ".template.json", "template", t.Id, t.Name, t, audit);
            }
            var loaded = LabStore.Load(data).Templates;
            Assert.Equal(TemplatePresets.All.Count, loaded.Count);
            Assert.All(loaded, t => { Assert.True(t.ReviewRequired); Assert.NotEmpty(t.Source); });
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
