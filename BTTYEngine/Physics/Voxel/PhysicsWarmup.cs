using System;
using BTTYEngine.Animation;
using BTTYEngine.Defs;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// .NET compiles a method the first time it runs, and the physics has a great many that run only when something new happens: a first contact between two
    /// kinds of shape, a fast body, a pile, a first ragdoll. Left to play, each is a hitch of up to a tenth of a second. This does all of it once, at load, in a
    /// small world of its own that is then thrown away, so the game's own bodies, random numbers and results are as if it had never run.
    /// </summary>
    public static class PhysicsWarmup
    {
        const float Dt = 1f / 60f;

        /// <summary>Call while loading; it takes a fraction of a second.</summary>
        /// <param name="rig">A character that may later fall as a ragdoll, or null.</param>
        /// <returns>How many bodies it made.</returns>
        public static int Run(DefinitionDb db = null, Skeleton rig = null, float rigScale = 1f)
        {
            // A floor, a wall and a step, so that things touch one face, an edge, a corner and several boxes at once.
            var world = new VoxelWorld(1, 1, 1);
            for (int x = 0; x < world.X_SIZE; x++)
                for (int z = 0; z < world.Z_SIZE; z++)
                    for (int y = 0; y < 10; y++)
                        if (y < 2 || x == 0 || (z > 20 && y < 4))
                            world.SetVoxel(x, y, z, true, 1, VoxelType.Ground, Color.Gray, Color.Gray, 0);

            using var physics = new VoxelPhysics(world, db);
            long tick = 0;
            int made = 0;
            void Steps(int count) { for (int i = 0; i < count; i++) physics.Step(new SimStep(++tick, Dt, 1)); }
            void Add(BodySpec spec) { if (!physics.Create(spec).IsNone) made++; }
            BodySpec Shape(int kind, Vector3 at, float size) => kind == 0 ? BodySpec.Sphere(size, at)
                : kind == 1 ? BodySpec.Box(new Vector3(size, size * 0.6f, size * 0.8f), at) : BodySpec.Capsule(size * 0.7f, size, at);

            // Every kind of shape thrown fast at every kind that stands still, and at the wall.
            for (int still = 0; still < 3; still++)
                for (int thrown = 0; thrown < 3; thrown++)
                {
                    float z = 1.5f + (still * 3 + thrown) * 0.9f;
                    Add(Shape(still, new Vector3(4f, 2f, z), 0.3f) with { Kinematic = true });
                    Add(Shape(thrown, new Vector3(6f, 2f, z), 0.1f) with { Velocity = new Vector3(-14f, 0f, 0f), Continuous = true });
                    Add(Shape(thrown, new Vector3(2f, 1.5f, z), 0.1f) with { Velocity = new Vector3(-14f, 0f, 0f), Continuous = true });
                }
            Steps(60);

            // A pile of all of them, turning as they fall, so they rest on the floor and on each other in many ways.
            for (int i = 0; i < 36; i++)
                Add(Shape(i % 3, new Vector3(3f + (i % 3) * 0.35f, 1.6f + (i / 6) * 0.45f, 12f + (i / 3 % 2) * 0.35f), i % 4 == 0 ? 0.08f : 0.28f) with
                {
                    AngularVelocity = new Vector3(i % 5, i % 7, i % 3), Velocity = new Vector3(0.5f - (i % 2), 0f, 0f),
                });
            Steps(90);

            if (rig != null)
            {
                var joints = new Matrix[rig.Joints.Count];
                var pose = new Pose(rig.Joints.Count);
                // One onto the floor and one onto the pile.
                for (int i = 0; i < 2; i++)
                {
                    rig.EvaluateJoints(pose, Matrix.CreateScale(rigScale) * Matrix.CreateTranslation(i == 0 ? new Vector3(5f, 1.6f, 6f) : new Vector3(3.3f, 3f, 12f)), joints);
                    var doll = Ragdoll.Create(physics, rig, joints, joints, Dt, rigScale, new RagdollSettings { CollisionGroup = i + 3 });
                    if (doll == null) continue;
                    made += Ragdoll.Parts;
                    doll.Push(RagdollPart.Torso, new Vector3(60f, 20f, 0f));
                }
            }
            // Long enough to settle and fall asleep.
            Steps(240);
            return made;
        }
    }
}
