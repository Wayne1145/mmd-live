using System.Numerics;
using MmdLive.Tracking;

namespace MmdLive.Rig;

internal sealed partial class AvatarRig
{
    // A hand at the face is placed by the part that touches it, not by the wrist. An avatar's hand
    // is small next to its head, so matching the wrist left the fingers short of the chin.
    // Distances are in chin-to-forehead heights: full effect when touching, none half a face away.
    const float ContactNear = .15f,
        ContactFar = .6f;

    // A hand rests into the face rather than just reaching its outline.
    const float ContactPress = .15f;

    // Time for the shift onto the face to settle, and its current value per arm.
    const float ContactSeconds = .1f;
    readonly Vector2[] contactShift = new Vector2[2];

    // Avatar chin in the bind pose and the height of the eyes above it, read from the mesh.
    Vector3 chinRest;
    float eyesAboveChin;

    void PrepareFace()
    {
        eyesAboveChin = 0;
        int head = map.Head,
            leftEye = map.Sides[0].Eye,
            rightEye = map.Sides[1].Eye;
        if (head < 0 || leftEye < 0 || rightEye < 0)
            return;
        var eyes = (Model.Bones[leftEye].Position + Model.Bones[rightEye].Position) / 2;
        float halfWidth = Math.Abs(Model.Bones[leftEye].Position.X - eyes.X);
        float front = Model.Bones[head].Position.Z;
        float chin = float.PositiveInfinity;
        // The avatar faces -Z. Hair usually follows its own bones; the face follows the head.
        foreach (var v in Model.Vertices)
            if (
                Math.Abs(v.Coordinate.X - eyes.X) < halfWidth * .5f
                && v.Coordinate.Z < front
                && v.Coordinate.Y < Math.Min(eyes.Y, chin)
                && MainBone(v) == head
            )
                chin = v.Coordinate.Y;
        if (chin >= eyes.Y)
            return;
        chinRest = new(eyes.X, chin, front);
        eyesAboveChin = eyes.Y - chin;
    }

    static int MainBone(Coocoo3D.Extensions.FileFormat.PMX_Vertex v)
    {
        var w = v.Weights;
        float most = Math.Max(Math.Max(w.X, w.Y), Math.Max(w.Z, w.W));
        return most == w.X ? v.boneId0
            : most == w.Y ? v.boneId1
            : most == w.Z ? v.boneId2
            : v.boneId3;
    }

    // Where the wrist goes so that the touching part of the hand meets the same spot of the
    // avatar's face, seen from the front.
    (Vector2 Wrist, float Weight)? ContactTarget(Motion m, Hand hand)
    {
        var side = map.Sides[hand.Left ? 0 : 1];
        if (
            eyesAboveChin <= 1e-4f
            || m.Face.Length != FaceLandmark.Count
            || hand.Points.Length != HandLandmark.Count
            || !orientations.TryGetValue(side.Wrist, out var palm)
        )
            return null;
        var face = m.Face;
        var chin = face[FaceLandmark.Chin];
        var eyes = (face[FaceLandmark.LeftEyeOuter] + face[FaceLandmark.RightEyeOuter]) / 2;
        float eyeHeight = Vector2.Distance(XY(chin), XY(eyes)),
            faceHeight = Vector2.Distance(XY(chin), XY(face[FaceLandmark.Forehead]));
        if (eyeHeight < 8)
            return null;
        float scale = eyesAboveChin / eyeHeight;

        // Joints from the knuckles outward, with the avatar's offset of each from its wrist.
        Span<(int Landmark, Vector2 Reach, float Gap)> joints = stackalloc (int, Vector2, float)[12];
        int count = 0;
        float closest = float.PositiveInfinity;
        for (int finger = 1; finger < 5; finger++)
        {
            int previous = side.Wrist;
            var reach = Vector3.Zero;
            for (int part = 0; part < 3; part++)
            {
                int bone = side.Fingers[finger, part];
                if (bone < 0)
                    break;
                var segment = Model.Bones[bone].Position - Model.Bones[previous].Position;
                reach += absolute.TryGetValue(previous, out var aim) && part > 0
                    ? Vector3.Normalize(aim.target) * segment.Length()
                    : Vector3.Transform(segment, palm);
                int k = HandLandmark.Joint(finger, part);
                float gap = float.PositiveInfinity;
                foreach (var f in face)
                    gap = Math.Min(gap, Vector2.DistanceSquared(XY(f), XY(hand.Points[k])));
                gap = MathF.Sqrt(gap) / faceHeight;
                closest = Math.Min(closest, gap);
                joints[count++] = (k, XY(reach), gap);
                previous = bone;
            }
        }
        float t = Math.Clamp((ContactFar - closest) / (ContactFar - ContactNear), 0, 1);
        if (count == 0 || t <= 0)
            return null;
        // Blend the joints nearest the face, so contact can roll along the hand without a jump.
        var head = Vector3.Transform(chinRest, Skin[map.Head]);
        var target = Vector2.Zero;
        float total = 0;
        foreach (var (k, reach, gap) in joints[..count])
        {
            float w = MathF.Exp((closest - gap) / .12f);
            // Image x and y both point the opposite way to model x and y.
            var touch = Vector2.Lerp(XY(hand.Points[k]), XY(eyes), ContactPress);
            target += w * (XY(head) - (touch - XY(chin)) * scale - reach);
            total += w;
        }
        return (target / total, t * t * (3 - 2 * t));
    }
}
