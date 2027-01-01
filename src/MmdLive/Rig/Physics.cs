using System.Numerics;
using BulletSharp;
using Coocoo3D.Extensions.FileFormat;
using BtMatrix = BulletSharp.Math.Matrix;
using BtVector = BulletSharp.Math.Vector3;

namespace MmdLive.Rig;

// A Bullet world with the rigid bodies and spring joints of one model. MMD simulates with Bullet too,
// so the values in a model file mean the same here. One unit is 8 cm.
internal sealed class Physics : IDisposable
{
    const float Gravity = 98,
        StepsPerSecond = 180;

    internal sealed class Body
    {
        public required int Bone;
        public required PMX_RigidBodyType Type;
        public required Vector3 RestPosition;
        public required Quaternion RestRotation;
        public required RigidBody Native;
        public Vector3 Position,
            From,
            Target;
        public Quaternion Rotation,
            RotationFrom,
            RotationTarget;
        public bool Moves => Type != PMX_RigidBodyType.Kinematic;

        public void Place()
        {
            Position = From = Target;
            Rotation = RotationFrom = RotationTarget;
            Native.CenterOfMassTransform = Native.InterpolationWorldTransform = ToBullet(
                Target,
                RotationTarget
            );
            Native.LinearVelocity = Native.AngularVelocity = default;
            Native.InterpolationLinearVelocity = Native.InterpolationAngularVelocity = default;
            Native.ClearForces();
        }
    }

    readonly DefaultCollisionConfiguration configuration = new();
    readonly CollisionDispatcher dispatcher;
    readonly DbvtBroadphase broadphase = new();
    readonly SequentialImpulseConstraintSolver solver = new();
    readonly DiscreteDynamicsWorld world;
    readonly List<TypedConstraint> joints = [];
    readonly List<CollisionShape> shapes = [];
    public Body[] Bodies { get; }

    public Physics(List<PMX_RigidBody> bodies, List<PMX_Joint> links)
    {
        dispatcher = new(configuration);
        world = new(dispatcher, broadphase, solver, configuration)
        {
            Gravity = new(0, -Gravity, 0),
        };
        Bodies = bodies.Select(Create).ToArray();
        foreach (var j in links)
            if (
                (uint)j.AssociatedRigidBodyIndex1 < (uint)Bodies.Length
                && (uint)j.AssociatedRigidBodyIndex2 < (uint)Bodies.Length
                && Bodies[j.AssociatedRigidBodyIndex1] is var a
                && Bodies[j.AssociatedRigidBodyIndex2] is var b
                && a != b
                && (a.Moves || b.Moves)
            )
                Link(j, a, b);
    }

