using System.Numerics;
using MmdLive.Tracking;

namespace MmdLive.Rig;

internal sealed partial class MotionFilter
{
    // One side's hand across samples. The hand model does not know every gesture: it loses the
    // hand, or returns a palm facing the wrong way or sitting somewhere else for a few frames.
    // Following that threw the arm down and back and twisted the wrist. Impossible changes are
    // treated as a lost hand, and a hand lost in view stays up and moves with the pose wrist.
    sealed class HandTrack
    {
        // Limits for one sample, above anything measured in real gestures (60° and .84 palms).
        const float MaxForwardTurn = 60,
            MaxPalmTurn = 75,
            MaxPalmScale = 2,
            MaxPalmStep = 1.5f;

        // A change that persists this long is real, such as a hand that moved while unseen.
        const int MaxDoubts = 5;

        // How long a lost hand keeps its arm up: followed by the pose wrist, without it, and
        // when it was last seen leaving through the bottom of the frame.
        const float FollowedSeconds = 3,
            UnfollowedSeconds = .8f,
            LeavingSeconds = .2f,
            LeavingHeight = .9f;

        readonly PointSet points = new();
        Vector3[]? observed,
            settled;
        Vector2? poseWrist;
        float away;
        int doubts;

        public Hand? Last { get; private set; }

        public void Reset()
        {
            points.Reset();
            observed = settled = null;
            poseWrist = null;
            away = 0;
            doubts = 0;
            Last = null;
        }

        // False for a detection that no real hand could have moved into since the last one.
        public bool Accepts(Hand hand)
        {
            if (observed == null || away > .25f || Continues(observed, hand.Points, hand.Left))
            {
                doubts = 0;
                return true;
            }
            if (++doubts <= MaxDoubts)
                return false;
            doubts = 0;
            return true;
        }

        static bool Continues(Vector3[] before, Vector3[] now, bool left)
        {
            var (forward, palm, size) = Frame(before, left);
            var (newForward, newPalm, newSize) = Frame(now, left);
            static float Angle(Vector3 a, Vector3 b) =>
                MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) * 180 / MathF.PI;
            return Angle(forward, newForward) < MaxForwardTurn
                && Angle(palm, newPalm) < MaxPalmTurn
                && Math.Max(size / newSize, newSize / size) < MaxPalmScale
                && Vector2.Distance(XY(before[0]), XY(now[0])) < size * MaxPalmStep;
        }

        static (Vector3 Forward, Vector3 Palm, float Size) Frame(Vector3[] p, bool left)
        {
            var (forward, palm) = PalmFrame(p, left);
            return (
                forward,
                palm,
                Math.Max(1, Vector3.Distance(p[HandLandmark.Wrist], p[HandLandmark.MiddleBase]))
            );
        }

        public Hand Seen(Hand hand, float dt, float unit, Vector2? pose)
        {
            // After a gap the old filter state describes another place.
            if (away > .1f)
            {
                points.Reset();
                settled = null;
            }
            away = 0;
            observed = hand.Points;
            var now = points.Step(hand.Points, dt, unit, Hands);
            var ahead = PalmStep(settled, now) * (HandLead / dt);
            settled = now;
            float palm = Vector2.Distance(
                XY(hand.Points[HandLandmark.Wrist]),
                XY(hand.Points[HandLandmark.MiddleBase])
            );
            poseWrist =
                pose is { } p && Vector2.Distance(p, XY(hand.Points[0])) < Math.Max(8, palm) * 1.2f
                    ? p
                    : null;
            return Last = hand with { Points = now.Select(q => q + ahead).ToArray() };
        }

        // The hand to keep showing while it is not detected, or null once the arm should rest.
        public Hand? Missed(float dt, Vector2? pose, int width, int height)
        {
            if (Last is not { } hand)
                return null;
            away += dt;
            settled = null;
            var wrist = XY(hand.Points[HandLandmark.Wrist]);
            float palm = Math.Max(8, Vector2.Distance(wrist, XY(hand.Points[HandLandmark.MiddleBase])));
            if (
                poseWrist is { } from
                && pose is { } to
                && Vector2.Distance(from, to) < palm * MaxPalmStep
            )
            {
                var step = (to - from) / 2;
                poseWrist = from + step;
                wrist += step;
                hand = hand with
                {
                    Points = hand.Points.Select(q => q + new Vector3(step, 0)).ToArray(),
                };
            }
            else
                poseWrist = null;
            // Seated performers raise their hands with the wrist at the bottom edge, so judge by the palm.
            var knuckles = XY(hand.Points[HandLandmark.MiddleBase]);
            bool inView = knuckles.Y < height * LeavingHeight && knuckles.X > 0 && knuckles.X < width;
            if (
                away
                > (
                    !inView ? LeavingSeconds
                    : poseWrist != null ? FollowedSeconds
                    : UnfollowedSeconds
                )
            )
            {
                Reset();
                return null;
            }
            return Last = hand with { Held = true };
        }

        // Mean image-plane movement of the palm since the previous sample.
        static Vector3 PalmStep(Vector3[]? before, Vector3[] now)
        {
            if (before == null)
                return Vector3.Zero;
            var sum = Vector2.Zero;
            foreach (int i in Palm)
                sum += XY(now[i]) - XY(before[i]);
            return new(sum / Palm.Length, 0);
        }
    }

    static Vector2 XY(Vector3 p) => new(p.X, p.Y);

    // Unit directions of a hand in image coordinates: wrist to middle finger, and out of the palm.
    internal static (Vector3 Forward, Vector3 Palm) PalmFrame(Vector3[] p, bool left)
    {
        static Vector3 Unit(Vector3 v, Vector3 fallback) =>
            v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : fallback;
        var forward = Unit(p[HandLandmark.MiddleBase] - p[HandLandmark.Wrist], -Vector3.UnitY);
        var normal = Vector3.Cross(forward, p[HandLandmark.IndexBase] - p[HandLandmark.LittleBase]);
        return (forward, Unit(left ? normal : -normal, -Vector3.UnitZ));
    }
}
