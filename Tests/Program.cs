using System.Diagnostics;
using System.Text.RegularExpressions;
using SinmaiAssist.Cheat;

internal static class Program
{
    private static int _checks;
    private static readonly uint[,] Scores = new uint[6, 15];
    private static readonly decimal[] Bounds = { 0, 50, 60, 70, 75, 80, 90, 94, 97, 98, 99, 99.5m, 100, 100.5m, 101 };

    private static void Main(string[] args)
    {
        ConfigChecks.Run();
        InfoChecks.Run();
        RuntimeChecks.Run();
        BatchChecks.Run();
        BatchInterfaceChecks.Run();
        AudioChecks.Run();
        uint[][] rows = {
            new uint[] {0,250,400,400,400,500,500,500,500,500,400,400,400,250,0},
            new uint[] {0,500,800,800,800,1000,1000,1000,1000,1000,800,800,800,500,0},
            new uint[] {0,750,1200,1200,1200,1500,1500,1500,1500,1500,1200,1200,1200,750,0},
            new uint[] {0,1000,1250,1500,2000,2500,2500,2500,2500,2500,2000,1500,1250,1000,0},
            new uint[] {0,250,400,400,400,500,500,500,500,500,400,400,400,250,0},
            new uint[] {0,30,40,40,40,50,75,100,75,50,40,40,40,30,0}
        };
        for (int k = 0; k < 6; k++) for (int t = 0; t < 15; t++) Scores[k, t] = rows[k][t];
        TestFixedJudgements();
        TestTheoryTargets();
        TestRealisticDistribution();
        TestDxScoreControl();
        if (args.Length > 0) { NativeChecks.Run(args[0]); VerifyGameTable(args[0]); }
        if (args.Length > 1) TestRealCharts(args[1]);
        if (args.Length > 2)
        {
            InfoChecks.VerifyBinary(args[2], Path.Combine(Path.GetDirectoryName(args[0]), "AMDaemon.NET.dll"), args.Length > 3 ? args[3] : null);
            NativeChecks.CheckSignatures(args[2],args[0]);
        }

        // Exhaustive oracle, including EX, BREAK, BreakSlide, BreakHold, TouchHold, and ExSlide:
        // compare narrow intervals against every legal native judgement combination.
        foreach (var kinds in new[] { new[] {0}, new[] {3}, new[] {0,3}, new[] {1,4,3}, new[] {2,0,3} })
        foreach (bool ex in new[] {false, true})
        foreach (MinimumCombo combo in Enum.GetValues<MinimumCombo>())
        {
            var notes = kinds.Select((k, i) => new ScorePlanner.Note { Index = i, Kind = k, Ex = ex && i == 0 }).ToArray();
            var reachable = Enumerate(notes, combo).Distinct().Order().ToArray();
            foreach (decimal value in reachable)
            {
                decimal lower = Math.Max(0, value - 0.000000001m);
                var result = Generate(notes, lower, value + 0.000001m, combo, 123);
                Check(result.Success, $"missed reachable {value} {combo}");
                Validate(notes, result, lower, value + 0.000001m, combo);
            }
            for (int i = 0; i < Bounds.Length - 1; i++)
            {
                bool possible = reachable.Any(v => v >= Bounds[i] && (i == 13 ? v <= Bounds[i+1] : v < Bounds[i+1]));
                var result = Generate(notes, Bounds[i], Bounds[i+1], combo, 77, i == 13);
                Check(result.Success == possible, $"feasibility mismatch {combo} [{Bounds[i]}, {Bounds[i+1]}]: {result.Error}");
                if (result.Success) Validate(notes, result, Bounds[i], Bounds[i+1], combo, i == 13);
            }
        }
        // Exhaustive oracle for native subtype profiles: BreakSlide, BreakHold, TouchHold, ExSlide.
        foreach (var notes in new[] {
            new[] { new ScorePlanner.Note { Index = 0, Kind = 3, Profile = ScorePlanner.JudgeProfile.Slide }, new ScorePlanner.Note { Index = 1, Kind = 0 } },
            new[] { new ScorePlanner.Note { Index = 0, Kind = 3, Profile = ScorePlanner.JudgeProfile.Hold }, new ScorePlanner.Note { Index = 1, Kind = 1, Profile = ScorePlanner.JudgeProfile.TouchHold } },
            new[] { new ScorePlanner.Note { Index = 0, Kind = 3, Ex = true, Profile = ScorePlanner.JudgeProfile.ExSlide }, new ScorePlanner.Note { Index = 1, Kind = 4, Profile = ScorePlanner.JudgeProfile.Touch } }
        })
        foreach (MinimumCombo combo in Enum.GetValues<MinimumCombo>())
        {
            var reachable = Enumerate(notes, combo).Distinct().Order().ToArray();
            for (int i = 0; i < Bounds.Length - 1; i++)
            {
                bool possible = reachable.Any(v => v >= Bounds[i] && (i == 13 ? v <= Bounds[i+1] : v < Bounds[i+1]));
                var result = Generate(notes, Bounds[i], Bounds[i+1], combo, 91, i == 13);
                Check(result.Success == possible, $"subtype feasibility mismatch {combo} [{Bounds[i]}, {Bounds[i+1]}]: {result.Error}");
                if (result.Success) Validate(notes, result, Bounds[i], Bounds[i+1], combo, i == 13);
            }
        }
        var charts = new[] {
            Enumerable.Range(0, 800).Select(i => new ScorePlanner.Note { Index=i, Kind=i%5, Ex=i%17==0 }).ToArray(),
            Enumerable.Range(0, 3000).Select(i => new ScorePlanner.Note { Index=i, Kind=i%5 }).ToArray(),
            Enumerable.Range(0, 600).Select(i => new ScorePlanner.Note { Index=i, Kind=i%3 }).ToArray()
        };
        var watch = Stopwatch.StartNew();
        int runs = 0;
        foreach (var notes in charts)
        foreach (MinimumCombo combo in Enum.GetValues<MinimumCombo>())
        for (int rank = 0; rank < 14; rank++)
        for (int seed = 0; seed < 5; seed++)
        {
            var result = Generate(notes, Bounds[rank], Bounds[rank+1], combo, seed, rank == 13);
            if (result.Success) Validate(notes, result, Bounds[rank], Bounds[rank+1], combo, rank == 13);
            else Check(!result.Error.Contains("limit"), $"unexpected search timeout: {combo} rank {rank}");
            runs++;
        }
        var sample = charts[0];
        Check(Generate(sample,99,100,MinimumCombo.None,1).Timings.SequenceEqual(Generate(sample,99,100,MinimumCombo.None,1).Timings), "seed reproducibility");
        Check(!Generate(sample,99,100,MinimumCombo.None,1).Timings.SequenceEqual(Generate(sample,99,100,MinimumCombo.None,2).Timings), "randomness");
        var forced = new[] {
            new ScorePlanner.Note {Index=0,Kind=0,ForceMiss=true},
            new ScorePlanner.Note {Index=1,Kind=2,ForceMiss=true},
            new ScorePlanner.Note {Index=2,Kind=4,ForceMiss=true},
            new ScorePlanner.Note {Index=3,Kind=3}
        };
        var forcedResult = Generate(forced,0,101,MinimumCombo.None,3,true);
        Check(forcedResult.Success && (forcedResult.Timings[0] == 0 || forcedResult.Timings[0] == 14) &&
            forcedResult.Timings[1] == 14 && forcedResult.Timings[2] == 14, "forced miss respects native Slide/Touch TooLate");
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Check(!ScorePlanner.Generate(new ScorePlanner.Request {Notes=sample,Scores=Scores,Lower=99,Upper=100},cancel.Token).Success,"cancellation");
        Check(!ScorePlanner.Generate(new ScorePlanner.Request {Notes=sample,Scores=Scores,Lower=99,Upper=100,NodeLimit=0}).Success,"node budget");
        var custom = new ScorePlanner.Request {Notes=sample,Scores=Scores,Lower=98,Upper=99,IncludeUpper=true,PreferUpper=true,Seed=1};
        var customResult=ScorePlanner.Generate(custom);
        Check(customResult.Success,"custom approximate score");
        sample[0].Time=1;
        Validate(sample,customResult,98,99,MinimumCombo.None,true);
        Console.WriteLine($"PASS: {_checks} assertions; {runs} large-chart cases in {watch.ElapsedMilliseconds} ms.");
    }

