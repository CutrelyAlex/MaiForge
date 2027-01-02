// SPDX-License-Identifier: GPL-3.0-only
using MaiForge.Desktop;
using MaiForge.Simai;

internal partial class Program
{
    private static void CheckHandCounts()
    {
        static MuriReport Replay(string chart, string first = "0")
        {
            var data = SimaiDocument.Parse($"&first={first}\n&inote_6={chart},E\n");
            return MuriAnalysis.Run(new Scene(data.Difficulties.Single()), true, true);
        }

        static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException("Hand count: " + description);
        }

        const string staggered = "(187.5){4}7xqq4pp7b[4:5]`1-4[8:1],";
        var same = Replay(staggered + "1", "151.068");
        var other = Replay(staggered + "5", "151.068");
        Check(same.Issues.Length == 0 && same.Progress.Count == 2 &&
            same.Progress.Values.All(t => t is [.., { Fraction: 1 }]), "A1 tap continues into the slide");
        Check(other.Issues is [{ Kind: MuriKind.多押, Hands: 3, Caution: true, HandRisk: HandWarning.TapRelease,
            Actual: double time }] && Math.Abs(time - 151.400) < 1e-7, "A5 release overlaps the second slide");
        foreach (string body in new[] { "1/3/5", "1h[4:3]/5h[4:3],,,,3", "5-8[4:1]*>8[4:1],,,,1",
            "1-5[4:5]" + new string(',', 16) + "2/7" })
            Check(Replay("(150){16}" + body).Issues is
                [{ Kind: MuriKind.多押, Hands: 3, Caution: false, Informational: false }], body);
        Console.WriteLine("Hand count: clear, warning, risk, risk, risk, risk");

        Check(Replay(staggered + "1/5", "151.068").Issues.Any(i =>
            i is { Kind: MuriKind.多押, Caution: false, Informational: false } && Math.Abs(i.Time - 151.388) < 1e-7),
            "the hand is still busy before launch");
        Check(Replay(staggered + "5`5", "151.068").Issues is
            [{ Kind: MuriKind.叠键 }, { Kind: MuriKind.多押, Caution: false, Informational: false }],
            "a fresh press on a releasing pad remains mandatory");

        foreach (string first in new[] { "150.987", "150.988" })
        {
            const string split = "(150){4}7xqq4pp7b[4:5]`1-4[8:1],";
            Check(Replay(split + "1", first).Issues.Length == 0 &&
                Replay(split + "5", first).Issues is [{ HandRisk: HandWarning.TapRelease }],
                "12.5 ms handoff independent of &first " + first);
        }

        // A backtick is 1/32 beat. Probe just below and at the 1- and 3-tick edges.
        foreach (var (bpm, severity) in new[] { ("375", "risk"), ("337.5", "warning"),
            ("120", "warning"), ("112.5", "clear") })
        {
            var issues = Replay($"({bpm}){{4}}7xqq4pp7b[4:5]`1-4[8:1],5").Issues;
            Check(severity switch
            {
                "risk" => issues is [{ Kind: MuriKind.多押, Caution: false, Informational: false }],
                "warning" => issues is [{ HandRisk: HandWarning.TapRelease }],
                _ => issues.Length == 0
            }, "tap boundary at " + bpm);
        }

        const string start = "(120){4}8v3[4:2]*v5[4:2],";
        Check(Replay(start + "1").Issues is [{ HandRisk: HandWarning.SharedStart, Caution: true }],
            "tap during the common path");
        // The existing hold model allows release 200 ms before the written tail.
        Check(Replay(start + "1h[4:1]").Issues is [{ HandRisk: HandWarning.SharedStart }],
            "hold can release before the split");
        foreach (string suffix in new[] { ",1", "1h[4:2]" })
            Check(Replay(start + suffix).Issues is [{ Kind: MuriKind.多押, Hands: 3, Caution: false,
                Informational: false, Actual: > 0.9 }], "independent hands after the split " + suffix);
        foreach (string second in new[] { "*-3-1", "/1?-3-1" })
            Check(Replay("(150){4}1-3-5[4:2]" + second + "[4:2]/7h[4:5]").Issues is
                [{ Kind: MuriKind.多押, Caution: false, Informational: false, Actual: > 0.7 }],
                "hold across fork " + second);
        foreach (string second in new[] { "*-3", "/1?-3" })
            Check(Replay("(150){4}1-3[4:1]-5[4:1]" + second + "[4:1]-1[4:1],7").Issues is
                [{ HandRisk: HandWarning.SharedStart }], "common timed segment before split " + second);
        Check(Replay(staggered + "1h[4:2]", "151.068").Issues is
            [{ Kind: MuriKind.多押, Caution: false, Informational: false }], "holds do not hand off like taps");
        Check(Replay(start + "1/5").Issues is [{ Kind: MuriKind.多押, Hands: 3, Caution: false,
            Informational: false }], "shared start still needs one hand");
    }
}
