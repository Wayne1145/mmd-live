using System.Numerics;
using Coocoo3D.Extensions.FileFormat;
using MmdLive.Rig;

namespace MmdLive.Checks;

// A lock of six capsules hangs from a moving anchor, next to a ball it must not enter.
static class PhysicsChecks
{
    const float Length = 1;

    public static void Run()
    {
        var bodies = new List<PMX_RigidBody>
        {
            Body(PMX_RigidBodyType.Kinematic, PMX_RigidBodyShape.Sphere, new(.02f), new(0, 10, 0)),
            Body(PMX_RigidBodyType.Kinematic, PMX_RigidBodyShape.Sphere, new(1), new(0, 6, 1.5f)),
        };
        var joints = new List<PMX_Joint>();
        for (int i = 0; i < 6; i++)
        {
            bodies.Add(
                Body(
                    PMX_RigidBodyType.Physics,
                    PMX_RigidBodyShape.Capsule,
                    new(.1f, .7f, 0),
                    new(0, 9.5f - i * Length, 0)
                )
            );
            joints.Add(
                new()
                {
                    AssociatedRigidBodyIndex1 = i == 0 ? 0 : i + 1,
                    AssociatedRigidBodyIndex2 = i + 2,
                    Position = new(0, 10 - i * Length, 0),
                    AngularMinimum = new(-.7f),
                    AngularMaximum = new(.7f),
                    RotationSpring = new(1),
                }
            );
        }
        using var world = new Physics(bodies, joints);
        float swing = 0,
            drift = 0;
        for (int frame = 0; frame < 660; frame++)
        {
            // Two seconds of quick head shaking, then the lock has to come to rest.
            float x = frame < 120 ? 1.5f * MathF.Sin(frame * .25f) : 0;
            world.Bodies[0].Target = new(x, 10, 0);
            var before = world.Bodies[^1].Position;
            world.Step(1f / 60);
            var tip = world.Bodies[^1].Position;
            Check.Require(float.IsFinite(tip.LengthSquared()), "physics diverged");
            swing = Math.Max(swing, Math.Abs(tip.X));
            if (frame >= 600)
                drift = Math.Max(drift, Vector3.Distance(before, tip));
            for (int i = 2; i < world.Bodies.Length; i++)
            {
                var b = world.Bodies[i];
                var top = b.Position + Vector3.Transform(Vector3.UnitY * Length / 2, b.Rotation);
                var above = world.Bodies[i == 2 ? 0 : i - 1];
                var socket =
                    i == 2
                        ? above.Position
                        : above.Position
                            - Vector3.Transform(Vector3.UnitY * Length / 2, above.Rotation);
                Check.Require(Vector3.Distance(top, socket) < .25f, $"link {i - 2} came apart by {Vector3.Distance(top, socket)} at {frame}");
                Check.Require(
                    Vector3.Distance(b.Position, world.Bodies[1].Position) > .9f,
                    "hair went through the collider"
                );
            }
        }
        Check.Require(swing > .5f, "hair did not follow the head");
        Check.Require(drift < .01f, $"hair did not come to rest: {drift}");
        Check.Require(
            Math.Abs(world.Bodies[^1].Position.X) < .5f && world.Bodies[^1].Position.Y < 5,
            "hair did not hang down"
        );
    }

    static PMX_RigidBody Body(
        PMX_RigidBodyType type,
        PMX_RigidBodyShape shape,
        Vector3 size,
        Vector3 at
    ) =>
        new()
        {
            AssociatedBoneIndex = -1,
            CollisionMask = 0xffff,
            Type = type,
            Shape = shape,
            Dimensions = size,
            Position = at,
            Mass = .2f,
            TranslateDamp = .5f,
            RotateDamp = .5f,
        };
}