    private static void TestFixedJudgements()
    {
        var notes=new[]{new ScorePlanner.Note{Index=0,Kind=0,FixedTiming=14},new ScorePlanner.Note{Index=1,Kind=0}};
        var result=Generate(notes,50,50.000001m,MinimumCombo.None,1);
        Check(result.Success && result.Timings[0]==14 && result.Timings[1]>=5 && result.Timings[1]<=9,"fixed miss retained and full-chart denominator used");
        Check(!Generate(notes,99,100,MinimumCombo.None,1).Success,"mid-song unreachable rank rejected");
        Check(!Generate(notes,0,101,MinimumCombo.FC,1).Success,"past miss rejects FC");
        notes[0].FixedTiming=1;
        Check(!Generate(notes,0,101,MinimumCombo.FCPlus,1).Success,"past Good rejects FC+");
        notes[0].FixedTiming=4;
        Check(!Generate(notes,0,101,MinimumCombo.AP,1).Success,"past Great rejects AP");
        notes[0].FixedTiming=7;notes[1].FixedTiming=7;
        Check(Generate(notes,100,101,MinimumCombo.AP,1).Success,"all fixed valid exact result");
        notes[1].FixedTiming=15;
        Check(!Generate(notes,0,101,MinimumCombo.None,1).Success,"invalid fixed timing rejected");
        notes[0].Kind=3;notes[0].FixedTiming=6;notes[1].FixedTiming=null;
        result=Generate(notes,0,101,MinimumCombo.None,22);
        Check(result.Success && result.Timings[0]==6,"fixed BREAK bonus variant retained");
        Console.WriteLine("PASS: mid-song fixed judgements, historical combo restrictions and full-chart scoring denominator.");
    }

