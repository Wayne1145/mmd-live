using System.Diagnostics;
using System.Numerics;
using Coocoo3D.Extensions.FileFormat;

namespace MmdLive.Rig;

internal sealed partial class AvatarRig
{
    Physics? physics;
    // For each bone, the simulated body that moves it, or null.
    Physics.Body?[] simulated = [];
    // Simulated bones and everything attached to them, parents first.
    int[] swaying = [];
    long lastPhysics;

    public void Dispose()
    {
        physics?.Dispose();
        physics = null;
    }

    void PreparePhysics()
    {
        if (Model.RigidBodies.All(b => b.Type == PMX_RigidBodyType.Kinematic))
            return;
        physics = new(Model.RigidBodies, Model.Joints);
        simulated = new Physics.Body?[Model.Bones.Count];
        foreach (var body in physics.Bodies)
            if (body.Moves && (uint)body.Bone < (uint)simulated.Length)
                simulated[body.Bone] = body;
        var moved = new bool[simulated.Length];
        foreach (int i in order)
        {
            int parent = Model.Bones[i].ParentIndex;
            moved[i] = simulated[i] != null || parent >= 0 && moved[parent] || CopiesSwing(i);
        }
        swaying = order.Where(i => moved[i]).ToArray();
    }

    // A bone that repeats the rotation of a simulated bone, such as the second layer of a skirt.
    bool CopiesSwing(int i) =>
        (Model.Bones[i].Flags & PMX_BoneFlag.AcquireRotate) != 0
        && (uint)Model.Bones[i].AppendBoneIndex < (uint)simulated.Length
        && simulated[Model.Bones[i].AppendBoneIndex] != null;

    // Runs after the pose of this render frame. It moves hair and skirts also while the pose rests.
    internal void StepPhysics(long now)
    {
        if (physics == null)
            return;
        float elapsed =
            lastPhysics == 0 ? 0 : (float)Stopwatch.GetElapsedTime(lastPhysics, now).TotalSeconds;
        if (lastPhysics != 0 && elapsed <= 0)
            return;
        // After a pause or a jump across the stage the bodies start from the new pose.
        bool restart = lastPhysics == 0 || elapsed > .5f;
        lastPhysics = now;
        float jump = (Max.Y - Min.Y) * .2f;
        foreach (var body in physics.Bodies)
        {
            if (body.Moves || (uint)body.Bone >= (uint)positions.Length)
                continue;
            (body.Target, body.RotationTarget) = Carried(body);
            restart |= Vector3.DistanceSquared(body.Target, body.From) > jump * jump;
        }
        if (!restart)
        {
            physics.Step(Math.Min(elapsed, .05f));
            restart = physics.Bodies.Any(b => !float.IsFinite(b.Position.LengthSquared()));
        }
        if (restart)
            RestartPhysics(physics);
        foreach (int i in swaying)
        {
            if (simulated[i] is { } body)
                Follow(i, body);
            else if (CopiesSwing(i))
                Copy(i);
            else
                Compose(i);
        }
    }

    (Vector3 Position, Quaternion Rotation) Carried(Physics.Body body) =>
        (
            positions[body.Bone]
                + Vector3.Transform(
                    body.RestPosition - Model.Bones[body.Bone].Position,
                    global[body.Bone]
                ),
            Quaternion.Normalize(global[body.Bone] * body.RestRotation)
        );

    void RestartPhysics(Physics world)
    {
        foreach (int i in swaying)
            Compose(i);
        foreach (var body in world.Bodies)
        {
            if ((uint)body.Bone < (uint)positions.Length)
                (body.Target, body.RotationTarget) = Carried(body);
            body.Place();
        }
    }

    void Follow(int i, Physics.Body body)
    {
        var rest = Model.Bones[i].Position;
        Compose(i);
        global[i] = Quaternion.Normalize(body.Rotation * Quaternion.Inverse(body.RestRotation));
        // The strict type takes only its rotation from the simulation and stays on its parent.
        if (body.Type != PMX_RigidBodyType.PhysicsStrict)
            positions[i] = body.Position - Vector3.Transform(body.RestPosition - rest, global[i]);
        Skin[i] = SkinOf(i);
    }

    void Copy(int i)
    {
        int source = Model.Bones[i].AppendBoneIndex,
            parent = Model.Bones[source].ParentIndex;
        var swing =
            parent < 0 ? global[source] : Quaternion.Inverse(global[parent]) * global[source];
        var own = rotations[i];
        rotations[i] = Quaternion.Slerp(
            Quaternion.Identity,
            swing,
            Math.Clamp(Model.Bones[i].AppendBoneRatio, -1, 1)
        );
        Compose(i);
        rotations[i] = own;
    }
}
