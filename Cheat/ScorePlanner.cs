using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace SinmaiAssist.Cheat;

public enum MinimumCombo { None, FC, FCPlus, AP, APPlus }
public enum DxScoreMode { Off, Stars, Percent }

// No Unity/game calls: inputs are copied on the game thread; search runs on a worker.
internal static class ScorePlanner
{
    // Verified against SDGB 1.60.01 Assembly-CSharp.dll: DB.DeluxcorerankrateIDEnum
    // Rank_00=0, Rank_01=85, Rank_02=90, Rank_03=93, Rank_04=95, Rank_05=97.
    private static readonly int[] DxStarMinPercent = { 0, 85, 90, 93, 95, 97, 101 };

    internal enum JudgeProfile
    {
        Auto = 0,
        Tap = 1,
        Hold = 2,
        TouchHold = 3,
        Slide = 4,
        Touch = 5,
        Break = 6,
        Ex = 7,
        ExSlide = 8
    }

    internal sealed class Note
    {
        public int Index;
        public int Kind;
        public bool Ex;
        public JudgeProfile Profile;
        public float Time;
        public bool ForceMiss;
        public int? FixedTiming;
    }

    internal sealed class Request
    {
        public Note[] Notes;
        public uint[,] Scores;
        public MinimumCombo Minimum;
        public decimal Lower, Upper;
        public bool IncludeUpper;
        public bool PreferUpper;
        public bool ExcludeTheory;
        public DxScoreMode DxMode = DxScoreMode.Off;
        public int DxTargetStars = 3;
        public decimal DxLower = 93m;
        public decimal DxUpper = 95m;
        public int Seed;
        public int NodeLimit = 500000;
        public int TimeLimitMs = 1000;
    }

    internal sealed class Result
    {
        public int[] Timings;
        public decimal Achievement;
        public int DxScore;
        public int TheoryDxScore;
        public int DxStars;
        public string Error;
        public bool Success => Timings != null;
    }

    private enum Tier
    {
        Perfect = 0,
        BreakPerfHigh = 1,
        BreakPerfLow = 2,
        GreatHigh = 3,
        GreatMid = 4,
        GreatLow = 5,
        Good = 6,
        Miss = 7
    }

    private sealed class Choice
    {
        public long Loss;
        public int[] Timings;
        public Tier Tier;
        public int MinDx;
        public int MaxDx;
    }

    // Verified against SDGB 1.60.01 Assembly-CSharp.dll: Manager.JudgeResultSt.UpdateScore + NoteJudge.ConvertJudge.
    internal static int DxPoints(int timing)
    {
        if (timing == 7) return 3;
        if (timing >= 5 && timing <= 9) return 2;
        if (timing >= 2 && timing <= 12) return 1;
        return 0;
    }

    // Verified against SDGB 1.60.01 Assembly-CSharp.dll: Process.ResultProcess + GameManager.GetDeluxcoreRank.
    internal static int DxStarRank(int dxScore, int theoryDxScore)
    {
        if (theoryDxScore <= 0 || dxScore <= 0) return 0;
        int percent = (int)((long)dxScore * 100L / theoryDxScore);
        for (int star = 1; star <= 5; star++)
        {
            if (percent < DxStarMinPercent[star]) return star - 1;
        }
        return 5;
    }

    internal static bool ResolveDxBounds(DxScoreMode mode, int targetStars, decimal lowerPct, decimal upperPct,
        int theoryDxScore, out int dxLow, out int dxHigh, out string error)
    {
        dxLow = 0;
        dxHigh = theoryDxScore;
        error = null;
        if (theoryDxScore <= 0)
        {
            error = "Chart has no DX score notes.";
            return false;
        }
        if (mode == DxScoreMode.Off) return true;
        if (mode == DxScoreMode.Stars)
        {
            if (targetStars < 0 || targetStars > 5)
            {
                error = "DX star target must be between 0 and 5.";
                return false;
            }
            dxLow = targetStars == 0 ? 0 : (int)(((long)DxStarMinPercent[targetStars] * theoryDxScore + 99L) / 100L);
            dxHigh = targetStars == 5 ? theoryDxScore : (int)(((long)DxStarMinPercent[targetStars + 1] * theoryDxScore + 99L) / 100L) - 1;
            dxHigh = Math.Min(theoryDxScore, dxHigh);
            if (dxHigh < dxLow)
            {
                error = $"Chart is too short to land in DX {targetStars}* rank.";
                return false;
            }
            return true;
        }
        if (mode == DxScoreMode.Percent)
        {
            if (lowerPct < 0m || upperPct > 100m || lowerPct > upperPct)
            {
                error = "DX score percentage must be in [0, 100] with Min <= Max.";
                return false;
            }
            if (lowerPct == upperPct)
            {
                decimal exact = lowerPct * theoryDxScore / 100m;
                dxLow = Math.Max(0, (int)decimal.Floor(exact));
                dxHigh = Math.Min(theoryDxScore, (int)decimal.Ceiling(exact));
            }
            else
            {
                dxLow = Math.Max(0, (int)decimal.Ceiling(lowerPct * theoryDxScore / 100m));
                dxHigh = Math.Min(theoryDxScore, (int)decimal.Floor(upperPct * theoryDxScore / 100m));
            }
            if (dxHigh < dxLow)
            {
                error = "No achievable integer DX score in this percentage interval.";
                return false;
            }
            return true;
        }
        error = "Unsupported DX score mode.";
        return false;
    }

    public static Result Generate(Request request, CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested) return Fail("Score generation cancelled.");
        if (request.Notes == null || request.Notes.Length == 0 || request.Scores == null ||
            request.Scores.GetLength(0) != 6 || request.Scores.GetLength(1) != 15 ||
            request.Lower < 0 || request.Upper < request.Lower || !Enum.IsDefined(typeof(MinimumCombo), request.Minimum) ||
            !Enum.IsDefined(typeof(DxScoreMode), request.DxMode))
            return Fail("Invalid score plan input.");

        int theoryDx = checked(request.Notes.Length * 3);
        bool dxControlled = request.DxMode != DxScoreMode.Off;
        if (!ResolveDxBounds(request.DxMode, request.DxTargetStars, request.DxLower, request.DxUpper,
            theoryDx, out int dxLow, out int dxHigh, out string dxErr))
            return Fail(dxErr);

