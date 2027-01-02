// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using MaiForge.Desktop;
using MaiForge.Simai;
using MaiForge.Core;
using System.Reflection;

internal partial class Program
{
    private static void CheckAnalysis()
    {
        static Scene Parse(string body) => new(SimaiDocument.Parse("&inote_5=(150){16}" + body + ",E\n").Difficulties[0]);
        static void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException("Analysis: " + name);
        }
        var head = Parse("2-5[8:1],,,,,2");
        var scan = MuriAnalysis.Run(head, true, false);
        Check(scan.Issues is [{ Kind: MuriKind.外键, Pad: "A2", Actual: null }], "static head");
        var both = MuriAnalysis.Run(head, true, true);
        Check(both.Issues is [{ Actual: not null, Candidate: not null }], "two sources, one issue");
        Check(MuriAnalysis.Run(Parse("4h[4:2],,4"), true, false).Issues is [{ Kind: MuriKind.叠键 }], "overlap");
        const string shared = "5-8[4:1]*>8[4:1]";
        var stacked = Parse("5-8[4:1]/5>8[4:1]");
        Check(stacked.Chart.Notes.Count == 2 && MuriAnalysis.Run(stacked, true, true).Issues is
            [{ Kind: MuriKind.叠键, Pad: "A5", Candidate: not null, Actual: not null }], "explicit slash keeps both heads");
        var fork = Parse(shared);
        Check(fork.Notes is [{ Each: false, SlideEach: true, Note.Branches.Count: 2 }] &&
            fork.Impacts.Count(i => i.Time == 0) == 1, "one non-each head with two paths");
        var starHead = fork.Notes.Single();
        Check(Playfield.Variant(starHead) == "" && starHead.Routes.All(r => Playfield.PathVariant(starHead, r) == "_each"),
            "plain double star, both trails yellow");
        Check(Parse(shared + "/1").Notes.All(v => v.Each), "a separate tap makes the shared head yellow");
        Check(Parse("5-8[4:1]/1").Notes[0] is { Each: true, SlideEach: false }, "one trail stays plain with a tap");
        Check(Parse("5w1[4:1]").Notes.Single() is { SlideEach: false, Routes.Count: 3 } &&
            Parse("5-8[4:1]-3[4:1]").Notes.Single() is { SlideEach: false, Routes.Count: 2 },
            "a fan and a chain each count as one trail");
        var mixed = Parse("5-8[4:1]b*w1[4:1]").Notes.Single();
        Check(Playfield.PathVariant(mixed, mixed.Routes[0]) == "_break" &&
            mixed.Routes.Skip(1).All(r => Playfield.PathVariant(mixed, r) == "_each"),
            "break applies to its branch only");
        Check(MuriAnalysis.Run(fork, true, false).Issues.Length == 0, "one static press for a shared star");
        var moving = MuriAnalysis.Run(fork, false, true);
        Check(moving.Issues.Length == 0 && moving.Progress.Count == 2, "one dynamic press, both routes judged");
        Check(MuriAnalysis.Run(Parse(shared + "/5"), true, true).Issues is [{ Kind: MuriKind.叠键 }],
            "a real tap still overlaps the shared head once");
        Check(MuriAnalysis.Run(Parse(shared + ",,,,1"), true, true).Issues is [{ Kind: MuriKind.多押, Hands: 3 }],
            "shared head still needs both hands during travel");
        Check(MuriAnalysis.Run(Parse(shared + ",,,,,,,,8"), true, true).Issues is
            [{ Kind: MuriKind.撞尾 }, { Kind: MuriKind.撞尾 }], "both tail collisions still checked");
        Check(MuriAnalysis.Run(Parse("5-8[4:1]`5>8[4:1]"), true, true).Issues is [{ Kind: MuriKind.叠键 }],
            "staggered heads are independent");
        Check(MuriAnalysis.Run(Parse("5-8[4:1]/5?>8[4:1]"), true, true).Issues.Length == 0, "no press for a headless slide");
        var tailChart = Parse("1-5[4:1],,,,,,,,5");
        var tailSample = MuriAnalysis.Run(tailChart, true, true);
        Check(MuriAnalysis.Run(tailChart, true, false).Issues is [{ Severe: true, Actual: null }],
            "static and dynamic use the same severe threshold");
        Check(MuriAnalysis.Run(Parse("2-5[16:1],2-7[16:1],,,,2"), true, true).Issues.Any(i =>
            i.Kind == MuriKind.外键 && i.Informational && i.Actual.HasValue), "same-key slide relay");
        Check(tailSample.Issues.Single(i => i.Kind == MuriKind.撞尾) is { Severe: true, Caution: false }, "severe tail at 0.1 seconds");
        var adjustedTail = MuriAnalysis.Run(tailChart, true, true,
            limits: new TouchLimits(TailWarningSeconds: .15, TailSevereSeconds: .05));
        Check(adjustedTail.Issues.Single(i => i.Kind == MuriKind.撞尾) is { Severe: false, Caution: true }, "configurable tail severity");
        var wideTail = Parse("1-5[4:1],,,,,,,,,,5");
        Check(MuriAnalysis.Run(wideTail, true, false).Issues.Length == 0 &&
            MuriAnalysis.Run(wideTail, true, false, limits: new(TailWarningSeconds: .4)).Issues is
                [{ Kind: MuriKind.撞尾, Caution: true }], "static tail search covers the full setting range");
        Check(MuriAnalysis.Run(Parse("1/3/5"), false, true).Issues is [{ Hands: 3 }], "multi");
        Check(MuriAnalysis.Run(Parse("1/3"), true, true).Issues.Length == 0, "pair");
        Check(MuriAnalysis.Run(Parse("1b/Cf/B4/B5/E5"), false, true).Issues.Length == 0, "offset palm over touch group");
        Check(scan.Issues[0].Caution && both.Issues[0] is { Informational: false, Caution: false }, "isolated early slide start");
        Check(!MuriAnalysis.Run(tailChart, false, true, limits: new(TailWarningSeconds: .05, TailSevereSeconds: .04))
            .Issues.Any(i => i.Kind == MuriKind.撞尾), "dynamic tail respects narrow threshold");
        MuriIssue[] Touch(string body, TouchLimits? limits = null) =>
            MuriAnalysis.Run(Parse(body), true, true, limits: limits).Issues.Where(i => i.Kind == MuriKind.多押).ToArray();
        var detours = new TouchLimits(AllowSlideDetour: true);
        string slow = "1-5[4:5]" + new string(',', 16) + "2/7";
        string fast = "1-5[4:2]" + new string(',', 9) + "2/7";
        var ordinary = MuriAnalysis.Run(Parse(slow), true, true);
        Check(new StudioSettings().Reach is { AllowSlideDetour: false, SlideDetourSpeed: 1300 } &&
            ordinary.Issues is [{ Hands: 3, Informational: false }], "slide detours are opt-in");
        var relaxed = MuriAnalysis.Run(Parse(slow), false, true, limits: detours);
        Check(relaxed.Issues is [{ Hands: 2, Informational: true, Detour: { Leave: "C", Key: 7, OtherKey: 2,
            Resume: "B5", Speed: 1300 }, Participants.Length: 3 }] &&
            relaxed.Issues[0].HandHint!.Contains("1300"), "lift at C, press 7/2, rejoin B5 at 1300 mm/s");
        var resumed = relaxed.Progress.Single().Value;
        Check(resumed.Single(h => h.Pad == "B5").Time > 1.8 && resumed[^1].Fraction == 1 &&
            ordinary.Progress.Single().Value.Single(h => h.Pad == "B5").Time < 1.8,
            "detour replay removes ghost contacts and finishes the slide");
        Check(Touch(slow, detours with { SlideDetourSpeed = 1299 }) is [{ Hands: 3, Informational: false }] &&
            Touch(slow, detours with { SwipeSpeed = 100 }) is [{ Detour.Speed: 1300 }] &&
            Touch(fast, detours) is [{ Hands: 3, Informational: false }] &&
            Touch("1-5[4:5]" + new string(',', 25) + "2/7", detours).Length == 0,
            "detour speed is independent, tight timings stay red and completed slides stay quiet");
        Check(Touch(fast, detours with { SlideDetourSpeed = 2599 }) is [{ Hands: 3, Detour: null }] &&
            Touch(fast, detours with { SlideDetourSpeed = 2600 }) is [{ Detour.Speed: 2600 }] &&
            Touch(fast, detours with { SlideDetourSpeed = 5000 }) is [{ Detour.Speed: 2600 }],
            "a higher speed limit must not inflate the estimate for the same route");
        Check(MuriAnalysis.Run(Parse(slow), true, false, limits: detours).Issues.Length == 0 &&
            Touch(slow.Replace("2/7", "7/2"), detours) is [{ Detour.Key: 7 }] &&
            Touch(slow.Replace("2/7", "2/7h[4:1]"), detours) is [{ Hands: 3, Detour: null }] &&
            Touch(slow + ",5", detours) is [{ Hands: 3, Detour: null }] &&
            Touch(slow + ",,,,5", detours) is [{ Hands: 3, Detour: null }] &&
            Touch(slow + ",,,,2", detours) is [{ Detour.Key: 7 }] &&
            Touch(slow + ",,2/7", detours) is [{ Hands: 3, Detour: null }, { Hands: 3, Detour: null }],
            "tap order, neighbouring actions and unsupported chords");
        foreach (var shape in new[] { "1-3-5[4:5]", "1-5[4:5]-8[4:2]", "1-5[4:5]*-4[4:5]", "1w5[4:5]" })
            Check(Touch(slow.Replace("1-5[4:5]", shape), detours with { SlideDetourSpeed = 5000 })
                is [{ Informational: false, Detour: null }], "complex slide stays unresolved: " + shape);
        for (int rotation = 1; rotation < 8; rotation++)
        {
            int Rotate(int n) => (n + rotation - 1) % 8 + 1;
            string rotated = $"{Rotate(1)}-{Rotate(5)}[4:5]" + new string(',', 16) + $"{Rotate(2)}/{Rotate(7)}";
            Check(Touch(rotated, detours) is [{ Detour: { Speed: 1300 } path }] && path.Key == Rotate(7),
                "rotating a detour preserves the assignment and speed");
        }
        foreach (var body in new[] { "1b/Cf/B4/B5/A5", "Cf/B3/A3/E4/8b", "Ch[#3.2861]/B3/B6",
            "A1/A5", "4-1[4:1]/5-8[4:1],,,,A4/A5/D5f", "5/A1/B1", "5/C/B2", "C/B1/B2", "Ch[4:1]/5/B1/B2", "Ch[4:1],B3/B6" })
            Check(Touch(body).Length == 0, "two hands suffice: " + body);
        foreach (var body in new[] { "1h[4:3]/5h[4:3],C", "1h[4:3]/5h[4:3],A1/A5/C",
            "A1h[4:4]/A5h[4:4],,,,C", "A1h[4:4]/A3h[4:4]/A5h[4:4]", "1-4[4:1]/3-6[4:1]/5-8[4:1]" })
            Check(Touch(body).Any(i => !i.Caution && !i.Informational), "preserve actual conflicts: " + body);
        foreach (var body in new[] { "Ch[4:1]/A3/A6", "4-1[4:1]/5-8[4:1],,,,A4/A5/D5f/C",
            "5/B1/B3", "5/B1/B7", "C1/D6/E7/D8", "4-1[4:1]/5-8[4:1],,,,A4/A5/D5f,A4" })
            Check(Touch(body) is [{ Informational: true, HandHint: not null }], "timed swipe: " + body);
        Check(Touch("Ch[4:1],A3/A6").Length == 0, "short TouchHold only requires its head");
        Check(Touch("6/A1/A5", new(0, 1, 100)) is [{ Caution: false, Informational: false }], "anchored outer key");
        Check(Touch("1w5[4:5]/8w4[4:5]") is [{ Informational: true }] &&
            Touch("1w5[4:5]/5w1[4:5]") is [{ Informational: false, Caution: false }], "adjacent and separated fans");
        Check(Touch("Ch[4:4]/B2h[4:4]/B3h[4:4]/B4h[4:4]/B5h[4:4]/B6h[4:4]/B7h[4:4]")
            is [{ Informational: true, Participants.Length: 7 }], "each held sensor needs a finger, one tip per chord");
        const string growingGrip = "C1fh[4:10]/B2h[4:10],,,,B3h[4:9],,,,B4h[4:8],,,,B5h[4:7],,,,B6h[4:6],,,,B7h[4:5]";
        foreach (var limit in new[] { new TouchLimits(), new(0, 2), new(0, 1) })
        {
            var tips = Touch(growingGrip, limit);
            Check(tips is [{ Pad: "B6", Informational: true }, { Pad: "B7", Informational: true }],
                "wider reach must preserve both inner ring techniques: " + limit);
        }
        Check(Touch("A1h[4:4]/A2h[4:4]/A5h[4:4]", new(0, 1, 100)) is [{ Caution: true }],
            "an ordinary yellow grip cannot become a fingertip tip");
        Check(MuriAnalysis.Run(Parse("4-1[4:1]/5-8[4:1],,,,A4/A5/D5f"), true, true).Issues.Length == 0,
            "two slide starts complete the fireworks group without any warning");
        Check(Touch("E1/D6/E7/D8") is [{ Informational: true, Caution: false, HandHint: not null }] &&
            Touch("E1/D6/E7/D8", new(0, 1)) is [{ Informational: true, Caution: false }] &&
            Touch("E1/D6/E7/D8", new(2, 3)).Length == 0 &&
            Touch("E1/D6/E7/D8", new(0, 1, 100)) is [{ ReachRisk: true, Informational: false }],
            "speed-limited sweep and independent-pad boundaries");
        Check(Touch("5/B1/B3") is [{ Hands: 2, Caution: false, Informational: true, HandHint: not null, Participants.Length: 3 }] &&
            Touch("5/B1/B3", new(1, 2, 100)) is [{ Hands: 2, Caution: true, Informational: false, HandHint: not null }],
            "speed-limited sweep replaces a yellow boundary hint");
        Check(Touch("5/B8/B2") is [{ Informational: true, Caution: false }], "rotational symmetry and sweep");
        Check(Touch("5/E4/E5").Length == 0, "neighbouring Touch within the button hand");
        Check(Touch("5/E1/E2", new(0, 1, 100)) is [{ Caution: true }], "between A and B");
        Check(Touch("4-1[4:1]/5-8[4:1],,,,A4/A5`D5f") is [{ Caution: false, Informational: false }], "staggered Touch is separate");
        Check(Touch("Ch[4:4],,,,A3/A6", new(2, 3, 100)) is [{ Caution: true, HandHint: not null }],
            "sharing a hold uses the same limits");
        Check(Touch("5/A1/A2", new(3, 1)).Length == 0, "invalid limits revert to defaults");
        var overlap = new Scene(SimaiDocument.Parse("&inote_5=(198){4}2<5b[4:8],,,,,3,4,E5h[4:2],E4h[4:1],E").Difficulties[0]);
        Check(new StudioSettings().Reach == new TouchLimits(1, 2) &&
            MuriAnalysis.Run(overlap, true, true).Issues.Length == 0 &&
            MuriAnalysis.Run(overlap, true, true, limits: new(0, 1)).Issues is [{ Caution: true, Pad: "E4" }],
            "one hand holds E5 and reaches E4 while the other continues the slide");
        Check(MuriAnalysis.Run(Parse("5/A1/A1"), true, true).Issues is [{ Kind: MuriKind.叠键 }], "stacked pad");
        Check(Touch("5/A1/A2", new(0, 1, 100)) is [{ Caution: true }] &&
            Touch("5/A1/A2", new(1, 2, 100)).Length == 0,
            "reach thresholds move the same-hand boundary");
        for (int i = 0; i < TouchLimits.Examples.Length; i++)
        {
            var (a, b) = TouchLimits.Examples[i];
            var body = $"5/{a}/{b}";
            if (i > 0) Check(Touch(body, new(i - 1, i, 100)) is [{ Informational: false, Caution: false, ReachRisk: true }], "red " + body);
            if (i < 5) Check(Touch(body, new(i, i + 1, 100)) is [{ Caution: true }], "yellow " + body);
            if (i < 4) Check(Touch(body, new(i + 1, i + 2, 100)).Length == 0, "silent " + body);
        }
        var parallel = Parse("5>8[8:1]/8-5[8:1],,,,8-3[8:1]/5-8[8:1]");
        var jumps = MuriAnalysis.Run(parallel, false, true);
        Check(jumps.Issues.Any(i => i.Kind == MuriKind.内屏 && i.Detail.Contains("B6(跳过)")), "early judgement");
        Check(jumps.Progress.Values.Any(t => t.Any(a => a.Skipped) && t[^1].Fraction == 1), "progress");
        var star = parallel.Notes.Single(x => x.Note.Token == "5-8[8:1]");
        var route = star.Routes.Single();
        Check(jumps.Cleared(star, route, .6) == 1 && route.Start == .8 && jumps.Cleared(star, route, .4) == 0,
            "arrows can clear before departure and reset on rewind");
        var wifi = MuriAnalysis.Run(Parse("1w5[4:1]"), true, true);
        Check(wifi.Progress.Count == 3 && wifi.Issues.Length == 0, "fan uses two hands");
        static Scene At100(string body) => new(SimaiDocument.Parse("&first=0.2\n&inote_5=(100)" + body + ",E\n").Difficulties[0]);
        CheckSlideBrushes(At100);
        CheckSharedBranches();
        CheckHandCounts();
        var oneHand = new TouchLimits(AllowSharedSlide: true);
        Check(new StudioSettings().Reach is { AllowSharedSlide: false, SharedSlideRange: 2 }, "shared slide opt-in and C boundary");
        var pairs = new[] { "7>1[12:1]*-1[12:1]", "7-2[12:1]*v2[12:1]", "7-3[12:1]*s3[12:1]",
            "7-2[12:1]*>2[12:1]", "7-1[12:1]*-2[12:1]", "8-2[12:1]*-6[12:1]" };
        for (int i = 0; i < pairs.Length; i++)
        {
            var chart = At100($"{{4}}{pairs[i]},{pairs[i][0]}/6");
            var control = MuriAnalysis.Run(chart, true, true);
            Check(control.Issues is [{ Kind: MuriKind.多押, Hands: 3 }], "unfiltered pair " + pairs[i]);
            for (int range = 0; range < pairs.Length; range++)
            {
                var result = MuriAnalysis.Run(chart, true, true, limits: oneHand with { SharedSlideRange = range });
                bool quiet = i < 4 && i <= range;
                Check(quiet ? result.Issues.Length == 0 && result.Progress.Count == 2 &&
                    result.Progress.Values.All(t => t is [.., { Fraction: 1 }]) :
                    result.Issues is [{ Kind: MuriKind.多押, Hands: 3 }], $"shared slide {pairs[i]}, range {range}");
            }
        }
        foreach (int start in Enumerable.Range(1, 8))
        foreach (int direction in new[] { -1, 1 })
        {
            int end = Notation.Wrap(start + 3 * direction);
            string arc = (direction == 1) == Notation.Top(start) ? ">" : "<";
            var chart = At100($"{{4}}{start}{arc}{end}[12:1]*-{end}[12:1],{start}/{Notation.Wrap(start - direction)}");
            Check(MuriAnalysis.Run(chart, false, true, limits: oneHand).Issues is [{ Hands: 3 }] &&
                MuriAnalysis.Run(chart, false, true, limits: oneHand with { SharedSlideRange = 3 }).Issues.Length == 0,
                $"rotated and mirrored D boundary from {start} to {end}");
        }
        Check(MuriAnalysis.Run(At100("{4}6h[8:1]/" + pairs[0] + ",7/6"), false, true, limits: oneHand).Issues.Length == 0,
            "one hand covers the shared head and both branches while the other presses 6");
        foreach (var body in new[] { pairs[0] + ",6", pairs[0] + ",7/6/5", pairs[0] + ",7/6h[4:1]",
            "7>1[12:1]*-1[8:1],7/6", "7>1[12:1]/7-1[12:1],7/6", "7>1[12:1]*-1[12:1]-4[12:1],7/6" })
            Check(MuriAnalysis.Run(At100("{4}" + body), true, true, limits: oneHand).Issues.Any(i => i.Kind == MuriKind.多押),
                "unsupported simultaneous notes keep their warning: " + body);
        const string exHead = "{8}6x-1b[0.888##0.192]*-8[12:1],,,6x-3[12:1]*-3[12:1]";
        var ignoreEx = new TouchLimits(IgnoreSharedHeadEx: true);
        foreach (bool simulate in new[] { false, true })
        {
            MuriIssue[] Outer(string body, TouchLimits? limits = null) =>
                MuriAnalysis.Run(At100(body), true, simulate, limits: limits).Issues.Where(i => i.Kind == MuriKind.外键).ToArray();
            Check(Outer(exHead) is [{ Pad: "A6", Caution: true, Actual: null }] && Outer(exHead, ignoreEx).Length == 0 &&
                Outer(exHead.Replace("6x-1", "6-1"), ignoreEx).Length == 0, "optional EX filter checks the target head");
            Check(Outer(exHead.Replace("6x-3", "6-3"), ignoreEx).Length == 1 &&
                Outer(exHead.Replace("*-8[12:1]", ""), ignoreEx).Length == 1 &&
                Outer(exHead.Replace("0.888", "0.81"), ignoreEx).Length == 1, "keep plain targets, single starts and early hits");
        }
        Check(MuriAnalysis.Run(At100(exHead.Replace("0.888", "0.81")), false, true, limits: ignoreEx).Issues
                .Any(i => i is { Kind: MuriKind.外键, Actual: not null }) &&
            MuriAnalysis.Run(Parse(shared + ",,,,,,,,8x"), true, true, limits: ignoreEx).Issues.Count(i => i.Kind == MuriKind.撞尾) == 2 &&
            MuriAnalysis.Run(Parse(shared + "/5x"), true, true, limits: ignoreEx).Issues is [{ Kind: MuriKind.叠键 }],
            "EX filter never hides dynamic hits, tail collisions or stacks");
        foreach (var (body, skipped) in new[] { ("{8}1bw5[12:1],2/8>3[12:1],1,7", "A1"),
            ("{8}8bw4[12:1],7/1<6[12:1],8,2", "A8"), ("{4}8w4[12:1],8-2[12:1]*>2[12:1]", "") })
        {
            var chart = At100(body);
            var report = MuriAnalysis.Run(chart, true, true);
            var target = chart.Notes.Single(v => v.Routes.Count is 1 or 2);
            Check(!report.Issues.Any(i => i.Kind == MuriKind.内屏) && report.Progress.Count == 3 + target.Routes.Count &&
                report.Progress.Values.All(t => t is [.., { Fraction: 1, Skipped: false }]) &&
                target.Routes.All(r => report.Progress[r][^1] is var hit && hit.Time >= r.Start && hit.Source == target.Note.Id),
                "fan hands do not clear neighbouring tails: " + body);
            Check(skipped == "" ? target.Routes.All(r => report.Progress[r].All(h => !h.Skipped)) :
                report.Progress[target.Routes.Single()].Any(h => h.Skipped && h.Pad == skipped), "keep valid skips: " + body);
        }
        const string forkFan = "1w5[4:1]*-5[4:1]";
        MuriReport FanReport(string body) => MuriAnalysis.Run(Parse(body), true, true);
        foreach (int start in Enumerable.Range(1, 8))
        {
            int end = Notation.Wrap(start + 4);
            foreach (var branches in new[] { $"w{end}[4:1]*-{end}[4:1]", $"-{end}[4:1]*w{end}[4:1]",
                $"w{end}[4:1]*-{Notation.Wrap(end - 1)}[4:1]*-{end}[4:1]*-{Notation.Wrap(end + 1)}[4:1]" })
            {
                var result = FanReport(start + branches);
                Check(result.Issues.Length == 0 && result.Progress.Count == 3 + branches.Count(c => c == '*') &&
                    result.Progress.Values.All(t => t is [.., { Fraction: 1, Skipped: false }]),
                    "two fan sweeps finish each shared branch: " + start + branches);
            }
        }
        Check(FanReport("1w5[4:1]/1-5[4:1]").Issues is [{ Kind: MuriKind.叠键, Pad: "A1" }],
            "shared motion never merges explicit button presses");
        Check(FanReport(forkFan + ",,,,3").Issues is [{ Kind: MuriKind.多押, Hands: 3 }] &&
            FanReport(forkFan + ",,,,,,,,5").Issues.Any(i => i.Kind == MuriKind.撞尾),
            "fan still needs two hands and keeps tail collisions");
        foreach (var extra in new[] { ">5[4:1]", "-3[4:1]", "-5[4:4]", "-5[8:1]", "-4[4:1]-1[4:1]", "-5[4:1]*>5[4:1]" })
            Check(FanReport("1w5[4:1]*" + extra).Issues.Any(i => i is { Kind: MuriKind.多押, Hands: 3 }),
                "fan cannot finish incompatible branch: " + extra);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { MuriAnalysis.Run(head, true, true, cancelled.Token); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("Five analysis rules, evidence merging, skips, fan and cancellation OK");
    }

    private static void CheckSharedBranches()
    {
        static MuriReport Replay(string body, int bpm = 150, bool scan = true)
        {
            var chart = SimaiDocument.Parse($"&inote_5=({bpm}){{16}}{body},E").Difficulties.Single();
            return MuriAnalysis.Run(new Scene(chart), scan, true);
        }
        static void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException("Shared branches: " + name);
        }

        // A long arc and its prefix have identical motion even when their
        // durations differ by a factor of ten. A separate tap fits the free hand.
        foreach (string arcs in new[] { "8>2>4<6<8>2[4:5]*>1[8:1]", "8>1[8:1]*>2>4<6<8>2[4:5]" })
            Check(Replay(arcs + ",,,,4").Issues.Length == 0, "same local direction " + arcs);

