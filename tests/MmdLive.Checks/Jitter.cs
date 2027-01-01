using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using MmdLive.Rig;
using MmdLive.Tracking;

namespace MmdLive.Checks;

// Measures how jumpy the live avatar is on recorded observations: a 30 fps source drawn by a
// 60 Hz render loop, exactly as in the studio. Reports, per joint, angular travel, single-frame
// jumps and back-and-forth reversals, how far the rig wrist sits from the observed wrist, and
// how many milliseconds the avatar trails the performer. Camera and inference time are extra.
internal static class Jitter
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    static readonly string[] Joints =
    [
        "上半身",
        "頭",
        "左腕",
        "左ひじ",
        "左手首",
        "右腕",
        "右ひじ",
        "右手首",
    ];

    internal static void Run(string model, string observations, bool full, string? frames = null)
    {
        var rig = new AvatarRig(model);
        // Optional: one PNG per 60 Hz frame, to watch the motion instead of reading numbers.
        using var renderer = frames == null
            ? null
            : new MmdLive.Rendering.Renderer(0, MmdLive.Rendering.GraphicsAdapter.List().First().Index, 640, 360)
            {
                FullBody = full,
            };
        if (frames != null)
        {
            Directory.CreateDirectory(frames);
            renderer!.Load(rig);
        }
        int[] joints = Joints.Select(n => rig.Model.Bones.FindIndex(b => b.Name == n)).ToArray();
        if (joints.Contains(-1))
            throw new InvalidDataException("Jitter check requires a standard MMD upper body");
        Quaternion Rotation(int i) =>
            Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rig.Skin[i]));
        static float Angle(Quaternion a, Quaternion b) =>
            360 / MathF.PI * MathF.Acos(Math.Clamp(Math.Abs(Quaternion.Dot(a, b)), 0, 1));

        long tick = Stopwatch.Frequency / 30,
            render = Stopwatch.Frequency / 60;
        var travel = new double[joints.Length];
        var jumps = new int[joints.Length];
        var reversals = new int[joints.Length];
        Quaternion[]? previous = null;
        Vector3[]? lastAxis = null;
        var wristError = new List<float>();
        int rendered = 0,
            sample = 0,
            handToggles = 0;
        bool[] hadHand = new bool[2];
        int armed = 0,
            hanging = 0,
            bent = 0;
        int jaw = rig.Model.Morphs.FindIndex(m => m.Name == "あ");
        Follow[] follow = [new("左手首"), new("右手首"), new("頭の傾き"), new("頭の向き"), new("口"), new("上半身の傾き")];
        foreach (var line in File.ReadLines(observations))
        {
            var motion = JsonSerializer.Deserialize<Motion>(line, Json)!;
            for (int s = 0; s < 2; s++)
            {
                bool has = motion.Hands.Any(h => h.Left == (s == 0));
                if (sample > 0 && has != hadHand[s])
                    handToggles++;
                hadHand[s] = has;
            }
            long stamp = (sample + 1) * tick;
            var input = new InputSample(motion, stamp);
            foreach (long now in new[] { stamp, stamp + render })
            {
                var trace = rig.ApplySample(input, full, now);
                rig.StepPhysics(now);
                var current = joints.Select(Rotation).ToArray();
                if (previous != null)
                {
                    lastAxis ??= new Vector3[joints.Length];
                    for (int j = 0; j < joints.Length; j++)
                    {
                        float step = Angle(current[j], previous[j]);
                        travel[j] += step;
                        // 8° in one 60 Hz frame is 480°/s: a snap, or a very fast gesture.
                        if (step > 8)
                        {
                            jumps[j]++;
                            if (Environment.GetEnvironmentVariable("JITTER_LIST") == "1")
                                Console.WriteLine(
                                    $"sample {sample,4} {Joints[j]} {step,5:0.0} deg  hands L={motion.Hands.Any(h => h.Left)} R={motion.Hands.Any(h => !h.Left)}  vis el {motion.Visibility.ElementAtOrDefault(13):0.00}/{motion.Visibility.ElementAtOrDefault(14):0.00} wr {motion.Visibility.ElementAtOrDefault(15):0.00}/{motion.Visibility.ElementAtOrDefault(16):0.00}"
                                );
                        }
                        var delta = current[j] * Quaternion.Inverse(previous[j]);
                        if (delta.W < 0)
                            delta = -delta;
                        var axis = new Vector3(delta.X, delta.Y, delta.Z);
                        if (step > 1.5f)
                        {
                            axis = Vector3.Normalize(axis);
                            if (Vector3.Dot(axis, lastAxis[j]) < -.5f)
                                reversals[j]++;
                            lastAxis[j] = axis;
                        }
                    }
                }
                previous = current;
                bool fresh = now == stamp;
                for (int side = 0; side < 2; side++)
                {
                    var hand = motion.Hands.FirstOrDefault(h => h.Left == (side == 0));
                    int bone = joints[side == 0 ? 4 : 7];
                    var at = Vector3.Transform(rig.Model.Bones[bone].Position, rig.Skin[bone]);
                    follow[side].Add(
                        fresh,
                        hand == null ? null : new(-hand.Points[0].X, -hand.Points[0].Y),
                        new(at.X, at.Y)
                    );
                }
                var face = motion.Face;
                Vector3? eyes = face.Length == 478 ? face[263] - face[33] : null;
                var across = Vector3.Transform(Vector3.UnitX, current[1]);
                follow[2].Add(
                    fresh,
                    eyes is { } r ? new(MathF.Atan2(r.Y, r.X), 0) : null,
                    new(MathF.Atan2(across.Y, across.X), 0)
                );
                follow[3].Add(
                    fresh,
                    eyes is { } y ? new(MathF.Atan2(-y.Z, y.X), 0) : null,
                    new(MathF.Atan2(across.Z, across.X), 0)
                );
                follow[4].Add(
                    fresh,
                    motion.Expressions.Length == 52 ? new(motion.Expressions[25], 0) : null,
                    new(jaw < 0 ? 0 : rig.EffectiveWeights[jaw], 0)
                );
                var torso = Vector3.Transform(Vector3.UnitX, current[0]);
                follow[5].Add(
                    fresh,
                    motion.Sees(11) && motion.Sees(12)
                        ? new(
                            MathF.Atan2(
                                motion.Body[11].Y - motion.Body[12].Y,
                                motion.Body[11].X - motion.Body[12].X
                            ),
                            0
                        )
                        : null,
                    new(MathF.Atan2(torso.Y, torso.X), 0)
                );
                if (renderer != null)
                {
                    renderer.Render();
                    renderer.SavePng(Path.Combine(frames!, $"{rendered:D5}.png"));
                }
                rendered++;
                if (now == stamp)
                {
                    var snapshot = rig.Snapshot(trace, motion);
                    foreach (var hand in motion.Hands)
                    {
                        int wrist = joints[hand.Left ? 4 : 7];
                        Vector3 At(int i) => Vector3.Transform(rig.Model.Bones[i].Position, rig.Skin[i]);
                        var (top, elbow, end) = (At(joints[hand.Left ? 2 : 5]), At(joints[hand.Left ? 3 : 6]), At(wrist));
                        var middle = At(rig.Model.Bones.FindIndex(b => b.Name.Normalize(System.Text.NormalizationForm.FormKC) == (hand.Left ? "左" : "右") + "中指1"));
                        float reach = Vector3.Distance(top, elbow);
                        // The forearm dangles from an elbow lifted to the shoulder.
                        bool dangles = elbow.Y > top.Y - reach * .35f && end.Y < elbow.Y - reach * .3f;
                        float bend = 57.3f * MathF.Acos(
                            Math.Clamp(Vector3.Dot(Vector3.Normalize(end - elbow), Vector3.Normalize(middle - end)), -1, 1)
                        );
                        armed++;
                        hanging += dangles ? 1 : 0;
                        bent += bend > 65 ? 1 : 0;
                        if (Environment.GetEnvironmentVariable("ARM_LIST") == "1")
                            Console.WriteLine($"arm {sample} {(hand.Left ? "L" : "R")} elbow {(elbow - top) / reach:0.00} wrist {(end - top) / reach:0.00} bend {bend:0} {(dangles ? "DANGLES" : "")}");
                        if (snapshot.Alignment is { } a)
                        {
                            var p = Vector3.Transform(rig.Model.Bones[wrist].Position, rig.Skin[wrist]);
                            wristError.Add(
                                100
                                    * Vector2.Distance(a.Pixel(p), new(hand.Points[0].X, hand.Points[0].Y))
                                    / motion.Width
                            );
                        }
                    }
                }
            }
            sample++;
        }
        double seconds = rendered / 60.0;
        Console.WriteLine(
            $"{sample} samples, {seconds:0.0} s, hand appear/disappear events {handToggles}"
        );
        Console.WriteLine($"{"joint", -8} {"deg/s", 8} {"jumps", 6} {"reversals", 10}");
        for (int j = 0; j < joints.Length; j++)
            Console.WriteLine(
                $"{Joints[j], -8} {travel[j] / seconds, 8:0.0} {jumps[j], 6} {reversals[j], 10}"
            );
        Console.WriteLine(
            $"{"total", -8} {travel.Sum() / seconds, 8:0.0} {jumps.Sum(), 6} {reversals.Sum(), 10}"
        );
        if (wristError.Count > 0)
        {
            wristError.Sort();
            Console.WriteLine(
                $"wrist error vs observed hand: median {wristError[wristError.Count / 2]:0.00}% p90 {wristError[(int)(wristError.Count * .9)]:0.00}% of frame width"
            );
        }
        if (armed > 0)
            Console.WriteLine(
                $"arms with a hand: forearm dangling from a raised elbow {100.0 * hanging / armed:0.0}%, wrist bent over 65° {100.0 * bent / armed:0.0}%"
            );
        Console.WriteLine("lag " + string.Join("  ", follow.Select(f => f.Report())));
    }

    // Lag of the avatar behind one observed signal, from the peak of their velocity correlation.
    sealed class Follow(string name)
    {
        readonly List<Vector2?> seen = [];
        readonly List<Vector2> shown = [];

        public void Add(bool fresh, Vector2? observed, Vector2 avatar)
        {
            // Render frames between samples are filled in later, halfway to the next sample.
            seen.Add(fresh ? observed : null);
            shown.Add(avatar);
        }

        public string Report()
        {
            for (int i = 1; i + 1 < seen.Count; i += 2)
                seen[i] = seen[i - 1] is { } a && seen[i + 1] is { } b ? (a + b) / 2 : null;
            const int longest = 30;
            var score = new double[longest + 1];
            for (int lag = 0; lag <= longest; lag++)
            {
                double cross = 0,
                    left = 0,
                    right = 0;
                for (int i = 2; i + lag + 2 < seen.Count; i++)
                {
                    // Skip spans where the signal was lost: reacquisition is not following.
                    if (seen[i - 2] is not { } a || seen[i + 2] is not { } b || seen[i] is null)
                        continue;
                    var v = b - a;
                    var w = shown[i + lag + 2] - shown[i + lag - 2];
                    cross += Vector2.Dot(v, w);
                    left += v.LengthSquared();
                    right += w.LengthSquared();
                }
                score[lag] = left > 0 && right > 0 ? cross / Math.Sqrt(left * right) : 0;
            }
            int best = Array.IndexOf(score, score.Max());
            double peak = best;
            if (best > 0 && best < longest)
            {
                double curve = score[best - 1] - 2 * score[best] + score[best + 1];
                if (curve < 0)
                    peak += .5 * (score[best - 1] - score[best + 1]) / curve;
            }
            return $"{name} {peak * 1000 / 60:0} ms (r {score[best]:0.00})";
        }
    }
}