    static Quaternion Turn(Vector3 angles) =>
        Quaternion.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z);

    static BtMatrix ToBullet(Vector3 p, Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(q);
        return new()
        {
            M11 = m.M11,
            M12 = m.M12,
            M13 = m.M13,
            M21 = m.M21,
            M22 = m.M22,
            M23 = m.M23,
            M31 = m.M31,
            M32 = m.M32,
            M33 = m.M33,
            M41 = p.X,
            M42 = p.Y,
            M43 = p.Z,
            M44 = 1,
        };
    }

    Body Create(PMX_RigidBody source)
    {
        var size = Vector3.Abs(source.Dimensions);
        CollisionShape shape = source.Shape switch
        {
            PMX_RigidBodyShape.Sphere => new SphereShape(size.X),
            PMX_RigidBodyShape.Box => new BoxShape(size.X, size.Y, size.Z),
            _ => new CapsuleShape(size.X, size.Y),
        };
        shapes.Add(shape);
        bool moves = source.Type != PMX_RigidBodyType.Kinematic;
        // Bullet treats a body without mass as fixed, which would freeze the bone in the air.
        double mass = !moves ? 0 : source.Mass > 0 ? source.Mass : 1;
        var rotation = Turn(source.Rotation);
        using var info = new RigidBodyConstructionInfo(
            mass,
            null,
            shape,
            moves ? shape.CalculateLocalInertia(mass) : default
        )
        {
            LinearDamping = source.TranslateDamp,
            AngularDamping = source.RotateDamp,
            Restitution = source.Restitution,
            Friction = source.Friction,
            AdditionalDamping = true,
            StartWorldTransform = ToBullet(source.Position, rotation),
        };
        var native = new RigidBody(info) { ActivationState = ActivationState.DisableDeactivation };
        if (!moves)
            native.CollisionFlags |= CollisionFlags.KinematicObject;
        world.AddRigidBody(native, 1 << source.CollisionGroup, source.CollisionMask);
        return new()
        {
            Bone = source.AssociatedBoneIndex,
            Type = source.Type,
            RestPosition = source.Position,
            RestRotation = rotation,
            Native = native,
            Position = source.Position,
            From = source.Position,
            Target = source.Position,
            Rotation = rotation,
            RotationFrom = rotation,
            RotationTarget = rotation,
        };
    }

    void Link(PMX_Joint j, Body a, Body b)
    {
        var frame = Turn(j.Rotation);
        BtMatrix Frame(Body body)
        {
            var inverse = Quaternion.Inverse(body.RestRotation);
            return ToBullet(
                Vector3.Transform(j.Position - body.RestPosition, inverse),
                inverse * frame
            );
        }
        // The loader mirrors X, which swaps and negates limits along X and around Y and Z.
        Vector3 lo = j.LinearMinimum,
            hi = j.LinearMaximum,
            angleLo = j.AngularMinimum,
            angleHi = j.AngularMaximum;
        var joint = new Generic6DofSpringConstraint(a.Native, b.Native, Frame(a), Frame(b), true)
        {
            LinearLowerLimit = new(-hi.X, lo.Y, lo.Z),
            LinearUpperLimit = new(-lo.X, hi.Y, hi.Z),
            AngularLowerLimit = new(angleLo.X, -angleHi.Y, -angleHi.Z),
            AngularUpperLimit = new(angleHi.X, -angleLo.Y, -angleLo.Z),
        };
        for (int axis = 0; axis < 6; axis++)
        {
            float spring = axis < 3 ? j.LinearSpring[axis] : j.RotationSpring[axis - 3];
            if (spring == 0)
                continue;
            joint.EnableSpring(axis, true);
            joint.SetStiffness(axis, spring);
        }
        // Linked bodies often overlap at the joint. Colliding there would shake them without end.
        world.AddConstraint(joint, true);
        joints.Add(joint);
    }

    // The caller has set Target and RotationTarget of every kinematic body.
    public void Step(float seconds)
    {
        int steps = Math.Max(1, (int)MathF.Round(seconds * StepsPerSecond));
        for (int s = 1; s <= steps; s++)
        {
            float t = (float)s / steps;
            foreach (var b in Bodies)
                if (!b.Moves)
                    b.Native.CenterOfMassTransform = ToBullet(
                        Vector3.Lerp(b.From, b.Target, t),
                        Quaternion.Slerp(b.RotationFrom, b.RotationTarget, t)
                    );
            world.StepSimulation(seconds / steps, 0);
        }
        foreach (var b in Bodies)
            if (b.Moves)
            {
                var m = b.Native.CenterOfMassTransform;
                b.Position = new((float)m.M41, (float)m.M42, (float)m.M43);
                b.Rotation = Quaternion.CreateFromRotationMatrix(
                    new(
                        (float)m.M11, (float)m.M12, (float)m.M13, 0,
                        (float)m.M21, (float)m.M22, (float)m.M23, 0,
                        (float)m.M31, (float)m.M32, (float)m.M33, 0,
                        0, 0, 0, 1
                    )
                );
            }
            else
            {
                b.Position = b.From = b.Target;
                b.Rotation = b.RotationFrom = b.RotationTarget;
            }
    }

    public void Dispose()
    {
        foreach (var joint in joints)
        {
            world.RemoveConstraint(joint);
            joint.Dispose();
        }
        foreach (var body in Bodies)
        {
            world.RemoveRigidBody(body.Native);
            body.Native.Dispose();
        }
        foreach (var shape in shapes)
            shape.Dispose();
        world.Dispose();
        solver.Dispose();
        broadphase.Dispose();
        dispatcher.Dispose();
        configuration.Dispose();
    }
}
