using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace SinmaiAssist.Cheat;

public enum MinimumCombo { None, FC, FCPlus, AP, APPlus }

// No Unity/game calls: inputs are copied on the game thread; search runs on a worker.
internal static class ScorePlanner
{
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
        public int Seed;
        public int NodeLimit = 500000;
        public int TimeLimitMs = 1000;
    }

    internal sealed class Result
    {
        public int[] Timings;
        public decimal Achievement;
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
    }

    public static Result Generate(Request request, CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested) return Fail("Score generation cancelled.");
        if (request.Notes == null || request.Notes.Length == 0 || request.Scores == null ||
            request.Scores.GetLength(0) != 6 || request.Scores.GetLength(1) != 15 ||
            request.Lower < 0 || request.Upper < request.Lower || !Enum.IsDefined(typeof(MinimumCombo), request.Minimum))
            return Fail("Invalid score plan input.");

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
                .Select(p => new Choice
                {
                    Loss = p.Key,
                    Timings = p.Value.ToArray(),
                    Tier = ClassifyTier(note.Kind, p.Value)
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

        // Compute global reachability bounds before sampling or DFS.
        var order = Enumerable.Range(0, choices.Length).ToArray();
        Shuffle(order, random);
        order = order.OrderByDescending(i => choices[i].Max(c => c.Loss)).ToArray();
        var min = new long[order.Length + 1];
        var max = new long[order.Length + 1];
        var gcd = new long[order.Length + 1];
        for (int i = order.Length - 1; i >= 0; i--)
        {
            var list = choices[order[i]];
            min[i] = checked(min[i + 1] + list.Min(c => c.Loss));
            max[i] = checked(max[i + 1] + list.Max(c => c.Loss));
            gcd[i] = gcd[i + 1];
            foreach (var choice in list) gcd[i] = Gcd(gcd[i], choice.Loss - list.Min(c => c.Loss));
        }
        low = Math.Max(low, min[0]);
        high = Math.Min(high, max[0]);
        if (high < low) return Fail("Target rank is incompatible with this chart / combo restriction.");
        if (gcd[0] != 0 && decimal.Ceiling((decimal)(low - min[0]) / gcd[0]) > decimal.Floor((decimal)(high - min[0]) / gcd[0]))
            return Fail("No achievable score in this rank / combo combination.");

        long target = request.PreferUpper ? low : low + (long)(random.NextDouble() * (high - low));
        double targetAchievement = (double)((perfect - (decimal)target * divisor) / denominator);
        double lossRatio = max[0] > 0 ? Math.Max(0.0, Math.Min(1.0, (double)target / max[0])) : 0.0;
        var watch = Stopwatch.StartNew();
        if (request.NodeLimit <= 0 || request.TimeLimitMs <= 0)
            return Fail("Score search limit reached. Try another rank / combo restriction.");

        // Stage 1: Realistic per-note probabilistic sampling + targeted local adjustment.
        // Distributes non-critical judgements naturally across note kinds and song time.
        var realistic = TryRealisticSample(request.Notes, choices, low, high, target, lossRatio, request.NodeLimit, request.TimeLimitMs, watch, random, cancellation);
        if (realistic != null)
        {
            long sum = 0;
            for (int i = 0; i < realistic.Length; i++) sum = checked(sum + realistic[i].Loss);
            return BuildResult(request.Notes, realistic, sum, perfect, divisor, denominator, targetAchievement, random);
        }
        if (cancellation.IsCancellationRequested) return Fail("Score generation cancelled.");

        // Stage 2: Exact bounded DFS fallback guarantees completeness on narrow/tiny charts.
        var attempts = new Choice[order.Length][];
        var next = new int[order.Length];
        var selected = new Choice[order.Length];
        var sums = new long[order.Length + 1];
        var failed = new HashSet<(int, long)>();
        int depth = 0, nodes = 0;
        while (depth >= 0)
        {
            if (++nodes > request.NodeLimit || watch.ElapsedMilliseconds > request.TimeLimitMs)
                return Fail("Score search limit reached. Try another rank / combo restriction.");
            if (cancellation.IsCancellationRequested) return Fail("Score generation cancelled.");
            if (depth == order.Length)
            {
                if (sums[depth] >= low && sums[depth] <= high)
                {
                    var chosen = new Choice[order.Length];
                    for (int i = 0; i < order.Length; i++) chosen[order[i]] = selected[i];
                    return BuildResult(request.Notes, chosen, sums[depth], perfect, divisor, denominator, targetAchievement, random);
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
                if (!possible || failed.Contains((depth, total))) { depth--; continue; }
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
                failed.Add((depth, sums[depth]));
                attempts[depth] = null;
                depth--;
                continue;
            }
            selected[depth] = attempts[depth][next[depth]++];
            sums[depth + 1] = checked(sums[depth] + selected[depth].Loss);
            depth++;
            if (depth < order.Length) attempts[depth] = null;
        }
        return Fail("No achievable score in this rank / combo combination.");
    }

    private static Result BuildResult(Note[] notes, Choice[] chosen, long totalLoss, long perfect, long divisor, long denominator,
        double targetAchievement, Random random)
    {
        var timings = new int[notes.Length];
        // Slight per-song Fast/Late bias (0.42..0.58) looks natural instead of exact 50/50.
        double fastBias = 0.42 + random.NextDouble() * 0.16;
        for (int i = 0; i < notes.Length; i++)
            timings[i] = SampleTimingVariant(notes[i], chosen[i], targetAchievement, fastBias, random);
        return new Result
        {
            Timings = timings,
            Achievement = (perfect - (decimal)totalLoss * divisor) / denominator
        };
    }

    private static Choice[] TryRealisticSample(Note[] notes, Choice[][] choices, long low, long high, long target,
        double lossRatio, int nodeLimit, int timeLimitMs, Stopwatch watch, Random random, CancellationToken cancellation)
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
            for (int i = 0; i < n; i++) only[i] = choices[i][0];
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

        // Try a few independent draws + exact local adjustments.
        int maxTrials = n >= 16 ? 5 : 3;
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
                var result = new Choice[n];
                for (int i = 0; i < n; i++) result[i] = choices[i][pickedIdx[i]];
                return result;
            }
        }
        return null;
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

            // Evaluate a random subset of free notes for a move that lands in [low, high] or reduces gap naturally.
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

                    // Prefer realistic moves: avoid unnecessary Miss/Good or Break heavy drops on high scores.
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
                // Full scan fallback for one-step exact landing or any improving move.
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
            // Avoid overshooting past the opposite boundary into a ping-pong loop when close.
            if (!foundDirect)
            {
                long nextSum = sum + appliedDelta;
                long oldGap = needMore ? (low - sum) : (sum - high);
                long newGap = nextSum < low ? (low - nextSum) : (nextSum > high ? (nextSum - high) : 0);
                if (newGap >= oldGap)
                {
                    // Try exact 2-note swap (one up, one down) before giving up to exact DFS.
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
        // Build a small lookup of available single-note deltas to bridge tiny quantization gaps (e.g. Break bonus vs Tap Great).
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

        // Check if any pair (d1 + d2) lands inside [minDelta, maxDelta].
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
        // On high scores (low lossRatio), strongly penalize adding Miss/Good or heavy Break drops,
        // and strongly reward removing them when reducing excess loss.
        double severityTo = TierSeverity(to.Tier, note.Kind, note.Ex, lossRatio);
        double severityFrom = TierSeverity(from.Tier, note.Kind, note.Ex, lossRatio);
        return needMore ? severityTo : Math.Max(0.0, 4.0 - severityFrom) + severityTo * 0.5;
    }

    private static double TierSeverity(Tier tier, int kind, bool ex, double lossRatio)
    {
        bool highScore = lossRatio < 0.025; // >= ~98.5%
        bool veryHigh = lossRatio < 0.010;  // >= ~100.0%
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
        // Exponential family with note-kind & tier priors:
        // higher intensity monotonically shifts probability mass toward higher-loss tiers.
        double p = Math.Exp(intensity); // error scale > 0
        double kindScale = note.Ex ? 0.25 : note.Kind switch
        {
            0 => 1.00, // Tap
            1 => 0.72, // Hold
            2 => 0.78, // Slide
            3 => 1.05, // Break
            4 => 1.02, // Touch
            _ => 1.00
        };
        double err = p * kindScale;

        // Relative tier weights mirror real maimai DX play:
        // - Break at high accuracy drops mostly 2575 / 2550 before 2000, rarely 1500/1250/1000/Miss.
        // - Normal notes drop mostly Great >> Good >> Miss; EX rarely misses unless overall accuracy is low.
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
        // All timings in one Choice share the exact same score loss.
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

        // Normal note Perfect (5,6,7,8,9): realistic Critical ratio instead of uniform 1/5 (which ruined DX score).
        if (note.Kind != 3 && choice.Tier == Tier.Perfect)
        {
            // Touch / TouchHold have a +-9f Critical window and no Fast Perfect, so Critical strongly dominates.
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

        // Normal note Great (2,3,4,10,11,12): inner Great (4/10) much more common than outer Great (2/12).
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

        // Miss (0 TooFast, 14 TooLate): real misses are predominantly TooLate (missed input).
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

        // Fast/Late symmetric pairs (Good 1/13, Break 6/8, 5/9, 4/10, 3/11, 2/12).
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