    private static void TestTheoryTargets()
    {
        var notes=new[]{new ScorePlanner.Note{Index=0,Kind=0,FixedTiming=5},new ScorePlanner.Note{Index=1,Kind=3}};
        var request=new ScorePlanner.Request{Notes=notes,Scores=Scores,Minimum=MinimumCombo.APPlus,Lower=100.5m,Upper=101,IncludeUpper=true};
        var result=ScorePlanner.Generate(request);
        Check(result.Success&&result.Achievement==101&&result.Timings[0]==5&&result.Timings[1]==7,"AP+ includes non-critical normal Perfect and full BREAK bonus");
        notes[1].FixedTiming=6;
        Check(!ScorePlanner.Generate(request).Success,"BREAK Perfect with partial bonus is not AP+");
        notes[1].FixedTiming=null;request.Minimum=MinimumCombo.AP;request.ExcludeTheory=true;
        result=ScorePlanner.Generate(request);
        Check(result.Success&&result.Achievement<101&&result.Achievement>=100.5m,"ordinary high-rank candidate excludes unselected AP+");
        notes[1].FixedTiming=7;
        Check(!ScorePlanner.Generate(request).Success,"all-fixed theoretical score cannot enter an AP+-excluded draw");
        request.ExcludeTheory=false;request.Minimum=MinimumCombo.APPlus;request.Notes=new[]{new ScorePlanner.Note{Index=0,Kind=0,FixedTiming=6}};
        request.Lower=100;request.Upper=100;request.IncludeUpper=true;
        Check(ScorePlanner.Generate(request).Success,"no-BREAK native theory is 100%, not forced to 101%");
        Console.WriteLine("PASS: AP+ native theoretical-score semantics and exclusion from ordinary probability outcomes.");
    }