        const string paths = ">2>4<6<8>2[4:5]*>2[4:1]*>2[4:1]*>4[2:1]*>6[4:3]*>8[1:1]*>1[8:1]*>2[4:1]*>3[8:3]" +
            "*>4[2:1]*>5[8:5]*>6[4:3]*>7[8:7]*>8[1:1]*>8>1[8:9]*-2-4-6-8-2[4:5]*-2[4:1]*-2-4[2:1]" +
            "*-2-4-6[4:3]*-2-4-6-8[1:1]*-2-4-6-8-2[4:5]";
        foreach (int bpm in new[] { 120, 150, 180, 200 })
        foreach (string pattern in new[] { paths, string.Join('*', paths.Split('*').Reverse()) })
        {
            var result = Replay("8x" + pattern, bpm);
            Check(result.Issues.Length == 0 && result.Progress.Count == 21 &&
                result.Progress.Values.All(t => t is [.., { Fraction: 1, Skipped: false }]),
                $"all 21 tails survive at {bpm} BPM");
        }
        // Three distinct initial directions. The arc and chord share ordered
        // sensors, leaving a second hand for the opposite chord.
        const string triple = "8>2[4:1]*-2[4:1]*-6[4:1]";
        foreach (string body in new[] { triple, "8-6[4:1]*>2[4:1]*-2[4:1]", "8>2[4:1]>4[4:1]*-2[4:1]-4[4:1]*-6[4:1]" })
        {
            var result = Replay(body, scan: false);
            Check(result.Issues.Length == 0 && result.Progress.Count == body.Count(c => c == '[') &&
                result.Progress.Values.All(t => t is [.., { Fraction: 1 }] && t.All(h => !h.Skipped)),
                "two paths cover each segment " + body);
        }
        foreach (string body in new[] { "8>2[4:1]*-4[4:1]*-6[4:1]", "8>2[4:1]*-2[4:4]*-6[4:1]",
            "8>2[4:1]*>2[4:4]*-6[4:1]", "8>2[4:4]*-2[0.8##1.6]*-6[4:4]",
            "8>2[4:1]>4[4:1]*-2[4:1]-5[4:1]*-6[4:2]", "8-2[4:1]*-2-4[2:1]*-2-8[2:1]*-6[4:2]",
            "8-2-4[2:1]*-2-8[2:1]*-2[4:1]*-6[4:2]", triple + ",,,,4", triple + ",,,,5h[4:3]" })
            Check(Replay(body).Issues.Any(i => i is { Kind: MuriKind.多押, Hands: >= 3, Informational: false }),
                "preserve independent actions or incompatible timing " + body);
        Check(Replay(triple + "/8").Issues is [{ Kind: MuriKind.叠键 }] &&
            Replay(triple + ",,,,,,,,2").Issues.Count(i => i.Kind == MuriKind.撞尾) == 2 &&
            Replay(triple + ",,,,C").Issues is [{ Kind: MuriKind.多押, Informational: true }],
            "independent presses, both tail checks and Touch technique still apply");
    }

    private static void CheckSlideBrushes(Func<string, Scene> chart)
    {
        static MuriReport Test(Scene scene, int high, int warn) => MuriAnalysis.Run(scene, true, true,
            limits: new(SlideRiskRadius: high, SlideWarningRadius: warn));
        static MuriIssue? Early(MuriReport report) => report.Issues.SingleOrDefault(i => i.Kind == MuriKind.内屏);
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Slide contact: " + name);
        }
        var skip = chart("{8}1bp5[0.888##0.192],1q5[0.888##0.192],5-1[0.888##0.192]");
        var turn = chart("{8}4xV27[0.888##0.282],,,1>4[12:1]");
        var route = skip.Notes.Last().Routes.Single();
        foreach (var (name, high, warn) in TouchLimits.SlidePresets)
        {
            var report = Test(skip, high, warn);
            var first = Early(report);
            var second = Early(Test(turn, high, warn));
            Check(warn == 0 ? first == null : first?.Brush != null && first.Caution == (high < 29), name + " multi-source");
            Check(warn < 54 ? second == null : second?.Brush != null && second.Caution == (high < 54), name + " turn");
            Check(report.Progress[route] is [.., { Fraction: 1 }] &&
                report.Progress[route].Any(h => h.Skipped && h.Pad == "C") == (warn >= 29), name + " skip and progress");
        }
        var baseline = Early(Test(skip, 50, 60));
        Check(baseline is { Caution: false, Brush.Pads: "B5、B1" } && baseline.Explanation.Contains("418 ms") &&
            baseline.Delta == "-418 ms", "high risk identifies both brushes, keeps signed timing");
        Check(Early(Test(skip, 0, 28)) == null && Early(Test(skip, 28, 29)) is { Caution: true } &&
            Early(Test(skip, 29, 29)) is { Caution: false } && Early(Test(skip, 0, 60)) is { Caution: true },
            "inclusive custom boundaries");
        var broad = Test(turn, 60, 75);
        Check(Early(broad) is { Caution: false } hit && hit.Time == broad.Progress[turn.Notes.Last().Routes.Single()][^1].Time,
            "inner replay cannot duplicate an issue or replace outer timing");
        foreach (var direct in new[] { "{8}1>3[0.888##0.192],2,3", "{8}1>3[12:1],1>3[0.888##0.192]" })
            Check(Early(Test(chart(direct), 0, 0)) is { Caution: false, Brush: null }, "point retains " + direct);
        var wifi = chart("{8}1bw5[12:1],2/8>3[12:1],1,7");
        Check(Test(wifi, 0, 0).Progress.Values.All(t => t is [.., { Fraction: 1 }]) &&
            Early(Test(wifi, 65, 75)) == null, "two physical hands, three judgement lanes");
    }

    private static void CheckDemo(MuriIssue[] issues)
    {
        if (issues is not [
            { Kind: MuriKind.叠键 }, { Kind: MuriKind.外键 }, { Severe: true }, { Kind: MuriKind.内屏 },
            { Hands: 3 }, { ReachRisk: true }, { Kind: MuriKind.叠键 }, { Kind: MuriKind.外键 },
            { Kind: MuriKind.撞尾 }, { Kind: MuriKind.多押, Hint: not null },
            { SwipeSpeed: > 0 }, { Kind: MuriKind.多押, SwipeSpeed: null, Target.Kind: SimaiNoteKind.TouchHold },
            { Target.Kind: SimaiNoteKind.Wifi }, { Kind: MuriKind.外键 }
        ] || issues.Any(i => i.Informational != (i.Time >= 33.6) || i.Caution != (i.Time is >= 20.8 and < 33.6)))
            throw new Exception("Unexpected playability example results");
        Console.WriteLine("Bundled example: 6 risks, 4 warnings, 4 techniques and a quiet control");
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--fireworks"]) { CheckFireworks().GetAwaiter().GetResult(); return; }
        if (args is ["--slide-gaps"]) { CheckSlideGaps(); return; }
        if (args is ["--slide-geometry"]) { CheckSlideGeometry(); return; }
        if (args is ["--muri"]) { CheckAnalysis(); return; }
        if (args is ["--sound-mix"]) { CheckSoundMix(); return; }
        if (args is ["--overlays", .. var charts]) { CheckOverlays(charts).GetAwaiter().GetResult(); return; }
        if (args is ["--library"]) { CheckLibrary().GetAwaiter().GetResult(); return; }
        if (args is ["--onsets", .. var examples]) { CheckOnsets(examples).GetAwaiter().GetResult(); return; }
        if (args is ["--audio-ai", .. var aiInputs]) { CheckAudioAi(aiInputs).GetAwaiter().GetResult(); return; }
        if (args is ["--rhythm", .. var models]) { CheckRhythm(models); return; }
        if (args is ["--rhythm-sample", var ffmpeg, var sample, .. var engines])
        {
            MeasureRhythm(ffmpeg, sample, engines).GetAwaiter().GetResult();
            return;
        }
        AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
        if (args is ["--preview-gpu"]) { CheckPreviewGpu(); return; }
        if (args is ["--library-ui", .. var inputsForLibrary]) { LibraryUi(inputsForLibrary); return; }
        if (args is ["--alpha-perf", .. var paths]) { MeasureAlpha(paths); return; }
        if (args is ["--alpha-frames", var reference, var songs]) { CompareAlphaFrames(reference, songs); return; }
        if (args is ["--alpha-audit", var snapshot]) { CheckAlphaAudit(snapshot); return; }
        if (args is ["--alpha-community", .. var inputs]) { CheckCommunity(inputs); return; }
        if (args is ["--alpha"]) { CheckAlpha(); return; }
        bool coldPerf = args is ["--cold-perf"];
        bool mediaPerf = args is ["--open-perf"];
        bool editorPerf = mediaPerf || coldPerf || args is ["--alpha-editor-perf" or "--alpha-playback-perf" or "--interaction-perf", _];
        bool alphaUi = args is ["--alpha-ui"] || editorPerf;
        SimaiDocument demo = null!;
        if (!alphaUi && !args.Contains("--hover-ui") && !args.Contains("--touch-hold-ui") && !args.Contains("--overlays-ui") && !args.Contains("--rhythm-ui") && !args.Contains("--export-ui") && !args.Contains("--shortcuts") && !args.Contains("--close-ui") && !args.Contains("--updates-ui") && !args.Contains("--onsets-ui") && !args.Contains("--shape-ui") && !args.Contains("--simai-ui"))
        {
            CheckAnalysis();
            CheckFrameRanges();
            demo = SimaiDocument.FromBytes(File.ReadAllBytes(
                Path.Combine(Path.GetDirectoryName(LocalMedia.PracticeChart)!, "无理谱", "maidata.txt")));
            CheckDemo(MuriAnalysis.Run(new Scene(demo.Difficulties.Single()), true, true, limits: new StudioSettings().Reach).Issues);
        }
        if (args is ["--bench-frames", var chartPath])
        {
            BenchmarkFrames(chartPath);
            return;
        }
        if (args is ["--analysis", .. var sources])
        {
            foreach (var source in sources)
            {
                var doc = SimaiDocument.FromBytes(File.ReadAllBytes(source), (id, ex) => Console.WriteLine($"Draft {id}: {ex.Message}"));
                foreach (var chart in doc.Difficulties.Where(x => x.Notes.Count > 0))
                {
                    var scene = new Scene(chart);
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    var result = MuriAnalysis.Run(scene, true, true);
                    Console.WriteLine($"{Path.GetFileName(Path.GetDirectoryName(source))} {chart.Id}   {chart.Notes.Count} notes   {timer.Elapsed.TotalMilliseconds:F1} ms   {result.Issues.Length} results   info {result.Issues.Count(i => i.Informational)} · yellow {result.Issues.Count(i => i.Caution)} · red {result.Issues.Count(i => !i.Caution && !i.Informational)}");
                    foreach (var issue in result.Issues.Take(15))
                        Console.WriteLine($"  {issue.Time:F4} {issue.Kind} {issue.Pad} {issue.Hands} hands {issue.Detail} {issue.Delta} {issue.Evidence} {issue.HandHint}");
                }
            }
            return;
        }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(editorPerf ? 120 : alphaUi ? 30 : 150));
        Environment.ExitCode = 1;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Directory.CreateDirectory("artifacts/ui-check");
                Environment.SetEnvironmentVariable("MAIFORGE_SETTINGS", Path.GetFullPath("artifacts/ui-check/settings-" + Guid.NewGuid().ToString("N")));
                if (args is ["--onsets-ui", _, _, _, var aiPython, _, _])
                    Environment.SetEnvironmentVariable("MAIFORGE_AI_PYTHON", Path.GetFullPath(aiPython));
                bool setup = args.Contains("--setup");
                if (!setup)
                {
                    new StudioSettings(SetupComplete: true).Save();
                    var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaiForge", "tools", "ffmpeg.exe");
                    if (Environment.GetEnvironmentVariable("MAIFORGE_FFMPEG") == null && File.Exists(installed))
                        Environment.SetEnvironmentVariable("MAIFORGE_FFMPEG", installed);
                }
                PickerOptions? lastRequest = null;
                string? nextPath = null;
                Task<string?> SelectPath(PickerOptions options)
                {
                    lastRequest = options;
                    var path = nextPath;
                    nextPath = null;
                    return Task.FromResult(path);
                }
                var downloads = new TestDownload(args.SkipWhile(s => s != "--setup").Skip(1).FirstOrDefault());
                using var client = new HttpClient(downloads);
                var releases = args.Contains("--updates-ui") ? new ReleaseFixture() : null;
                using var updateClient = releases == null ? null : new HttpClient(releases);
                var updates = updateClient == null ? null : new AppUpdates(updateClient);
                var w = new MainWindow(SelectPath, setup ? new ComponentInstaller(client, ComponentPackage.Current) : null,
                    setup ? _ => null : null, updates)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(-11000, -11000),
                    ShowInTaskbar = false, ShowActivated = false
                };
                w.Show();
                if (coldPerf)
                {
                    var shown = DateTime.Now;
                    using var process = System.Diagnostics.Process.GetCurrentProcess();
                    Console.WriteLine($"startup={(shown - process.StartTime).TotalMilliseconds:F1}ms workingSet={process.WorkingSet64 / 1048576.0:F1}MiB");
                }
                double scale = alphaUi ? 1 : w.RenderScaling;
                w.Width = 1920 / scale; w.Height = 1080 / scale;
                Console.WriteLine("DPI " + scale);
                await Task.Delay(550);
                string dir = Path.GetFullPath("artifacts/ui-check");
                string Output(string name) => Path.Combine(dir, name);
                void Snapshot(string name, double factor = 1)
                {
                    var rect = w.Bounds;
                    using var bmp = new RenderTargetBitmap(new PixelSize((int)Math.Round(rect.Width * factor), (int)Math.Round(rect.Height * factor)), new Vector(96 * factor, 96 * factor));
                    bmp.Render(w); bmp.Save(Output(name + ".png"), new PngBitmapEncoderOptions());
                    Console.WriteLine("snapshot " + name + " " + rect);
                }
                var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                object? Call(string m, params object?[] args) => w.GetType().GetMethod(m, flags)!.Invoke(w, args);
                if (!setup)
                {
                    // Editor checks use the practice chart as an explicit fixture.
                    await (Task)Call("Practice")!;
                    w.UpdateLayout();
                }
                T Get<T>(string name) => (T)w.GetType().GetField(name, flags)!.GetValue(w)!;
                T Find<T>(string name) where T : Control => w.FindControl<T>(name)!;
                var field = Find<Control>("Field"); var timeline = Find<Control>("Timeline"); var code = Find<AvaloniaEdit.TextEditor>("Code");
                var status = Find<TextBlock>("Status");
                if (w.Title?.EndsWith(" · MaiForge", StringComparison.Ordinal) != true ||
                    w.Icon == null || Find<Image>("BrandMark").Source == null)
                    throw new Exception("Missing application title, icon or toolbar mark");
                Console.WriteLine("field " + field.Bounds + " axis " + timeline.Bounds + " status " + status.Text);
                if (args.Contains("--hover-ui"))
                {
                    await CheckPlacementHover(w, name => Snapshot(name, scale));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--touch-hold-ui"))
                {
                    Call("SetTool", Tool.TouchHold);
                    await Task.Delay(100);
                    if (Get<List<ToggleButton>>("_buttons")[(int)Tool.TouchHold].Content is not StudioCanvas ||
                        Find<Viewbox>("ActiveToolIcon").Child is not StudioCanvas) throw new Exception("Touch Hold tool skin");
                    Snapshot("touch-hold-tool", scale);
                    var sheet = Find<Grid>("ModalLayer");
                    foreach (bool enable in new[] { true, false })
                    {
                        var edit = (Task)Call("ShowPreferences", 7)!;
                        await Task.Delay(120);
                        var check = sheet.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Tag as string == "reverse-touch-hold");
                        if (check.IsChecked != !enable) throw new Exception("Touch Hold default or restore");
                        if (enable) check.IsChecked = true;
                        else sheet.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings-reset-page")
                            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        if (!enable) Snapshot("touch-hold-settings", scale);
                        Get<Action>("_acceptSheet")();
                        await edit;
                        if (StudioSettings.Load().ReverseTouchHold != enable || Get<Display>("_display").ReverseTouchHold != enable)
                            throw new Exception("Touch Hold setting mismatch");
                    }
                    Console.WriteLine("Touch Hold settings, reset and tool skin OK");
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--overlays-ui"))
                {
                    await CheckOverlayUi(w, name => Snapshot(name, scale));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--simai-ui"))
                {
                    await CheckSimaiUi(w, name => Snapshot(name,scale), args.Skip(1));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--shape-ui"))
                {
                    await CheckShapePreview(w, name => Snapshot(name,scale));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--onsets-ui"))
                {
                    await CheckOnsetUi(w, Snapshot, scale, args.Skip(1).ToArray(), path => nextPath = path);
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (releases != null)
                {
                    await CheckAppUpdates(w, releases, updates!, path => nextPath = path, name => Snapshot(name, scale), args.ElementAtOrDefault(1));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--close-ui"))
                {
                    await CheckClose(w, path => nextPath = path, () => lastRequest);
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--shortcuts"))
                {
                    await CheckShortcuts(w, Snapshot, scale);
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (editorPerf)
                {
                    if (coldPerf || mediaPerf || args[0] == "--interaction-perf")
                        await MeasureInteractions(w, args.ElementAtOrDefault(1), path => nextPath = path, mediaPerf);
                    else await MeasureAlphaEditor(w, args[1], args[0] == "--alpha-playback-perf");
                    w.Close(); Environment.ExitCode = 0; return;
                }
                if (alphaUi)
                {
                    await CheckPreparedEdits(w);
                    const string basic = "&title=Simai\n&inote_5=(120){4}1,2,3,E";
                    const string sample = "&title=MajdataAlpha\n&inote_5=(120){4}1,2h[4:1],<COLOR*AA22FF>1d,2m,1Q8K5[8:1],1~[5-7[8:1]]," +
                        "<TEXT*(\"Test\",2)><ROTATE*(True,45,4:1)>XC[4:1]/1,<INVERT*(True,1)>2,E";
                    var alphaDoc = SimaiDocument.Parse(sample, majdataAlpha:true);
                    var alphaChart = alphaDoc.Difficulties.Single();
                    var rail = Get<StackPanel>("_alphaRail");
                    var rows = Get<List<int>>("_rows");
                    void CheckLanes(bool alpha)
                    {
                        if (Find<Button>("AlphaTools").IsVisible != alpha || rail.IsVisible != alpha ||
                            Find<StackPanel>("AlphaStreams").IsVisible != alpha ||
                            Find<StackPanel>("AlphaLaneJumps").IsVisible != alpha ||
                            Find<TextBlock>("SimaiHeading").Text != (alpha ? "AlphaSimai" : "Simai") ||
                            Enumerable.Range(16, 9).Any(i => rows.Contains(i) != alpha))
                            throw new Exception("Wrong mode, lanes = " + string.Join(",", rows));
                        if (!alpha) return;
                        foreach (var button in rail.Children)
                        {
                            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), w);
                            if (point == null || button.Bounds.Width == 0 || w.InputHitTest(point.Value) is not Visual target ||
                                (target != button && !target.GetVisualAncestors().Contains(button)))
                                throw new Exception($"Hidden Alpha tool {button.Tag} at {point} / rail {rail.Bounds}");
                        }
                    }
                    CheckLanes(false);
                    Call("ResetLayoutNow");
                    await Task.Delay(100);
                    var segmented = SimaiDocument.Parse("&inote_5=(150){4}6>6[4:1]V42[4:1]*-1[4:1]-3[4:1],E");
                    Call("ResetSong",new SimaiDocumentEditor(segmented),null,"Simai",null,null);
                    Call("SelectNotes",new[]{segmented.Difficulties[0].Notes.Single()}, true);
                    await Task.Delay(100);
                    var pathPanel = Find<StackPanel>("Inspector");
                    var parts = pathPanel.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is string s && s.StartsWith("Slide.Part.")).ToArray();
                    if (parts.Length != 4) throw new Exception("Expected four compact segment rows");
                    parts[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(90);
                    Snapshot("slide-segments",scale);
                    await CheckInspectorScroll(w);
                    Console.WriteLine("Slide pathPanel " + pathPanel.Bounds + " visible " + Find<ScrollViewer>("InspectorScroll").Viewport);
                    TextBox TimeBox() => pathPanel.GetVisualDescendants().OfType<TextBox>().Last(b => b.Tag as string == "Time.Value");
                    Button TimeUnit() => pathPanel.GetVisualDescendants().OfType<Button>().Last(b => b.Tag as string == "Time.Unit");
                    void EnterTime(string text)
                    {
                        var box = TimeBox();
                        box.Text = text;
                        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                    }
                    var ratioDoc = SimaiDocument.Parse("&inote_5=(150){4}1-5[0.2##180#16:3],2h[8:5],Ch[4:1],E");
                    var ratioEditor = new SimaiDocumentEditor(ratioDoc);
                    Call("ResetSong",ratioEditor,null,"Simai",null,null);
                    foreach (var (note, expected) in ratioDoc.Difficulties.Single().Notes.Zip(new[] { "16:3","1","1" }))
                    {
                        Call("SelectNotes",new[]{note},true);
                        w.UpdateLayout();
                        if (TimeBox().Text != expected || (note.Token[0] == '2' && TimeUnit().Content as string != "s"))
                            throw new Exception("Time unit mismatch for " + note.Token + ": " + TimeBox().Text);
                    }
                    Call("SelectNotes",new[]{ratioDoc.Difficulties.Single().Notes.First()},true);
                    w.UpdateLayout();
                    foreach (var expected in new[] { "0.75","0.25","16:3" })
                    {
                        Click(TimeUnit());
                        if (TimeBox().Text != expected || ratioEditor.Document.Text != ratioDoc.Text)
                            throw new Exception("Unit change rounded or edited the chart: " + TimeBox().Text);
                    }
                    EnterTime("997:37");
                    if (ratioEditor.Document.Text != ratioDoc.Text.Replace("16:3","997:37"))
                        throw new Exception("Ratio edit lost precision or context: " + ratioEditor.Document.Text);
                    Console.WriteLine("Time units and exact ratio edit OK");
                    Call("ResetSong",new SimaiDocumentEditor(alphaDoc),null,"Alpha",null,null);
                    await Task.Delay(200);
                    foreach (var note in alphaChart.Notes)
                    {
                        if (note.Decoration == null) throw new Exception("No property data for " + note.Token);
                        Call("SelectNotes", new[]{note}, true);
                        if (!Find<Control>("Properties").IsVisible) throw new Exception("No inspector for " + note.Token);
                    }
                    Call("SelectNotes",new[]{alphaChart.Notes.Single(n => n.Token.Contains("Q8K"))}, true);
                    await Task.Delay(130);
                    Snapshot("alpha-note",scale);
                    if (TimeBox().Text != "8:1") throw new Exception("Expected fractional SlideCode duration");
                    Button Extras() => pathPanel.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "Slide.Extras");
                    Click(Extras());
                    await Task.Delay(70);
                    if (!pathPanel.GetVisualDescendants().OfType<Button>().Any(b => b.Tag as string == "Slide.Part.0"))
                        throw new Exception("Slide segments disappeared below expanded Alpha properties");
                    await CheckInspectorScroll(w);
                    Click(Extras());
                    CheckLanes(true);
                    var scroll = Find<RangeBase>("LaneScroll");
                    foreach (string control in new[] { "JumpCues", "JumpNotes" })
                    {
                        var button = Find<Button>(control);
                        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), w);
                        if (point == null || w.InputHitTest(point.Value) is not Visual target ||
                            target != button && !target.GetVisualAncestors().Contains(button))
                            throw new Exception("Hidden lane jump " + control);
                        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        if ((scroll.Value > 0) != (control == "JumpCues" && scroll.Maximum > 0))
                            throw new Exception("Lane jump " + control);
                    }
                    var handles = (Array)Call("ActiveCodeHandles")!;
                    if (handles.Length != 1) throw new Exception("Expected one Q8 orbit handle");
                    Call("CommitCodeHandle", handles.GetValue(0), new SkiaSharp.SKPoint(0, 0));
                    var edited = Get<SimaiDocumentEditor>("_editor");
                    if (edited.Document.Text != sample.Replace("1Q8K5", "1Q0K5"))
                        throw new Exception("Moving orbit changed an unrelated token: " + edited.Document.Text);
                    Call("History", false);
                    if (edited.Document.Text != sample) throw new Exception("SlideCode node undo");
                    Call("ResetSong",new SimaiDocumentEditor(alphaDoc),null,"Alpha",null,null);
                    foreach (var item in alphaChart.Events.Where(e => !e.Name.StartsWith('@')).OrderBy(e => e.Name == "ROTATE"))
                        Call("SelectEvent",item);
                    var cameraY = (float)Call("Y", rows.IndexOf(20) + 1)!;
                    if (cameraY < (float)w.GetType().GetProperty("Top", flags)!.GetValue(w)! || cameraY > timeline.Bounds.Height)
                        throw new Exception("Selected camera track not visible");
                    await Task.Delay(130);
                    Snapshot("alpha-event",scale);
                    if (string.IsNullOrEmpty(code.SelectedText) || !code.SelectedText.Contains("ROTATE"))
                        throw new Exception("Event selection did not follow the timeline: " + code.SelectedText);
                    var timed = Find<StackPanel>("Inspector").GetVisualDescendants().OfType<Button>()
                        .Single(b => b.Tag as string == "AlphaMode.Instant");
                    timed.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    if (!Get<SimaiDocumentEditor>("_editor").Document.Text.Contains("<ROTATE*(Instant,45,4:1)>"))
                        throw new Exception("Timed mode dropped event parameters");
                    Call("History", false);
                    if (Get<SimaiDocumentEditor>("_editor").Document.Text != sample)
                        throw new Exception("Event mode undo");

                    var noiseDoc = SimaiDocument.Parse("&inote_5=(120){4}XE1[4:1]/XC[4:1]/XD1[#0.09]/1,2,E",majdataAlpha:true);
                    var noiseEditor = new SimaiDocumentEditor(noiseDoc);
                    Call("ResetSong",noiseEditor,null,"Noise",null,null);
                    var noiseList = noiseDoc.Difficulties.Single().Events.ToArray();
                    Call("SelectCues",noiseList,Array.Empty<MaiForge.Simai.Alpha.AlphaMediaClip>());
                    await Task.Delay(80);
                    Snapshot("alpha-noise",scale);
                    CheckNoisePositions(w);
                    Call("Copy",false);
                    Call("Seek",.5,false);
                    Call("Paste");
                    if (noiseEditor.Document.Difficulties[0].Events.Count != 6) throw new Exception("Noise group paste");
                    Call("History",false);
                    if (noiseEditor.Document.Text != noiseDoc.Text) throw new Exception("Noise group undo");
                    var project = Directory.CreateTempSubdirectory("MaiForge-Clips-");
                    try
                    {
                        File.WriteAllText(Path.Combine(project.FullName,"maidata.txt"),sample);
                        File.Copy(Output("alpha-note.png"),Path.Combine(project.FullName,"still.png"));
                        File.WriteAllText(Path.Combine(project.FullName,AlphaAssets.Timeline),
                            """{"Clips":[{"Track":0,"TrackIndex":1,"SourcePath":"still.png","IsStillImage":true,"Duration":3}]}""");
                        var clipSession = await MaiForgeProjectSession.OpenAsync(project.FullName);
                        Call("ResetSong", clipSession.Editor,clipSession,"Alpha clips",null,null);
                        await Get<Task>("_alphaMediaReady");
                        if (!rows.Contains(26)) throw new Exception("Missing V2");
                        var clip = clipSession.Editor.Sheet!.Clips.Single();
                        Call("SelectClip",clip);
                        Call("CommitClip",clip,clip with { TimelineStart = .5, FadeIn = .3, Opacity = .7 });
                        await Get<Task>("_alphaMediaReady");
                        await Task.Delay(100);
                        Snapshot("alpha-clip",scale);
                        if (Get<Artwork>("_art").Media?.Plan.Clips.Single().TimelineStart != .5) throw new Exception("Media preview lost edit");
                        Call("History",false);
                        if (clipSession.Editor.Sheet.Clips.Single().TimelineStart != 0) throw new Exception("Media undo");
                        Call("History",true);
                        await Get<Task>("_alphaMediaReady");
                        if (clipSession.Editor.Sheet.Clips.Single().TimelineStart != .5) throw new Exception("Media redo");
                        await clipSession.SaveAsync();
                    }
                    finally { project.Delete(true); }
                    var overlay = new SimaiDocumentEditor(SimaiDocument.Parse(basic, majdataAlpha: true));
                    Call("ResetSong", overlay, null, "Alpha", null, null);
                    Find<Button>("AddStream").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    var chooser = Find<Button>("WriteStream");
                    if (chooser.Content?.ToString()?.Contains("@01") != true || overlay.Document.Difficulties.Single().Layers.Count != 1)
                        throw new Exception("New stream was not activated: " + overlay.Document.Text);
                    Call("Place", Enum.Parse(AppType("Tool"), "Tap"), default(MaiForge.Core.Beat), 5, "C",
                        MaiForge.Simai.NoteFlags.None, 1, null, false, null, 0);
                    var layered = overlay.Document.Difficulties.Single();
                    if (layered.Notes.Single(n => n.Token == "5").Stream != 1 || layered.Notes.Count(n => n.Stream == 0) != 3)
                        throw new Exception("Regular placement leaked to main: " + overlay.Document.Text);
                    Call("Seek", .75, true);
                    await Task.Delay(70);
                    Snapshot("alpha-stream-cursor",scale);
                    Call("SetWriteStream",0);
                    if (Get<int>("_alphaStream") != 0) throw new Exception("Stream chooser");
                    var manyStreams = SimaiDocument.Parse("&inote_5=(120){4}XC[4:1]/1," +
                        string.Concat(Enumerable.Repeat("@*{4}2,*@,", 64)) + "E", majdataAlpha:true);
                    Call("ResetSong", new SimaiDocumentEditor(manyStreams), null, "Streams", null, null);
                    await CheckStreamPicker(chooser, () => Get<Flyout>("_streamPicker"), () => Get<int>("_alphaStream"));
                    Call("SelectEvent", manyStreams.Difficulties[0].Events.First(e => e.Name == "NOISE"));
                    await Task.Delay(70);
                    Click(pathPanel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "＋ 位置"));
                    var zones = pathPanel.GetVisualDescendants().OfType<Button>().ToArray();
                    if (!zones.Single(b => b.Content as string == "E1").IsEnabled || zones.Single(b => b.Content as string == "C").IsEnabled)
                        throw new Exception("Noise positions retained a previous chart's occupancy");
                    Click(pathPanel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "主流  ▾"));
                    await Task.Delay(80);
                    var transfer = Get<Flyout>("_streamPicker");
                    var future = ((StackPanel)transfer.Content!).GetVisualDescendants().OfType<Button>().Single(b => b.Tag is 1);
                    if (future.IsEnabled) throw new Exception("Moving an event before the target stream starts was allowed");
                    transfer.Hide();

                    const string streams = "&inote_5=(120){4}@*{4}1,*@,@*{4}2,*@,@*{4}3,*@,E";
                    var numbered = new SimaiDocumentEditor(SimaiDocument.Parse(streams, majdataAlpha:true));
                    Call("ResetSong", numbered, null, "Streams", null, null);
                    Call("SetWriteStream",2);
                    void RemoveStream(string source)
                    {
                        numbered.Apply(SimaiDocument.Parse(streams.Replace(source, ""), majdataAlpha:true), [], "Remove stream");
                        Call("Reload", false, true, null, null, null);
                    }
                    RemoveStream("@*{4}1,*@");
                    if (Get<int>("_alphaStream") != 1) throw new Exception("Stream renumbering lost the selected target");
                    Call("History",false);
                    if (Get<int>("_alphaStream") != 2) throw new Exception("Undo lost stream identity");
                    RemoveStream("@*{4}2,*@");
                    if (Get<int>("_alphaStream") != 0) throw new Exception("Deleted stream redirected writes to its neighbour");
                    var scopeDoc = SimaiDocument.Parse("&inote_5=(120){4}@*{4}<COLOR*FF5599>A1,3,*@@*{4}A2,4,*@A3,@*{4}5,*@6,E",majdataAlpha:true);
                    var scopeChart = scopeDoc.Difficulties.Single();
                    var scopeEditor = new SimaiDocumentEditor(scopeDoc);
                    Call("ResetSong",scopeEditor,null,"Layers",null,null);
                    Call("SetLayerScope",new int[]{2});
                    Call("SelectAll");
                    if (scopeEditor.Selected.Count != 2 || Get<int>("_alphaStream") != 2 ||
                        scopeChart.Notes.Any(n => (bool)Call("Hidden",n)! != (n.Stream != 2)))
                        throw new Exception("Isolated notes and write layer disagree");
                    var provider = code.TextArea.ReadOnlySectionProvider;
                    int LayerOffset(int id) => scopeChart.Layer(id).BodySpan.Start - scopeChart.BodySpan.Start + 2;
                    if (!provider.CanInsert(LayerOffset(2)) || provider.CanInsert(LayerOffset(1)) ||
                        provider.CanInsert(0)) throw new Exception("Filtered text edit escaped scope");
                    Call("SetLayerScope",new int[]{1,3});
                    if (Get<int>("_alphaStream") != 1 || scopeEditor.Selected.Count != 0) throw new Exception("Multi-layer target or selection");
                    Call("SelectAll");
                    if (scopeEditor.Selected.Count != 3) throw new Exception("Multi-layer selection");
                    Call("SetLayerScope",(object?)null);
                    if (Get<int>("_alphaStream") != 0 || !code.TextArea.ReadOnlySectionProvider.CanInsert(0) || scopeEditor.Document != scopeDoc)
                        throw new Exception("Clearing the scope edited the chart or left a stale write layer");
                    Call("Seek",1.25d,true);
                    Click(Find<Button>("LayerFilter"));
                    await Task.Delay(100);
                    var layersPopup = Get<Flyout>("_layerMenu");
                    var layerPanel = (StackPanel)layersPopup.Content!;
                    var checks = layerPanel.GetVisualDescendants().OfType<CheckBox>().ToArray();
                    var allLayers = checks.Single(b => b.Tag is "Layer.All");
                    if (allLayers.IsChecked != true) throw new Exception("Scope default");
                    Click(allLayers);
                    if (checks.Any(b=>b.IsChecked != false) || chooser.IsEnabled || !layersPopup.IsOpen)
                        throw new Exception("Clear all did not apply immediately");
                    var secondLayer = checks.Single(b=>b.Tag is 2);
                    secondLayer.IsChecked = true;
                    Click(secondLayer);
                    if (allLayers.IsChecked != null || !chooser.IsEnabled || Get<int>("_alphaStream") != 2 ||
                        Math.Abs(Get<double>("_seconds")-1.25) > .00001)
                        throw new Exception("Partial selection did not apply immediately or changed playhead");
                    foreach (var check in checks.Where(b=>b.Tag is int id && id != 2))
                    {
                        check.IsChecked = true;
                        Click(check);
                    }
                    if (allLayers.IsChecked != true || Get<int>("_alphaStream") != 0)
                        throw new Exception("Checking the last layer did not return to all");
                    Click(allLayers);
                    Click(allLayers);
                    if (checks.Any(b=>b.IsChecked != true) || Get<int>("_alphaStream") != 0)
                        throw new Exception("Select all was not synchronized");
                    var layerButtons = layerPanel.GetVisualDescendants().OfType<Button>();
                    Click(layerButtons.Single(b => b.Tag as string == "Layer.3"));
                    if (Get<int>("_alphaStream") != 3 || Math.Abs(Get<double>("_seconds")-.5) > .00001)
                        throw new Exception("Layer menu did not isolate and seek to the clicked row");
                    Call("Place",Enum.Parse(AppType("Tool"),"Tap"),new MaiForge.Core.Beat(1,1),8,"C",MaiForge.Simai.NoteFlags.None,1,null,false,null,0);
                    if (!scopeEditor.Document.Difficulties.Single().Notes.Any(n=>n.Token=="8" && n.Stream==3))
                        throw new Exception("Filtered placement missed target");
                    Call("History",false);
                    if (scopeEditor.Document.Text != scopeDoc.Text || Get<int>("_alphaStream") != 3)
                        throw new Exception("Filtered placement undo");
                    Console.WriteLine("Layer picker, visual and text isolation, multiselect, clear, placement and undo OK");
                    // A stream can contain only frame-wide cues. Source ownership still
                    // determines which commands its timeline and text editor can change.
                    var effectsDoc = SimaiDocument.Parse("&inote_5=(120){4}<INVERT*(True,1)>1," +
                        "@*{4}<TRAIL*(True,0.3,4:1)><RIPPLE*(8:1,0,8:1,0.2)>,<ZOOM*(0,0,4:1,0.1)><JLINE*(FFBE48,4:1)>,,*@" +
                        "@*{4}<TEXT*(\"Caption\",2)><AUDIO*(False)>,,*@,E", majdataAlpha:true);
                    var effectsEditor = new SimaiDocumentEditor(effectsDoc);
                    Call("ResetSong", effectsEditor, null, "Layer effects", null, null);
                    var effectsChart = effectsDoc.Difficulties.Single();
                    void CheckCueScope(params int[] layers)
                    {
                        var expected = effectsChart.Events.Where(e => layers.Contains(e.Stream) && !e.Name.StartsWith('@')).ToArray();
                        var actual = Get<Dictionary<AlphaEvent,int>>("_cueRow");
                        if (!actual.Keys.ToHashSet().SetEquals(expected) || actual.Values.Any(row => row < 1 || row > rows.Count))
                            throw new Exception("Cue tracks disagree with selected streams");
                        foreach (var cue in effectsChart.Events)
                            if (code.TextArea.ReadOnlySectionProvider.CanInsert(cue.Span.Start - effectsChart.BodySpan.Start + 1) !=
                                expected.Contains(cue)) throw new Exception("Wrong write scope for " + cue.Name);
                    }
                    Call("SoloLayer", 1);
                    CheckCueScope(1);
                    Call("GroupTracks", true);
                    CheckCueScope(1);
                    Call("ToggleTrack", 22);
                    CheckCueScope(1);
                    if (rows.Count(r => r == 22) != 3) throw new Exception("Missing filter subtracks");
                    Call("ToggleTrack", 22);
                    Call("GroupTracks", false);
                    Call("InsertAlphaCommand", "<INVERT*(True,1)>", new Beat(2,1), null);
                    if (effectsEditor.Document.Difficulties.Single().Events.Count(e => e.Name == "INVERT" && e.Stream == 1) != 1)
                        throw new Exception("Filtered insertion missed its source stream");
                    Call("History", false);
                    if (effectsEditor.Document.Text != effectsDoc.Text) throw new Exception("Filtered cue undo");
                    Call("SelectEvent", effectsEditor.Document.Difficulties.Single().Events.Single(e => e.Name == "RIPPLE"));
                    Call("ChangeCueGroup", .5d);
                    if (effectsEditor.Document.Difficulties.Single().Events.Single(e => e.Name == "RIPPLE") is not { Stream: 1, Seconds: 1m })
                        throw new Exception("Filtered move missed its source stream");
                    Call("History", false);
                    Call("SetLayerScope", new int[]{1,2});
                    CheckCueScope(1,2);
                    Call("SetLayerScope", new int[]{0});
                    CheckCueScope(0);
                    Call("SetLayerScope", Array.Empty<int>());
                    CheckCueScope();
                    Call("SetLayerScope", (object?)null);
                    if (Get<Dictionary<AlphaEvent,int>>("_cueRow").Count != 7) throw new Exception("Filter scope mutated cached cues");
                    Console.WriteLine("Frame-wide cue tracks, source isolation, insertion and undo OK");
                    var largeLayers = new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(120){4}1,2,3,4,E\n||"+new string('a',80000),majdataAlpha:true));
                    Call("ResetSong",largeLayers,null,"New layer",null,null);
                    Call("Seek",.5d,true);
                    Click(Find<Button>("AddStream"));
                    await Get<Task>("_cueReady");
                    if (Get<int>("_alphaStream") != 1 || Get<SortedSet<int>?>("_layers")?.Single() != 1 ||
                        Math.Abs(Get<double>("_seconds")-.5) > .00001)
                        throw new Exception("Async overlay did not retain cursor and isolate the created layer");
                    var ranges = SimaiDocument.Parse("&inote_5=(120){4}<COLOR*tap=FF96BE><ALPHA*hold=0.45>1,2,<COLOR*tap=7BDAC6>3,4,<COLOR*tap=NULL>5,6,7,8,,,,,E",majdataAlpha:true);
                    var rangeEditor = new SimaiDocumentEditor(ranges);
                    Call("ResetSong",rangeEditor,null,"Ranges",null,null);
                    SimaiDifficulty RangeChart() => rangeEditor.Document.Difficulties.Single();
                    AlphaEvent RangeHead() => RangeChart().Events.Single(e=>e.Value=="tap=7BDAC6");
                    AlphaEvent RangeTail() => RangeChart().Events.Single(e=>e.Value=="tap=NULL");
                    Call("ToggleTrack",19);
                    Call("SelectEvent",RangeHead());
                    // Keep the playhead clear of the shared boundary in the visual check.
                    Call("Seek",2.5d,false);
                    await Task.Delay(110);
                    if (Get<HashSet<string>>("_affected").Count != 2 || rangeEditor.Selected.Count != 0 || rows.Count(r=>r==19)<3)
                        throw new Exception("Range affected notes or expanded style lanes");
                    Snapshot("alpha-ranges",scale);
                    Button LinkedButton(string prefix) => pathPanel.GetVisualDescendants().OfType<Button>()
                        .First(b => b.Tag is string tag && tag.StartsWith(prefix));
                    Click(LinkedButton("Affected."));
                    await Task.Delay(50);
                    if (rangeEditor.Selected.Count != 1) throw new Exception("Effect to note");
                    Click(LinkedButton("Source."));
                    if (Get<AlphaEvent>("_alphaSelection") != RangeHead()) throw new Exception("Note to effect");
                    Call("CopyCueGroup");
                    Call("Seek",1.5d,true);
                    try
                    {
                        Call("PasteCueGroup");
                        throw new Exception("Overlapping range accepted");
                    }
                    catch (TargetInvocationException conflict) when (conflict.InnerException is ArgumentException) { }
                    if (rangeEditor.Document != ranges) throw new Exception("Conflicting paste modified the chart");
                    Call("Seek",4d,true);
                    Call("PasteCueGroup");
                    if (RangeChart().Events.Count(e=>e.Value=="tap=NULL") != 2 ||
                        !RangeChart().Events.Any(e=>e.Value=="tap=NULL" && e.Seconds==5m)) throw new Exception("Paste omitted paired reset");
                    Call("History",false);
                    Call("SelectEvent",RangeHead());
                    Call("ChangeCueGroup",.5d);
                    if (RangeHead().Seconds!=1.5m || RangeTail().Seconds!=2.5m) throw new Exception("Move omitted paired reset");
                    Call("ResizeCue",RangeHead(),1,3d);
                    if (RangeHead().Seconds!=1.5m || RangeTail().Seconds!=3m) throw new Exception("Range resize");
                    Call("SelectEvent",RangeTail());
                    Call("DeleteNotes");
                    if (RangeChart().Events.Any(e=>e.Value is "tap=NULL" or "tap=7BDAC6")) throw new Exception("Delete left an orphan command");
                    Call("History",false);
                    if (RangeHead().Seconds!=1.5m || RangeTail().Seconds!=3m) throw new Exception("Paired undo");
                    Call("SelectEvent",RangeChart().Events.First(e=>e.Name=="COLOR"));
                    Call("DeleteNotes");
                    if (RangeHead().Seconds!=1.5m || RangeTail().Seconds!=3m) throw new Exception("Deleted an independent replacement");
                    Console.WriteLine("Cue links, expansion, paired paste, move, trim, delete and undo OK");
                    var carrierEditor = new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(120){4},,,,E", majdataAlpha:true));
                    Call("ResetSong",carrierEditor,null,"Carrier",null,null);
                    await CheckCarrierEditor(w,rail,carrierEditor,p => (SkiaSharp.SKPoint)Call("Local",p)!,s => Snapshot(s,scale));
                    Call("ResetSong",new SimaiDocumentEditor(SimaiDocument.Parse(basic)),null,"Simai",null,null);
                    await Task.Delay(100);
                    CheckLanes(false);
                    if (Get<object?>("_alphaSelection") != null || Get<object?>("_alphaTool") != null ||
                        Find<StackPanel>("Inspector").GetVisualDescendants().OfType<Button>().Any(b => b.Content?.ToString()?.Contains("AlphaSimai") == true))
                        throw new Exception("Alpha state leaked into standard Simai");
                    Console.WriteLine("Alpha rail and timeline, note and event inspectors, return to standard Simai OK");

                    var repairDir = Directory.CreateTempSubdirectory("MaiForge-Repair-");
                    try
                    {
                        var previous = Get<SimaiDocumentEditor>("_editor");
                        string brokenChart = Path.Combine(repairDir.FullName, "maidata.txt");
                        const string repairText = "&inote_5=(150)1,E\r\n&inote_7=(150)2h[,E\r\n";
                        await File.WriteAllTextAsync(brokenChart, repairText);
                        var invalid = Path.Combine(repairDir.FullName, "invalid.zip");
                        await File.WriteAllTextAsync(invalid, "not a zip");
                        try { await (Task)Call("ImportProject", invalid)!; throw new Exception("Accepted an invalid archive"); }
                        catch (InvalidDataException) { }
                        void Unchanged()
                        {
                            if (!Find<Control>("Layout").IsEnabled || previous != Get<SimaiDocumentEditor>("_editor"))
                                throw new Exception("A cancelled or failed open changed the editor");
                        }
                        Unchanged();
                        foreach (bool confirm in new[] { false, true })
                        {
                            nextPath = repairDir.FullName;
                            var loading = (Task)Call("OpenFolder")!;
                            for (int i = 0; i < 100 && !loading.IsCompleted && Get<Action?>("_dismiss") == null; ++i)
                                await Task.Delay(15);
                            Get<Action>(confirm ? "_acceptSheet" : "_dismiss")();
                            await loading.WaitAsync(TimeSpan.FromSeconds(3));
                            if (!confirm) Unchanged();
                        }
                        var repair = Get<MaiForgeProjectSession>("_session");
                        if (!Find<Control>("Layout").IsEnabled || repair.RootDirectory != repairDir.FullName ||
                            repair.Editor.ActiveDifficulty != "7" || code.Text != repair.TextDrafts["7"] ||
                            Get<DraftAnalysis>("_draftAnalysis").Preview != Get<Scene>("_scene").Chart ||
                            await File.ReadAllTextAsync(brokenChart) != repairText)
                            throw new Exception("Opening a repair draft lost text, preview or folder binding");
                        Call("ResetSong", previous, null, "Simai", null, null);
                        Console.WriteLine("Invalid ZIP, cancel and repair in original folder OK");
                    }
                    finally { repairDir.Delete(true); }
                    w.Close(); Environment.ExitCode = 0; return;
                }
                void CheckModeBar()
                {
                    var buttons = new[] { Find<Button>("LibraryMode"), Find<Button>("PrepareMode"), Find<Button>("EditMode"),
                        Find<Button>("ViewMode"), Find<Button>("Export") };
                    var centers = buttons.Select(b => b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), w)!.Value).ToArray();
                    // Localized labels can make the first and last buttons different widths.
                    double left = centers[0].X - buttons[0].Bounds.Width / 2;
                    double right = centers[^1].X + buttons[^1].Bounds.Width / 2;
                    if (Math.Abs((left + right) / 2 - w.Bounds.Width / 2) > 1 || !centers.Select(c => c.X).SequenceEqual(centers.Select(c => c.X).Order()) ||
                        centers.Any(p => Math.Abs(p.Y - centers[0].Y) > 1) ||
                        buttons.Where((button, i) => w.InputHitTest(centers[i]) is not Visual hit ||
                            hit != button && !hit.GetVisualAncestors().Contains(button)).Any())
                        throw new Exception("Mode bar misaligned or obscured");
                }
                Button ApplyButton() => Find<StackPanel>("Inspector").GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Classes.Contains("primary"));
                async Task CheckProjectFields(SimaiDocumentEditor live)
                {
                    string original = live.Document.Text;
                    Call("SelectTab", 2);
                    await Task.Delay(70);
                    var form = Find<StackPanel>("Inspector").GetVisualDescendants().OfType<TextBox>()
                        .Where(box => box.FindAncestorOfType<ComboBox>() == null).ToArray();
                    var songTitle = form.First();
                    var projectBpm = form.Last();
                    Assert(!ApplyButton().IsVisible && form.Length == 6, "unchanged project is quiet");
                    projectBpm.Text = "-1";
                    Assert(!ApplyButton().IsEnabled && projectBpm.Classes.Contains("invalidValue"), "invalid BPM highlighted");
                    projectBpm.Text = "126.5";
                    songTitle.Focus();
                    songTitle.Text = "练习谱 · 修订";
                    projectBpm.Focus();
                    Click(Find<Button>("Project"));
                    Assert(live.Document.Metadata.Title == "练习谱 · 修订" && projectBpm.IsFocused &&
                        ApplyButton().IsVisible && ApplyButton().IsEnabled && projectBpm.Text == "126.5" &&
                        live.Document.Difficulties[0].Tempo.BpmAt(default) != 126.5m, "blur keeps pending rhythm and focus");
                    Snapshot("project-pending", scale);
                    projectBpm.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                    Assert(live.Document.Difficulties[0].Tempo.BpmAt(default) == 126.5m && !ApplyButton().IsVisible, "apply rhythm");
                    Call("History", false);
                    Assert(live.Document.Metadata.Title == "练习谱 · 修订", "independent undo");
                    Call("History", false);
                    Assert(live.Document.Text == original, "undo metadata");
                    var copy = (Task)Call("AddDifficulty", true)!;
                    var modalPanel = Find<Panel>("ModalLayer");
                    await Task.Delay(60);
                    Assert(!modalPanel.GetVisualDescendants().OfType<ComboBox>().Any() &&
                        modalPanel.GetVisualDescendants().OfType<ToggleButton>().Count() == 20 - live.Document.Difficulties.Count,
                        "available difficulty buttons");
                    Click(modalPanel.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "取消"));
                    await copy;
                    Console.WriteLine("Project metadata, pending timing, undo and difficulty options OK");
                }
                if (args.Contains("--caption") && !OperatingSystem.IsMacOS())
                {
                    var close = Find<Button>("CloseWindow");
                    var restore = Find<Button>("MaximizeWindow");
                    var normalRadius = close.CornerRadius;
                    Click(restore);
                    await Task.Delay(220);
                    var area = w.Screens.ScreenFromWindow(w)!.WorkingArea;
                    bool Hits(Button button, Point point) => w.InputHitTest(point) is Visual hit &&
                        (hit == button || hit.GetVisualAncestors().Contains(button));
                    Assert(w.WindowState == WindowState.Maximized, "maximize window");
                    for (int x = 1; x <= 12; x++)
                        for (int y = 0; y < 12; y++)
                            Assert(Hits(close, w.PointToClient(new PixelPoint(area.Right - x, area.Y + y))),
                                $"close at screen edge (-{x}, {y})");
                    Assert(Hits(restore, restore.TranslatePoint(new Point(23, 17), w)!.Value), "restore still clickable");
                    Click(restore);
                    await Task.Delay(150);
                    Assert(w.WindowState == WindowState.Normal && close.CornerRadius == normalRadius, "restore caption");
                    Console.WriteLine("Maximized close target and restored caption OK");
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--auto-save"))
                {
                    await CheckAutoSave(w, path => nextPath = path, () => lastRequest, () => Snapshot("settings-saving", scale));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (Array.IndexOf(args, "--repair-project") is var repairIndex && repairIndex >= 0)
                {
                    var copyRoot = Directory.CreateTempSubdirectory("MaiForge-Repair-");
                    try
                    {
                        byte[] input = args.Length > repairIndex + 1 ? await File.ReadAllBytesAsync(args[repairIndex + 1])
                            : System.Text.Encoding.UTF8.GetBytes("&title=demo\r\n&inote_5=(120){4}1,E\r\n&lv_7=14\r\n&inote_7=(120){4}1h[,E");
                        var chartPath = Path.Combine(copyRoot.FullName, "maidata.txt");
                        await File.WriteAllBytesAsync(chartPath, input);
                        var dialog = Find<Panel>("ModalLayer");
                        nextPath = copyRoot.FullName;
                        var opening = (Task)Call("OpenFolder")!;
                        for (int i = 0; i < 120 && !dialog.IsVisible && !opening.IsCompleted; i++) await Task.Delay(25);
                        if (dialog.IsVisible) Get<Action>("_acceptSheet")();
                        await opening.WaitAsync(TimeSpan.FromSeconds(5));
                        Find<Control>("Layout").IsEnabled = true;
                        lastRequest = null;
                        var bound = Get<MaiForgeProjectSession>("_session");
                        Assert(bound?.RootDirectory == copyRoot.FullName && Get<string>("_id") == "7", "repair folder binding");
                        var errors = Get<DraftAnalysis>("_draftAnalysis").Errors;
                        var body = bound!.TextDrafts["7"];
                        Console.WriteLine($"UTAGE {errors.Count} issues");
                        foreach (var item in errors.Take(8))
                            Console.WriteLine($"{item.Location.Line}:{item.Location.Column} {item.Message} " +
                                new string(body.ReplaceLineEndings("\n").Split('\n')[item.Location.Line - 1].Take(120).ToArray()));
                        var before = bound.Editor.Document;
                        string BodyOf(SimaiDocument doc, string id)
                        {
                            var span = doc.Difficulties.Single(d => d.Id == id).BodySpan;
                            return doc.Text[span.Start..span.End];
                        }
                        Call("History", false);
                        Assert(bound.TextDrafts["7"] == body && !bound.IsDirty, "undo cannot expose placeholder");
                        var cancel = (Task)Call("RemoveDifficulty")!;
                        Get<Action>("_acceptSheet")();
                        await cancel;
                        Assert(bound.TextDrafts["7"] == body && !bound.IsDirty, "cancel removal");
                        var removing = (Task)Call("RemoveDifficulty")!;
                        await Task.Delay(60);
                        Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "删除"));
                        await removing;
                        Assert(bound.TextDrafts.Count == 0 && bound.Editor.Document.Difficulties.All(d => d.Id != "7"), "remove error");
                        Call("History", false);
                        Assert(bound.TextDrafts["7"] == body && Get<string>("_id") == "7" && !bound.IsDirty, "undo restores verbatim draft");
                        Call("History", true);
                        Assert(bound.TextDrafts.Count == 0 && bound.IsDirty, "redo removal");
                        Send(Key.S, KeyModifiers.Control);
                        for (int i = 0; i < 120 && Get<bool>("_busy") && !dialog.IsVisible; i++) await Task.Delay(25);
                        Assert(!dialog.IsVisible && lastRequest == null && !bound.IsDirty && File.Exists(chartPath + ".bak"),
                            "Ctrl+S saves in place without picker or sheet");
                        var after = SimaiDocument.FromBytes(await File.ReadAllBytesAsync(chartPath));
                        var backup = await File.ReadAllBytesAsync(chartPath + ".bak");
                        Assert(input.SequenceEqual(backup) &&
                            after.Difficulties.Count == before.Difficulties.Count - 1 &&
                            after.Difficulties.All(d => BodyOf(before, d.Id) == BodyOf(after, d.Id)), "backup and unchanged other charts");
                        Call("History", false);
                        Assert(bound.TextDrafts["7"] == body, "undo after save");
                        code.Text = "(120){4}3,E\n";
                        Call("FlushText");
                        Assert(await ((Task<bool>)Call("SaveProject", false)!).WaitAsync(TimeSpan.FromSeconds(4)) &&
                            !dialog.IsVisible && lastRequest == null &&
                            (await MaiForgeProjectSession.OpenAsync(copyRoot.FullName)).Editor.Document.FindNote("7:0").Token == "3",
                            "repair and save in place");
                        Console.WriteLine("Folder repair, delete, undo, redo, Ctrl+S, backup and repair in place OK");
                    }
                    finally { copyRoot.Delete(true); }
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--project-fields"))
                {
                    await CheckProjectFields(Get<SimaiDocumentEditor>("_editor"));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--workspace"))
                {
                    CheckModeBar();
                    await CheckWorkspace(w, Snapshot, scale, (control, a, b, clicks) => Gesture(control, a, b, clicks: clicks));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--rhythm-ui"))
                {
                    const string original = "&first=0\n&inote_5=(120){4}1,2,(180)3,E\n&inote_6=(130){4}1,E\n";
                    var rhythmEditor = new SimaiDocumentEditor(SimaiDocument.Parse(original));
                    Call("ResetSong", rhythmEditor, null, "Simai", Pulses(150, .235), null);
                    Call("OpenRhythm");
                    async Task Ready()
                    {
                        for (int j = 0; j < 300 && Get<CancellationTokenSource?>("_analyzingRhythm") != null; j++) await Task.Delay(50);
                        Assert(Get<CancellationTokenSource?>("_analyzingRhythm") == null, "timed out");
                        await Task.Delay(80);
                    }
                    await Ready();
                    T Tagged<T>(string tag) where T : Control => w.GetVisualDescendants().OfType<T>().Single(b => b.Tag as string == tag);
                    var first = Tagged<TextBox>("rhythm-first");
                    var bpm = Tagged<TextBox>("rhythm-bpm");
                    var submit = Tagged<Button>("rhythm-apply");
                    Assert(bpm.Text == "150" && first.Text == "0.235" && submit.IsEnabled && rhythmEditor.Document.Text == original, "suggestions only");
                    Snapshot("rhythm", scale);
                    var span = w.GetType().GetProperty("RhythmSpan", flags)!;
                    double initialSpan = (double)span.GetValue(w)!;
                    Click(Tagged<Button>("rhythm-zoom-in"));
                    Assert((double)span.GetValue(w)! == initialSpan / 2, "waveform zoom");
                    Click(Tagged<Button>("rhythm-zoom-out"));
                    Click(Tagged<Button>("rhythm-next"));
                    Click(Tagged<Button>("rhythm-next"));
                    Assert(Math.Abs(Get<double>("_outputPosition") - .635) < .00001, "next grid beat");
                    Click(Tagged<Button>("rhythm-previous"));
                    Assert(Math.Abs(Get<double>("_outputPosition") - .235) < .00001, "previous grid beat");
                    Tagged<CheckBox>("rhythm-lock").IsChecked = true;
                    first.Text = "2";
                    Click(Tagged<Button>("rhythm-analyze"));
                    await Ready();
                    Assert(bpm.Text == "150" && first.Text == "0.235", "lock BPM");
                    Click(submit);
                    var chart = rhythmEditor.Document.Difficulties;
                    Assert(rhythmEditor.Document.Metadata.FirstBeatSeconds == .235m && chart[0].Tempo.Changes.Select(t => t.Bpm).SequenceEqual([150m, 180m])
                        && chart[1].Tempo.BpmAt(default) == 130, "preserve later changes and other difficulties");
                    Call("History", false);
                    Assert(rhythmEditor.Document.Text == original, "single undo");
                    bpm.Text = "75";
                    var sheet = (Task)Call("ShowPreferences", 3)!;
                    await Task.Delay(160);
                    Snapshot("beat-models", scale);
                    Assert(!Tagged<Button>("beat-final0").IsEnabled && Get<StudioSettings>("_settings").RhythmEngine == BeatEngine.Small, "opt-in");
                    Click(Tagged<Button>("beat-signal"));
                    Click(Tagged<Button>("component-media"));
                    await Task.Delay(120);
                    Assert(Find<Grid>("ModalLayer").GetVisualDescendants().OfType<TextBlock>()
                        .Any(t => t.Text == "FFmpeg 音视频组件"), "media component details");
                    Snapshot("component-media", scale);
                    Click(Tagged<Button>("component-transition"));
                    await Task.Delay(80);
                    Assert(Find<Grid>("ModalLayer").GetVisualDescendants().OfType<Button>()
                        .Any(b => b.Content as string == "安装转场"), "transition component details");
                    Snapshot("component-transition", scale);
                    Click(Tagged<Button>("component-beats"));
                    await Task.Delay(80);
                    Assert(Avalonia.Automation.AutomationProperties.GetName(Tagged<Button>("beat-signal"))!.Contains("待应用")
                        && Get<StudioSettings>("_settings").RhythmEngine == BeatEngine.Small, "retain pending selection");
                    Get<Action>("_acceptSheet")();
                    await sheet;
                    await Ready();
                    Assert(StudioSettings.Load().RhythmEngine == BeatEngine.Signal && Tagged<TextBox>("rhythm-bpm").Text == "75"
                        && Tagged<CheckBox>("rhythm-lock").IsChecked == true, "switch engine without losing locked tempo");
                    var mix = Get<SoundMix>("_mix");
                    Assert(w.GetType().GetProperty("FinalMix", flags)!.GetValue(w) is SoundMix audition
                        && audition == (mix with { Answer = 0, Notes = 0 }), "audition volume");
                    Click(Tagged<Button>("rhythm-engine"));
                    await Task.Delay(100);
                    Click(Tagged<Button>("beat-small0"));
                    Get<Action>("_dismiss")();
                    await Task.Delay(100);
                    Assert(StudioSettings.Load().RhythmEngine == BeatEngine.Signal, "cancel leaves applied engine unchanged");
                    w.Width = 920;
                    w.Height = 580;
                    foreach (string locale in new[] { "en-US", "ja-JP" })
                    {
                        Call("ChangeLanguage", locale);
                        Call("BuildMediaPanel");
                        await Ready();
                        Snapshot("rhythm-" + locale, 1);
                        sheet = (Task)Call("ShowPreferences", 3)!;
                        await Task.Delay(100);
                        Assert(!Find<Grid>("ModalLayer").GetVisualDescendants().OfType<TextBlock>()
                            .Where(t => t.IsEffectivelyVisible).Any(t => t.TextLayout.TextLines.Any(line => line.HasCollapsed)),
                            "component labels fit " + locale);
                        Snapshot("beat-models-" + locale, 1);
                        Get<Action>("_dismiss")();
                        await sheet;
                    }
                    Click(Tagged<Button>("media-compress"));
                    await Task.Delay(80);
                    Assert(Get<int>("_mediaMode") == 2 && Find<Border>("RhythmHeader").Child == null && Find<Button>("OutputHome").IsVisible, "leave beat player");
                    Click(Tagged<Button>("media-rhythm"));
                    await Ready();
                    Assert(Tagged<TextBox>("rhythm-bpm").Text == "75", "restore tempo on tool switch");
                    Call("CloseExport");
                    Assert(!Find<Border>("MediaRail").IsVisible && Grid.GetRowSpan(Find<Grid>("Workspace")) == 1, "restore editor layout");
                    Console.WriteLine("Rhythm preview, zoom, stepping, lock, apply, undo, component preference and tool navigation OK");
                    w.Close(); Environment.ExitCode = 0; return;
                }
                if (args.Contains("--media-tools"))
                {
                    await CheckMediaTools(w, Snapshot, scale, path => nextPath = path, (a, b) => Gesture(Find<Control>("OutputTimeline"), a, b));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--video-track"))
                {
                    await CheckVideoLane(w, Snapshot, scale, path => nextPath = path, (a,b) => Gesture(timeline, a, b));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args is ["--export-ui", .. var archives])
                {
                    await CheckExportUi(w, Snapshot, scale, archives);
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--publishing"))
                {
                    await CheckPublishing(w, Snapshot, scale);
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--exports"))
                {
                    await CheckExports(w, Snapshot, scale, path => nextPath = path, (a, b) => Gesture(Find<Control>("OutputTimeline"), a, b));
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--platform"))
                {
                    await CheckPlatform();
                    field.Focus();
                    var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
                    var key = OperatingSystem.IsMacOS() ? Key.LWin : Key.LeftCtrl;
                    void ModifierEvent(Key symbol, KeyModifiers mods, bool up = false) =>
                        w.RaiseEvent(new KeyEventArgs { RoutedEvent = up ? InputElement.KeyUpEvent : InputElement.KeyDownEvent,
                            Key = symbol, KeyModifiers = mods });
                    ModifierEvent(Key.A, 0);
                    ModifierEvent(key, primary);
                    ModifierEvent(Key.LeftAlt, primary | KeyModifiers.Alt);
                    var breakLight = Find<ToggleButton>("BreakLock");
                    var exLight = Find<ToggleButton>("ExLock");
                    if (!breakLight.Classes.Contains("momentary") || !exLight.Classes.Contains("momentary") ||
                        (NoteFlags)Call("Modifiers", primary | KeyModifiers.Alt)! != (NoteFlags.Break | NoteFlags.Ex))
                        throw new Exception("Combined modifiers");
                    ModifierEvent(key, KeyModifiers.Alt, true);
                    ModifierEvent(Key.LeftAlt, 0, true);
                    if (breakLight.Classes.Contains("momentary") || exLight.Classes.Contains("momentary") ||
                        (NoteFlags)Call("Modifiers", KeyModifiers.Shift)! != NoteFlags.None)
                        throw new Exception("Sticky modifiers or Shift interference");
                    if (OperatingSystem.IsMacOS() && (!w.ExtendClientAreaToDecorationsHint ||
                        !w.IsExtendedIntoWindowDecorations ||
                        Math.Abs(w.ExtendClientAreaTitleBarHeightHint - Find<Border>("FileBar").Bounds.Height) > 1 ||
                        Find<Image>("BrandMark").TranslatePoint(default, w) is not { X: >= 80 } ||
                        Find<Button>("CloseWindow").IsVisible || Find<Button>("MinimizeWindow").IsVisible ||
                        Find<Button>("MaximizeWindow").IsVisible ||
                        (NoteFlags)Call("Modifiers", KeyModifiers.Control)! != NoteFlags.None ||
                        !MaiForge.Core.Messages.Tr("保存工程     Ctrl+S").EndsWith("⌘S")))
                        throw new Exception("macOS caption or shortcut conflict");
                    Console.WriteLine("Platform keys, BREAK + EX, Shift and temporary highlights OK");
                    CheckModeBar();
                    var pasted = new SimaiDocumentEditor(SimaiDocument.Parse("&first=1\n&inote_5=(120){16}1,2/3,(240),,E"));
                    Call("ResetSong", pasted, null, "连续粘贴", null, null);
                    var gridSize = Find<ComboBox>("GridSize");
                    gridSize.SelectedIndex = Array.IndexOf(Get<int[]>("_divs"), 16);
                    field.Focus();
                    Send(Key.A, primary);
                    Send(Key.C, primary);
                    Call("Seek", 1.25d, true);
                    Send(Key.V, primary);
                    Assert(pasted.Selected.Count == 3 && pasted.CursorSeconds == 1.375d, "advance after the final chord's onset");
                    Send(Key.V, primary);
                    Assert(pasted.Document.Difficulties[0].Notes.Count == 9 &&
                        pasted.Document.Difficulties[0].Notes[6].Beat == new Beat(1, 1) &&
                        pasted.CursorSeconds == 1.5d, "repeat paste after tempo change");
                    Send(Key.Z, primary);
                    Assert(pasted.CursorSeconds == 1.375d && pasted.Document.Difficulties[0].Notes.Count == 6, "undo paste and cursor");
                    Send(Key.Z, primary | KeyModifiers.Shift);
                    Assert(pasted.CursorSeconds == 1.5d, "redo paste and cursor");
                    gridSize.SelectedIndex = Array.IndexOf(Get<int[]>("_divs"), 8);
                    Send(Key.V, primary);
                    Assert(pasted.CursorSeconds == 1.625d, "stop at first grid line after an off-grid note");
                    foreach (var token in new[] { "1h[4:2]", "Ch[4:2]", "1-5[8:1]*-4[4:1]" })
                    {
                        // First paste begins at beat 1. Its two-beat tail crosses the BPM change at beat 2.
                        var tails = new SimaiDocumentEditor(SimaiDocument.Parse($"&inote_5=(120){{16}}{token},3,,,,,,,(240),E"));
                        Call("ResetSong", tails, null, "跨变速长音符", null, null);
                        gridSize.SelectedIndex = Array.IndexOf(Get<int[]>("_divs"), 16);
                        field.Focus();
                        Send(Key.A, primary);
                        Send(Key.C, primary);
                        Call("Seek", .5d, true);
                        Send(Key.V, primary);
                        Assert(tails.CursorSeconds == 1.5625d, $"next grid after {token} tail across BPM change");
                        Send(Key.V, primary);
                        var notes = tails.Document.Difficulties[0].Notes;
                        Assert(notes.Count == 6 && notes[4].TimeSeconds == 1.5625m && notes[4].TimeSeconds > notes[2].EndSeconds,
                            $"no overlap on repeated paste of {token}");
                        Send(Key.Z, primary);
                        Send(Key.Z, primary);
                    }
                    var pasteSettings = Get<StudioSettings>("_settings");
                    Set("_settings", pasteSettings with { PasteFromEnd = false });
                    Send(Key.V, primary);
                    Assert(Get<double>("_seconds") == .75d, "advance after the last onset even when a slide continues");
                    Send(Key.Z, primary);
                    Set("_settings", pasteSettings with { AutoAdvanceAfterPaste = false });
                    Send(Key.V, primary);
                    Assert(Get<double>("_seconds") == .5d && Get<SimaiDocumentEditor>("_editor").Selected.Count == 2,
                        "paste without moving the playhead");
                    Send(Key.Z, primary);
                    Set("_settings", pasteSettings);
                    Console.WriteLine("Repeated paste, grid change and playhead history OK");
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                if (setup)
                {
                    await CheckSetup(w, downloads, file => nextPath = file, Snapshot, scale);
                    Environment.ExitCode = 0;
                    return;
                }
                if (args.Contains("--slide-heads"))
                {
                    const string source = "&first=1\n&inote_5=(150){16}5-8[4:1],E";
                    var slides = new SimaiDocumentEditor(SimaiDocument.Parse(source));
                    Call("ResetSong", slides, null, "同头星星", null, null);
                    Call("Seek", 1d, true);
                    Set("_shape", ">");
                    Send(Key.Q);
                    Gesture(field, Pad(5), Pad(8));
                    Assert(slides.Document.Text.Contains("5-8[4:1]*>8[4:1],E"), "draw shared star");
                    Call("SelectNotes", Array.Empty<SimaiNote>(), true);
                    Call("Seek", .92d, true);
                    await Task.Delay(100);
                    Snapshot("shared-head", scale);
                    Call("Seek", 1d, true);
                    Send(Key.A);
                    Gesture(field, Pad(1), Pad(1));
                    Assert(Get<Scene>("_scene").Notes is [{ Each: true, Note.Branches.Count: 2 }, { Each: true }],
                        "separate tap gives both heads each colour");
                    Call("SelectNotes", Array.Empty<SimaiNote>(), true);
                    Call("Seek", .92d, true);
                    await Task.Delay(100);
                    Snapshot("shared-head-tap", scale);
                    Call("History", false);
                    void UndoSlide()
                    {
                        Call("History", false);
                        Assert(slides.Document.Text == source, "undo one added path");
                        Call("Seek", 1d, true);
                    }
                    UndoSlide();
                    Set("_shape", "-");
                    Send(Key.Q);
                    Send(Key.D);
                    Gesture(field, Pad(5), Pad(2));
                    KeyUp(Key.D);
                    Assert(slides.Document.Text.Contains("5-8[4:1]*-2[4:1]"), "draw freehand branch");
                    UndoSlide();
                    Send(Key.C);
                    Gesture(field, Pad(5), Pad(2));
                    Gesture(field, Pad(7), Pad(7));
                    Send(Key.Enter);
                    Assert(slides.Document.Text.Contains("5-8[4:1]*-2[4:1]-7[4:1]"), "draw continuous branch");
                    UndoSlide();
                    Send(Key.W);
                    Gesture(field, Pad(5), Pad(1));
                    Assert(slides.Document.Text.Contains("5-8[4:1]*w1[4:1]"), "draw Wi-Fi branch");
                    UndoSlide();

                    var layer = Find<Grid>("ModalLayer");
                    CheckBox MergeSwitch() => layer.GetVisualDescendants().OfType<CheckBox>()
                        .Single(b => b.Tag as string == "auto-merge-slide-heads");
                    var mergeSheet = (Task)Call("ShowPreferences", 1)!;
                    await Task.Delay(120);
                    Assert(MergeSwitch().IsChecked == true, "merge on by default");
                    Snapshot("merge-setting", scale);
                    MergeSwitch().IsChecked = false;
                    Get<Action>("_acceptSheet")();
                    await mergeSheet;
                    Assert(!StudioSettings.Load().AutoMergeSlideHeads, "merge setting saved");
                    const string moveSource = "&first=1\n&inote_5=(150){16}1w5[4:1],1-5[4:1],E";
                    void MoveBack(bool enabled)
                    {
                        var song = new SimaiDocumentEditor(SimaiDocument.Parse(moveSource));
                        Call("ResetSong", song, null, "移动同头星星", null, null);
                        Call("SelectNotes", new[] { song.Document.FindNote("5:1") }, true);
                        field.Focus();
                        Send(Key.Left, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
                        Assert(song.Document.Text.Contains(enabled ? "1w5[4:1]*-5[4:1]" : "1w5[4:1]/1-5[4:1]"),
                            "keyboard move respects merge setting: " + song.Document.Text);
                        Call("History", false);
                        Assert(song.Document.Text == moveSource, "undo keyboard move");
                    }
                    MoveBack(false);
                    Call("ResetSong", slides, null, "同头星星", null, null);
                    Call("Seek", 1d, true);
                    Set("_shape", ">");
                    Send(Key.Q);
                    Gesture(field, Pad(5), Pad(5));
                    Gesture(field, Pad(8), Pad(8));
                    Assert(slides.Document.Text.Contains("5-8[4:1]/5>8[4:1],E") &&
                        MuriAnalysis.Run(Get<Scene>("_scene"), true, true).Issues is [{ Kind: MuriKind.叠键 }],
                        "disabled merge keeps independent heads");
                    mergeSheet = (Task)Call("ShowPreferences", 1)!;
                    await Task.Delay(120);
                    Click(layer.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings-reset-page"));
                    Assert(MergeSwitch().IsChecked == true, "reset restores merging");
                    Get<Action>("_acceptSheet")();
                    await mergeSheet;
                    Assert(StudioSettings.Load().AutoMergeSlideHeads && slides.Document.Text.Contains("5-8[4:1]/5>8[4:1],E"),
                        "enabling merge leaves existing stacked heads alone");
                    UndoSlide();
                    MoveBack(true);
                    var moved = Get<SimaiDocumentEditor>("_editor");
                    await Task.Delay(100);
                    Point OnLane(double second, int key) => new((float)Call("X", second)!, (float)Call("Y", key)!);
                    Gesture(timeline, OnLane(1.1, 1), OnLane(1, 1));
                    Assert(moved.Document.Text.Contains("1w5[4:1]*-5[4:1]") && moved.Selected.Count == 1 &&
                        MuriAnalysis.Run(Get<Scene>("_scene"), true, true).Issues.Length == 0,
                        "drag onto Wi-Fi: " + moved.Document.Text);
                    Call("History", false);
                    Assert(moved.Document.Text == moveSource, "undo drag and merge together");
                    Call("SelectNotes", new[] { moved.Document.FindNote("5:1") }, true);
                    var startBeat = Find<StackPanel>("Inspector").GetVisualDescendants().OfType<TextBox>()
                        .Single(b => b.Tag as string == "Slide.Beat");
                    startBeat.Text = "0";
                    startBeat.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                    w.UpdateLayout();
                    Assert(moved.Document.Text.Contains("1w5[4:1]*-5[4:1]") &&
                        Find<StackPanel>("Inspector").GetVisualDescendants().OfType<Button>()
                            .Any(b => b.Tag as string == "Slide.Part.1"), "property move refreshes the shared head inspector");
                    Call("History", false);
                    var rotate = new SimaiDocumentEditor(SimaiDocument.Parse("&first=1\n&inote_5=(150){16}1w5[4:1]/2-6[4:1],E"));
                    Call("ResetSong", rotate, null, "框体移动", null, null);
                    Call("Seek", 1d, true);
                    Gesture(field, Pad(2), Pad(1));
                    Assert(rotate.Document.Text.Contains("1w5[4:1]*-5[4:1]"), "rotate onto another head by dragging on field");
                    Call("History", false);
                    Console.WriteLine("Shared stars: draw, keyboard/field/timeline moves, inspector, undo, settings and stacking OK");
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                CheckModeBar();
                Snapshot("studio", scale);
                if (args.Contains("--languages"))
                {
                    await CheckLanguages(w, Snapshot, scale);
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                var art = Get<object>("_art");
                var skin = art.GetType().GetProperty("SkinFolder")!.GetValue(art);
                var cue = (short[])AppType("LocalMedia").GetProperty("Answer")!.GetValue(null)!;
                Console.WriteLine($"Local media {skin}, answer {cue.Length / 2} frames");
                if (args.Contains("--local-media") && (skin == null || cue.Length == 0))
                    throw new Exception("Local preview assets missing");
                if (args.Contains("--local-media"))
                {
                    var installed = AppType("LocalMedia").GetMethod("Installed")!.Invoke(null, ["默认"]);
                    var classic = AppType("LocalMedia").GetMethod("ClassicSkin")!.Invoke(null, null);
                    if (classic == null || installed == null || classic.Equals(installed)) throw new Exception("Both skins required");
                    foreach (var (folderName, screenshot) in new[] { (classic, "classic"), (installed, "default") })
                    {
                        Call("ApplySkin", folderName);
                        var sprites = (System.Collections.IDictionary)art.GetType().GetProperty("Skin")!.GetValue(art)!;
                        AssertSkin("BreakIcon", "tap_break");
                        AssertSkin("ExIcon", "tap_ex");
                        void AssertSkin(string icon, string asset)
                        {
                            if (!sprites.Contains(asset) || !Find<Control>(icon).IsEffectivelyVisible)
                                throw new Exception($"Missing skin lock icon {asset}");
                        }
                        if (sprites.Count < 68 || !sprites.Contains("wifi_10") || !sprites.Contains("star_double_ex")) throw new Exception("Missing sprites");
                        Call("Redraw"); await Task.Delay(100);
                        Snapshot(screenshot, scale);
                    }
                    if (File.ReadAllBytes(Output("classic.png")).SequenceEqual(File.ReadAllBytes(Output("default.png"))))
                        throw new Exception("Star and Tap textures did not switch");
                    Console.WriteLine("Classic/default: 68 or more textures, different frames");
                }
                var example = Get<SimaiDocumentEditor>("_editor").Document.Difficulties[0];
                var wifi = example.Notes.Single(n => n.Kind == SimaiNoteKind.Wifi);
                Call("SelectNotes", new SimaiNote[] { wifi }, true);
                Call("Seek", (double)wifi.TimeSeconds, true);
                await Task.Delay(100);
                Snapshot("wifi", scale);
                Call("SetPreview", true);
                Call("Seek", (double)wifi.TimeSeconds + .55, true);
                await Task.Delay(120);
                Snapshot("wifi-moving", scale);
                Call("SetPreview", false);
                var display = Get<object>("_display");
                double Velocity(double speed) => 107.25f / (71.41845f * MathF.Pow((float)speed + .9975f, -.9855586f));
                foreach (double speed in new double[] { 1, 4.5, 8, 9.5, 10, 20 })
                {
                    var test = Activator.CreateInstance(display.GetType(), true, false, 1f, speed, 8d, 35, 0d)!;
                    var growth = test.GetType().GetMethod("Growth")!;
                    var radius = test.GetType().GetMethod("Radius")!;
                    for (int ms = 0; ms <= 2200; ms++)
                    {
                        double lead = ms / 1000d;
                        float distance = (float)lead * (float)Velocity(speed);
                        float size = (float)growth.Invoke(test, [lead])!;
                        float r = (float)radius.Invoke(test, [lead])!;
                        if (Math.Abs(size - Math.Clamp((4.8f - distance) * .4f + .51f, 0, 1)) > .000001 ||
                            Math.Abs(r - Math.Max(122.5f, 480f - distance * 100)) > .0001)
                            throw new Exception($"Timing mismatch {speed} {ms}");
                    }
                }
                Console.WriteLine("Spawn and growth OK: 13,206 speed/time pairs");
                var baseDoc = SimaiDocument.FromBytes(await File.ReadAllBytesAsync(Path.GetFullPath("examples/simai/双难度/maidata.txt")));
                Call("ResetSong", new SimaiDocumentEditor(baseDoc), null, "测试", null, null);
                Call("Seek", 1.75, true);
                await Task.Delay(140);
                var editor = Get<SimaiDocumentEditor>("_editor");
                void Assert(bool ok, string reason) { if (!ok) throw new Exception(reason + " " + status.Text); }
                void Send(Key key, KeyModifiers mods = 0) => w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });
                void KeyUp(Key key) => w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
                void Gesture(Control c, Point from, Point to, KeyModifiers mods = 0, int clicks = 1, bool cancel = false,
                    bool right = false, Point[]? via = null, string? capture = null)
                {
                    var ptr = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                    var root = TopLevel.GetTopLevel(c)!;
                    Point P(Point p) => c.TranslatePoint(p, root)!.Value;
                    var press = new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                        right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
                    c.RaiseEvent(new PointerPressedEventArgs(c, ptr, root, P(from), 0, press, mods, clicks));
                    foreach (var point in via ?? [])
                        c.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, c, ptr, root, P(point), 1, press, mods));
                    c.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, c, ptr, root, P(to), 1, press, mods));
                    if (capture != null) Snapshot(capture, scale);
                    if (cancel) Send(Key.Escape);
                    c.RaiseEvent(new PointerReleasedEventArgs(c, ptr, root, P(to), 2, new PointerPointProperties(0, right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased),
                        mods, right ? MouseButton.Right : MouseButton.Left));
                }
                if (args.Contains("--placement"))
                {
                    var empty = new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(150){16},,,,E"));
                    Call("ResetSong", empty, null, "手势", null, null);
                    Call("Seek", 0d, true);
                    await Task.Delay(65);
                    Point Lane(double sec, int row) => new((float)Call("X", sec)!, Y(row));
                    var touchCenter = new Point(field.Bounds.Width / 2, field.Bounds.Height / 2);
                    var notes = () => empty.Document.Difficulties[0].Notes;
                    void UndoStroke()
                    {
                        Send(Key.Z, KeyModifiers.Control);
                        Assert(notes().Count == 0, "one undo removes the stroke");
                    }
                    Send(Key.T);
                    Gesture(field, Pad(1), touchCenter, capture: "touch-preview");
                    Assert(notes() is [{ Token: "C" }], "release determines Touch zone");
                    Gesture(field, touchCenter, touchCenter, right: true);
                    Gesture(field, Pad(2), Pad(2), right: true);
                    Assert(notes().Count == 0 && Get<double>("_seconds") == 0, "right click erases without advancing");
                    Gesture(field, Pad(1), Pad(1), KeyModifiers.Shift, via: [Pad(5)], capture: "touch-brush");
                    var zones = notes().Select(n => n.Token).ToHashSet();
                    Assert(zones.IsSupersetOf(["A1", "B1", "C", "B5", "A5"]) && zones.Count == notes().Count &&
                        notes().All(n => n.TimeSeconds == 0), "field brush interpolates and deduplicates");
                    UndoStroke();
                    Gesture(timeline, Lane(.2, 9), Lane(.6, 9));
                    Assert(notes() is [{ Kind: SimaiNoteKind.Touch, TimeSeconds: .6m }], "Touch drag adjusts time");
                    UndoStroke();
                    Gesture(timeline, Lane(.6, 9), Lane(.2, 9), KeyModifiers.Shift);
                    Assert(notes().Count == 5 && notes().All(n => n.Kind == SimaiNoteKind.Touch), "reverse Touch brush");
                    UndoStroke();
                    Send(Key.H);
                    Gesture(timeline, Lane(.2, 2), Lane(.5, 4), KeyModifiers.Alt, capture: "hold-head");
                    Assert(notes().Count == 0, "Hold head is pending");
                    Gesture(timeline, Lane(1.3, 4), Lane(1.3, 4));
                    Assert(notes() is [{ Token: "4hx[4:2]", TimeSeconds: .5m }], "Hold head follows key and beat");
                    UndoStroke();
                    Send(Key.R);
                    Gesture(timeline, Lane(.3, 10), Lane(.7, 10), capture: "touchhold-head");
                    Gesture(timeline, Lane(1.5, 10), Lane(1.5, 10));
                    Assert(notes() is [{ Kind: SimaiNoteKind.TouchHold, TimeSeconds: .7m, EndSeconds: 1.5m }], "TouchHold head follows beat");
                    UndoStroke();
                    Gesture(field, Pad(4), touchCenter);
                    Gesture(field, touchCenter, touchCenter);
                    Assert(notes().Single().Token.StartsWith("Ch"), "TouchHold head follows zone");
                    UndoStroke();
                    var instant = Lane(.5, 10);
                    Gesture(timeline, instant, instant);
                    Gesture(timeline, Lane(.3, 10), Lane(.3, 10));
                    Assert(notes().Count == 0 && Get<object?>("_hold") != null, "negative TouchHold stays pending");
                    Gesture(timeline, instant, instant);
                    Assert(notes() is [{ Token: "Ch", TimeSeconds: .5m, EndSeconds: .5m, Kind: SimaiNoteKind.TouchHold }] &&
                        Get<object?>("_hold") == null, "same beat commits a short TouchHold");
                    void HoldInput(string value)
                    {
                        w.UpdateLayout();
                        var box = Find<StackPanel>("Inspector").GetVisualDescendants().OfType<TextBox>()
                            .Single(t => t.Tag as string == "Time.Value");
                        box.Text = value;
                        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                    }
                    HoldInput("1");
                    Assert(notes().Single().EndSeconds == .9m, "extend a short TouchHold from properties");
                    HoldInput("1:0");
                    Assert(notes().Single().Token == "Ch[1:0]", "explicit zero ratio");
                    HoldInput("1");
                    HoldInput("0s");
                    Assert(notes().Single().Token == "Ch", "zero seconds uses short syntax");
                    for (int undo = 0; undo < 4; undo++) Send(Key.Z, KeyModifiers.Control);
                    UndoStroke();
                    Send(Key.R);
                    HoldInput("0");
                    Gesture(field, touchCenter, touchCenter);
                    Gesture(field, touchCenter, touchCenter);
                    Assert(notes().Single().Token == "Ch" && Get<Beat>("_length") != default, "zero field preset keeps slide time");
                    UndoStroke();
                    Send(Key.H);
                    Gesture(field, Pad(2), Pad(7));
                    Gesture(field, Pad(7), Pad(7));
                    Assert(notes().Single().Token.StartsWith("7h"), "Hold head follows key");
                    UndoStroke();
                    Gesture(field, Pad(3), Pad(1));
                    Gesture(field, Pad(1), Pad(1), right: true);
                    Assert(notes().Count == 0 && Get<object?>("_hold") == null, "right click cancels");
                    Console.WriteLine("Touch brushes, right-click, drag previews and two-phase holds OK");
                    w.Close();
                    Environment.ExitCode = 0;
                    return;
                }
                Assert(w.ExtendClientAreaToDecorationsHint && w.IsExtendedIntoWindowDecorations, "custom window caption");
                Assert(w.FindControl<Button>("ImportAudio") == null && w.FindControl<Button>("Save") == null, "file commands live in menu");
                void CheckTransport()
                {
                    var controls = new[] { "Record", "MarkerSnap", "MarkA", "MarkB", "Repeat", "Previous", "Play", "Next" }
                        .Select(Find<Button>).ToArray();
                    var centers = controls.Select(b => b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), w)!.Value).ToArray();
                    Assert(controls.All(b => Math.Abs(b.Bounds.Width - 30) < 1 && Math.Abs(b.Bounds.Height - 30) < 1) &&
                        centers.All(p => Math.Abs(p.Y - centers[0].Y) <= 1) &&
                        centers.Zip(centers.Skip(1)).All(pair => Math.Abs(pair.Second.X - pair.First.X - 33) <= 1), "transport hit areas and alignment");
                }
                CheckTransport();
                var caption = new[] { Find<Button>("MinimizeWindow"), Find<Button>("MaximizeWindow"), Find<Button>("CloseWindow") };
                Assert(OperatingSystem.IsMacOS() ? caption.All(b => !b.IsVisible) :
                    caption.All(b => b.IsEffectivelyVisible && b.Bounds.Width >= 44), "platform caption buttons");
                var menuBar = Find<Menu>("Commands");
                var viewMenu = menuBar.Items.OfType<MenuItem>().Single(m => m.Header as string == "视图");
                var layoutMenu = viewMenu.Items.OfType<MenuItem>().Single(m => m.Header as string == "布局");
                var switches = layoutMenu.Items.OfType<MenuItem>().Where(item => item.StaysOpenOnClick).ToArray();
                var workspace = Find<Grid>("Workspace");
                var layoutGrid = Find<Grid>("Layout");
                async Task Flip(int index)
                {
                    var item = switches[index];
                    item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                    await Task.Delay(65);
                }
                var codePane = Find<Control>("CodePane");
                var inspectorPane = Find<Control>("InspectorPane");
                var initialSize = (codePane.Bounds.Width, inspectorPane.Bounds.Width, timeline.Bounds.Height);
                Assert(switches.Length == 3 && switches.All(item => item.StaysOpenOnClick), "three layout switches");
                bool SwitchOn(MenuItem item) => ((Grid)item.Header!).Children.OfType<TextBlock>().Single(t => t.Text == "✓").IsVisible;
                Assert(switches.All(SwitchOn), "default layout switches");
                viewMenu.IsSubMenuOpen = true;
                await Task.Delay(90);
                layoutMenu.IsSubMenuOpen = true;
                await Task.Delay(130);
                if (TopLevel.GetTopLevel(switches[0]) is { } popup && popup != w && popup.Bounds.Width > 0)
                {
                    using var image = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(popup.Bounds.Width * scale),
                        (int)Math.Ceiling(popup.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale));
                    image.Render(popup);
                    image.Save(Output("layout-menu.png"), new PngBitmapEncoderOptions());
                }
                await Flip(0);
                Assert(!SwitchOn(switches[0]) && SwitchOn(switches[1]) && SwitchOn(switches[2]), "menu mirrors hidden code pane");
                layoutMenu.IsSubMenuOpen = false;
                viewMenu.IsSubMenuOpen = false;
                menuBar.Close();
                Assert(!codePane.IsVisible && workspace.ColumnDefinitions[5].ActualWidth == 0 &&
                    workspace.ColumnDefinitions[4].ActualWidth == 0 && inspectorPane.IsVisible, "collapse Simai and splitter");
                await Flip(1);
                await Flip(2);
                Assert(!inspectorPane.IsVisible && workspace.ColumnDefinitions[1].ActualWidth == 0 &&
                    layoutGrid.RowDefinitions[3].ActualHeight == 0 && layoutGrid.RowDefinitions[5].ActualHeight <= 42 &&
                    !timeline.IsVisible && !Find<Button>("More").IsEffectivelyVisible && Find<Button>("Play").IsEffectivelyVisible,
                    "collapsed layout keeps playback");
                Snapshot("panels-hidden", scale);
                Call("SetPreview", true);
                Call("SaveLayout");
                Call("SetPreview", false);
                Assert(!codePane.IsVisible && !timeline.IsVisible, "preserve choices after preview");
                Call("ResetLayoutNow");
                Assert(codePane.IsVisible && inspectorPane.IsVisible && timeline.IsVisible, "reset panels");
                Call("LoadLayout");
                Assert(!codePane.IsVisible && !inspectorPane.IsVisible && !timeline.IsVisible, "load collapsed startup layout");
                await Flip(2);
                await Flip(1);
                await Flip(0);
                Assert(initialSize == (codePane.Bounds.Width, inspectorPane.Bounds.Width, timeline.Bounds.Height), "restore panel sizes");
                Console.WriteLine("Independent panel switches, preview, startup layout and reset OK");
                var zoomBefore = Get<double>("_pps");
                Click(Find<Button>("Less"));
                Assert(Get<double>("_pps") < zoomBefore, "timeline zoom out");
                Click(Find<Button>("More"));
                Assert(Math.Abs(Get<double>("_pps") - zoomBefore) < .001, "timeline zoom in");
                var origin = Get<double>("_origin");
                double X(double s) => 127 + (s - origin) * 175;
                double Y(int row) => (float)Call("Y", row)!;
                void Wheel(double y, double delta, KeyModifiers mods)
                {
                    var ptr = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                    var position = timeline.TranslatePoint(new Point(X(1), y), w)!.Value;
                    var e = new PointerWheelEventArgs(timeline, ptr, w, position, 0,
                        new PointerPointProperties(0, PointerUpdateKind.Other), mods, new Vector(0, delta));
                    timeline.RaiseEvent(e);
                    Assert(e.Handled, "timeline wheel");
                }
                var laneScroll = Find<ScrollBar>("LaneScroll");
                double anchor = Y(5), stepBefore = Y(2) - Y(1);
                Wheel(anchor, 4, KeyModifiers.Alt);
                await Task.Delay(100);
                double enlarged = Y(2) - Y(1);
                Assert(enlarged > stepBefore * 2 && Math.Abs(Y(5) - anchor) < .01 &&
                    laneScroll.IsEffectivelyVisible && laneScroll.Maximum > 0 && laneScroll.Bounds.Height > 0 &&
                    Get<double>("_pps") == zoomBefore && Get<double>("_origin") == origin, "anchored lane zoom");
                double oldScroll = laneScroll.Value;
                Wheel(anchor, -1, KeyModifiers.Shift);
                Assert(laneScroll.Value > oldScroll && Get<double>("_origin") == origin, "vertical wheel scroll");
                laneScroll.Value = laneScroll.Maximum;
                await Task.Delay(90);
                Assert((int)Call("Row", Y(10))! == 10 && (int)Call("Row", 27d)! == 0 &&
                    Y(10) < timeline.Bounds.Height && Y(1) < 0, "scroll coordinates with pinned audio");
                var laneLock = new Point(110, Y(10));
                Gesture(timeline, laneLock, laneLock);
                Assert(Get<HashSet<int>>("_locked").SetEquals([10]), "lock correct lane after scroll");
                Gesture(timeline, laneLock, laneLock);
                var lastNote = baseDoc.Difficulties[0].Notes.Single(n => n.Kind == SimaiNoteKind.TouchHold);
                var lastPoint = new Point((float)Call("X", (double)lastNote.TimeSeconds)!, Y(10));
                Gesture(timeline, lastPoint, lastPoint);
                Assert(editor.Selected.Contains(lastNote.Id), "select visible TouchHold after scrolling");
                Snapshot("lane-zoom", scale);
                Call("GroupTracks", true);
                await Task.Delay(70);
                Assert(Math.Abs(Y(2) - Y(1) - enlarged) < .01, "group tracks retain explicit width");
                Call("GroupTracks", false);
                Call("SaveLayout");
                Call("ResetLaneHeight");
                Assert(Math.Abs(Y(2) - Y(1) - stepBefore) < .01 && laneScroll.Value == 0, "reset lane size");
                Call("LoadLayout");
                Assert(Math.Abs(Y(2) - Y(1) - enlarged) < .01, "persist lane size");
                Wheel(anchor, -4, KeyModifiers.Alt);
                Assert(Math.Abs(Y(2) - Y(1) - stepBefore) < .01 && !laneScroll.IsVisible, "zoom back out");
                Call("ResetLaneHeight");
                Console.WriteLine("Alt wheel lane zoom, pinned audio, scrollbar and lane hit tests OK");
                Point Pad(int key)
                {
                    double a = (key * 45 - 112.5) * Math.PI / 180, radius = field.Bounds.Height * .41;
                    return new Point(field.Bounds.Width / 2 + radius * Math.Cos(a), field.Bounds.Height / 2 + radius * Math.Sin(a));
                }
                void Set(string name, object? val) => w.GetType().GetField(name, flags)!.SetValue(w, val);
                var difficultyButtons = Find<StackPanel>("Levels");
                string difficultySet = string.Join("\n", Enumerable.Range(2, 6).Reverse()
                    .Select(i => $"&lv_{i}={i + 4}+\n&inote_{i}=(120){{4}}1,E"));
                Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse(difficultySet)), null, "多难度", null, null);
                await Task.Delay(100);
                Assert(difficultyButtons.Children.Select(c => c.Tag as string).SequenceEqual(["2", "3", "4", "5", "6", "7"]),
                    "difficulty buttons sorted by Simai slot");
                Click((Button)difficultyButtons.Children[3]);
                Send(Key.B, KeyModifiers.Control);
                Send(Key.E, KeyModifiers.Control);
                await Task.Delay(120);
                Assert(Find<ToggleButton>("BreakLock").IsChecked == true && Find<ToggleButton>("ExLock").IsChecked == true,
                    "rail locks reflect shortcuts");
                Snapshot("difficulty-colors", scale);
                var brk = Find<ToggleButton>("BreakLock");
                var ex = Find<ToggleButton>("ExLock");
                void CheckLights(bool b, bool x) => Assert(brk.Classes.Contains("momentary") == b &&
                    ex.Classes.Contains("momentary") == x, $"temporary BREAK={b}, EX={x}");
                field.Focus();
                Send(Key.A);
                Send(Key.RightAlt, KeyModifiers.Alt);
                CheckLights(false, true);
                KeyUp(Key.RightAlt);
                CheckLights(false, false);
                Assert(brk.IsChecked == true && ex.IsChecked == true, "temporary keys preserve locks");
                brk.IsChecked = ex.IsChecked = false;
                Send(Key.LeftCtrl, KeyModifiers.Control);
                CheckLights(true, false);
                Send(Key.RightCtrl, KeyModifiers.Control);
                KeyUp(Key.LeftCtrl);
                CheckLights(true, false);
                Send(Key.LeftAlt, KeyModifiers.Control | KeyModifiers.Alt);
                CheckLights(true, true);
                Assert(brk.IsChecked == false && ex.IsChecked == false, "temporary keys never lock");
                await Task.Delay(90);
                Snapshot("temporary-modifiers", scale);
                KeyUp(Key.RightCtrl);
                CheckLights(false, true);
                code.TextArea.Focus();
                CheckLights(false, false);
                field.Focus();
                CheckLights(false, true);
                Call("SetPreview", true);
                CheckLights(false, false);
                Call("SetPreview", false);
                CheckLights(false, true);
                Send(Key.V);
                CheckLights(false, false);
                Send(Key.D);
                CheckLights(false, true);
                KeyUp(Key.D);
                CheckLights(false, false);
                foreach (var placement in new[] { Key.H, Key.Q, Key.W, Key.T, Key.R })
                {
                    Send(placement);
                    CheckLights(false, true);
                }
                KeyUp(Key.LeftAlt);
                CheckLights(false, false);
                Send(Key.V);
                Console.WriteLine("Temporary note highlights, placement tools, focus, preview and persistent locks OK");
                string manyLevels = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"&inote_{i}=(120){{4}}1,E"));
                Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse(manyLevels)), null, "扩展难度", null, null);
                await Task.Delay(100);
                CheckModeBar();
                Assert(Find<Button>("LaterLevels").IsEffectivelyVisible, "overflow navigation");
                Click(Find<Button>("LaterLevels"));
                await Task.Delay(100);
                Assert(Find<ScrollViewer>("LevelScroll").Offset.X > 0, "browse more difficulties");
                Call("ResetSong", editor, null, "测试", null, null);
                await Task.Delay(90);
                Assert(!Find<Button>("LaterLevels").IsVisible && Find<ToggleButton>("BreakLock").IsChecked == false, "reset locks and overflow");
                var grid = Find<ComboBox>("GridSize");
                await CheckProjectFields(editor);
                void ApplyMeter(int numerator, int denominator)
                {
                    Call("SelectTab", 2);
                    var boxes = Find<StackPanel>("Inspector").GetVisualDescendants().OfType<ComboBox>().ToArray();
                    boxes.Single(b => b.ItemCount == 32).SelectedIndex = numerator - 1;
                    boxes.Single(b => b.ItemCount == 6).SelectedItem = denominator.ToString();
                    Assert(ApplyButton().IsEnabled && boxes.Any(b => b.Classes.Contains("pending")), "meter needs apply");
                    Click(ApplyButton());
                    Assert(!ApplyButton().IsEnabled, "meter applied");
                    Assert(Get<TimeSignature>("_meter") == new TimeSignature(numerator, denominator), "apply meter");
                }
                ApplyMeter(3, 4);
                grid.SelectedItem = "整拍";
                Call("Seek", .75, false);
                Assert(Find<TextBlock>("MeasureText").Text!.StartsWith("第 1 小节  ·  3 拍"), "3/4 pulse");
                ApplyMeter(6, 8);
                Assert(Find<TextBlock>("MeasureText").Text!.StartsWith("第 1 小节  ·  5 拍"), "6/8 pulse");
                Call("StepCursor", 1);
                Assert(Get<double>("_seconds") == 1, "6/8 eighth step");
                grid.SelectedItem = "整小节";
                Assert((Beat)Call("SnapAt", 1.27)! == new Beat(3, 1), "6/8 bar snap");
                grid.SelectedItem = "1/16";
                Call("Seek", 1.25, false);
                Assert(Find<TextBlock>("MeasureText").Text!.StartsWith("第 2 小节  ·  1 拍"), "6/8 bar");
                Assert(editor.Document.Text == baseDoc.Text && !editor.IsDirty, "meter changed source");
                await Task.Delay(90);
                Snapshot("meter-6-8", scale);
                double changeX = (float)Call("X", 1.75)!;
                void HoverRuler(double x, double y)
                {
                    var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                    timeline.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, timeline, pointer, w,
                        timeline.TranslatePoint(new Point(x, y), w)!.Value, 1, new PointerPointProperties(0, PointerUpdateKind.Other), 0));
                }
                decimal TempoAfter(double x)
                {
                    var marker = Call("TempoMarkerAt", x)!;
                    return (decimal)marker.GetType().GetProperty("After")!.GetValue(marker)!;
                }
                Assert(TempoAfter(changeX) == 150 && Call("TempoMarkerAt", changeX + 20) == null, "tempo marker");
                Gesture(timeline, new(changeX, 7), new(changeX, 7), right: true);
                HoverRuler(changeX, 16);
                Assert(Get<double?>("_rulerPointer") == changeX, "hover tempo with manual flag");
                await Task.Delay(70);
                Snapshot("tempo-hover", scale);
                HoverRuler(changeX, 30);
                Assert(Get<double?>("_rulerPointer") == null, "leave ruler");
                Gesture(timeline, new(changeX + 3, 16), new(changeX + 3, 16));
                Assert(Get<double>("_seconds") == 1.75 && status.Text!.Contains("150 BPM"), "seek blue marker");
                Gesture(timeline, new(changeX, 16), new(changeX + 35, 16));
                Assert(Math.Abs(Get<double>("_seconds") - 1.95) < .00001, "scrub away from tempo marker");
                Gesture(timeline, new(changeX, 6), new(changeX + 17.5, 6));
                Assert(Math.Abs(Get<List<double>>("_marks").Single() - 1.85) < .00001 && TempoAfter(changeX) == 150,
                    "overlapping flag moves independently");
                Gesture(timeline, new(changeX + 17.5, 6), new(changeX + 17.5, 6), right: true);
                Assert(Get<List<double>>("_marks").Count == 0 && TempoAfter(changeX) == 150, "deleting flag preserves tempo");
                var tempoPopup = Find<Border>("TempoPopup");
                var tempoValue = Find<TextBox>("TempoValue");
                var tempoBefore = editor.Document.Text;
                grid.SelectedItem = "整小节";
                Gesture(timeline, new(changeX, 16), new(changeX, 16), right: true);
                await Task.Delay(120);
                Assert(tempoPopup.IsEffectivelyVisible && tempoValue.Text == "150" && !Find<Grid>("ModalLayer").IsVisible &&
                    Find<Grid>("Layout").IsEnabled && Get<List<double>>("_marks").Count == 0, "nonmodal tempo edit without flag");
                Assert(tempoValue.IsEffectivelyVisible && tempoValue.Bounds.Width > 60 &&
                    w.InputHitTest(tempoValue.TranslatePoint(new Point(12, 10), w)!.Value) is Visual inputVisual &&
                    (inputVisual == tempoValue || tempoValue.IsVisualAncestorOf(inputVisual)), "tempo value hit area");
                Snapshot("tempo-edit", scale);
                tempoValue.Text = "0";
                Send(Key.Enter);
                Assert(tempoPopup.IsVisible && Find<TextBlock>("TempoError").IsVisible && editor.Document.Text == tempoBefore, "invalid tempo stays open");
                tempoValue.Text = "157.25";
                Send(Key.Enter);
                Assert(!tempoPopup.IsVisible && TempoAfter(changeX) == 157.25m && editor.Document.Text == tempoBefore.Replace("(150)", "(157.25)"),
                    "right-click mutates original unsnapped marker");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == tempoBefore, "tempo tempoPopup undo");
                grid.SelectedItem = "1/16";
                Call("Seek", 1.25, true);
                Call("EditTempoAtCursor");
                await Task.Delay(80);
                tempoValue.Text = "111";
                Send(Key.Escape);
                Assert(!tempoPopup.IsVisible && editor.Document.Text == tempoBefore, "tempo tempoPopup cancel");
                Call("EditTempoAtCursor");
                await Task.Delay(80);
                tempoValue.Text = "111";
                Click(Find<Button>("ConfirmTempo"));
                Assert(TempoAfter((float)Call("X", 1.25)!) == 111, "tempo at cursor");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == tempoBefore, "undo insertion");
                Console.WriteLine("Blue tempo hover, nonmodal BPM, exact beat, validation and undo OK");
                Call("ResetSong", editor, null, "测试", null, null);
                Assert(Get<TimeSignature>("_meter") == TimeSignature.CommonTime, "new project restores default meter");
                Call("Seek", 1.75, true);
                Console.WriteLine("3/4, 6/8, bar and pulse snap, lossless meter OK");
                // Optional private fixture: read only the supplied chart bytes, never open a project session.
                int repairAt = Array.IndexOf(args, "--repair-chart");
                byte[] broken = repairAt >= 0 ? await File.ReadAllBytesAsync(args[repairAt + 1]) :
                    System.Text.Encoding.UTF8.GetBytes("&title=测试\r\n&inote_7=\r\n(120){8}1,2\r\n{4}3,4,\r\n" +
                        new string(',', 360) + "\r\nA9,5,E");
                var (repaired, drafts) = SimaiDocument.OpenForRepair(broken);
                var repairEditor = new SimaiDocumentEditor(repaired);
                Call("ResetSong", repairEditor, null, "诊断测试", null, null);
                foreach (var pair in drafts) repairEditor.TextDrafts[pair.Key] = pair.Value;
                Set("_id", drafts.Keys.First());
                Call("Reload", false, true, null, null, null);
                await Task.Delay(200);
                var analysis = Get<DraftAnalysis>("_draftAnalysis");
                var firstError = analysis.Errors.First();
                Assert(analysis.Errors.Count >= 2 && analysis.Preview.Notes.Count > 0 &&
                    code.CaretOffset == firstError.Span.Start && Find<Border>("ErrorPanel").IsVisible, "first error focus");
                Console.WriteLine($"Repair preview {analysis.Preview.Notes.Count} notes, {analysis.Errors.Count} errors, first {firstError.Location}");
                Assert(Find<TextBlock>("Caret").Text == $"行 {firstError.Location.Line}   列 {firstError.Location.Column}", "body coordinates");
                Snapshot("errors", scale);
                double expandedCodeHeight = code.Bounds.Height;
                var foldError = Find<Button>("FoldError");
                int caretBeforeFold = code.CaretOffset;
                Click(foldError);
                await Task.Delay(100);
                Assert(!Find<Button>("ErrorJump").IsVisible && Find<Button>("NextError").IsEffectivelyVisible &&
                    code.Bounds.Height > expandedCodeHeight + 15 && code.CaretOffset == caretBeforeFold && code.IsKeyboardFocusWithin,
                    "fold error details keeps caret and editor focus");
                Snapshot("errors-folded", scale);
                await Flip(0);
                Assert(!codePane.IsVisible, "hide code with errors");
                Send(Key.F8);
                Assert(codePane.IsVisible && SwitchOn(switches[0]), "F8 reopens code and restores toggle");
                await Task.Delay(110);
                Assert(Math.Min(code.SelectionStart, (code.SelectionStart + code.SelectionLength)) == analysis.Errors[1].Span.Start, "jump to next issue");
                Assert(!Find<Button>("ErrorJump").IsVisible && Find<TextBlock>("ErrorCount").Text!.Contains("2/"),
                    "F8 navigation keeps fold and updates count");
                Click(foldError);
                await Task.Delay(70);
                Assert(Find<Button>("ErrorJump").IsEffectivelyVisible, "can reopen error details");
                Snapshot("errors-next", scale);
                Send(Key.F8, KeyModifiers.Shift);
                Assert(code.CaretOffset == firstError.Span.Start, "back to first issue");
                Find<Button>("PrevError").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(120);
                Assert(Math.Min(code.SelectionStart, (code.SelectionStart + code.SelectionLength)) == analysis.Errors[^1].Span.Start, "previous error wraps");
                Snapshot("errors-last", scale);
                Assert(repairEditor.Document == repaired && repairEditor.Revision == 0, "repair preview must not change source");
                field.Focus();
                var checkChart = new SimaiDocumentEditor(SimaiDocument.Parse(
                    "&title=无理检测练习\n&inote_5=(150){16}2-5[8:1],,,,,2,,,,,,,1/3/5,E"));
                var checkMenu = menuBar.Items.OfType<MenuItem>().Single(m => m.Header as string == "无理");
                MuriIssue[] Warnings() => Get<MuriIssue[]>("_warnings");
                Call("ResetSong", new SimaiDocumentEditor(demo), null, "无理谱", null, null);
                Call("SetPreview", true);
                for (int i = 0; i < 100 && Warnings().Length != 14; i++) await Task.Delay(20);
                Call("SetPreview", false);
                CheckDemo(Warnings());
                Call("ResetSong", checkChart, null, "检测练习", null, null);
                await Task.Delay(290);
                Assert(Warnings() is [{ Kind: MuriKind.外键, Actual: null }], "edit triggers only static by default");
                var warningPanel = Find<Border>("WarningPanel");
                var warningNav = Find<Border>("WarningNav");
                var warningPresenter = Get<SimaiPresenter>("_presenter");
                var warningToggle = checkMenu.Items.OfType<MenuItem>().Last();
                void ToggleHints() => warningToggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                Assert(warningPanel.IsVisible && warningNav.IsVisible && warningPresenter.Warnings.Length == 2 &&
                    Find<TextBlock>("WarningCount").Text == "警告  1/1", "candidate has orange text and both source spans");
                var foldWarning = Find<Button>("FoldWarning");
                Click(foldWarning);
                await Task.Delay(80);
                Assert(!Find<Button>("WarningJump").IsVisible && Find<Button>("ErrorJump").IsVisible &&
                    warningNav.IsVisible && warningPresenter.Warnings.Length == 2, "only hide warning details");
                Snapshot("warning-folded", scale);
                ToggleHints();
                Assert(!warningPanel.IsVisible && !warningNav.IsVisible && warningPresenter.Warnings.Length == 0 &&
                    !Get<TextBlock>("_warningCheck").IsVisible, "hide warnings everywhere");
                ToggleHints();
                Assert(Get<TextBlock>("_warningCheck").IsVisible, "menu state reflects visible warnings");
                Call("SetPreview", true);
                await Task.Delay(140);
                Assert(Warnings() is [{ Kind: MuriKind.外键, Actual: not null, Candidate: not null }, { Hands: 3 }], "preview adds dynamic evidence");
                Call("SetPreview", false);
                Assert(!Find<Button>("WarningJump").IsVisible && warningPanel.IsVisible &&
                    Find<TextBlock>("WarningCount").Text!.Contains("1/2"), "fold survives updated analysis");
                Click(foldWarning);
                double wx = (float)Call("X", .5)!;
                double wy = (float)w.GetType().GetProperty("Top", flags)!.GetValue(w)! - 8;
                HoverRuler(wx, wy);
                await Task.Delay(100);
                Assert(Get<MuriIssue?>("_hoverWarning")?.Kind == MuriKind.外键, "waveform warning hover");
                Snapshot("warning-hover", scale);
                Gesture(timeline, new(wx, wy), new(wx, wy));
                Assert(Get<double>("_seconds") == .5 && code.SelectedText == "2", "warning links note and source");
                Assert(Find<TextBlock>("WarningCount").Text == "高风险  1/2" && warningPresenter.Warnings.Length == 5,
                    "merged risk and all participants underlined");
                Click(Find<Button>("NextWarning"));
                Assert(Get<double>("_seconds") == 1.2 && !checkChart.CanUndo, "next warning");
                Click(Find<Button>("EarlierWarning"));
                Assert(code.SelectedText == "2", "timeline previous warning");
                Send(Key.F8);
                Assert(code.SelectedText == "5", "Simai next warning shortcut");
                Click(Find<Button>("OpenWarnings"));
                await Task.Delay(140);
                var warningWindow = Get<WarningWindow>("_warningWindow");
                var problemList = warningWindow.FindControl<ListBox>("Problems")!;
                Assert(warningWindow.IsVisible && !Find<Grid>("ModalLayer").IsVisible && Find<Grid>("Layout").IsEnabled &&
                    !Get<bool>("_busy") && problemList.ItemCount == 2, "modeless list");
                problemList.SelectedIndex = 0;
                Assert(code.SelectedText == "2" && Get<double>("_seconds") == .5 && warningWindow.IsVisible, "selection keeps list open");
                Click(Find<Button>("LaterWarning"));
                Assert(problemList.SelectedIndex == 1 && code.SelectedText == "5", "list follows editor");
                Snapshot("warnings", scale);
                Set("_settings", new StudioSettings(CheckTiming.Manual, CheckTiming.Save));
                Call("ResetSong", checkChart, null, "手动检测", null, null);
                Call("SetPreview", true);
                await Task.Delay(210);
                Assert(Warnings().Length == 0 && problemList.ItemCount == 0 && warningWindow.IsVisible, "list clears across changes");
                Call("SetPreview", false);
                checkMenu.Items.OfType<MenuItem>().Single(m => m.Header as string == "静态无理检测")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                await Task.Delay(100);
                Assert(Warnings().Length == 1, "manual static");
                Call("AnalyzeOn", CheckTiming.Save);
                await Task.Delay(100);
                Assert(Warnings().Length == 2, "save triggers dynamic");
                Set("_settings", new StudioSettings(CheckTiming.Edit, CheckTiming.Edit));
                Call("ResetSong", checkChart, null, "旧检测", null, null);
                Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(120){4}1,E")), null, "切换工程", null, null);
                await Task.Delay(250);
                Assert(Warnings().Length == 0 && !warningNav.IsVisible && !warningPanel.IsVisible && warningPresenter.Warnings.Length == 0,
                    "cancel stale analysis");
                Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse(
                    "&title=触区练习\r\n&inote_5=(150){4}1,2,3,4,\r\n5/B1/B3,,,,E")), null, "触区练习", null, null);
                await Task.Delay(290);
                Click(Find<Button>("WarningJump"));
                await Task.Delay(90);
                Assert(code.SelectedText == "B3" && Find<TextBlock>("WarningDetail").Text!.StartsWith("第 2 行") &&
                    Warnings() is [{ Informational: true, HandHint: not null }] && warningPresenter.Warnings.Length == 3,
                    "CRLF body coordinates and shared touch hint");
                Snapshot("shared-touch", scale);
                Assert(problemList.ItemCount == 1 && warningWindow.FindControl<TextBlock>("Reason")!.Text!.Contains("横扫"),
                    "modeless list refreshes and explains swipe");
                using (var bitmap = new RenderTargetBitmap(new PixelSize((int)(warningWindow.Bounds.Width * scale),
                    (int)(warningWindow.Bounds.Height * scale)), new Vector(96 * scale, 96 * scale)))
                {
                    bitmap.Render(warningWindow);
                    bitmap.Save(Output("warning-window.png"), new PngBitmapEncoderOptions());
                }
                int checkAt = Array.IndexOf(args, "--touch-chart");
                if (checkAt >= 0)
                {
                    var sample = SimaiDocument.FromBytes(await File.ReadAllBytesAsync(args[checkAt + 1]));
                    Call("ResetSong", new SimaiDocumentEditor(sample), null, "只读对照", null, null);
                    await Task.Delay(400);
                    Assert(Warnings().Length == 0 && warningPresenter.Warnings.Length == 0, "easy centre hold is silent");
                    Snapshot("touch-chart", scale);
                    Call("ResetSong", new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(150){4}5/B1/B3,E")),
                        null, "触区练习", null, null);
                    await Task.Delay(300);
                }
                double savedWidth = w.Width;
                foreach (var width in new[] { 920, 1120, 1250 })
                {
                    w.Width = width;
                    await Task.Delay(120);
                    var speedBox = Find<ComboBox>("Speed");
                    double right = speedBox.TranslatePoint(new Point(speedBox.Bounds.Width, 0), w)!.Value.X;
                    Assert(right <= warningNav.TranslatePoint(default, w)!.Value.X &&
                        Find<Button>("More").TranslatePoint(new Point(30, 0), w)!.Value.X <= w.Bounds.Width, "warning controls fit " + width);
                    if (width == 920) Snapshot("warning-compact", scale);
                }
                w.Width = savedWidth;
                await Task.Delay(100);
                warningWindow.Close();
                Assert(Get<WarningWindow?>("_warningWindow") == null, "release list on close");
                Set("_settings", new StudioSettings());
                Console.WriteLine("Timing hierarchy, warning hover, navigation, issue list and stale cancellation OK");
                var touchChart = new SimaiDocumentEditor(SimaiDocument.Parse(
                    "&inote_5=(120){4}1/5,A1/A2/A3/A4/A5/A6/A7/A8/B1/B2/B3/B4/B5/B6/B7/B8,Ch[4:1]/A1h[4:2],E"));
                Call("ResetSong", touchChart, null, "触区测试", null, null);
                foreach (bool byType in new[] { false, true })
                {
                    Call("GroupTracks", byType);
                    await Task.Delay(110);
                    var rows = Get<List<int>>("_rows");
                    Assert(rows.Count == (byType ? 6 : 10) && rows.Count(l => l == (byType ? 14 : 9)) == 1 &&
                        rows.Count(l => l == (byType ? 15 : 10)) == 1, "one lane per touch family");
                    Assert(Get<System.Collections.ICollection>("_hits").Count == 5, "one head per touch family, one longest hold tail");
                    foreach (var (time, expected) in new[] { (.5, 16), (1d, 2) })
                    {
                        var pos = new Point((float)Call("X", time)!, (float)Call("Y", rows.Count - (expected == 16 ? 1 : 0))!);
                        Gesture(timeline, pos, pos);
                        Assert(touchChart.Selected.Count == expected, "touch icon selects every source note");
                    }
                    Assert(touchChart.Document.Difficulties[0].Notes.Count == 20, "touch source preserved");
                    Snapshot(byType ? "touch-type" : "touch-key", scale);
                }
                Call("GroupTracks", false);
                var sameHead = new SimaiDocumentEditor(SimaiDocument.Parse(
                    "&inote_5=(120){4}1-4[4:1]/1-6[4:1],,,,2-5[4:1]*q6[0.75##0.5],E"));
                Call("ResetSong", sameHead, null, "等待提示", null, null);
                foreach (bool byType in new[] { false, true })
                {
                    Call("GroupTracks", byType);
                    await Task.Delay(120);
                    string shot = byType ? "wait-type" : "wait-key";
                    Snapshot(shot, scale);
                    Assert(Get<System.Collections.ICollection>("_hits").Count == 7, "wait guides add no hit targets");
                    using var image = SkiaSharp.SKBitmap.Decode(Output(shot + ".png"));
                    int CountDots(double seconds, double y)
                    {
                        var pos = timeline.TranslatePoint(new Point((float)Call("X", seconds)!, y), w)!.Value;
                        int dots = 0;
                        bool lit = false;
                        for (int x = (int)(pos.X * scale); x < (int)((pos.X + 40) * scale); x++)
                        {
                            int row = (int)(pos.Y * scale);
                            bool bright = Enumerable.Range(row - 1, 3).Any(r => image.GetPixel(x, r).Green > 135);
                            if (bright && !lit) dots++;
                            lit = bright;
                        }
                        return dots;
                    }
                    double YAt(int row) => (float)Call("Y", row)!;
                    double offset = (YAt(2) - YAt(1)) / 4;
                    double upper = byType ? YAt(3) : YAt(1) - offset;
                    double lower = byType ? YAt(4) : YAt(1) + offset;
                    Assert(CountDots(.2, upper) >= 6 && CountDots(.2, lower) >= 6, "both waiting paths visible");
                    Assert(CountDots(2.2, byType ? lower : YAt(2)) >= 6, "shared head wait");
                    if (byType) Assert(CountDots(2.2, upper) >= 6, "each branch has its own wait");
                }
                Call("GroupTracks", false);
                var pathChart = new SimaiDocumentEditor(SimaiDocument.Parse(
                    "&inote_5=(120){4}1-3-7[4:3],,,,8-4[4:1]q2[4:1]*-5[4:2],,,E"));
                Call("ResetSong", pathChart, null, "连续星星", null, null);
                Call("SelectNotes", new[] { pathChart.Document.FindNote("5:0") }, true);
                await Task.Delay(125);
                Snapshot("chain-key", scale);
                double joinTime = .5 + 1.5 / (1 + Math.Sqrt(2));
                var middle = new Point((float)Call("X", joinTime)!, (float)Call("Y", 3)!);
                Gesture(timeline, middle, middle);
                Assert(Math.Abs(Get<double>("_seconds") - joinTime) < .00001, "shared path length proportion");
                Gesture(timeline, middle, new Point(middle.X + 10, (float)Call("Y", 4)!));
                Assert(pathChart.Document.FindNote("5:0").Token == "1-4-7[4:3]", "move shared join without changing total");
                Send(Key.Z, KeyModifiers.Control);
                Call("GroupTracks", true);
                Call("SelectNotes", new[] { pathChart.Document.FindNote("5:1") }, true);
                await Task.Delay(125);
                Assert(Get<List<int>>("_rows").Count(row => row == 13) == 3, "separate coincident slide handles and simultaneous paths");
                Snapshot("chain-type", scale);
                Call("GroupTracks", false);
                Call("ResetSong", editor, null, "测试", null, null);
                Call("Seek", 1.75, true);
                await Task.Delay(120);
                var volume = Find<RangeBase>("Volume");
                Assert(w.InputHitTest(volume.TranslatePoint(new Point(36, 14), w)!.Value) == volume, "volume hit target");
                Gesture(volume, new(7, 14), new(42, 14));
                Assert(volume.Value == 50 && Find<TextBlock>("VolumeText").Text == "50%", "volume drag");
                Gesture(timeline, new(111, 35), new(111, 35));
                Assert(volume.Value == 0, "mute");
                Gesture(timeline, new(111, 35), new(111, 35));
                Assert(volume.Value == 50, "restore");
                volume.Value = 78;
                var magnet = Find<ToggleButton>("MarkerSnap");
                Assert(magnet.IsChecked == true && magnet.Bounds.Left > Find<ToggleButton>("Record").Bounds.Left &&
                    magnet.Bounds.Right <= Find<Button>("MarkA").Bounds.Left, "marker magnet default and location");
                magnet.IsChecked = false;
                Call("SaveLayout");
                magnet.IsChecked = true;
                Call("LoadLayout");
                Assert(magnet.IsChecked == false, "saved magnet setting");
                Set("_origin", 10d);
                Gesture(timeline, new(214.5, 9), new(214.5, 9));
                Assert(Math.Abs(Get<double>("_seconds") - 10.5) < .001, "off-screen seek");
                Gesture(timeline, new(214.5, 9), new(214.5, 9), clicks: 2);
                var marks = Get<List<double>>("_marks");
                Assert(marks.Count == 1 && Math.Abs(marks[0] - 10.5) < .001, "create flag");
                Gesture(timeline, new(220.5, 9), new(221, 34));
                Assert(Math.Abs(marks.Single() - 10.5) < .00001, "vertical jitter must not drag");
                Gesture(timeline, new(220.5, 9), new(308, 9), cancel: true);
                Assert(Math.Abs(marks.Single() - 10.5) < .00001, "cancel edge drag");
                Gesture(timeline, new(220.5, 9), new(308, 9));
                Assert(Math.Abs(marks.Single() - 11) < .00001 && Get<double>("_seconds") == 10.5, "retain grab offset and playhead");
                Gesture(timeline, new(312, 9), new(312, 9), right: true);
                Gesture(timeline, new(309, 9), new(344, 9));
                Assert(marks.Count == 2 && Math.Abs(marks[0] - 11) < .00001 && Math.Abs(marks[1] - (11 + 45d / 175)) < .00001, "move nearest flag");
                Gesture(timeline, new(347, 9), new(347, 9), right: true);
                Gesture(timeline, new(302, 9), new(302, 9), clicks: 2);
                Assert(marks.Count == 1 && Math.Abs(Get<double>("_seconds") - 11) < .001, "double-click keeps and seeks flag");
                Gesture(timeline, new(302, 9), new(302, 9), right: true);
                Assert(marks.Count == 0, "right-click removes flag");
                Gesture(timeline, new(302, 9), new(302, 9), right: true);
                Assert(marks.Count == 1 && status.Text!.Contains("再次右键移除"), "right-click adds flag with removal hint");
                Gesture(timeline, new(302, 9), new(302, 9), right: true);
                Assert(marks.Count == 0, "right-click toggles flag");
                magnet.IsChecked = true;
                Gesture(timeline, new(216.25, 9), new(216.25, 9), right: true);
                Assert(Math.Abs(marks.Single() - 10.55) < .00001, "snap flag after tempo change while scrolled");
                Gesture(timeline, new(229.25, 9), new(253.25, 9));
                Assert(Math.Abs(marks.Single() - 10.65) < .00001, "snap from original flag, not edge");
                Call("Seek", 10.81, false);
                Send(Key.P);
                Assert(marks.Count == 2 && Math.Abs(marks[1] - 10.85) < .00001, "P snaps to nearest cell");
                Gesture(timeline, new(240.75, 9), new(275.75, 9));
                Assert(marks.Count == 2 && Math.Abs(marks[0] - 10.65) < .00001, "reject duplicate destination");
                Send(Key.P);
                Assert(marks.Count == 1, "P removes only snapped target");
                magnet.IsChecked = false;
                Gesture(timeline, new(240.75, 9), new(248.75, 9));
                magnet.IsChecked = true;
                Assert(Math.Abs(marks.Single() - (10.65 + 8d / 175)) < .00001, "enabling magnet keeps previous free placement");
                Gesture(timeline, new(248.75, 9), new(248.75, 9), right: true);
                Assert(marks.Count == 0, "remove unsnapped flag");
                Set("_origin", origin);
                Call("Seek", 1.75, true);
                var bpmHandle = Find<Control>("BpmHandle");
                var bpmInput = Find<TextBox>("BpmInput");
                var initial = editor.Document.Text;
                Gesture(bpmHandle, new(10, 6), new(20, 6));
                var map = editor.Document.Difficulties[0].Tempo;
                Assert(map.BpmAt(default) == 120 && map.BpmAt(new Beat(4, 1)) == 152, "drag BPM");
                Assert(TempoAfter(X(1.75)) == 152, "BPM drag updates tempo marker");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == initial, "BPM undo");
                Assert(TempoAfter(X(1.75)) == 150, "undo rebuilds tempo marker");
                Gesture(bpmHandle, new(10, 6), new(10, 6), clicks: 2);
                Assert(bpmInput.IsVisible, "BPM input");
                bpmInput.Text = "149.5";
                bpmInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Assert(editor.Document.Difficulties[0].Tempo.BpmAt(new Beat(4, 1)) == 149.5m, "type BPM");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == initial, "BPM input undo");
                Set("_origin", origin);
                Call("Seek", 1.75, true);
                await Task.Delay(100);
                Console.WriteLine("Volume, mute, off-screen seek, ruler flags and BPM gestures OK");
                var old = editor.Document.Text;
                Send(Key.A);
                foreach (var mods in new KeyModifiers[] { KeyModifiers.Control, KeyModifiers.Alt, KeyModifiers.Alt | KeyModifiers.Control })
                {
                    Gesture(field, Pad(4), Pad(4), mods);
                    Console.WriteLine($"Gesture {mods} => {status.Text}");
                    string token = mods == KeyModifiers.Control ? "4b" : mods == KeyModifiers.Alt ? "4x" : "4bx";
                    Assert(editor.Document.FindNote(editor.Selection!).Token == token, "modifiers");
                    Send(Key.Z, KeyModifiers.Control);
                    Assert(editor.Document.Text == old, "undo");
                }
                Send(Key.B, KeyModifiers.Control);
                Gesture(timeline, new(X(1.75), Y(6)), new(X(1.75), Y(6)), KeyModifiers.Alt);
                Assert(editor.Document.FindNote(editor.Selection!).Token == "6bx", "lock + alt");
                Send(Key.Z, KeyModifiers.Control); Send(Key.B, KeyModifiers.Control);
                Send(Key.V); await Task.Delay(100);
                Gesture(timeline, new(X(.18), Y(1)), new(X(1.38), Y(10)));
                Console.WriteLine($"box {editor.Selected.Count} status {status.Text}");
                Assert(editor.Selected.Count > 1, "box");
                Send(Key.X);
                Assert(editor.Selected.All(id => editor.Document.FindNote(id).Token.Contains('x')), "bulk X");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "bulk undo");
                Call("Seek", 1.75, true); Gesture(field, Pad(3), Pad(4));
                Console.WriteLine($"drag {status.Text} {editor.Selection}");
                Assert(editor.Document.Text != old, "drag");
                Send(Key.Z, KeyModifiers.Control); Assert(editor.Document.Text == old, "drag undo");
                await Task.Delay(180);
                Snapshot("drag", scale);
                if (w.InputHitTest(field.TranslatePoint(Pad(2), w)!.Value) != field) throw new Exception("field click intercepted");
                if (w.InputHitTest(timeline.TranslatePoint(new Point(400, 100), w)!.Value) != timeline) throw new Exception("timeline click intercepted");
                Send(Key.A);
                Gesture(timeline, new(X(1.75), Y(1)), new(X(2.15), Y(5)));
                var tapEnd = editor.Document.FindNote(editor.Selection!);
                Assert(editor.Selected.Count == 1 && tapEnd.Token == "5" && tapEnd.TimeSeconds == 2.15m, "single Tap follows pointer");
                await Task.Delay(100);
                var targetTap = new Point(X(2.15), Y(5));
                Gesture(timeline, targetTap, targetTap);
                Assert(editor.Document.Difficulties[0].Notes.Count(n => n.TimeSeconds == 2.15m && n.Token == "5") == 2,
                    "short press stacks even when selected");
                Send(Key.Z, KeyModifiers.Control);
                await Task.Delay(90);
                async Task LongPressTap(double seconds, bool drift)
                {
                    var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                    var down = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                    Point P(Point p) => timeline.TranslatePoint(p, w)!.Value;
                    timeline.RaiseEvent(new PointerPressedEventArgs(timeline, pointer, w, P(targetTap), 0, down, 0, 1));
                    var jitter = new Point(drift ? 15 : 1, 1);
                    timeline.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, timeline, pointer, w, P(targetTap + jitter), 1, down, 0));
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                    var end = P(new Point(X(2.35), Y(7)));
                    timeline.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, timeline, pointer, w, end, 2, down, 0));
                    timeline.RaiseEvent(new PointerReleasedEventArgs(timeline, pointer, w, end, 3,
                        new PointerPointProperties(0, PointerUpdateKind.LeftButtonReleased), 0, MouseButton.Left));
                }
                Assert(Get<StudioSettings>("_settings").MoveDelay == .4m, "default move delay 400 ms");
                await LongPressTap(.50, false);
                var movedTap = editor.Document.FindNote(editor.Selection!);
                Assert(movedTap.Token == "7" && movedTap.TimeSeconds == 2.35m &&
                    editor.Document.Difficulties[0].Notes.Count == baseDoc.Difficulties[0].Notes.Count + 1, "held same note moves");
                Send(Key.Z, KeyModifiers.Control);
                await Task.Delay(90);
                Set("_settings", new StudioSettings(MoveDelay: .12m));
                await LongPressTap(.21, true);
                Assert(editor.Document.Difficulties[0].Notes.Count == baseDoc.Difficulties[0].Notes.Count + 2, "early movement cancels long press");
                Send(Key.Z, KeyModifiers.Control);
                await Task.Delay(90);
                await LongPressTap(.21, false);
                Assert(editor.Document.Difficulties[0].Notes.Count == baseDoc.Difficulties[0].Notes.Count + 1 &&
                    editor.Document.FindNote(editor.Selection!).TimeSeconds == 2.35m, "adjustable long press");
                Set("_settings", new StudioSettings());
                Send(Key.Z, KeyModifiers.Control);
                Send(Key.Z, KeyModifiers.Control);
                Gesture(timeline, new(X(2.15), Y(5)), new(X(1.75), Y(1)), KeyModifiers.Shift);
                Assert(editor.Selected.Count == 5 && editor.Selected.All(id => editor.Document.FindNote(id).Token.Length == 1), "reverse brush without break");
                Send(Key.Z, KeyModifiers.Control);
                Gesture(timeline, new(X(1.75), Y(1)), new(X(2.15), Y(5)), KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt,
                    capture: "brush-preview");
                Assert(editor.Selected.Count == 5 && editor.Selected.All(id => editor.Document.FindNote(id).Token.EndsWith("bx")), "continuous placement");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "brush undo");
                Send(Key.H);
                Gesture(timeline, new(X(1.55), Y(3)), new(X(1.75), Y(4)), KeyModifiers.Alt);
                Assert(editor.Document.Text == old, "first release does not commit Hold");
                await Task.Delay(100);
                Snapshot("hold-preview", scale);
                Gesture(timeline, new(X(2.55), Y(4)), new(X(2.55), Y(4)));
                var hold = editor.Document.FindNote(editor.Selection!);
                Assert(hold.Token == "4hx[4:2]", "hold drag " + hold.Token);
                Send(Key.V); await Task.Delay(150);
                var bodyPoint = new Point(X(2.15), Y(4));
                Gesture(timeline, bodyPoint, bodyPoint);
                Assert(editor.Selection == hold.Id, "select the middle of a Hold");
                Gesture(timeline, new(X(2.05), Y(3)), new(X(2.25), Y(5)));
                Assert(editor.Selected.Contains(hold.Id), "marquee across Hold body");
                Send(Key.H);
                Gesture(timeline, new(X(2.55), Y(4)), new(X(2.95), Y(4)));
                Assert(editor.Document.FindNote(editor.Selection!).HoldLength?.Seconds == 1.2m, "resize");
                Send(Key.Z, KeyModifiers.Control); Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "resize undo");
                Send(Key.R);
                var holdStart = new Point(X(1.85), Y(10));
                var holdEnd = new Point(X(2.35), Y(10));
                Gesture(timeline, holdStart, holdStart);
                Send(Key.Escape);
                Assert(editor.Document.Text == old && Get<object?>("_hold") == null, "Esc cancels TouchHold");
                Gesture(timeline, holdStart, holdStart);
                Gesture(timeline, holdEnd, holdEnd, right: true);
                Assert(editor.Document.Text == old && Get<object?>("_hold") == null, "right click cancels TouchHold");
                Gesture(timeline, holdStart, holdStart);
                Gesture(timeline, new Point(X(1.65), Y(10)), new Point(X(1.65), Y(10)));
                Assert(editor.Document.Text == old && Get<object?>("_hold") != null, "negative duration keeps draft");
                Gesture(timeline, holdEnd, holdEnd);
                var touchHold = editor.Document.FindNote(editor.Selection!);
                Assert(touchHold.Kind == SimaiNoteKind.TouchHold && touchHold.HoldLength?.Seconds == .5m, "TouchHold two clicks");
                await Task.Delay(100);
                Gesture(timeline, holdEnd, new Point(X(2.55), Y(10)));
                Assert(editor.Document.FindNote(editor.Selection!).HoldLength?.Seconds == .7m, "TouchHold tool resizes tail");
                Send(Key.Z, KeyModifiers.Control); Send(Key.Z, KeyModifiers.Control);
                Send(Key.H);
                Gesture(field, Pad(3), Pad(3));
                Assert(editor.Document.Text == old, "field hold preview");
                Gesture(field, Pad(3), Pad(3));
                Assert(editor.Document.FindNote(editor.Selection!).Kind == SimaiNoteKind.Hold, "field hold confirmed");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "holds undo");
                Send(Key.Q); Call("Seek", 1.75, true);
                Gesture(field, Pad(2), Pad(6), KeyModifiers.Alt | KeyModifiers.Control);
                Assert(editor.Document.FindNote(editor.Selection!).Token == "2bx-6[4:1]", "slide");
                Send(Key.Z, KeyModifiers.Control);
                Send(Key.V);
                code.TextArea.Focus();
                Send(Key.D);
                Assert(!Get<HashSet<Key>>("_held").Contains(Key.D), "typing D must not arm drawing");
                field.Focus();
                Send(Key.D);
                var center = new Point(field.Bounds.Width / 2, field.Bounds.Height / 2);
                Gesture(field, center, Pad(1));
                Gesture(field, Pad(1), center);
                Gesture(field, Pad(1), Pad(1));
                Assert(editor.Document.Text == old, "reject invalid freehand strokes");
                Gesture(field, Pad(1), Pad(3), KeyModifiers.Alt | KeyModifiers.Control, via: [center]);
                KeyUp(Key.D);
                Assert(editor.Selection != null && editor.Document.FindNote(editor.Selection).Token == "1bxv3[4:1]", "freehand V through center");
                Assert(Get<object>("_tool").ToString() == "Select" && !Get<HashSet<Key>>("_held").Contains(Key.D), "D is temporary");
                Send(Key.Z, KeyModifiers.Control);
                Send(Key.W);
                Send(Key.D);
                Gesture(field, Pad(2), Pad(6));
                KeyUp(Key.D);
                Assert(editor.Selection != null && editor.Document.FindNote(editor.Selection).Token == "2w6[4:1]", "explicit Wifi");
                Send(Key.Z, KeyModifiers.Control);
                Send(Key.Q);
                Gesture(field, Pad(1), Pad(1), KeyModifiers.Control);
                Send(Key.D);
                Gesture(field, Pad(1), Pad(1), via: [Pad(2), Pad(3), Pad(4), Pad(5), Pad(6), Pad(7), Pad(8)]);
                KeyUp(Key.D);
                Assert(editor.Selection != null && editor.Document.FindNote(editor.Selection).Token == "1b>1[4:1]", "closed arc with existing head");
                Send(Key.Z, KeyModifiers.Control);
                Send(Key.C);
                Send(Key.D);
                Gesture(field, Pad(1), Pad(4));
                await Task.Delay(110);
                Gesture(field, Pad(3), Pad(6));
                Gesture(field, Pad(4), Pad(6), via: [center + new Point(7, 4)], capture: "freehand-live");
                Gesture(field, Pad(6), Pad(1), cancel: true);
                KeyUp(Key.D);
                var draftChain = Get<object>("_chain");
                Assert(editor.Document.Text == old && (int)draftChain.GetType().GetField("Hover")!.GetValue(draftChain)! == 0,
                    "cancel just one stroke without leaving a ghost segment");
                await Task.Delay(110);
                Snapshot("freehand-chain", scale);
                Send(Key.Enter);
                Assert(editor.Selection != null && editor.Document.FindNote(editor.Selection).Token == "1-4[4:1]v6[4:1]", "freehand chain");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "undo whole freehand chain");
                // Sparse, slightly uneven strokes exercise turns and loops in addition to straight drags.
                var routeMethod = AppType("FieldGeometry").GetMethod("Route")!;
                Send(Key.D);
                foreach (var path in new[] { "-5", "p4", "q6", "pp4", "qq6", "s5", "z5", "V74", "V36" })
                {
                    var route = (SkiaSharp.SKPoint[])routeMethod.Invoke(null, [1, path, 0, null])!;
                    var points = route.Where((_, i) => i % 14 == 0).Select((p, i) => center +
                        new Point(p.X + 9 * Math.Sin(i), p.Y + 7 * Math.Cos(i)) * (field.Bounds.Height / 1140)).ToArray();
                    Gesture(field, Pad(1), Pad(path[^1] - '0'), via: points);
                    Assert(editor.Selection != null && editor.Document.FindNote(editor.Selection).Token == $"1{path}[4:1]", "freehand " + path);
                    Send(Key.Z, KeyModifiers.Control);
                }
                KeyUp(Key.D);
                Console.WriteLine("Q selects stars, D draws single and continuous paths, invalid strokes, cancel and undo OK");
                Send(Key.C);
                Call("SelectTab", 0);
                Gesture(field, Pad(1), Pad(4), KeyModifiers.Control | KeyModifiers.Alt);
                Gesture(field, Pad(7), Pad(7));
                Gesture(field, Pad(2), Pad(2));
                Gesture(field, Pad(7), Pad(7), right: true);
                Assert(editor.Document.Text == old, "drawing and right-click do not touch source");
                await Task.Delay(110);
                Snapshot("chain-draft", scale);
                Send(Key.Enter);
                Assert(editor.Selection != null && editor.Document.FindNote(editor.Selection).Token == "1bx-4[4:1]-7[4:1]", "commit draft");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "undo entire continuous slide");
                Send(Key.C);
                Gesture(field, Pad(1), Pad(1));
                Gesture(field, Pad(2), Pad(2));
                Assert(editor.Document.Text == old, "invalid end rejects only that step");
                Gesture(field, Pad(3), Pad(3));
                Send(Key.Back);
                Send(Key.Escape);
                Assert(editor.Document.Text == old, "cancel continuous slide");
                Send(Key.C);
                var chainControls = Find<StackPanel>("Inspector");
                var chainTiming = chainControls.GetVisualDescendants().OfType<ComboBox>().Single(b => b.ItemCount == 2);
                chainTiming.SelectedIndex = 1;
                var chainShape = chainControls.GetVisualDescendants().OfType<ComboBox>().Single(b => b.ItemCount == 12);
                Gesture(field, Pad(2), Pad(6));
                chainShape.SelectedIndex = 5;
                Gesture(field, Pad(3), Pad(3));
                await Task.Delay(120);
                Snapshot("chain-shared", scale);
                Send(Key.Enter);
                Assert(editor.Selection != null && editor.Document.FindNote(editor.Selection).Token == "2-6p3[4:1]", "shared timing");
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "shared slide undo");
                Send(Key.T);
                Gesture(field, new Point(field.Bounds.Width / 2, field.Bounds.Height / 2), new Point(field.Bounds.Width / 2, field.Bounds.Height / 2));
                Assert(editor.Document.FindNote(editor.Selection!).Token == "C", "touch");
                Send(Key.Z, KeyModifiers.Control);
                Send(Key.V);
                await Task.Delay(130);
                Call("Seek", 1.75, true);
                Send(Key.Q);
                Gesture(timeline, new(X(2.55), Y(6)), new(X(2.65), Y(6)));
                Assert(editor.Document.FindNote("5:6").Branches[0].Segments[0].Duration.Seconds == .5m, "sample segment " + editor.Document.FindNote("5:6").Token);
                Send(Key.Z, KeyModifiers.Control);
                Assert(editor.Document.Text == old, "end move undo");
                Console.WriteLine("Hit targets, Hold/Slide/Touch, tail stretch and multi-segment edit OK");

                w.Width = 940; w.Height = 600;
                await Task.Delay(250);
                CheckModeBar();
                Assert(magnet.IsEffectivelyVisible && Find<ToggleButton>("Record").IsEffectivelyVisible &&
                    magnet.Bounds.Right <= Find<Button>("MarkA").Bounds.Left, "compact marker control");
                CheckTransport();
                Snapshot("compact2");
                Find<ToggleButton>("ZoneMenu").IsChecked = true;
                await Task.Delay(90);
                var guideHeader = Find<ToggleButton>("GuideMenu");
                var lowerEdge = guideHeader.TranslatePoint(new Point(0, guideHeader.Bounds.Height), field)!.Value;
                Assert(lowerEdge.Y <= field.Bounds.Height - 25, "compact preview menus fit above zoom controls");
                Snapshot("compact-layers");
                Find<ToggleButton>("ZoneMenu").IsChecked = false;
                w.Width = 1920 / scale; w.Height = 1080 / scale;
                await Task.Delay(200);
                string folder = Output("run-" + DateTime.Now.ToString("MMdd-HHmmss"));
                Directory.CreateDirectory(folder);
                string wave = Path.Combine(folder, "pulse.wav");
                using (var bw = new BinaryWriter(File.Create(wave)))
                {
                    int frames = 48000 * 6;
                    bw.Write("RIFF"u8); bw.Write(36 + frames * 4); bw.Write("WAVEfmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)2);
                    bw.Write(48000); bw.Write(192000); bw.Write((short)4); bw.Write((short)16); bw.Write("data"u8); bw.Write(frames * 4);
                    var noise = new Random(72);
                    for (int i = 0; i < frames; i++)
                    {
                        var t = i % 19200; var s = (short)(Math.Exp(-t / 2400d) * noise.Next(-4600, 4600)); bw.Write(s); bw.Write(s);
                    }
                }
                Type AppType(string name) => typeof(MainWindow).Assembly.GetType("MaiForge.Desktop." + name)!;
                object Mix(float master, float music, float notes, float answer) => Activator.CreateInstance(
                    AppType("SoundMix"), master, music, notes, answer, Enumerable.Repeat(1f, 11).ToArray())!;
                if (cue.Length > 0)
                {
                    var fixture = SimaiDocument.Parse("&inote_5=(120){4}1/5,E").Difficulties[0];
                    var stream = AppType("Transport").GetNestedType("PreviewStream", flags)!;
                    var clicks = Activator.CreateInstance(stream, null, fixture, 0d, 1d, Mix(1, 0, 0, 0), true, 0d, 0d, 0d, new TimeSignature(6, 8))!;
                    Assert(((long[])stream.GetField("_beats", flags)!.GetValue(clicks)!).Take(3).SequenceEqual([0L, 12000L, 24000L]), "6/8 click spacing");
                    var mixer = Activator.CreateInstance(stream, null, fixture, 0d, 1d, Mix(1, 0, 0, 1), false, .02, 0d, 0d, TimeSignature.CommonTime)!;
                    var data = new byte[cue.Length * 2 + 960 * 4];
                    stream.GetMethod("Read")!.Invoke(mixer, [data, 0, data.Length]);
                    var samples = new short[cue.Length];
                    Buffer.BlockCopy(data, 960 * 4, samples, 0, cue.Length * 2);
                    Assert(data.Take(960 * 4).All(b => b == 0) && samples.SequenceEqual(cue), "answer delay or duplicate chord sample");
                    Console.WriteLine("20 ms answer delay and single cue for simultaneous chord, PCM identical");
                }
                if (args.Contains("--local-media"))
                {
                    foreach (var kind in Enum.GetValues<Cue>())
                    {
                        var sample = (short[])AppType("LocalMedia").GetMethod("Sample")!.Invoke(null, [kind])!;
                        Assert(sample.Any(x => x != 0) && sample.Length % 2 == 0, $"missing {kind}");
                    }
                    var stream = AppType("Transport").GetNestedType("PreviewStream", flags)!;
                    byte[] Simulate(object levels)
                    {
                        var fixture = SimaiDocument.Parse("&inote_5=(120){4}1bx,E").Difficulties[0];
                        var player = Activator.CreateInstance(stream, null, fixture, 0d, 1d, levels, false, 0d, 0d, 0d, TimeSignature.CommonTime)!;
                        var bytes = new byte[24000];
                        stream.GetMethod("Read")!.Invoke(player, [bytes, 0, bytes.Length]);
                        return bytes;
                    }
                    Assert(Simulate(Mix(0, 1, 1, 1)).All(x => x == 0), "master mute");
                    Assert(Simulate(Mix(1, 0, 1, 0)).Any(x => x != 0), "isolated note effects");
                    Assert(Simulate(Mix(1, 1, 0, 0)).All(x => x == 0), "mute effects and answer");
                    Console.WriteLine("11 samples loaded, isolated note and master gain checks passed");
                }
                if (OperatingSystem.IsWindows())
                {
                    Assert(w.StorageProvider.CanOpen && w.StorageProvider.CanSave && w.StorageProvider.CanPickFolder,
                        "system file dialogs available");
                    Console.WriteLine("System picker provider " + w.StorageProvider.GetType().FullName);
                }
                var blank = new SimaiDocumentEditor(SimaiDocument.Parse("&inote_5=(120){4}E"));
                Call("ResetSong", blank, null, "新工程", null, null);
                var files = menuBar.Items.OfType<MenuItem>().Single(m => m.Header as string == "文件");
                var import = files.Items.OfType<MenuItem>().Single(m => m.Header as string == "导入音频");
                import.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                await Task.Delay(70);
                Assert(lastRequest is FilePickerOpenOptions { AllowMultiple: false } request &&
                    request.FileTypeFilter!.Single().Patterns!.SequenceEqual(new[] { "*.wav", "*.ogg", "*.mp3", "*.flac", "*.m4a", "*.aac", "*.opus" }) &&
                    Get<object?>("_track") == null && !Find<Grid>("ModalLayer").IsVisible && !Get<bool>("_busy"), "cancel audio picker");
                nextPath = wave;
                await (Task)Call("Import")!;
                Find<Grid>("Layout").IsEnabled = true;
                var track = Get<object>("_track");
                Assert(Get<SimaiDocumentEditor>("_editor").Document.Metadata.Title == "pulse", "picked audio decoded");
                Console.WriteLine("Import menu, cancellation, audio filter and selected file OK");
                {
                    var stream = AppType("Transport").GetNestedType("PreviewStream", flags)!;
                    var loop = Activator.CreateInstance(stream, track, baseDoc.Difficulties[0], .25, 1d, Mix(1, 1, 0, 0), false, 0d, .25, .5, TimeSignature.CommonTime)!;
                    var firstPass = new byte[12000 * 4];
                    var pass = new byte[firstPass.Length];
                    var read = stream.GetMethod("Read")!;
                    read.Invoke(loop, [firstPass, 0, firstPass.Length]);
                    Assert(firstPass.Any(x => x != 0), "loop test needs audible samples");
                    for (int i = 0; i < 200; i++)
                    {
                        read.Invoke(loop, [pass, 0, 4096]);
                        read.Invoke(loop, [pass, 4096, pass.Length - 4096]);
                        Assert(firstPass.AsSpan().SequenceEqual(pass), "PCM loop drift");
                    }
                    Console.WriteLine("200 PCM loops matched sample for sample");
                }
                Console.WriteLine("Decoded " + track.GetType().GetProperty("Duration")!.GetValue(track) + "s");
                var doc = new SimaiDocumentEditor(SimaiDocument.Parse("&title=折光练习\n&first=0\n&lv_5=13+\n&inote_5=(150){16}\nE\n&inote_6=(120){8}1,2,E\n"));
                Call("ResetSong", doc, null, "新工程", track, null);
                var beforeShift = doc.Document.Text;
                Gesture(timeline, new(300, 35), new(335, 35), KeyModifiers.Shift, cancel: true);
                Assert(doc.Document.Text == beforeShift && !doc.CanUndo, "cancel audio drag");
                Gesture(timeline, new(300, 35), new(300, 35), KeyModifiers.Shift);
                Assert(!doc.CanUndo, "no movement");
                var startOrigin = Get<double>("_origin");
                Gesture(timeline, new(300, 35), new(335, 35), KeyModifiers.Shift);
                Assert(doc.Document.Metadata.FirstBeatSeconds == -.2m && doc.Document.Difficulties[1].Notes[0].TimeSeconds == -.2m, "audio alignment");
                Assert(Math.Abs(Get<double>("_origin") - startOrigin + .2) < .001, "audio drag origin");
                Send(Key.Z, KeyModifiers.Control);
                Assert(doc.Document.Text == beforeShift && Math.Abs(Get<double>("_origin") - startOrigin) < .001, "undo audio");
                Send(Key.Y, KeyModifiers.Control);
                Assert(doc.Document.Metadata.FirstBeatSeconds == -.2m, "redo audio");
                Send(Key.Z, KeyModifiers.Control);
                Assert(doc.Document.Text == beforeShift, "undo audio again");
                Assert(Find<StackPanel>("Levels").Children.Count == 2, "levels");
                code.TextArea.Focus();
                code.SelectAll();
                code.TextArea.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "(150){16}1h[" });
                await Task.Delay(490);
                Assert(doc.Document.Difficulties[0].Notes.Count == 0 && Find<TextBlock>("Syntax").Text!.Contains("草稿"), "protect invalid draft");
                var levels = Find<StackPanel>("Levels");
                Click((Button)levels.Children[1]); await Task.Delay(100);
                Assert(Get<string>("_id") == "6", "level button changes active difficulty");
                Click((Button)levels.Children[0]); await Task.Delay(140);
                Assert(code.Text!.EndsWith("1h["), "draft lost");
                string text = "|| 八键\n(150){16}\n1,2,3,4,5,6,7,8,\n4h[4:1],,,A2,,7,2,8,\n\n|| 星星与触区\n2-6[8:3],,E8,,7,4,,,\n1/5,,2,,3,,4,,\nCh[4:1],,8,,A2,,5,,\n\n|| 绝赞和保护套\n1bx,,2x,,3b,,4,,\n5,,6,,7,,8,,\n1w5[4:1],,,,,,,,\nE\n";
                code.TextArea.Focus();
                code.SelectAll();
                code.TextArea.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });
                await Task.Delay(440);
                Assert(doc.Document.Difficulties[0].Notes.Count > 25 && !Find<Border>("ErrorPanel").IsVisible, "code sync and clear errors");
                field.Focus(); Send(Key.A); Call("Seek", 3.2, true);
                Gesture(field, Pad(3), Pad(3), KeyModifiers.Control | KeyModifiers.Alt);
                Assert(doc.Document.FindNote(doc.Selection!).Token == "3bx", "edit audio chart");
                Send(Key.V); Call("Seek", 1.6, true);
                var selected = doc.Document.Difficulties[0].Notes.Single(n => n.Token == "2-6[8:3]");
                Call("SelectNotes", new SimaiNote[] { selected }, true);
                await Task.Delay(160);
                Gesture(timeline, new(X(2.9), 10), new(X(2.9), 10), clicks: 2);
                await Task.Delay(100);
                Snapshot("editor-1920", scale);
                Gesture(timeline, new(X(2.9), 10), new(X(2.9), 10), right: true);
                var inspector = Find<StackPanel>("Inspector");
                Button[] Markers() => inspector.GetVisualDescendants().OfType<Button>().Where(b => b.Content is StackPanel).ToArray();
                Assert(Markers().Length == 3, "slide property columns");
                T Property<T>(string name) where T : Control => inspector.GetVisualDescendants().OfType<T>()
                    .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);
                SimaiNote CurrentNote() => doc.Document.FindNote(doc.Selection!);
                void UndoProperty() { field.Focus(); Send(Key.Z, KeyModifiers.Control); }
                Click(Property<Button>("等待增加一拍"));
                Assert(CurrentNote().Branches[0].WaitSeconds == .8m, "immediate wait step");
                var lengthInput = Property<TextBox>("时长 / 拍");
                lengthInput.Focus();
                lengthInput.Text = "2.25";
                await Task.Delay(360);
                Assert(lengthInput.IsFocused && CurrentNote().Branches[0].Segments[0].Duration.Seconds == .9m, "fractional slide duration without losing focus");
                Click(Property<Button>("时长减少一拍"));
                Assert(CurrentNote().Branches[0].Segments[0].Duration.Seconds == .5m, "immediate focused step retains fraction");
                lengthInput.Text = "0";
                await Task.Delay(340);
                Assert(lengthInput.Classes.Contains("invalidValue") && CurrentNote().Branches[0].Segments[0].Duration.Seconds == .5m, "reject zero duration");
                lengthInput.Text = "1.25";
                field.Focus();
                for (int i = 0; i < 3; ++i) UndoProperty();
                Assert(CurrentNote().Token == selected.Token, "each step undoes once");
                await Task.Delay(100);
                var shapeList = inspector.GetVisualDescendants().OfType<ComboBox>().Single(b => b.ItemCount == Notation.Shapes.Length);
                shapeList.IsDropDownOpen = true;
                await Task.Delay(130);
                var option = (ComboBoxItem)shapeList.Items[5]!;
                var hoverPointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                option.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, option, hoverPointer, w, new Point(0,0), 1,
                    new PointerPointProperties(0, PointerUpdateKind.Other), 0));
                Assert(Get<(ComboBoxItem, SkiaSharp.SKPoint[][])?>("_shapePreview")?.Item1 == option &&
                    CurrentNote().Token == selected.Token, "shape hover without commit");
                await Task.Delay(90);
                Snapshot("shape-hover", scale);
                shapeList.IsDropDownOpen = false;
                Assert(Get<object?>("_shapePreview") == null && CurrentNote().Token == selected.Token, "close clears preview");
                shapeList.SelectedIndex = 5;
                Assert(CurrentNote().Token == "2p6[8:3]", "choice updates immediately");
                UndoProperty();
                await Task.Delay(80);
                var positionInput = Property<TextBox>("起拍");
                positionInput.Focus();
                positionInput.Text = "4.25";
                positionInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Assert(CurrentNote().SlotBeat == new Beat(17, 4), "instant snapped beat");
                var keyBoxes = inspector.GetVisualDescendants().OfType<ComboBox>().Where(b => b.ItemCount == 8).ToArray();
                keyBoxes[1].SelectedIndex = 4;
                Assert(CurrentNote().Token == "2-5[8:3]", "end key after moving beat");
                UndoProperty();
                UndoProperty();
                Assert(CurrentNote().Token == selected.Token && CurrentNote().SlotBeat == selected.SlotBeat, "undo key and start beat");
                foreach (string touchToken in new[] { "Ch[4:1]", "A2" })
                {
                    var touchNote = doc.Document.Difficulties[0].Notes.First(n => n.Token == touchToken);
                    Call("SelectNotes", new SimaiNote[] { touchNote }, true);
                    await Task.Delay(80);
                    Assert(Markers().Length == 3, "firework column");
                    Click(Markers()[2]);
                    Assert(Notation.Flags(CurrentNote().Token).HasFlag(NoteFlags.Firework), "firework activated");
                    await Task.Delay(90);
                    if (touchToken.StartsWith("C")) Snapshot("firework", scale);
                    UndoProperty();
                }
                Call("SelectNotes", new SimaiNote[] { doc.Document.FindNote(selected.Id) }, true);
                await Task.Delay(90);
                Console.WriteLine("Live timing, shape hover, commit, firework and undo OK");
                for (int i = 0; i < 3; i++) Markers()[i].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var marked = Notation.Flags(doc.Document.FindNote(doc.Selection!).Token);
                Assert(marked.HasFlag(NoteFlags.Break | NoteFlags.Ex | NoteFlags.SlideBreak), "slide markers");
                await Task.Delay(130);
                Snapshot("marked", scale);
                for (int i = 0; i < 3; i++) Send(Key.Z, KeyModifiers.Control);
                Assert(doc.Document.FindNote(selected.Id).Token == selected.Token, "markers undo");
                Call("SelectNotes", Array.Empty<SimaiNote>(), true);
                var propertiesTab = Find<ToggleButton>("Properties");
                var batchTab = Find<ToggleButton>("Batch");
                var projectTab = Find<ToggleButton>("Project");
                Assert(projectTab.IsChecked == true && !propertiesTab.IsVisible, "no inert properties tab");
                await Task.Delay(130);
                Assert(batchTab.Bounds.X < 6 && Math.Abs(batchTab.Bounds.Width - projectTab.Bounds.Width) < 1,
                    "remaining inspector tabs fill the header");
                Snapshot("empty", scale);
                Call("SelectTab", 1);
                Assert(batchTab.IsChecked == true && !propertiesTab.IsVisible, "no properties on empty batch");
                Send(Key.Q);
                Assert(propertiesTab.IsVisible && propertiesTab.IsChecked == true, "placement options available");
                Send(Key.V);
                Call("SelectNotes", new SimaiNote[] { selected }, true);
                Assert(propertiesTab.IsVisible && propertiesTab.IsChecked == true, "selection switches inspector");
                Call("GroupTracks", true); await Task.Delay(90);
                Snapshot("bytype", scale);
                var assigned = Get<Dictionary<string, int>>("_assigned");
                var chord = doc.Document.Difficulties[0].Notes.Where(n => n.TimeSeconds == 2.4m).ToList();
                Assert(chord.Count == 2 && chord.Select(n => assigned[n.Id]).Distinct().Count() == 2, "type lanes");
                Call("GroupTracks", false);
                Call("SetPreview", true); await Task.Delay(100);
                Snapshot("playback");
                Call("SetPreview", false);
                var modal = Find<Grid>("ModalLayer");
                var panel = Find<Grid>("Layout");
                void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                void Switch(string name, bool on)
                {
                    var toggle = Find<ToggleButton>(name);
                    toggle.IsChecked = on;
                    Click(toggle);
                }
                var mixSheet = (Task)Call("VolumeSettings")!;
                await Task.Delay(150);
                var sliders = modal.GetVisualDescendants().OfType<RangeBase>().Where(c => c.GetType().Name == "VolumeBar").ToArray();
                var auditions = modal.GetVisualDescendants().OfType<Button>().Where(b => b.Content as string == "▷").ToArray();
                Assert(sliders.Length == 14 && auditions.Length == 11, "mix controls");
                var oldVolume = volume.Value;
                sliders[1].Value = 41;
                Assert(Math.Abs(volume.Value - 41) < .001, "live gain");
                sliders[4].Value = 72;
                Click(auditions[1]);
                await Task.Delay(120);
                Snapshot("mix", scale);
                Get<Action>("_dismiss")(); await mixSheet;
                Assert(Math.Abs(volume.Value - oldVolume) < .001, "restore gain");
                mixSheet = (Task)Call("VolumeSettings")!;
                await Task.Delay(120);
                Get<Action>("_acceptSheet")(); await mixSheet;
                Call("LoadSoundSettings");
                Assert(Math.Abs(volume.Value - oldVolume) < .001, "saved gain");

                Call("SelectTab", 2);
                var headings = inspector.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text).ToList();
                Assert(new[] { "曲目", "节奏", "难度与媒体" }.All(headings.Contains) &&
                    !inspector.GetVisualDescendants().OfType<ToggleButton>().Any(b => b.Content as string == "节奏"), "unified project sections");
                await Task.Delay(90);
                Snapshot("timing", scale);
                Call("SelectNotes", doc.Document.Difficulties[0].Notes.Where(n => !Notation.IsSlide(n)).Take(16).ToArray(), true);
                Call("SelectTab", 1);
                await Task.Delay(90);
                Snapshot("batch", scale);
                Button Operation(string name) => inspector.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name);
                Button MarkerAction(string name) => inspector.GetVisualDescendants().OfType<Button>()
                    .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);
                Assert(!MarkerAction("绝赞还原").IsEnabled && MarkerAction("绝赞标记").IsEnabled, "bulk marker availability");
                Assert(!MarkerAction("无头星标记").IsEnabled, "non-slide selection");
                Click(inspector.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "变换"));
                await Task.Delay(90);
                Snapshot("transform", scale);
                Assert(!Operation("前移一格").IsEnabled && Operation("长按转连打").IsEnabled, "time and hold availability");
                Click(Operation("星星"));
                Call("SelectNotes", new[] { selected }, true);
                Assert(!Operation("合成连续星星").IsEnabled && !Operation("拆分同头星").IsEnabled &&
                    Operation("续接星星 / 添加分支").IsEnabled, "single slide availability");
                await Task.Delay(90);
                Snapshot("batch-slide", scale);
                Click(inspector.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "标记"));
                Call("SelectNotes", Array.Empty<SimaiNote>(), true);
                Call("Seek", .47, true);
                var frameSettings = menuBar.Items.OfType<MenuItem>().Single(i => i.Header as string == "配置");
                var frameMenu = frameSettings.Items.OfType<MenuItem>().Single(i => i.Header as string == "主题");
                MenuItem FrameOption(string label) => frameMenu.Items.OfType<MenuItem>()
                    .Single(i => Avalonia.Automation.AutomationProperties.GetName(i) == label);
                void PickFrame(string label) => FrameOption(label).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                Assert(SwitchOn(FrameOption("线")) && !Get<Display>("_display").Layers.KeyNumbers &&
                    frameSettings.Items.OfType<MenuItem>().Any(i => i.Header as string == "从文件加载…"), "frame defaults and file picker");
                PickFrame("无");
                Assert(SwitchOn(FrameOption("无")) && !SwitchOn(FrameOption("线")), "exclusive frame selection");
                PickFrame("点");
                Switch("ZoneMenu", true);
                var opacity = Find<RangeBase>("ZoneOpacity");
                await Task.Delay(130);
                Assert(opacity.IsEffectivelyVisible && opacity.Value == 50 && Find<ToggleButton>("ZoneLabels").IsChecked == false, "layer defaults");
                Switch("Judgement", false);
                Switch("KeyNumbers", true);
                Assert(Find<ToggleButton>("KeyNumbers").IsEffectivelyEnabled &&
                    Get<Display>("_display").Layers is { KeyNumbers: true, Labels: false, Zones: false }, "independent key numbers");
                Assert(!opacity.IsEffectivelyEnabled && Find<ToggleButton>("HitEffects").IsEffectivelyEnabled, "effects independent");
                Switch("Judgement", true);
                Switch("ZoneLabels", true);
                opacity.Value = 74;
                Switch("GuideMenu", true);
                Assert(!opacity.IsEffectivelyVisible && Find<ToggleButton>("Guides").IsEffectivelyVisible &&
                    !Find<ToggleButton>("GuideRings").IsEffectivelyEnabled, "only guide details open");
                Switch("Guides", true);
                await Task.Delay(290);
                Call("LoadPreviewSettings");
                Assert(Find<ToggleButton>("GuideRings").IsEffectivelyEnabled && Get<Display>("_display").Guides &&
                    opacity.Value == 74, "independent layers persist");
                Assert(Get<Display>("_display").Layers is { Skin: BoardSkin.Dots, KeyNumbers: true } && SwitchOn(FrameOption("点")),
                    "frame survives other layer edits and reload");
                PickFrame("线");
                Switch("KeyNumbers", false);
                Snapshot("guides", scale);
                Switch("ZoneMenu", true);
                await Task.Delay(310);
                Snapshot("layers", scale);
                Assert((bool)Call("CloseLayerMenus")! && !opacity.IsEffectivelyVisible, "close layer details");
                Switch("Guides", false);
                Switch("ZoneLabels", false);
                opacity.Value = 50;
                await Task.Delay(110);
                Snapshot("hit", scale);
                Switch("HitEffects", false);
                await Task.Delay(100);
                Snapshot("no-hit", scale);
                Assert(!File.ReadAllBytes(Output("hit.png")).SequenceEqual(File.ReadAllBytes(Output("no-hit.png"))), "effect switch");
                Switch("HitEffects", true);
                await Task.Delay(300);
                Call("LoadPreviewSettings");
                Assert(opacity.Value == 50 && Find<ToggleButton>("HitEffects").IsChecked == true, "layer persistence");
                Console.WriteLine("Layer settings, hit effects, audio alignment, inspector groups, mix UI passed");
                var settings = (Task)Call("StudioPreferences")!;
                await Task.Delay(120);
                var tabs = modal.GetVisualDescendants().OfType<TabControl>().Single();
                Assert(tabs.SelectedIndex == 0 && tabs.ItemCount == 8, "settings pages including Easter eggs");
                tabs.SelectedIndex = 2;
                await Task.Delay(100);
                var timings = modal.GetVisualDescendants().OfType<ComboBox>().ToArray();
                Assert(timings.Length == 2 && timings[0].SelectedIndex == 3 && timings[1].SelectedIndex == 2, "default check frequencies");
                Snapshot("settings-performance", scale);
                timings[0].SelectedIndex = 0;
                timings[1].SelectedIndex = 1;
                tabs.SelectedIndex = 1;
                await Task.Delay(100);
                var delay = modal.GetVisualDescendants().OfType<TextBox>().Single();
                Assert(delay.Text == "0.4", "400 ms setting in editor");
                Snapshot("settings-edit", scale);
                delay.Text = "0";
                Get<Action>("_acceptSheet")();
                Assert(!settings.IsCompleted && modal.IsVisible, "invalid gesture delay cannot be applied");
                delay.Text = "0.25";
                Get<Action>("_acceptSheet")();
                await settings;
                Assert(StudioSettings.Load() == new StudioSettings(CheckTiming.Manual, CheckTiming.Save, .25m), "persist per-user settings");
                settings = (Task)Call("StudioPreferences")!;
                await Task.Delay(100);
                Click(modal.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings-reset-page"));
                Get<Action>("_dismiss")();
                await settings;
                Assert(StudioSettings.Load().MoveDelay == .25m, "cancel discards changes");
                settings = (Task)Call("StudioPreferences")!;
                await Task.Delay(100);
                var resetMenu = modal.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings-reset-menu");
                ((MenuItem)resetMenu.ContextMenu!.Items[0]!).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                Assert(modal.Children.Count == 2, "reset all requires confirmation");
                Get<Action>("_acceptSheet")();
                await Task.Delay(100);
                Get<Action>("_acceptSheet")();
                await settings;
                Assert(StudioSettings.Load() == new StudioSettings() && StudioSettings.Load().MoveDelay == .4m, "restore defaults");
                new StudioSettings(MoveDelay: 0m).Save();
                Assert(StudioSettings.Load().MoveDelay == .4m, "bad delay falls back to 400 ms");
                new StudioSettings().Save();
                var preferences = (Task)Call("Preferences")!;
                await Task.Delay(150);
                Assert(modal.IsVisible && !panel.IsEnabled, "sheet focus");
                Snapshot("preferences", scale);
                Get<Action>("_dismiss")(); await preferences;
                Assert(!modal.IsVisible && panel.IsEnabled, "sheet close");
                foreach (var lead in new[] { -3d, 3d, -.375, 0d })
                {
                    var task = (Task)Call("Preferences")!;
                    await Task.Delay(80);
                    var leadBox = modal.GetVisualDescendants().OfType<TextBox>().Single(b =>
                        Avalonia.Automation.AutomationProperties.GetName(b) == "星星提前显示秒数");
                    if (lead == -3)
                    {
                        leadBox.Text = "-3.01";
                        Get<Action>("_acceptSheet")();
                        Assert(!task.IsCompleted && modal.IsVisible, "reject invalid star delay");
                    }
                    leadBox.Text = lead.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Get<Action>("_acceptSheet")();
                    await task.WaitAsync(TimeSpan.FromSeconds(2));
                    Call("LoadPreviewSettings");
                    var loaded = Get<Display>("_display");
                    Assert(loaded.StarLead == lead && (lead != 0 || loaded.StarSeconds > 0), "signed star time persists");
                    var threshold = 4 - loaded.StarSeconds;
                    Assert(!loaded.ShowSlide(4, threshold - .001) && loaded.ShowSlide(4, threshold), "slide visibility boundary");
                }
                var delayedScene = new Scene(SimaiDocument.Parse("&inote_5=(120){4}1-5[4:3],E").Difficulties[0]);
                using (var bitmap = new SkiaSharp.SKBitmap(320, 320))
                using (var canvas = new SkiaSharp.SKCanvas(bitmap))
                using (var ink = new Ink(canvas))
                {
                    byte[] DrawAt(double at, double lead)
                    {
                        canvas.Clear(SkiaSharp.SKColors.Transparent);
                        var style = new Display(StarLead: lead) { Layers = new LayerOptions(Effects: false) };
                        Playfield.DrawNotes(ink, 320, 320, delayedScene, at, style, (Artwork)art);
                        return bitmap.Bytes;
                    }
                    Assert(DrawAt(.74, -.75).All(b => b == 0), "no arrows or moving star before delay");
                    var visible = DrawAt(.76, -.75);
                    Assert(visible.Any(b => b != 0) && visible.SequenceEqual(DrawAt(.76, 0)), "delayed star at real progress");
                }
                Console.WriteLine("Signed slide visibility, preferences and range OK");
                var destination = new TextBox();
                var measure = (Task)Call("TapTempo", destination)!;
                await Task.Delay(100);
                for (int i = 0; i < 3; ++i)
                {
                    Send(Key.Space);
                    w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
                    if (i != 2) await Task.Delay(390);
                }
                await Task.Delay(100);
                Snapshot("tap-tempo", scale);
                Get<Action>("_acceptSheet")();
                await measure.WaitAsync(TimeSpan.FromSeconds(2));
                Assert(double.TryParse(destination.Text, out var tempo) && tempo is > 80 and < 210, "tap tempo");
                Click(Find<Button>("Export"));
                await Task.Delay(120);
                Snapshot("export-chart", scale);
                var exports = Find<Border>("ExportPane");
                var mode = ExportTool(w, "video");
                mode.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(100);
                Snapshot("export-video", scale);
                Click(Find<Button>("EditMode"));
                await Task.Delay(100);
                Assert(!Get<bool>("_busy") && Find<ToggleButton>("EditMode").IsChecked == true, "export returns to editor");
                Click(Find<Button>("ViewMode"));
                Click(Find<Button>("Export"));
                await Task.Delay(100);
                Click(Find<Button>("Export"));
                Assert(exports.IsVisible, "repeat export stays open");
                Call("CloseExport");
                await Task.Delay(100);
                Assert(!modal.IsVisible && Find<ToggleButton>("ViewMode").IsChecked == true, "export returns to preview");
                Click(Find<Button>("EditMode"));
                var repeat = Find<ToggleButton>("Repeat");
                Call("Seek", 1.7, true); Call("SetLoop", true);
                Call("Seek", 1.86, true); Call("SetLoop", false);
                repeat.IsChecked = true;
                Call("TogglePlay");
                await Task.Delay(560);
                var presenter = Get<object>("_presenter");
                int PlayingStart() => (int)presenter.GetType().GetProperty("PlayingStart")!.GetValue(presenter)!;
                Assert(PlayingStart() >= 0, "loop tracking");
                Switch("FollowCode", false);
                Assert(PlayingStart() == -1, "disable tracking");
                Switch("FollowCode", true);
                Assert(PlayingStart() >= 0, "enable tracking");
                var loopTime = Get<double>("_seconds");
                Assert(loopTime >= 1.7 && loopTime < 1.86, "A/B loop");
                Call("TogglePlay");
                repeat.IsChecked = false;
                Set("_loopA", 0d); Set("_loopB", 0d);
                Console.WriteLine($"Internal dialogs, tap tempo {tempo}, loop position {loopTime} OK");
                Assert(PlayingStart() == -1, "stop tracking");
                var selectionBefore = (code.CaretOffset, code.SelectionStart, (code.SelectionStart + code.SelectionLength), code.Text);
                Call("Seek", 2.41, true);
                Call("TogglePlay");
                await Task.Delay(60);
                Snapshot("tracking", scale);
                Assert(PlayingStart() >= 0 && selectionBefore == (code.CaretOffset, code.SelectionStart, (code.SelectionStart + code.SelectionLength), code.Text), "follow preserves caret and text");
                Call("TogglePlay");
                Call("Seek", .2, true); Call("TogglePlay"); await Task.Delay(475);
                var transport = Get<object>("_transport");
                Assert(Find<PathIcon>("PauseSymbol").IsEffectivelyVisible && !Find<PathIcon>("PlaySymbol").IsVisible, "playing icon");
                Console.WriteLine("Playback at " + Get<double>("_seconds") + "s Silent=" + transport.GetType().GetProperty("Silent")!.GetValue(transport));
                Assert(Get<double>("_seconds") > .35, "transport");
                Call("TogglePlay");
                Send(Key.R, KeyModifiers.Control);
                await Task.Delay(120);
                Send(Key.D5, KeyModifiers.Control | KeyModifiers.Alt);
                await Task.Delay(150);
                Send(Key.D2);
                Send(Key.Space);
                Assert(doc.Selected.Count == 2 && doc.Document.FindNote(doc.Selection!).Token == "5bx", "take");
                Send(Key.Z, KeyModifiers.Control);
                Send(Key.R, KeyModifiers.Control);
                bool testBackground = args.Contains("--background");
                if (testBackground)
                {
                    var bgPath = Path.Combine(folder, "bga-test.mp4");
                    var proc = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("MAIFORGE_FFMPEG") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaiForge", "tools", "ffmpeg.exe")) { UseShellExecute = false, CreateNoWindow = true };
                    foreach (var a in new[] { "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=7", "-c:v", "libx264", bgPath }) proc.ArgumentList.Add(a);
                    using var background = System.Diagnostics.Process.Start(proc)!;
                    await background.WaitForExitAsync();
                    await (Task)Call("SetVideo", bgPath)!;
                    Call("Seek", 1.6, true); await Task.Delay(600);
                    Snapshot("background");
                }
                ApplyMeter(7, 8);
                Call("Marker");
                var saved = Path.Combine(folder, "重开测试");
                await (Task)Call("WriteProject", saved)!;
                var session = Get<MaiForgeProjectSession>("_session");
                Assert(!session.IsDirty && File.Exists(Path.Combine(saved, "track.wav")), "project");
                await ExportAndWait(w, Path.Combine(folder, "export.zip"), new(ExportKind.Zip));
                await ExportAndWait(w, Path.Combine(folder, "export.txt"), new(ExportKind.Text));
                await (Task)Call("OpenFile", session.ChartPath)!;
                Assert(Get<SimaiDocumentEditor>("_editor").Document.Text == doc.Document.Text, "reopen");
                Assert(Get<object>("_track") != null, "media");
                Assert(Get<List<double>>("_marks").Count == 1, "markers");
                Assert(Get<TimeSignature>("_meter") == new TimeSignature(7, 8), "reopen 7/8");
                using (var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(folder, "export.zip")))
                {
                    Assert(zip.GetEntry("track.wav") != null && zip.GetEntry("maidata.txt") != null, "ZIP contents");
                    Assert(zip.Entries.Count == (testBackground ? 3 : 2), "unexpected archive entries");
                }
                Assert(File.ReadAllBytes(session.ChartPath).SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "export.txt"))), "text export changed chart");
                if (testBackground) Assert(File.Exists(Path.Combine(saved, "pv.mp4")), "background missing");
                var adx = Path.Combine(folder, "export.adx");
                await ExportAndWait(w, adx, new(ExportKind.Adx));
                using (var archive = System.IO.Compression.ZipFile.OpenRead(adx))
                    Assert(archive.GetEntry("chart.json") != null && archive.GetEntry("track.ogg") != null, "adx entries");
                var exported = Path.Combine(folder, "folder");
                Directory.CreateDirectory(exported);
                await ExportAndWait(w, exported, new(ExportKind.Folder));
                Assert(File.Exists(Path.Combine(exported, "maidata.txt")) && File.Exists(Path.Combine(exported, "track.wav")), "folder export");
                nextPath = exported;
                await (Task)Call("OpenFolder")!;
                Assert(lastRequest is FolderPickerOpenOptions { AllowMultiple: false }, "project folder picker");
                panel.IsEnabled = true;
                Assert(Get<MaiForgeProjectSession>("_session").RootDirectory == exported, "bind original folder");
                Assert(await ((Task<bool>)Call("SaveProject", false)!).WaitAsync(TimeSpan.FromSeconds(5)) &&
                    !modal.IsVisible && status.Text!.Contains(exported), "save in place without confirmation");
                panel.IsEnabled = true;
                foreach (string path in new[] { Path.Combine(folder, "export.zip"), adx })
                {
                    var bytes = await File.ReadAllBytesAsync(path);
                    nextPath = path;
                    await (Task)Call("Open")!;
                    Assert(lastRequest is FilePickerOpenOptions projectRequest &&
                        projectRequest.FileTypeFilter!.Single().Patterns!.SequenceEqual(new[] { "*.txt", "*.zip", "*.adx" }), "project filter");
                    var temp = Get<string>("_archiveRoot");
                    Assert(Get<object?>("_session") == null && Directory.Exists(temp), "detached");
                    Assert(Get<SimaiDocumentEditor>("_editor").Document.Text == doc.Document.Text && Get<object>("_track") != null, "import package");
                    Assert(!await (Task<bool>)Call("SaveProject", false)! && Directory.Exists(temp), "cancel detached save as");
                    string target = Path.GetExtension(path).TrimStart('.') + "-saved";
                    nextPath = path == adx ? Directory.CreateDirectory(Path.Combine(folder, target)).FullName : folder;
                    var save = (Task<bool>)Call("SaveProject", false)!;
                    await Task.Delay(130);
                    Assert(lastRequest is FolderPickerOpenOptions, "save as folder picker");
                    if (path != adx)
                    {
                        var name = modal.GetVisualDescendants().OfType<TextBox>().Single();
                        name.Text = target;
                        Get<Action>("_acceptSheet")();
                        await Task.Delay(110);
                    }
                    Assert(modal.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text?.Contains(target) == true), "confirm target");
                    if (path == adx) Snapshot("confirm", scale);
                    Get<Action>("_acceptSheet")();
                    Assert(await save.WaitAsync(TimeSpan.FromSeconds(10)), "package save as");
                    panel.IsEnabled = true;
                    Assert(File.Exists(Path.Combine(folder, target, path == adx ? "track.ogg" : "track.wav")) && !Directory.Exists(temp), "release extracted media");
                    var original = await File.ReadAllBytesAsync(path);
                    Assert(bytes.SequenceEqual(original), "archive changed");
                }
                nextPath = Path.Combine(folder, "adx-saved");
                await ((Task)Call("OpenFolder")!).WaitAsync(TimeSpan.FromSeconds(10));
                panel.IsEnabled = true;
                Assert(Get<MaiForgeProjectSession>("_session").RootDirectory == Path.Combine(folder, "adx-saved"), "reopen project folder");
                Click(Find<Button>("Export"));
                await Task.Delay(80);
                Click(ExportTool(w, "chart"));
                await Task.Delay(80);
                Click(exports.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "ADX"));
                var pick = exports.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "export-path");
                bool DestinationIs(string path) => ToolTip.GetTip(pick) is string hint && hint.EndsWith(path, StringComparison.Ordinal);
                Assert(DestinationIs(Path.Combine(Environment.CurrentDirectory, "outputs", "折光练习", "折光练习.adx")), "project-specific destination");
                Click(pick);
                await Task.Delay(100);
                Assert(exports.IsVisible && !modal.IsVisible && lastRequest is FilePickerSaveOptions { DefaultExtension: "adx" } saveOptions &&
                    saveOptions.SuggestedFileName == "折光练习.adx" && saveOptions.FileTypeChoices!.Single().Patterns!.Single() == "*.adx",
                    "cancel keeps export page, suggested file name and type");
                nextPath = adx;
                Click(pick);
                await Task.Delay(100);
                Assert(DestinationIs(adx), "existing file selectable");
                var replace = (Task)Call("QueueOutput")!;
                await Task.Delay(90);
                Click(modal.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "取消"));
                await replace;
                string chosen = Path.Combine(folder, "自选输出");
                nextPath = chosen;
                Click(pick);
                await Task.Delay(110);
                Assert(exports.IsVisible && !modal.IsVisible && DestinationIs(chosen + ".adx") &&
                    !File.Exists(chosen + ".adx"), "extension added before export");
                Snapshot("adx", scale);
                await (Task)Call("QueueOutput")!;
                await Get<ExportQueue>("_exports").Idle.WaitAsync(TimeSpan.FromSeconds(10));
                Click(Find<Button>("EditMode"));
                panel.IsEnabled = true;
                Assert(File.Exists(chosen + ".adx"), "export through UI");
                Console.WriteLine("Folder binding, ZIP, ADX, archive save as and source preservation OK");
                string video = Path.Combine(folder, "preview.mp4");
                await CheckCancelledExport(w, video);
                int iterations = args.Contains("--bench-export") ? 3 : 1;
                for (int run = 0; run < iterations; run++)
                {
                    string moviePath = run == 0 ? video : Path.Combine(folder, $"preview-{run}.mp4");
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    await ExportAndWait(w, moviePath, new(ExportKind.Mp4, 1920, 1080, testBackground ? 30 : 60,
                        testBackground ? null : (SoundMix)Mix(1, .78f, .45f, .30f)));
                    Console.WriteLine($"Export time {watch.Elapsed.TotalSeconds:F3}s  {moviePath}");
                }
                Assert(!modal.IsVisible && !Directory.GetFiles(folder, ".render-*").Any(), "export cleanup");
                Console.WriteLine("Exported " + video + " " + new FileInfo(video).Length);
                Assert(new FileInfo(video).Length > 5000, "video");

                w.Close();
                Environment.ExitCode = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { cts.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(cts.Token);
    }
}
