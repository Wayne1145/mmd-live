using System.Numerics;
using MmdLive.Tracking;

namespace MmdLive.Rig;

internal sealed partial class AvatarRig
{
    // Palm orientation from the wrist, middle, index and little bases; then each finger segment.
    void AimHands(Motion m, RigTrace? frameTrace)
    {
        foreach (var h in m.Hands)
        {
            // The preview draws only what this frame observed. A held hand drives silently.
            var trace = h.Held ? null : frameTrace;
            var b = map.Sides[h.Left ? 0 : 1];
            var p = h.Points;
            int wrist = b.Wrist,
                middle = b.Finger(Digit.Middle, 0),
                index = b.Finger(Digit.Index, 0),
                little = b.Finger(Digit.Little, 0);
            var palmWrist = p[HandLandmark.Wrist];
            var palmMiddle = p[HandLandmark.MiddleBase];
            // The tracker keeps a hand whose wrist is just below the frame when its palm is in
            // view. Its extrapolated wrist still orients the palm.
            bool wristSeen = m.Sees(palmWrist) || (h.Points.Length == HandLandmark.Count && float.IsFinite(palmWrist.X) && float.IsFinite(palmWrist.Y));
            if (
                wrist >= 0
                && middle >= 0
                && index >= 0
                && little >= 0
                && wristSeen
                && m.Sees(palmMiddle)
                && m.Sees(p[HandLandmark.IndexBase])
                && m.Sees(p[HandLandmark.LittleBase])
                && (palmMiddle - palmWrist).LengthSquared() > .001f
            )
            {
                orientations[wrist] = PalmRotation(
                    Model.Bones[middle].Position - Model.Bones[wrist].Position,
                    Model.Bones[index].Position - Model.Bones[little].Position,
                    ToModel(palmMiddle - palmWrist),
                    ToModel(p[HandLandmark.IndexBase] - p[HandLandmark.LittleBase])
                );
                trace?.Mark(wrist, middle);
            }
            else if (wristSeen && m.Sees(palmMiddle))
                Aim(wrist, middle, palmMiddle - palmWrist, trace);
            var (forward, palmOut) = MotionFilter.PalmFrame(p, h.Left);
            for (int finger = 0; finger < 5; finger++)
            {
                float bend = 0;
                var ahead = forward;
                for (int part = 0; part < 3; part++)
                {
                    int joint = b.Fingers[finger, part],
                        next = part < 2 ? b.Fingers[finger, part + 1] : -1;
                    if (joint < 0)
                        continue;
                    int k = HandLandmark.Joint(finger, part);
                    if (!m.Sees(p[k]) || !m.Sees(p[k + 1]))
                        continue;
                    var direction = p[k + 1] - p[k];
                    // The thumb moves in a plane of its own.
                    if (finger > 0)
                        direction = Flex(direction, palmOut, part, ref ahead, ref bend);
                    if (next >= 0)
                        Aim(joint, next, direction, trace);
                    else
                    {
                        // A fingertip bone has no child to aim at. Aim its offset from the previous joint.
                        int prev = b.Fingers[finger, Math.Max(0, part - 1)];
                        if (prev >= 0 && prev != joint)
                        {
                            var tail = Model.Bones[joint].Position - Model.Bones[prev].Position;
                            absolute[joint] = (tail, ToModel(direction));
                            trace?.Mark(joint, offset: tail);
                        }
                    }
                }
            }
        }
    }

    // Keeps a finger inside what a hand can do. On gestures the hand model does not know, its
    // depths bend fingers backwards or sideways. Each segment bends in the finger's own plane,
    // towards the palm, by a limited angle from the one before.
    static Vector3 Flex(Vector3 direction, Vector3 palm, int part, ref Vector3 ahead, ref float bend)
    {
        if (direction.LengthSquared() < 1e-8f)
            return direction;
        float length = direction.Length();
        if (part == 0)
        {
            var across = Vector3.Cross(palm, ahead);
            float spread = Math.Clamp(Vector3.Dot(direction, across) / length, -.42f, .42f);
            ahead = Vector3.Normalize(ahead * MathF.Sqrt(1 - spread * spread) + across * spread);
        }
        float turn = MathF.Atan2(Vector3.Dot(direction, palm), Vector3.Dot(direction, ahead)) - bend;
        turn = MathF.IEEERemainder(turn, 2 * MathF.PI);
        // Past the limit, the short way round can look like a backward bend.
        if (turn < -MathF.PI / 2)
            turn += 2 * MathF.PI;
        var (least, most) = part switch
        {
            0 => (-.35f, 1.65f),
            1 => (-.1f, 1.95f),
            _ => (-.15f, 1.4f),
        };
        bend += Math.Clamp(turn, least, most);
        return (ahead * MathF.Cos(bend) + palm * MathF.Sin(bend)) * length;
    }
}
