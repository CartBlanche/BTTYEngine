using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine
{
    /// <summary>
    /// An over-the-shoulder third person camera: close behind a character and off to one side, turning after them, so they stand to one side of the frame and
    /// the way ahead is open. Rather than let a wall get between it and them it comes in behind their head, and then closer. Gives an eye and a point to look at; any camera can use them. No allocation.
    /// </summary>
    public sealed class ShoulderCamera
    {
        /// <summary>The height of the shoulders above the feet.</summary>
        public float Height = 2.6f;
        /// <summary>To the character's right; negative looks over the left shoulder.</summary>
        public float Side = 0.8f;
        public float Distance = 3.8f;
        /// <summary>The eye's height above the shoulders.</summary>
        public float Rise = 0.5f;
        /// <summary>How fast it comes round after the character, and eases back out after coming in.</summary>
        public float TurnRate = 5f, EaseRate = 3f;
        /// <summary>The room kept round the eye.</summary>
        public float Radius = 0.3f;

        public Vector3 Eye { get; private set; }
        public Vector3 LookAt { get; private set; }

        float _yaw, _arm = 1f, _side = 1f;
        bool _placed;

        /// <summary>The next update starts afresh, straight behind.</summary>
        public void Reset() => _placed = false;

        public void Update(float dt, Vector3 feet, float yaw, VoxelWorld world)
        {
            if (!_placed) { _yaw = yaw; _arm = 1f; _side = 1f; }
            _yaw += MathHelper.WrapAngle(yaw - _yaw) * (1f - MathF.Exp(-TurnRate * dt));
            var forward = new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw));
            var right = new Vector3(-forward.Z, 0f, forward.X);
            var neck = feet + new Vector3(0f, Height, 0f);
            // Where something is in the way, first come in behind the head: the furthest out to the side that leaves the whole way back clear.
            float wanted = 0f, best = -1f;
            for (int i = 3; i >= 0; i--)
            {
                float share = i / 3f, clear = Back(world, neck, forward, right, share);
                if (clear > best + 0.001f) { best = clear; wanted = share; }
                if (clear >= 1f) break;
            }
            _side = !_placed || wanted < _side ? wanted : _side + (wanted - _side) * (1f - MathF.Exp(-EaseRate * dt));
            // Then, and only for what is still in the way, come closer.
            var shoulder = neck + right * (Side * _side * Free(world, neck, neck + right * (Side * _side), Vector3.Zero));
            var eye = shoulder - forward * Distance + Vector3.Up * Rise;
            float free = Free(world, shoulder, eye, right);
            // In at once, so it is never inside anything; out gently.
            _arm = !_placed || free < _arm ? free : _arm + (free - _arm) * (1f - MathF.Exp(-EaseRate * dt));
            _placed = true;
            Eye = shoulder + (eye - shoulder) * _arm;
            LookAt = shoulder + forward * 4f - Vector3.Up * 0.2f;
        }

        float Back(VoxelWorld world, Vector3 neck, Vector3 forward, Vector3 right, float share)
        {
            var shoulder = neck + right * (Side * share);
            if (Free(world, neck, shoulder, Vector3.Zero) < 1f) return 0f;
            return Free(world, shoulder, shoulder - forward * Distance + Vector3.Up * Rise, right);
        }

        // How much of the way from one point to another is clear, 0 to 1, for something Radius wide.
        float Free(VoxelWorld world, Vector3 from, Vector3 to, Vector3 right)
        {
            float length = Vector3.Distance(from, to);
            if (length < 0.001f) return 1f;
            float free = Ray(world, from, to);
            if (right != Vector3.Zero)
            {
                free = Math.Min(free, Ray(world, from + right * Radius, to + right * Radius));
                free = Math.Min(free, Ray(world, from - right * Radius, to - right * Radius));
                free = Math.Min(free, Ray(world, from + Vector3.Up * Radius, to + Vector3.Up * Radius));
            }
            return free >= 1f ? 1f : Math.Max(0.1f, free - Radius / length);
        }

        // A ray that starts inside something says nothing about the way to the eye.
        static float Ray(VoxelWorld world, Vector3 from, Vector3 to) => VoxelRaycast.Segment(world, from, to, out float t, out _) && t > 0f ? t : 1f;
    }
}
