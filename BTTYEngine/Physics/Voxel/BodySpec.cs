using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    public enum BodyShape : byte { Sphere, Box, Capsule }

    /// <summary>
    /// Everything needed to create a body. Build one with <see cref="Sphere"/>, <see cref="Box"/> or <see cref="Capsule"/> and adjust with a
    /// <c>with { ... }</c> expression. Mass is density times volume (a <see cref="Mass"/> above 0 overrides it); density comes from the spec,
    /// else from the material in the definitions, else from the configuration's default.
    /// </summary>
    public struct BodySpec
    {
        public BodyShape Shape;
        /// <summary>Sphere: X is the radius. Box: half extents. Capsule: X is the radius and Y the half length of the straight part (along local Y).</summary>
        public Vector3 Size;
        public Vector3 Position;
        public Quaternion Orientation;
        public Vector3 Velocity;
        public Vector3 AngularVelocity;

        /// <summary>Material id in the definitions (0 = none). Gives density, friction and the material reported in impact events.</summary>
        public byte Material;
        /// <summary>Kilograms per cubic metre; 0 = take it from the material, else the configuration default.</summary>
        public float Density;
        /// <summary>Kilograms; above 0 it overrides density times volume.</summary>
        public float Mass;
        /// <summary>The body's own dry friction coefficient; 0 = take it from the material, else the configuration default.</summary>
        public float Friction;
        /// <summary>Fraction of the closing speed given back on a hit hard enough to raise an impact event (0.5 = bounces to a quarter of the height). Negative (the default) = take it from <see cref="Material"/>. The livelier of the two surfaces wins.</summary>
        public float Restitution;
        /// <summary>Cubic metres of water it pushes aside (its lift). 0 = the volume of its own substance, mass over density, never more than the shape;
        /// give a hollow thing (a ball) its shape's volume. Negative = water ignores it.</summary>
        public float Displacement;
        /// <summary>Square metres the moving air pushes on. 0 = worked out from the shape; negative = air ignores it.</summary>
        public float DragArea;
        public float LinearDamping;
        public float AngularDamping;
        /// <summary>1 = normal gravity, 0 = none (a floating balloon, a glider), negative flips it.</summary>
        public float GravityScale;
        /// <summary>Continuous collision detection, for small fast bodies (thrown items, grenades: a voxel is only 0.5 wide).</summary>
        public bool Continuous;
        /// <summary>May be recycled when the body cap is reached (debris, scraps).</summary>
        public bool Expendable;
        /// <summary>Moved by the owner, never by the simulation (the hero). It pushes dynamic bodies but is not pushed back. See <see cref="VoxelPhysics.PushContacts"/>.</summary>
        public bool Kinematic;
        /// <summary>Bodies of one jointed thing share a group above 0, so that some of its parts can pass through each other.</summary>
        public int CollisionGroup;
        /// <summary>This body's number in its group, 0 to 31.</summary>
        public int CollisionIndex;
        /// <summary>Bit n set: do not collide with the group's body number n.</summary>
        public uint CollisionIgnore;
        /// <summary>Optional chemistry body whose position follows this body after every step.</summary>
        public Chemistry.ChemistryBody Chemistry;
        /// <summary>Optional owner, handed back when the adapter removes the body (it fell out of the world).</summary>
        public object Owner;

        public BodySpec()
        {
            Shape = BodyShape.Sphere; Size = new Vector3(0.5f); Position = Vector3.Zero; Orientation = Quaternion.Identity;
            Velocity = Vector3.Zero; AngularVelocity = Vector3.Zero; Material = 0; Density = 0f; Mass = 0f; Friction = 0f; Restitution = -1f;
            Displacement = 0f; DragArea = 0f; LinearDamping = 0f; AngularDamping = 0f; GravityScale = 1f; Continuous = false; Expendable = false; Kinematic = false;
            Chemistry = null; Owner = null; CollisionGroup = 0; CollisionIndex = 0; CollisionIgnore = 0u;
        }

        public static BodySpec Sphere(float radius, Vector3 position) =>
            new BodySpec { Shape = BodyShape.Sphere, Size = new Vector3(radius), Position = position, Continuous = radius < 0.3f };

        public static BodySpec Box(Vector3 halfExtents, Vector3 position) =>
            new BodySpec { Shape = BodyShape.Box, Size = halfExtents, Position = position, Continuous = System.Math.Min(halfExtents.X, System.Math.Min(halfExtents.Y, halfExtents.Z)) < 0.2f };

        public static BodySpec Capsule(float radius, float halfLength, Vector3 position) =>
            new BodySpec { Shape = BodyShape.Capsule, Size = new Vector3(radius, halfLength, 0f), Position = position };

        /// <summary>Radius of a sphere that contains the shape.</summary>
        public readonly float BoundingRadius => Shape switch
        {
            BodyShape.Sphere => Size.X,
            BodyShape.Box => Size.Length(),
            _ => Size.X + Size.Y,
        };

        /// <summary>Volume in cubic metres (world units are metres).</summary>
        public readonly float Volume => Shape switch
        {
            BodyShape.Sphere => 4f / 3f * MathF.PI * Size.X * Size.X * Size.X,
            BodyShape.Box => 8f * Size.X * Size.Y * Size.Z,
            _ => MathF.PI * Size.X * Size.X * (2f * Size.Y) + 4f / 3f * MathF.PI * Size.X * Size.X * Size.X,
        };
    }
}
