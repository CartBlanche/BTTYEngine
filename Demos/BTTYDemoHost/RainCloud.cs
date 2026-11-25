using System;
using BTTYEngine;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BTTYDemoHost
{
    /// <summary>
    /// A voxel rain cloud that follows a target point and drops cubes that fall until they hit a solid voxel (or a body). Drawn with its own
    /// vertex buffer, so it is not limited by the 300-particle cap. The owner decides what a landing means (water, petrol, ...).
    /// </summary>
    public sealed class RainCloud
    {
        public const int MaxDrops = 400, PuffCount = 14;

        public float Height = 8f;                 // world units above the origin
        public float RadiusVoxels = 4f;
        public float Gravity = 30f;
        public float DropsPerSecond = 140f;
        public Color PuffColor = new Color(235, 238, 245);
        public Color DropColor = new Color(90, 150, 255);
        public Vector2 Target = new Vector2(8f, 8f);   // world units (x, z)

        Vector2 _pos = new Vector2(8f, 8f);
        readonly Vector3[] _puffs = new Vector3[PuffCount];
        readonly Vector3[] _drops = new Vector3[MaxDrops];
        readonly float[] _speed = new float[MaxDrops];
        int _count;
        float _budget;
        SimRng _rng;
        VertexPositionNormalColor[] _verts = new VertexPositionNormalColor[(PuffCount + MaxDrops) * 24];
        short[] _idx = new short[(PuffCount + MaxDrops) * 36];

        public int DropCount => _count;
        public Vector2 Position => _pos;

        public RainCloud(ulong seed)
        {
            _rng = SimRng.ForStream(seed, "rain");
            var shape = SimRng.ForStream(seed, "cloud");
            for (int i = 0; i < PuffCount; i++)
            {
                float a = shape.NextFloat(0f, MathHelper.TwoPi), r = shape.NextFloat(0f, RadiusVoxels * Voxel.SIZE * 0.8f);
                _puffs[i] = new Vector3(MathF.Cos(a) * r, shape.NextFloat(-0.15f, 0.25f), MathF.Sin(a) * r);
            }
        }

        public void Clear() { _count = 0; _budget = 0f; }

        /// <summary>
        /// Moves the cloud, spawns drops while <paramref name="raining"/>, and advances every drop. A drop that enters a solid voxel calls
        /// <paramref name="land"/>(voxel x, y, z); <paramref name="hitsBody"/> may swallow a drop first (return true).
        /// </summary>
        public void Update(float dt, bool raining, VoxelWorld world, Func<Vector3, bool> hitsBody, Action<int, int, int> land)
        {
            _pos += (Target - _pos) * (1f - MathF.Exp(-10f * dt));
            if (raining)
            {
                _budget += DropsPerSecond * dt;
                while (_budget >= 1f && _count < MaxDrops)
                {
                    _budget -= 1f;
                    float a = _rng.NextFloat(0f, MathHelper.TwoPi), r = RadiusVoxels * Voxel.SIZE * MathF.Sqrt(_rng.NextFloat());
                    _drops[_count] = new Vector3(_pos.X + MathF.Cos(a) * r, Height - 0.2f, _pos.Y + MathF.Sin(a) * r);
                    _speed[_count++] = 0f;
                }
            }
            else _budget = 0f;

            for (int i = 0; i < _count; i++)
            {
                _speed[i] += Gravity * dt;
                var p = _drops[i];
                float newY = p.Y - _speed[i] * dt;
                if (hitsBody != null && hitsBody(new Vector3(p.X, newY, p.Z))) { Remove(ref i); continue; }
                int vx = (int)MathF.Floor(p.X / Voxel.SIZE), vz = (int)MathF.Floor(p.Z / Voxel.SIZE);
                int yFrom = (int)MathF.Floor(p.Y / Voxel.SIZE), yTo = (int)MathF.Floor(newY / Voxel.SIZE);
                bool landed = false;
                // Walk the drop's vertical path voxel by voxel so a fast drop cannot tunnel through a thin layer.
                for (int vy = yFrom; vy >= yTo && vy >= 0; vy--)
                    if (world.GetVoxel(vx, vy, vz).Active) { land(vx, vy, vz); landed = true; break; }
                if (landed || newY < 0f) { Remove(ref i); continue; }
                _drops[i] = new Vector3(p.X, newY, p.Z);
            }
        }

        void Remove(ref int i) { _drops[i] = _drops[--_count]; _speed[i] = _speed[_count]; i--; }

        /// <summary>Draws the puffs and drops fullbright. Call after the opaque scene.</summary>
        public void Draw(GraphicsDevice gd, VoxelEffect fx, ICamera camera, long tick)
        {
            int n = 0;
            float bob = MathF.Sin(tick * 0.02f) * 0.06f;
            var centre = new Vector3(_pos.X, Height + bob, _pos.Y);
            for (int i = 0; i < PuffCount; i++) ParticleCube.Create(ref _verts, ref _idx, centre + _puffs[i], n++, i == 0 ? 0.5f : 0.38f, PuffColor);
            for (int i = 0; i < _count; i++) ParticleCube.Create(ref _verts, ref _idx, _drops[i], n++, 0.05f, DropColor);
            fx.SetFullbright();
            fx.SetTint(Vector3.One);
            fx.Apply(camera.WorldMatrix, camera.ViewMatrix, camera.ProjectionMatrix);
            gd.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _verts, 0, n * 24, _idx, 0, n * 12);
        }
    }
}