        var random = new Random(request.Seed);
        long normal = 0, bonus = 0;
        foreach (var note in request.Notes)
        {
            if (note.Kind < 0 || note.Kind > 4) return Fail("Unsupported note type.");
            normal = checked(normal + request.Scores[note.Kind, 7]);
            if (note.Kind == 3) bonus = checked(bonus + request.Scores[5, 7]);
        }
        if (normal == 0) return Fail("Chart has no scoring notes.");
        long denominator = checked(normal * (bonus == 0 ? 1 : bonus));
        long perfect = checked((bonus == 0 ? 100 : 101) * denominator);
        var choices = new Choice[request.Notes.Length][];
        long divisor = 0;
        for (int i = 0; i < choices.Length; i++)
        {
            var note = request.Notes[i];
            var profile = ResolveProfile(note);
            if (note.ForceMiss && request.Minimum != MinimumCombo.None)
                return Fail("Forced Miss conflicts with the minimum combo restriction.");
            var equivalent = new Dictionary<long, List<int>>();
            if (note.FixedTiming.HasValue && (note.FixedTiming < 0 || note.FixedTiming >= 15 ||
                !ComboAllowed(note.FixedTiming.Value, request.Minimum)))
                return Fail("Existing judgements violate the requested combo restriction.");
            for (int timing = 0; timing < 15; timing++)
            {
                if (note.FixedTiming.HasValue)
                {
                    if (timing != note.FixedTiming.Value) continue;
                }
                else
                {
                    bool miss = timing == 0 || timing == 14;
                    if (note.ForceMiss ? (!miss || !NativeAllowed(timing, profile)) : !Allowed(timing, request.Minimum, profile)) continue;
                }
                long loss = checked(100 * (bonus == 0 ? 1 : bonus) *
                    (request.Scores[note.Kind, 7] - (long)request.Scores[note.Kind, timing]));
                if (note.Kind == 3)
                    loss = checked(loss + normal * (request.Scores[5, 7] - (long)request.Scores[5, timing]));
                if (loss < 0) return Fail("Unsupported scoring table.");
                if (request.Minimum == MinimumCombo.APPlus && loss != 0) continue;
                if (!equivalent.TryGetValue(loss, out var timings)) equivalent[loss] = timings = new List<int>();
                timings.Add(timing);
                divisor = Gcd(divisor, loss);
            }
            if (equivalent.Count == 0) return Fail("No allowed judgement for a note.");
            choices[i] = equivalent
                .OrderBy(p => p.Key)
                .Select(p =>
                {
                    int minDx = int.MaxValue, maxDx = int.MinValue;
                    for (int k = 0; k < p.Value.Count; k++)
                    {
                        int d = DxPoints(p.Value[k]);
                        if (d < minDx) minDx = d;
                        if (d > maxDx) maxDx = d;
                    }
                    return new Choice
                    {
                        Loss = p.Key,
                        Timings = p.Value.ToArray(),
                        Tier = ClassifyTier(note.Kind, p.Value),
                        MinDx = minDx,
                        MaxDx = maxDx
                    };
                })
                .ToArray();
        }
        if (divisor == 0) divisor = 1;
        foreach (var list in choices) foreach (var choice in list) choice.Loss /= divisor;

        // Convert the achievement interval to an exact integer loss interval.
        decimal rawLow = (perfect - request.Upper * denominator) / divisor;
        decimal rawHigh = (perfect - request.Lower * denominator) / divisor;
        long low = Math.Max(0, (long)(request.IncludeUpper ? decimal.Ceiling(rawLow) : decimal.Floor(rawLow) + 1));
        if (request.ExcludeTheory) low = Math.Max(1, low);
        long high = (long)decimal.Floor(rawHigh);
        if (high < low) return Fail("No achievable score in this rank interval.");

        // Compute global reachability bounds (achievement loss + DX score) before sampling or DFS.
        var order = Enumerable.Range(0, choices.Length).ToArray();
        Shuffle(order, random);
        order = order.OrderByDescending(i => choices[i].Max(c => c.Loss)).ToArray();
        var min = new long[order.Length + 1];
        var max = new long[order.Length + 1];
        var gcd = new long[order.Length + 1];
        var minDxSuffix = new int[order.Length + 1];
        var maxDxSuffix = new int[order.Length + 1];
        for (int i = order.Length - 1; i >= 0; i--)
        {
            var list = choices[order[i]];
            min[i] = checked(min[i + 1] + list.Min(c => c.Loss));
            max[i] = checked(max[i + 1] + list.Max(c => c.Loss));
            minDxSuffix[i] = minDxSuffix[i + 1] + list.Min(c => c.MinDx);
            maxDxSuffix[i] = maxDxSuffix[i + 1] + list.Max(c => c.MaxDx);
            gcd[i] = gcd[i + 1];
            foreach (var choice in list) gcd[i] = Gcd(gcd[i], choice.Loss - list.Min(c => c.Loss));
        }
        low = Math.Max(low, min[0]);
        high = Math.Min(high, max[0]);
        if (high < low) return Fail("Target rank is incompatible with this chart / combo restriction.");
        if (gcd[0] != 0 && decimal.Ceiling((decimal)(low - min[0]) / gcd[0]) > decimal.Floor((decimal)(high - min[0]) / gcd[0]))
            return Fail("No achievable score in this rank / combo combination.");
        if (dxControlled && (dxLow > maxDxSuffix[0] || dxHigh < minDxSuffix[0]))
            return Fail($"Target DX score is unreachable for this chart / combo (achievable DX: {minDxSuffix[0] * 100.0 / theoryDx:0.0}%-{maxDxSuffix[0] * 100.0 / theoryDx:0.0}%).");

        long target = request.PreferUpper ? low : low + (long)(random.NextDouble() * (high - low));
        double targetAchievement = (double)((perfect - (decimal)target * divisor) / denominator);
        double lossRatio = max[0] > 0 ? Math.Max(0.0, Math.Min(1.0, (double)target / max[0])) : 0.0;
        var watch = Stopwatch.StartNew();
        if (request.NodeLimit <= 0 || request.TimeLimitMs <= 0)
            return Fail("Score search limit reached. Try another rank / combo restriction.");