    private static void TestRealisticDistribution()
    {
        // Build a realistic 900-note maimai chart: ~500 Tap, ~100 Hold, ~120 Slide, ~140 Touch, ~40 Break (with EX notes).
        var notes = new List<ScorePlanner.Note>();
        void AddKind(int count, int kind, int exEvery = 0)
        {
            for (int i = 0; i < count; i++)
                notes.Add(new ScorePlanner.Note { Index = notes.Count, Kind = kind, Ex = exEvery > 0 && (i % exEvery == 0), Time = notes.Count * 120f });
        }
        AddKind(500, 0, 12);
        AddKind(80, 1, 10);
        for (int i = 0; i < 20; i++)
            notes.Add(new ScorePlanner.Note { Index = notes.Count, Kind = 1, Profile = ScorePlanner.JudgeProfile.TouchHold, Time = notes.Count * 120f });
        AddKind(120, 2, 0);
        AddKind(140, 4, 0);
        AddKind(30, 3, 8);
        for (int i = 0; i < 5; i++)
            notes.Add(new ScorePlanner.Note { Index = notes.Count, Kind = 3, Profile = ScorePlanner.JudgeProfile.Slide, Time = notes.Count * 120f });
        for (int i = 0; i < 5; i++)
            notes.Add(new ScorePlanner.Note { Index = notes.Count, Kind = 3, Profile = ScorePlanner.JudgeProfile.Hold, Time = notes.Count * 120f });
        var chart = notes.ToArray();

        // 1. Narrow custom score intervals such as 100.5 ~ 100.6.
        var intervals = new (decimal lo, decimal hi)[] { (100.5m, 100.6m), (100.1m, 100.2m), (99.0m, 99.2m), (97.0m, 97.5m), (93.0m, 94.0m) };
        foreach (var (lo, hi) in intervals)
        {
            for (int seed = 1; seed <= 8; seed++)
            {
                var res = Generate(chart, lo, hi, MinimumCombo.None, seed, inclusive: true);
                Check(res.Success, $"custom interval [{lo}, {hi}] seed {seed} failed: {res.Error}");
                Validate(chart, res, lo, hi, MinimumCombo.None, inclusive: true);

                int normalPerf = 0, normalCrit = 0, touchPerf = 0, touchCrit = 0, great = 0, good = 0, miss = 0, breakMiss = 0, breakLow = 0;
                for (int i = 0; i < chart.Length; i++)
                {
                    int t = res.Timings[i];
                    if (chart[i].Kind != 3 && t >= 5 && t <= 9) { normalPerf++; if (t == 7) normalCrit++; }
                    if (chart[i].Kind == 4 && t >= 5 && t <= 9) { touchPerf++; if (t == 7) touchCrit++; }
                    if (t >= 2 && t <= 12 && (t < 5 || t > 9)) great++;
                    if (t == 1 || t == 13) good++;
                    if (t == 0 || t == 14) { miss++; if (chart[i].Kind == 3) breakMiss++; }
                    if (chart[i].Kind == 3 && (t == 1 || t == 2 || t == 12 || t == 13)) breakLow++;
                }
                double critRatio = normalPerf > 0 ? (double)normalCrit / normalPerf : 1.0;
                double touchCritRatio = touchPerf > 0 ? (double)touchCrit / touchPerf : 1.0;
                Check(critRatio >= 0.60, $"unrealistic Critical ratio {critRatio:P1} on [{lo}, {hi}]");
                Check(touchCritRatio >= 0.85, $"unrealistic Touch Critical ratio {touchCritRatio:P1} on [{lo}, {hi}]");
                if (lo >= 100.5m)
                {
                    Check(critRatio >= 0.78, $"high-score Critical ratio too low: {critRatio:P1}");
                    Check(breakMiss == 0, $"100.5+ should not have Break Miss (got {breakMiss})");
                    Check(miss <= 1, $"100.5+ should have at most 1 Miss (got {miss})");
                    Check(good <= 2, $"100.5+ should have at most 2 Good (got {good})");
                    Check(breakLow == 0, $"100.5+ should not drop Break to 1000/1250 (got {breakLow})");
                }
                if (lo >= 97.0m && lo <= 99.5m)
                {
                    Check(great > good, $"mid-high score [{lo},{hi}] should have Great ({great}) > Good ({good})");
                    Check(great > miss, $"mid-high score [{lo},{hi}] should have Great ({great}) > Miss ({miss})");
                }
            }
        }

        // Print one sample 100.5-100.6 breakdown for inspection.
        var sample = Generate(chart, 100.5m, 100.6m, MinimumCombo.None, 42, inclusive: true);
        string[] kindNames = { "Tap", "Hold", "Slide", "Break", "Touch" };
        var summaryParts = new List<string>();
        for (int k = 0; k < 5; k++)
        {
            int c = 0, p = 0, gr = 0, gd = 0, m = 0;
            for (int i = 0; i < chart.Length; i++)
            {
                if (chart[i].Kind != k) continue;
                int t = sample.Timings[i];
                if (t == 7) c++;
                else if (t >= 5 && t <= 9) p++;
                else if (t >= 2 && t <= 12) gr++;
                else if (t == 1 || t == 13) gd++;
                else m++;
            }
            summaryParts.Add($"{kindNames[k]}(C:{c},P:{p},Gr:{gr},Gd:{gd},M:{m})");
        }
        Console.WriteLine($"PASS: realistic custom-interval distributions. Sample 100.5-100.6 => {sample.Achievement:0.0000}% | " + string.Join(" ", summaryParts));
    }

