using System.Text;
using System.Text.Json.Nodes;
using OpenVerse.Common;
using Xunit.Abstractions;

namespace OpenVerse.Tests.OfficialReplay;

// Passes unchecked unless OPENVERSE_REPLAYS lists NewReplay folders, since the records are not in the repo
[Collection("Sqlite")]
public class OfficialReplayTests(ITestOutputHelper output)
{
    [Fact]
    public void TheRelayStatesWhatTheOfficialServerStated()
    {
        var roots = Environment.GetEnvironmentVariable("OPENVERSE_REPLAYS");
        if (string.IsNullOrWhiteSpace(roots) || Fixtures.DataDir() is not { } dir) return;
        var costs = CardCostMap.Load(dir);
        var baseIds = BaseCardIdMap.Load(dir);
        var decks = new BattleDeckStore(Path.Combine(Path.GetTempPath(), $"ov-replay-{Guid.NewGuid():N}.db"));
        var total = new ReplayTally();
        var records = 0;
        foreach (var rec in ReplayRecord.Find(roots))
        {
            total.Merge(new ReplayRun(rec, costs, baseIds, decks).Run());
            records++;
        }
        Assert.True(records > 0, "OPENVERSE_REPLAYS is set but holds no official records");

        var report = Render(total, records);
        var path = Environment.GetEnvironmentVariable("OPENVERSE_REPLAY_REPORT") is { Length: > 0 } p
            ? p : Path.Combine(Path.GetTempPath(), "openverse-official-replay-report.txt");
        File.WriteAllText(path, report);
        output.WriteLine(report[..Math.Min(report.Length, 4000)]);
        output.WriteLine($"full report: {path}");
        var asserted = total.Mismatches.Count(m => m.Asserted);
        Assert.True(asserted == 0, $"{asserted} plays where the relay states something the official record does not. See {path}");
    }

    static string Render(ReplayTally t, int records)
    {
        var names = Names();
        var sb = new StringBuilder();
        sb.AppendLine($"records {records}");
        foreach (var (k, v) in t.Counts) sb.AppendLine($"{k}\t{v}");
        sb.AppendLine();
        foreach (var g in t.Mismatches.GroupBy(m => (m.Check, m.Side)).OrderBy(g => g.Key.Check).ThenBy(g => g.Key.Side))
        {
            var open = g.Count(m => !m.Asserted);
            sb.AppendLine($"## {g.Key.Check} {g.Key.Side}: {g.Count()} mismatches{(open > 0 ? $", {open} not asserted" : "")}");
            foreach (var m in g)
                sb.AppendLine($"{m.Record}\tg{m.Group}\tidx {m.Idx}\t{m.CardId}\t{names(m.CardId)}\texpected {m.Expected}\tstated {m.Stated}\t{m.Note}");
            sb.AppendLine();
        }
        sb.AppendLine("## notes");
        foreach (var n in t.Notes) sb.AppendLine(n);
        return sb.ToString();
    }

    static Func<int, string> Names()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "OpenVerse.Api", "data", "shadowverse_ja.json");
        if (!File.Exists(path)) return _ => "";
        var ja = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        return id => ja?[id.ToString()]?["name_"]?.GetValue<string>() ?? "";
    }
}