        // Stage 1: Realistic per-note probabilistic sampling + targeted local adjustment (achievement + DX).
        var realistic = TryRealisticSample(request.Notes, choices, low, high, target, lossRatio,
            dxControlled, dxLow, dxHigh, request.NodeLimit, request.TimeLimitMs, watch, random, cancellation);
        if (realistic != null)
        {
            long sum = 0;
            for (int i = 0; i < realistic.Length; i++) sum = checked(sum + realistic[i].Loss);
            return BuildResult(request, realistic, sum, perfect, divisor, denominator, targetAchievement, theoryDx, dxLow, dxHigh, random);
        }
        if (cancellation.IsCancellationRequested) return Fail("Score generation cancelled.");

        // Stage 2: Exact bounded DFS fallback guarantees completeness on narrow/tiny charts and tight DX constraints.
        var attempts = new Choice[order.Length][];
        var next = new int[order.Length];
        var selected = new Choice[order.Length];
        var sums = new long[order.Length + 1];
        var dxMinSums = new int[order.Length + 1];
        var dxMaxSums = new int[order.Length + 1];
        var failed = new HashSet<(int, long, int, int)>();
        int depth = 0, nodes = 0;
        while (depth >= 0)
        {
            if (++nodes > request.NodeLimit || watch.ElapsedMilliseconds > request.TimeLimitMs)
                return Fail("Score search limit reached. Try another rank / combo / DX target.");
            if (cancellation.IsCancellationRequested) return Fail("Score generation cancelled.");
            if (depth == order.Length)
            {
                bool achOk = sums[depth] >= low && sums[depth] <= high;
                bool dxOk = !dxControlled || (dxMaxSums[depth] >= dxLow && dxMinSums[depth] <= dxHigh);
                if (achOk && dxOk)
                {
                    var chosen = new Choice[order.Length];
                    for (int i = 0; i < order.Length; i++) chosen[order[i]] = selected[i];
                    return BuildResult(request, chosen, sums[depth], perfect, divisor, denominator, targetAchievement, theoryDx, dxLow, dxHigh, random);
                }
                depth--;
                continue;
            }
            if (attempts[depth] == null)
            {
                long total = sums[depth];
                long reachableLow = Math.Max(low - total, min[depth]);
                long reachableHigh = Math.Min(high - total, max[depth]);
                bool possible = reachableLow <= reachableHigh;
                if (possible && gcd[depth] != 0)
                    possible = decimal.Ceiling((decimal)(reachableLow - min[depth]) / gcd[depth]) <=
                        decimal.Floor((decimal)(reachableHigh - min[depth]) / gcd[depth]);
                if (possible && dxControlled)
                {
                    if (dxMaxSums[depth] + maxDxSuffix[depth] < dxLow || dxMinSums[depth] + minDxSuffix[depth] > dxHigh)
                        possible = false;
                }
                var stateKey = dxControlled ? (depth, total, dxMinSums[depth], dxMaxSums[depth]) : (depth, total, 0, 0);
                if (!possible || failed.Contains(stateKey)) { depth--; continue; }
                var list = choices[order[depth]].ToArray();
                Shuffle(list, random);
                double desired = max[depth] == min[depth] ? list[0].Loss :
                    list.Min(c => c.Loss) + (double)(target - total - min[depth]) /
                    (max[depth] - min[depth]) * (list.Max(c => c.Loss) - list.Min(c => c.Loss));
                attempts[depth] = list.OrderBy(c => Math.Abs(c.Loss - desired)).ToArray();
                next[depth] = 0;
            }
            if (next[depth] == attempts[depth].Length)
            {
                var stateKey = dxControlled ? (depth, sums[depth], dxMinSums[depth], dxMaxSums[depth]) : (depth, sums[depth], 0, 0);
                failed.Add(stateKey);
                attempts[depth] = null;
                depth--;
                continue;
            }
            selected[depth] = attempts[depth][next[depth]++];
            sums[depth + 1] = checked(sums[depth] + selected[depth].Loss);
            dxMinSums[depth + 1] = dxMinSums[depth] + selected[depth].MinDx;
            dxMaxSums[depth + 1] = dxMaxSums[depth] + selected[depth].MaxDx;
            depth++;
            if (depth < order.Length) attempts[depth] = null;
        }
        return Fail(dxControlled
            ? "No achievable score in this rank / combo / DX combination."
            : "No achievable score in this rank / combo combination.");
    }

    private static Result BuildResult(Request request, Choice[] chosen, long totalLoss, long perfect, long divisor, long denominator,
        double targetAchievement, int theoryDx, int dxLow, int dxHigh, Random random)
    {
        var notes = request.Notes;
        var timings = new int[notes.Length];
        // Slight per-song Fast/Late bias (0.42..0.58) looks natural instead of exact 50/50.
        double fastBias = 0.42 + random.NextDouble() * 0.16;

        if (request.DxMode == DxScoreMode.Off)
        {
            for (int i = 0; i < notes.Length; i++)
                timings[i] = SampleTimingVariant(notes[i], chosen[i], targetAchievement, fastBias, random);
        }
        else
        {
            AssignDxControlledTimings(request, chosen, timings, targetAchievement, fastBias, theoryDx, dxLow, dxHigh, random);
        }

        int dxScore = 0;
        for (int i = 0; i < timings.Length; i++) dxScore += DxPoints(timings[i]);

        return new Result
        {
            Timings = timings,
            Achievement = (perfect - (decimal)totalLoss * divisor) / denominator,
            DxScore = dxScore,
            TheoryDxScore = theoryDx,
            DxStars = DxStarRank(dxScore, theoryDx)
        };
    }

    private static void AssignDxControlledTimings(Request request, Choice[] chosen, int[] timings,
        double targetAchievement, double fastBias, int theoryDx, int dxLow, int dxHigh, Random random)
    {
        var notes = request.Notes;
        int minDx = 0, maxDx = 0;
        var adjustable = new List<int>();
        for (int i = 0; i < notes.Length; i++)
        {
            minDx += chosen[i].MinDx;
            maxDx += chosen[i].MaxDx;
            if (chosen[i].MinDx < chosen[i].MaxDx)
            {
                // Adjustable choices have both Critical (7 -> 3 DX) and non-critical Perfect (5/6/8/9 -> 2 DX).
                adjustable.Add(i);
            }
        }

        int effLow = Math.Max(dxLow, minDx);
        int effHigh = Math.Min(dxHigh, maxDx);
        int dxTarget;
        if (request.DxMode == DxScoreMode.Percent && request.DxLower == request.DxUpper)
        {
            int ideal = (int)Math.Round(request.DxLower * theoryDx / 100m, MidpointRounding.AwayFromZero);
            dxTarget = Math.Max(effLow, Math.Min(effHigh, ideal));
        }
        else if (request.DxMode == DxScoreMode.Stars && request.DxTargetStars == 5 && effHigh == theoryDx && effHigh - effLow >= 5)
        {
            // For 5*, avoid landing on exact 100.0% all-Critical unless forced.
            int softMax = Math.Max(effLow, effHigh - Math.Max(1, (effHigh - effLow) / 5));
            dxTarget = effLow + random.Next(softMax - effLow + 1);
        }
        else
        {
            dxTarget = effLow >= effHigh ? effLow : effLow + random.Next(effHigh - effLow + 1);
        }

        int dropsNeeded = Math.Max(0, Math.Min(adjustable.Count, maxDx - dxTarget));
        var dropSet = new HashSet<int>();
        if (dropsNeeded > 0)
        {
            // Weighted selection without replacement (Efraimidis-Spirakis key):
            // Tap/Hold drop Critical->Perfect much more naturally than Touch/TouchHold (wide +-9f Critical window).
            var keyed = new (double key, int index)[adjustable.Count];
            for (int k = 0; k < adjustable.Count; k++)
            {
                int idx = adjustable[k];
                var profile = ResolveProfile(notes[idx]);
                double w = profile switch
                {
                    JudgeProfile.Tap => 1.00,
                    JudgeProfile.Hold => 0.85,
                    JudgeProfile.TouchHold => 0.22,
                    JudgeProfile.Touch => 0.16,
                    _ => 0.60
                };
                double u = Math.Max(1e-12, random.NextDouble());
                keyed[k] = (Math.Pow(u, 1.0 / w), idx);
            }
            Array.Sort(keyed, (a, b) => b.key.CompareTo(a.key));
            for (int k = 0; k < dropsNeeded; k++) dropSet.Add(keyed[k].index);
        }

        for (int i = 0; i < notes.Length; i++)
        {
            var c = chosen[i];
            if (c.MinDx < c.MaxDx)
            {
                if (dropSet.Contains(i))
                {
                    timings[i] = SampleNonCriticalPerfect(notes[i], c, fastBias, random);
                }
                else
                {
                    timings[i] = 7;
                }
            }
            else
            {
                timings[i] = SampleTimingVariant(notes[i], c, targetAchievement, fastBias, random);
            }
        }
    }

    private static int SampleNonCriticalPerfect(Note note, Choice choice, double fastBias, Random random)
    {
        var variants = choice.Timings;
        var profile = ResolveProfile(note);
        bool isTouch = profile == JudgeProfile.Touch || profile == JudgeProfile.TouchHold;
        var nonCrit = new List<int>(variants.Length);
        var weights = new List<double>(variants.Length);
        double total = 0.0;
        for (int i = 0; i < variants.Length; i++)
        {
            int t = variants[i];
            if (DxPoints(t) != 2) continue;
            double w = isTouch
                ? (t == 8 ? 0.72 : t == 9 ? 0.28 : 0.05)
                : (t == 6 ? fastBias * 0.68
                    : t == 8 ? (1.0 - fastBias) * 0.68
                    : t == 5 ? fastBias * 0.32
                    : t == 9 ? (1.0 - fastBias) * 0.32
                    : 0.05);
            nonCrit.Add(t);
            weights.Add(w);
            total += w;
        }
        if (nonCrit.Count == 0) return variants[0];
        return PickWeighted(nonCrit.ToArray(), weights.ToArray(), total, random);
    }

    private static Choice[] TryRealisticSample(Note[] notes, Choice[][] choices, long low, long high, long target,
        double lossRatio, bool dxControlled, int dxLow, int dxHigh,
        int nodeLimit, int timeLimitMs, Stopwatch watch, Random random, CancellationToken cancellation)
    {
        int n = notes.Length;
        if (nodeLimit < n || watch.ElapsedMilliseconds > timeLimitMs) return null;
        var freeIndices = new List<int>(n);
        long fixedLoss = 0;
        for (int i = 0; i < n; i++)
        {
            if (choices[i].Length > 1) freeIndices.Add(i);
            else fixedLoss = checked(fixedLoss + choices[i][0].Loss);
        }
        if (freeIndices.Count == 0)
        {
            if (fixedLoss < low || fixedLoss > high) return null;
            var only = new Choice[n];
            int minDx = 0, maxDx = 0;
            for (int i = 0; i < n; i++) { only[i] = choices[i][0]; minDx += only[i].MinDx; maxDx += only[i].MaxDx; }
            if (dxControlled && (maxDx < dxLow || minDx > dxHigh)) return null;
            return only;
        }

        // Solve scalar error intensity s via binary search so E[sum Loss] ~= target.
        double freeTarget = Math.Max(0.0, target - fixedLoss);
        double loS = -10.0, hiS = 10.0;
        for (int iter = 0; iter < 28; iter++)
        {
            double mid = 0.5 * (loS + hiS);
            double expected = 0.0;
            for (int k = 0; k < freeIndices.Count; k++)
            {
                int idx = freeIndices[k];
                expected += ExpectedLoss(notes[idx], choices[idx], mid, lossRatio);
            }
            if (expected < freeTarget) loS = mid;
            else hiS = mid;
        }
        double intensity = 0.5 * (loS + hiS);

        // Precompute per-note CDFs for the calibrated intensity.
        var cdfs = new double[n][];
        for (int k = 0; k < freeIndices.Count; k++)
        {
            int idx = freeIndices[k];
            cdfs[idx] = BuildCdf(notes[idx], choices[idx], intensity, lossRatio);
        }

        // Try a few independent draws + exact local adjustments (achievement + optional DX range).
        int maxTrials = dxControlled ? (n >= 16 ? 8 : 5) : (n >= 16 ? 5 : 3);
        var pickedIdx = new int[n];
        var freeArr = freeIndices.ToArray();
        for (int trial = 0; trial < maxTrials; trial++)
        {
            if (cancellation.IsCancellationRequested || watch.ElapsedMilliseconds > timeLimitMs) return null;
            long sum = fixedLoss;
            for (int i = 0; i < n; i++)
            {
                if (choices[i].Length == 1) { pickedIdx[i] = 0; continue; }
                int cIdx = SampleCdf(cdfs[i], random.NextDouble());
                pickedIdx[i] = cIdx;
                sum = checked(sum + choices[i][cIdx].Loss);
            }

            if (AdjustIntoInterval(notes, choices, freeArr, pickedIdx, ref sum, low, high, target, lossRatio, random, cancellation))
            {
                if (!dxControlled || AdjustDxIntoInterval(choices, freeArr, pickedIdx, ref sum, low, high, dxLow, dxHigh, random, cancellation))
                {
                    var result = new Choice[n];
                    for (int i = 0; i < n; i++) result[i] = choices[i][pickedIdx[i]];
                    return result;
                }
            }
        }
        return null;
    }

    private static bool AdjustDxIntoInterval(Choice[][] choices, int[] freeArr, int[] pickedIdx,
        ref long sum, long low, long high, int dxLow, int dxHigh, Random random, CancellationToken cancellation)
    {
        int curMinDx = 0, curMaxDx = 0;
        for (int i = 0; i < choices.Length; i++)
        {
            var c = choices[i][pickedIdx[i]];
            curMinDx += c.MinDx;
            curMaxDx += c.MaxDx;
        }
        if (curMaxDx >= dxLow && curMinDx <= dxHigh) return true;

        int maxSteps = Math.Min(1500, Math.Max(64, freeArr.Length * 2));
        for (int step = 0; step < maxSteps; step++)
        {
            if ((step & 31) == 0 && cancellation.IsCancellationRequested) return false;
            if (curMaxDx >= dxLow && curMinDx <= dxHigh) return true;

            bool needHigherDx = curMaxDx < dxLow;

            // Try 1-note move within [low, high] that moves DX toward [dxLow, dxHigh].
            int bestN = -1, bestC = -1, bestDxGain = 0;
            int probes = Math.Min(freeArr.Length, 96);
            for (int p = 0; p < probes; p++)
            {
                int idx = freeArr.Length <= probes ? freeArr[p] : freeArr[random.Next(freeArr.Length)];
                var list = choices[idx];
                int cur = pickedIdx[idx];
                long curLoss = list[cur].Loss;
                for (int c = 0; c < list.Length; c++)
                {
                    if (c == cur) continue;
                    long nextSum = sum + (list[c].Loss - curLoss);
                    if (nextSum < low || nextSum > high) continue;
                    int gain = needHigherDx ? (list[c].MaxDx - list[cur].MaxDx) : (list[cur].MinDx - list[c].MinDx);
                    if (gain > bestDxGain)
                    {
                        bestDxGain = gain;
                        bestN = idx;
                        bestC = c;
                    }
                }
            }
            if (bestN >= 0)
            {
                var prev = choices[bestN][pickedIdx[bestN]];
                var next = choices[bestN][bestC];
                sum += next.Loss - prev.Loss;
                curMinDx += next.MinDx - prev.MinDx;
                curMaxDx += next.MaxDx - prev.MaxDx;
                pickedIdx[bestN] = bestC;
                continue;
            }

            // Try 2-note swap keeping total achievement loss in [low, high] while improving DX
            // (e.g., trading a Tap Great for a Hold/Slide/Break drop raises DX; reverse lowers DX).
            if (!TryTwoNoteDxSwap(choices, freeArr, pickedIdx, ref sum, ref curMinDx, ref curMaxDx, low, high, needHigherDx, random))
            {
                break;
            }
        }
        return curMaxDx >= dxLow && curMinDx <= dxHigh;
    }

    private static bool TryTwoNoteDxSwap(Choice[][] choices, int[] freeArr, int[] pickedIdx,
        ref long sum, ref int curMinDx, ref int curMaxDx, long low, long high, bool needHigherDx, Random random)
    {
        int sampleLimit = Math.Min(freeArr.Length, 140);
        var moves = new List<(int note, int choice, long dLoss, int dDx)>(sampleLimit * 3);
        for (int s = 0; s < sampleLimit; s++)
        {
            int idx = freeArr.Length <= sampleLimit ? freeArr[s] : freeArr[random.Next(freeArr.Length)];
            var list = choices[idx];
            int cur = pickedIdx[idx];
            var prev = list[cur];
            for (int c = 0; c < list.Length; c++)
            {
                if (c == cur) continue;
                var next = list[c];
                int dDx = needHigherDx ? (next.MaxDx - prev.MaxDx) : (prev.MinDx - next.MinDx);
                moves.Add((idx, c, next.Loss - prev.Loss, dDx));
            }
        }
        if (moves.Count < 2) return false;
        moves.Sort((a, b) => a.dLoss.CompareTo(b.dLoss));

        int bestA = -1, bestB = -1, bestGain = 0;
        for (int i = 0; i < moves.Count; i++)
        {
            var a = moves[i];
            long needLow = low - sum - a.dLoss;
            long needHigh = high - sum - a.dLoss;
            int lo = 0, hi = moves.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (moves[mid].dLoss < needLow) lo = mid + 1;
                else hi = mid;
            }
            for (int j = lo; j < moves.Count && moves[j].dLoss <= needHigh; j++)
            {
                if (j == i || moves[j].note == a.note) continue;
                int gain = a.dDx + moves[j].dDx;
                if (gain > bestGain)
                {
                    bestGain = gain;
                    bestA = i;
                    bestB = j;
                    if (bestGain >= 2) break;
                }
            }
            if (bestGain >= 2) break;
        }

        if (bestA < 0) return false;
        var ma = moves[bestA];
        var mb = moves[bestB];
        var pa = choices[ma.note][pickedIdx[ma.note]];
        var na = choices[ma.note][ma.choice];
        var pb = choices[mb.note][pickedIdx[mb.note]];
        var nb = choices[mb.note][mb.choice];
        pickedIdx[ma.note] = ma.choice;
        pickedIdx[mb.note] = mb.choice;
        sum += (na.Loss - pa.Loss) + (nb.Loss - pb.Loss);
        curMinDx += (na.MinDx - pa.MinDx) + (nb.MinDx - pb.MinDx);
        curMaxDx += (na.MaxDx - pa.MaxDx) + (nb.MaxDx - pb.MaxDx);
        return true;
    }

    private static bool AdjustIntoInterval(Note[] notes, Choice[][] choices, int[] freeArr, int[] pickedIdx,
        ref long sum, long low, long high, long target, double lossRatio, Random random, CancellationToken cancellation)
    {
        if (sum >= low && sum <= high) return true;
        int maxSteps = Math.Min(4000, Math.Max(64, freeArr.Length * 4));
        int probeCount = Math.Min(freeArr.Length, 48);

        for (int step = 0; step < maxSteps; step++)
        {
            if ((step & 63) == 0 && cancellation.IsCancellationRequested) return false;
            if (sum >= low && sum <= high) return true;

            long desiredDelta = target - sum;
            long minDelta = low - sum;
            long maxDelta = high - sum;
            bool needMore = sum < low;

            int bestNote = -1, bestChoice = -1;
            double bestScore = double.PositiveInfinity;
            bool foundDirect = false;

            for (int p = 0; p < probeCount; p++)
            {
                int idx = freeArr[random.Next(freeArr.Length)];
                var list = choices[idx];
                int cur = pickedIdx[idx];
                long curLoss = list[cur].Loss;
                var note = notes[idx];

                for (int c = 0; c < list.Length; c++)
                {
                    if (c == cur) continue;
                    long delta = list[c].Loss - curLoss;
                    if (needMore ? delta <= 0 : delta >= 0) continue;

                    bool lands = delta >= minDelta && delta <= maxDelta;
                    if (foundDirect && !lands) continue;

                    double penalty = MovePenalty(note, list[cur], list[c], lossRatio, needMore);
                    double dist = lands
                        ? Math.Abs((double)(delta - desiredDelta)) / Math.Max(1.0, Math.Abs((double)desiredDelta))
                        : Math.Abs((double)(delta - desiredDelta));
                    double score = lands
                        ? penalty * 10.0 + dist + random.NextDouble() * 0.25
                        : dist * (1.0 + penalty * 0.35);

                    if (lands && !foundDirect)
                    {
                        foundDirect = true;
                        bestScore = score;
                        bestNote = idx;
                        bestChoice = c;
                    }
                    else if (score < bestScore)
                    {
                        bestScore = score;
                        bestNote = idx;
                        bestChoice = c;
                    }
                }
            }

            if (bestNote < 0)
            {
                for (int k = 0; k < freeArr.Length; k++)
                {
                    int idx = freeArr[k];
                    var list = choices[idx];
                    int cur = pickedIdx[idx];
                    long curLoss = list[cur].Loss;
                    for (int c = 0; c < list.Length; c++)
                    {
                        if (c == cur) continue;
                        long delta = list[c].Loss - curLoss;
                        if (needMore ? delta <= 0 : delta >= 0) continue;
                        bool lands = delta >= minDelta && delta <= maxDelta;
                        double score = lands ? MovePenalty(notes[idx], list[cur], list[c], lossRatio, needMore) : Math.Abs((double)(delta - desiredDelta));
                        if (lands && !foundDirect)
                        {
                            foundDirect = true;
                            bestScore = score;
                            bestNote = idx;
                            bestChoice = c;
                        }
                        else if ((lands == foundDirect) && score < bestScore)
                        {
                            bestScore = score;
                            bestNote = idx;
                            bestChoice = c;
                        }
                    }
                }
            }

            if (bestNote < 0) break;
            long appliedDelta = choices[bestNote][bestChoice].Loss - choices[bestNote][pickedIdx[bestNote]].Loss;
            if (!foundDirect)
            {
                long nextSum = sum + appliedDelta;
                long oldGap = needMore ? (low - sum) : (sum - high);
                long newGap = nextSum < low ? (low - nextSum) : (nextSum > high ? (nextSum - high) : 0);
                if (newGap >= oldGap)
                {
                    if (TryTwoNoteFix(choices, freeArr, pickedIdx, ref sum, low, high, random))
                        return true;
                    break;
                }
            }
            pickedIdx[bestNote] = bestChoice;
            sum += appliedDelta;
        }
        return sum >= low && sum <= high;
    }

    private static bool TryTwoNoteFix(Choice[][] choices, int[] freeArr, int[] pickedIdx,
        ref long sum, long low, long high, Random random)
    {
        long minDelta = low - sum;
        long maxDelta = high - sum;
        int sampleLimit = Math.Min(freeArr.Length, 160);
        var byDelta = new Dictionary<long, (int note, int choice)>();
        var listA = new List<(int note, int choice, long delta)>(sampleLimit * 2);

        for (int s = 0; s < sampleLimit; s++)
        {
            int idx = freeArr.Length <= sampleLimit ? freeArr[s] : freeArr[random.Next(freeArr.Length)];
            var list = choices[idx];
            int cur = pickedIdx[idx];
            long curLoss = list[cur].Loss;
            for (int c = 0; c < list.Length; c++)
            {
                if (c == cur) continue;
                long d = list[c].Loss - curLoss;
                if (!byDelta.ContainsKey(d)) byDelta[d] = (idx, c);
                listA.Add((idx, c, d));
            }
        }

        var distinctDeltas = byDelta.Keys.ToArray();
        Array.Sort(distinctDeltas);
        for (int i = 0; i < listA.Count; i++)
        {
            var a = listA[i];
            long needLow = minDelta - a.delta;
            long needHigh = maxDelta - a.delta;
            int pos = Array.BinarySearch(distinctDeltas, needLow);
            if (pos < 0) pos = ~pos;
            while (pos < distinctDeltas.Length && distinctDeltas[pos] <= needHigh)
            {
                var b = byDelta[distinctDeltas[pos]];
                if (b.note != a.note)
                {
                    pickedIdx[a.note] = a.choice;
                    pickedIdx[b.note] = b.choice;
                    sum += a.delta + distinctDeltas[pos];
                    return true;
                }
                pos++;
            }
        }
        return false;
    }

    private static double MovePenalty(Note note, Choice from, Choice to, double lossRatio, bool needMore)
    {
        double severityTo = TierSeverity(to.Tier, note.Kind, note.Ex, lossRatio);
        double severityFrom = TierSeverity(from.Tier, note.Kind, note.Ex, lossRatio);
        return needMore ? severityTo : Math.Max(0.0, 4.0 - severityFrom) + severityTo * 0.5;
    }

    private static double TierSeverity(Tier tier, int kind, bool ex, double lossRatio)
    {
        bool highScore = lossRatio < 0.025;
        bool veryHigh = lossRatio < 0.010;
        switch (tier)
        {
            case Tier.Perfect: return 0.0;
            case Tier.BreakPerfHigh: return 0.15;
            case Tier.BreakPerfLow: return 0.30;
            case Tier.GreatHigh: return kind == 3 ? (veryHigh ? 1.8 : 0.9) : 0.45;
            case Tier.GreatMid: return veryHigh ? 4.5 : (highScore ? 2.6 : 1.1);
            case Tier.GreatLow: return veryHigh ? 6.0 : (highScore ? 3.5 : 1.5);
            case Tier.Good: return veryHigh ? 6.5 : (highScore ? 3.2 : 1.2);
            case Tier.Miss:
                if (kind == 3) return veryHigh ? 14.0 : (highScore ? 8.0 : 2.5);
                if (ex) return veryHigh ? 12.0 : (highScore ? 6.5 : 2.0);
                return veryHigh ? 10.0 : (highScore ? 5.0 : 1.8);
            default: return 1.0;
        }
    }

    private static double ExpectedLoss(Note note, Choice[] list, double intensity, double lossRatio)
    {
        double wSum = 0.0, weightedLoss = 0.0;
        for (int i = 0; i < list.Length; i++)
        {
            double w = ChoiceWeight(note, list[i], intensity, lossRatio);
            wSum += w;
            weightedLoss += w * list[i].Loss;
        }
        return wSum > 0 ? weightedLoss / wSum : list[0].Loss;
    }

    private static double[] BuildCdf(Note note, Choice[] list, double intensity, double lossRatio)
    {
        var cdf = new double[list.Length];
        double total = 0.0;
        for (int i = 0; i < list.Length; i++)
        {
            total += ChoiceWeight(note, list[i], intensity, lossRatio);
            cdf[i] = total;
        }
        if (total <= 0)
        {
            for (int i = 0; i < list.Length; i++) cdf[i] = (double)(i + 1) / list.Length;
        }
        else
        {
            for (int i = 0; i < list.Length; i++) cdf[i] /= total;
            cdf[list.Length - 1] = 1.0;
        }
        return cdf;
    }

    private static int SampleCdf(double[] cdf, double u)
    {
        for (int i = 0; i < cdf.Length - 1; i++)
            if (u < cdf[i]) return i;
        return cdf.Length - 1;
    }

    private static double ChoiceWeight(Note note, Choice choice, double intensity, double lossRatio)
    {
        double p = Math.Exp(intensity);
        double kindScale = note.Ex ? 0.25 : note.Kind switch
        {
            0 => 1.00,
            1 => 0.72,
            2 => 0.78,
            3 => 1.05,
            4 => 1.02,
            _ => 1.00
        };
        double err = p * kindScale;

        double missBoost = lossRatio > 0.05 ? (1.0 + (lossRatio - 0.05) * 10.0) : (lossRatio < 0.01 ? 0.12 : 0.45);
        double goodBoost = lossRatio > 0.04 ? (1.0 + (lossRatio - 0.04) * 5.0) : (lossRatio < 0.01 ? 0.30 : 0.70);

        double w = choice.Tier switch
        {
            Tier.Perfect => 1.0,
            Tier.BreakPerfHigh => 1.80 * Math.Pow(err, 0.55),
            Tier.BreakPerfLow => 0.95 * Math.Pow(err, 0.75),
            Tier.GreatHigh => note.Kind == 3 ? 0.28 * Math.Pow(err, 1.15) : 1.00 * Math.Pow(err, 1.00),
            Tier.GreatMid => 0.08 * Math.Pow(err, 1.45),
            Tier.GreatLow => 0.035 * Math.Pow(err, 1.70),
            Tier.Good => (note.Kind == 3 ? 0.025 : 0.14) * goodBoost * Math.Pow(err, 1.65),
            Tier.Miss => (note.Kind == 3 ? 0.008 : (note.Ex ? 0.04 : 0.035)) * missBoost * Math.Pow(err, 2.25),
            _ => 0.01 * err
        };
        return double.IsNaN(w) || double.IsInfinity(w) ? 1e12 : Math.Max(1e-12, w);
    }

    private static Tier ClassifyTier(int kind, List<int> timings)
    {
        int t = timings[0];
        if (t == 7 || (kind != 3 && t >= 5 && t <= 9)) return Tier.Perfect;
        if (kind == 3)
        {
            if (t == 6 || t == 8) return Tier.BreakPerfHigh;
            if (t == 5 || t == 9) return Tier.BreakPerfLow;
            if (t == 4 || t == 10) return Tier.GreatHigh;
            if (t == 3 || t == 11) return Tier.GreatMid;
            if (t == 2 || t == 12) return Tier.GreatLow;
        }
        if (t >= 2 && t <= 12) return Tier.GreatHigh;
        if (t == 1 || t == 13) return Tier.Good;
        return Tier.Miss;
    }

    private static int SampleTimingVariant(Note note, Choice choice, double targetAchievement, double fastBias, Random random)
    {
        var variants = choice.Timings;
        if (variants.Length == 1) return variants[0];
        var profile = ResolveProfile(note);

        if (note.Kind != 3 && choice.Tier == Tier.Perfect)
        {
            bool isTouch = profile == JudgeProfile.Touch || profile == JudgeProfile.TouchHold;
            double critProb = isTouch
                ? (targetAchievement >= 100.5 ? 0.985
                    : targetAchievement >= 100.0 ? 0.975
                    : targetAchievement >= 99.0 ? 0.965
                    : targetAchievement >= 97.0 ? 0.955
                    : 0.94)
                : (targetAchievement >= 100.5 ? 0.86
                    : targetAchievement >= 100.0 ? 0.82
                    : targetAchievement >= 99.0 ? 0.78
                    : targetAchievement >= 97.0 ? 0.74
                    : 0.68);
            double total = 0;
            var weights = new double[variants.Length];
            for (int i = 0; i < variants.Length; i++)
            {
                int t = variants[i];
                double w;
                if (isTouch)
                {
                    w = t == 7 ? critProb
                        : t == 8 ? (1.0 - critProb) * 0.72
                        : t == 9 ? (1.0 - critProb) * 0.28
                        : 0.01;
                }
                else
                {
                    w = t == 7 ? critProb
                        : t == 6 ? (1.0 - critProb) * fastBias * 0.68
                        : t == 8 ? (1.0 - critProb) * (1.0 - fastBias) * 0.68
                        : t == 5 ? (1.0 - critProb) * fastBias * 0.32
                        : t == 9 ? (1.0 - critProb) * (1.0 - fastBias) * 0.32
                        : 0.05;
                }
                weights[i] = w;
                total += w;
            }
            return PickWeighted(variants, weights, total, random);
        }

        if (note.Kind != 3 && choice.Tier == Tier.GreatHigh)
        {
            double total = 0;
            var weights = new double[variants.Length];
            for (int i = 0; i < variants.Length; i++)
            {
                int t = variants[i];
                double side = t < 7 ? fastBias : (1.0 - fastBias);
                double band = (t == 4 || t == 10) ? 0.58 : (t == 3 || t == 11) ? 0.28 : 0.14;
                weights[i] = side * band;
                total += weights[i];
            }
            return PickWeighted(variants, weights, total, random);
        }

        if (choice.Tier == Tier.Miss)
        {
            double total = 0;
            var weights = new double[variants.Length];
            for (int i = 0; i < variants.Length; i++)
            {
                weights[i] = variants[i] == 14 ? 0.88 : 0.12;
                total += weights[i];
            }
            return PickWeighted(variants, weights, total, random);
        }

        double pairTotal = 0;
        var pairWeights = new double[variants.Length];
        for (int i = 0; i < variants.Length; i++)
        {
            pairWeights[i] = variants[i] < 7 ? fastBias : (variants[i] > 7 ? (1.0 - fastBias) : 0.5);
            pairTotal += pairWeights[i];
        }
        return PickWeighted(variants, pairWeights, pairTotal, random);
    }

    private static int PickWeighted(int[] variants, double[] weights, double total, Random random)
    {
        if (total <= 0) return variants[random.Next(variants.Length)];
        double u = random.NextDouble() * total;
        double acc = 0;
        for (int i = 0; i < variants.Length - 1; i++)
        {
            acc += weights[i];
            if (u < acc) return variants[i];
        }
        return variants[variants.Length - 1];
    }

    // Native reachable ETiming masks verified against SDGB 1.60.01 Assembly-CSharp.dll
    // (NoteJudge.judgeParamTbl, NoteJudge.holdJudgeParam, Monitor.SlideRoot.Judge).
    private const int MaskAll = 0x7FFF;
    private const int MaskEx = (1 << 0) | (1 << 7) | (1 << 14);
    private const int MaskExSlide = (1 << 7) | (1 << 14);
    private const int MaskSlide = (1 << 1) | (1 << 2) | (1 << 3) | (1 << 4) | (1 << 7) | (1 << 10) | (1 << 11) | (1 << 12) | (1 << 13) | (1 << 14);
    private const int MaskTouch = (1 << 7) | (1 << 8) | (1 << 9) | (1 << 10) | (1 << 11) | (1 << 12) | (1 << 13) | (1 << 14);
    private const int MaskHold = (1 << 0) | (1 << 1) | (1 << 4) | (1 << 6) | (1 << 7) | (1 << 8) | (1 << 10) | (1 << 13) | (1 << 14);
    private const int MaskTouchHold = (1 << 7) | (1 << 8) | (1 << 10) | (1 << 13) | (1 << 14);

    internal static JudgeProfile ResolveProfile(Note note)
    {
        if (note.Profile != JudgeProfile.Auto) return note.Profile;
        if (note.Ex) return note.Kind == 2 ? JudgeProfile.ExSlide : JudgeProfile.Ex;
        return note.Kind switch
        {
            0 => JudgeProfile.Tap,
            1 => JudgeProfile.Hold,
            2 => JudgeProfile.Slide,
            3 => JudgeProfile.Break,
            4 => JudgeProfile.Touch,
            _ => JudgeProfile.Tap
        };
    }

    internal static bool NativeAllowed(int timing, JudgeProfile profile)
    {
        if (timing < 0 || timing >= 15) return false;
        int mask = profile switch
        {
            JudgeProfile.Ex => MaskEx,
            JudgeProfile.ExSlide => MaskExSlide,
            JudgeProfile.Slide => MaskSlide,
            JudgeProfile.Touch => MaskTouch,
            JudgeProfile.Hold => MaskHold,
            JudgeProfile.TouchHold => MaskTouchHold,
            _ => MaskAll
        };
        return (mask & (1 << timing)) != 0;
    }

    private static bool ComboAllowed(int timing, MinimumCombo minimum)
    {
        if (minimum == MinimumCombo.None) return true;
        if (timing == 0 || timing == 14) return false;
        if (minimum == MinimumCombo.FC) return true;
        if (timing == 1 || timing == 13) return false;
        return minimum < MinimumCombo.AP || (timing >= 5 && timing <= 9);
    }

    private static bool Allowed(int timing, MinimumCombo minimum, JudgeProfile profile)
    {
        return NativeAllowed(timing, profile) && ComboAllowed(timing, minimum);
    }

    private static Result Fail(string message) => new Result { Error = message };
    private static long Gcd(long a, long b) { while (b != 0) { long n = a % b; a = b; b = n; } return a; }
    private static void Shuffle<T>(T[] array, Random random)
    {
        for (int i = array.Length - 1; i > 0; i--) { int j = random.Next(i + 1); (array[i], array[j]) = (array[j], array[i]); }
    }
}