    private static void TestDxScoreControl()
    {
        // Build a realistic 801-note chart (non-multiple-of-100 TheoryDxScore = 2403 to test exact integer rounding).
        var notes = new List<ScorePlanner.Note>();
        void AddKind(int count, int kind, int exEvery = 0)
        {
            for (int i = 0; i < count; i++)
                notes.Add(new ScorePlanner.Note { Index = notes.Count, Kind = kind, Ex = exEvery > 0 && (i % exEvery == 0), Time = notes.Count * 120f });
        }
        AddKind(451, 0, 15);
        AddKind(80, 1, 12);
        AddKind(100, 2, 0);
        AddKind(130, 4, 0);
        AddKind(40, 3, 10);
        var chart = notes.ToArray();
        int theoryDx = chart.Length * 3; // 2403

        // 1. All 6 star ranks (0*..5*) with SSS+ (100.5-100.7%) and AP
        for (int star = 0; star <= 5; star++)
        {
            for (int seed = 1; seed <= 4; seed++)
            {
                var req = new ScorePlanner.Request
                {
                    Notes = chart, Scores = Scores, Minimum = MinimumCombo.None,
                    Lower = 100.5m, Upper = 100.7m, IncludeUpper = true,
                    DxMode = DxScoreMode.Stars, DxTargetStars = star, Seed = seed
                };
                var res = ScorePlanner.Generate(req);
                Check(res.Success, $"DX {star}* with 100.5-100.7% seed {seed} failed: {res.Error}");
                Validate(chart, res, 100.5m, 100.7m, MinimumCombo.None, inclusive: true);
                int actualDx = res.Timings.Sum(ScorePlanner.DxPoints);
                Check(actualDx == res.DxScore && res.TheoryDxScore == theoryDx, "DX result matches summed note DX points");
                int nativePercent = (int)((long)actualDx * 100L / theoryDx);
                int actualStar = ScorePlanner.DxStarRank(actualDx, theoryDx);
                Check(actualStar == star && res.DxStars == star, $"expected DX {star}*, got {actualStar}* ({actualDx}/{theoryDx} = {nativePercent}%)");
            }
        }

        // 2. Exact single DX percentages (Min == Max) on non-round TheoryDxScore=2403
        foreach (decimal exactPct in new[] { 80m, 85m, 90m, 93.5m, 95m, 96m, 97.5m, 99m, 100m })
        {
            var req = new ScorePlanner.Request
            {
                Notes = chart, Scores = Scores, Minimum = MinimumCombo.AP,
                Lower = 100.5m, Upper = 101.0m, IncludeUpper = true,
                DxMode = DxScoreMode.Percent, DxLower = exactPct, DxUpper = exactPct, Seed = 17
            };
            var res = ScorePlanner.Generate(req);
            if (exactPct == 100m)
            {
                // With AP and exact 100% DX, every single note must be Critical -> 101.0000%
                Check(res.Success && res.DxScore == theoryDx && res.Achievement == 101m, "exact 100% DX yields all-Critical");
            }
            else
            {
                Check(res.Success, $"exact DX {exactPct}% failed: {res.Error}");
                int actualDx = res.Timings.Sum(ScorePlanner.DxPoints);
                decimal gotPct = actualDx * 100m / theoryDx;
                Check(Math.Abs(gotPct - exactPct) <= 100m / theoryDx + 0.0001m, $"exact DX {exactPct}% landed at {gotPct:0.00}%");
            }
        }

        // 3. DX percentage ranges (e.g. 92%-94%, 95.5%-96.5%)
        foreach (var (dlo, dhi) in new[] { (86m, 89m), (92m, 94m), (95.5m, 96.5m), (97.2m, 98.5m) })
        {
            var req = new ScorePlanner.Request
            {
                Notes = chart, Scores = Scores, Minimum = MinimumCombo.FC,
                Lower = 99.5m, Upper = 100.2m, IncludeUpper = true,
                DxMode = DxScoreMode.Percent, DxLower = dlo, DxUpper = dhi, Seed = 31
            };
            var res = ScorePlanner.Generate(req);
            Check(res.Success, $"DX range [{dlo},{dhi}] failed: {res.Error}");
            Validate(chart, res, 99.5m, 100.2m, MinimumCombo.FC, inclusive: true);
            decimal gotPct = res.DxScore * 100m / theoryDx;
            Check(gotPct >= dlo && gotPct <= dhi, $"DX range [{dlo},{dhi}] landed outside at {gotPct:0.00}%");
        }

        // 4. Challenging DX-upward repair: 99.0-99.2% achievement + 5* DX (97%+)
        var tightUp = ScorePlanner.Generate(new ScorePlanner.Request
        {
            Notes = chart, Scores = Scores, Minimum = MinimumCombo.None,
            Lower = 99.0m, Upper = 99.2m, IncludeUpper = true,
            DxMode = DxScoreMode.Stars, DxTargetStars = 5, Seed = 9
        });
        Check(tightUp.Success && tightUp.DxStars == 5, $"99% + 5* DX repair failed: {tightUp.Error}");
        Validate(chart, tightUp, 99.0m, 99.2m, MinimumCombo.None, inclusive: true);

        // 5. Impossible DX target cleanly rejected (AP+ on all-EX chart cannot be 0* / 80% DX)
        var allEx = Enumerable.Range(0, 20).Select(i => new ScorePlanner.Note { Index = i, Kind = 0, Ex = true }).ToArray();
        var impossible = ScorePlanner.Generate(new ScorePlanner.Request
        {
            Notes = allEx, Scores = Scores, Minimum = MinimumCombo.AP,
            Lower = 100m, Upper = 100m, IncludeUpper = true,
            DxMode = DxScoreMode.Stars, DxTargetStars = 0, Seed = 1
        });
        Check(!impossible.Success && impossible.Error.Contains("DX"), "impossible DX on all-EX AP rejected cleanly");

        Console.WriteLine($"PASS: DX score control (0*-5* stars, exact %, ranges, tight 99%+5* repair, and impossibility checks).");
    }

    private static ScorePlanner.Result Generate(ScorePlanner.Note[] notes, decimal lower, decimal upper, MinimumCombo combo, int seed, bool inclusive=false)
        => ScorePlanner.Generate(new ScorePlanner.Request {Notes=notes,Scores=Scores,Lower=lower,Upper=upper,Minimum=combo,Seed=seed,IncludeUpper=inclusive});

    private static IEnumerable<decimal> Enumerate(ScorePlanner.Note[] notes, MinimumCombo combo)
    {
        var timings = new int[notes.Length];
        var values = new List<decimal>();
        void Visit(int i)
        {
            if (i == notes.Length) { values.Add(Achievement(notes,timings)); return; }
            var profile = ScorePlanner.ResolveProfile(notes[i]);
            for (int t=0;t<15;t++)
            {
                bool allowed = ScorePlanner.NativeAllowed(t, profile);
                allowed &= combo switch {
                    MinimumCombo.None => true,
                    MinimumCombo.FC => t != 0 && t != 14,
                    MinimumCombo.FCPlus => t >= 2 && t <= 12,
                    MinimumCombo.AP => t >= 5 && t <= 9,
                    MinimumCombo.APPlus => t>=5 && t<=9 && Scores[notes[i].Kind,t]==Scores[notes[i].Kind,7] && (notes[i].Kind!=3||Scores[5,t]==Scores[5,7]),
                    _ => false
                };
                if (allowed) {timings[i]=t; Visit(i+1);}
            }
        }
        Visit(0); return values;
    }

    private static decimal Achievement(ScorePlanner.Note[] notes, int[] timings)
    {
        long total=0,bonus=0,got=0,gotBonus=0;
        for (int i=0;i<notes.Length;i++)
        {
            int kind=notes[i].Kind; total+=Scores[kind,7]; got+=Scores[kind,timings[i]];
            if(kind==3) {bonus+=Scores[5,7];gotBonus+=Scores[5,timings[i]];}
        }
        return 100m*got/total+(bonus==0?0:(decimal)gotBonus/bonus);
    }

    private static void Validate(ScorePlanner.Note[] notes, ScorePlanner.Result result, decimal lower, decimal upper, MinimumCombo combo, bool inclusive=false)
    {
        decimal achievement=Achievement(notes,result.Timings);
        Check(Math.Abs(achievement-result.Achievement)<0.000000000001m,"native arithmetic match");
        Check(achievement>=lower && (inclusive?achievement<=upper:achievement<upper),"rank boundary");
        for(int i=0;i<notes.Length;i++)
        {
            int t=result.Timings[i];
            var profile=ScorePlanner.ResolveProfile(notes[i]);
            Check(!notes[i].FixedTiming.HasValue || notes[i].FixedTiming==t,"fixed judgement retained");
            Check(notes[i].FixedTiming.HasValue || ScorePlanner.NativeAllowed(t,profile),$"illegal native timing {t} for profile {profile}");
            if (!notes[i].FixedTiming.HasValue)
            {
                if (notes[i].Kind==2 || profile==ScorePlanner.JudgeProfile.Slide || profile==ScorePlanner.JudgeProfile.ExSlide)
                    Check(t!=0 && t!=5 && t!=6 && t!=8 && t!=9,$"Slide produced impossible timing {t}");
                if (profile==ScorePlanner.JudgeProfile.Touch || profile==ScorePlanner.JudgeProfile.TouchHold)
                    Check(t>=7,$"Touch/TouchHold produced impossible Fast timing {t}");
            }
            Check(!notes[i].Ex || t==0 || t==7 || t==14,"EX rule");
            Check(combo==MinimumCombo.None || (t!=0 && t!=14),"FC rule");
            Check(combo<MinimumCombo.FCPlus || (t!=1 && t!=13),"FC+ rule");
            Check(combo<MinimumCombo.AP || (t>=5 && t<=9),"AP rule");
        }
    }

    private static void VerifyGameTable(string path)
    {
        // SDGB's protected/mixed-mode assembly cannot be executed by CoreCLR.
        // Inspect its IL through ILSpy instead; never launch the game or its initializers.
        var start=new ProcessStartInfo("ilspycmd") {RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false};
        foreach(var arg in new[]{"--disable-updatecheck","-t","NoteScore",Path.GetFullPath(path)}) start.ArgumentList.Add(arg);
        using var process=Process.Start(start);
        string text=process.StandardOutput.ReadToEnd();
        string error=process.StandardError.ReadToEnd();
        process.WaitForExit();
        Check(process.ExitCode==0,"ILSpy inspection: "+error);
        var rows=Regex.Matches(text,@"new JuggeScore\(new uint\[15\]\s*\{([^}]+)\}",RegexOptions.Singleline);
        Check(rows.Count==6,"game table layout");
        for(int kind=0;kind<6;kind++)
        {
            var values=Regex.Matches(rows[kind].Groups[1].Value,@"(\d+)u").Select(m=>uint.Parse(m.Groups[1].Value)).ToArray();
            Check(values.Length==15,"game timing count");
            for(int timing=0;timing<15;timing++) Check(values[timing]==Scores[kind,timing],"game score table");
        }
        Console.WriteLine("Verified all 90 scoring entries against the supplied game assembly.");
    }

    private static void TestRealCharts(string root)
    {
        var mapping=new Dictionary<string,(int Kind,bool Ex,ScorePlanner.JudgeProfile Profile)> {
            ["TAP"]=(0,false,ScorePlanner.JudgeProfile.Tap),["STR"]=(0,false,ScorePlanner.JudgeProfile.Tap),
            ["XTP"]=(0,true,ScorePlanner.JudgeProfile.Ex),["XST"]=(0,true,ScorePlanner.JudgeProfile.Ex),
            ["HLD"]=(1,false,ScorePlanner.JudgeProfile.Hold),["XHO"]=(1,true,ScorePlanner.JudgeProfile.Ex),
            ["SLD"]=(2,false,ScorePlanner.JudgeProfile.Slide),
            ["BRK"]=(3,false,ScorePlanner.JudgeProfile.Break),["BST"]=(3,false,ScorePlanner.JudgeProfile.Break),
            ["BXX"]=(3,true,ScorePlanner.JudgeProfile.Ex),["BHO"]=(3,false,ScorePlanner.JudgeProfile.Hold),
            ["BXH"]=(3,true,ScorePlanner.JudgeProfile.Ex),["BSL"]=(3,false,ScorePlanner.JudgeProfile.Slide),
            ["XBS"]=(3,true,ScorePlanner.JudgeProfile.ExSlide),["TTP"]=(4,false,ScorePlanner.JudgeProfile.Touch),
            ["THO"]=(1,false,ScorePlanner.JudgeProfile.TouchHold)
        };
        int charts=0,cases=0;
        long worst=0;
        foreach(var file in Directory.EnumerateFiles(root,"*_03.ma2",SearchOption.AllDirectories).Where(f=>int.TryParse(Path.GetFileName(f).Split('_')[0],out int id)&&id<100000).Order().Take(12))
        {
            var counts=File.ReadLines(file).Where(l=>l.StartsWith("T_REC_")).Select(l=>l.Split('\t')).ToDictionary(p=>p[0],p=>int.Parse(p[1]));
            if(!counts.TryGetValue("T_REC_ALL",out int total)) continue;
            var notes=new List<ScorePlanner.Note>();
            foreach(var pair in mapping)
                for(int i=0;i<counts.GetValueOrDefault("T_REC_"+pair.Key);i++)
                    notes.Add(new ScorePlanner.Note {Index=notes.Count,Kind=pair.Value.Kind,Ex=pair.Value.Ex,Profile=pair.Value.Profile,Time=notes.Count});
            Check(notes.Count==total,"real chart summary coverage: "+Path.GetFileName(file));
            var array=notes.ToArray();
            foreach(MinimumCombo combo in Enum.GetValues<MinimumCombo>())
            for(int rank=0;rank<14;rank++)
            for(int seed=0;seed<3;seed++)
            {
                var timer=Stopwatch.StartNew();
                var result=Generate(array,Bounds[rank],Bounds[rank+1],combo,seed,rank==13);
                worst=Math.Max(worst,timer.ElapsedMilliseconds);
                Check(result.Success||!result.Error.Contains("limit"),"real chart search timeout");
                if(result.Success) Validate(array,result,Bounds[rank],Bounds[rank+1],combo,rank==13);
                cases++;
            }
            charts++;
        }
        Check(charts>0,"no supported real chart summaries found");
        Console.WriteLine($"Real chart composition checks: {charts} charts, {cases} cases, slowest search {worst} ms.");
    }
    private static void Check(bool value,string message) {if(!value)throw new Exception(message);_checks++;}
}
