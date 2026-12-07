using System;
using BTTYEngine.Defs;
using BTTYEngine.Physics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Chemistry
{
    /// <summary>A hit that threw off an element, for effects and sound. <see cref="Normal"/> points away from what was struck.</summary>
    public readonly struct ImpactStrike
    {
        public readonly Vector3 Point, Normal;
        public readonly float ApproachSpeed;
        public readonly byte Element;
        /// <summary>Voxels that caught fire from it.</summary>
        public readonly int Lit;
        public ImpactStrike(Vector3 point, Vector3 normal, float approachSpeed, byte element, int lit) { Point = point; Normal = normal; ApproachSpeed = approachSpeed; Element = element; Lit = lit; }
    }

    /// <summary>
    /// Physics to chemistry (P5): reads the step's impact events, and when the two materials are listed in the definitions' impact table and the hit is hard
    /// enough, scatters the emitted element at the contact (<see cref="ChemistrySim.Strike"/>). The materials do not act on each other: the table says what is
    /// thrown off, and the ordinary rules say what that element lights. Register it on the clock after the physics. Nothing is allocated while stepping.
    /// </summary>
    public sealed class ChemistryImpactCoupler : ISimSystem
    {
        readonly VoxelPhysics _physics;
        readonly ChemistrySim _chem;
        readonly ImpactDef[] _impacts;
        readonly (byte a, byte b, Vector3 point, Vector3 normal, float speed)[] _reported = new (byte, byte, Vector3, Vector3, float)[16];
        int _reportedCount;
        readonly short[] _pair = new short[256 * 256];          // 1 + index into _impacts, by (material, material); 0 = nothing is thrown off

        public ChemistryImpactCoupler(VoxelPhysics physics, ChemistrySim chemistry, DefinitionDb db)
        {
            _physics = physics; _chem = chemistry;
            _impacts = new ImpactDef[db.Impacts.Count];
            for (int i = 0; i < _impacts.Length; i++)
            {
                var d = _impacts[i] = db.Impacts[i];
                _pair[d.MaterialA * 256 + d.MaterialB] = _pair[d.MaterialB * 256 + d.MaterialA] = (short)(i + 1);
            }
        }

        public string Name => "chemistry.impacts";
        /// <summary>The physics' own divisor, so each physics step's events are read exactly once.</summary>
        public int Divisor => _physics.Divisor;

        /// <summary>Raised for every element thrown off, whether or not anything caught.</summary>
        public event Action<ImpactStrike> Struck;

        /// <summary>
        /// A hit the physics does not see, such as a swung blade: <paramref name="normal"/> points away from what was struck. It is judged by the same table on
        /// the next step. Up to 16 can wait; more are dropped.
        /// </summary>
        public void Report(byte materialA, byte materialB, Vector3 point, Vector3 normal, float speed)
        {
            if (_reportedCount < _reported.Length) _reported[_reportedCount++] = (materialA, materialB, point, normal, speed);
        }

        public void Step(in SimStep step)
        {
            var events = _physics.Impacts;
            if (events.Length == 0 && _reportedCount == 0) return;
            var rng = SimRng.ForStep(step, "chemistry.impacts");
            for (int i = 0; i < events.Length; i++)
            {
                ref readonly var e = ref events[i];
                Judge(e.MaterialA, e.MaterialB, e.Point, e.Normal, e.ApproachSpeed, ref rng);
            }
            for (int i = 0; i < _reportedCount; i++)
            {
                var r = _reported[i];
                Judge(r.a, r.b, r.point, r.normal, r.speed, ref rng);
            }
            _reportedCount = 0;
        }

        void Judge(byte materialA, byte materialB, Vector3 point, Vector3 normal, float speed, ref SimRng rng)
        {
            int index = _pair[materialA * 256 + materialB] - 1;
            if (index < 0) return;
            var impact = _impacts[index];
            if (speed < impact.MinSpeed || !rng.Chance(impact.Chance)) return;
            // Half a voxel back from the contact, into what was struck, names the struck cell.
            var inside = point - normal * (Voxel.HALF_SIZE * 0.5f);
            int x = (int)MathF.Round(inside.X / Voxel.SIZE), y = (int)MathF.Round(inside.Y / Voxel.SIZE), z = (int)MathF.Round(inside.Z / Voxel.SIZE);
            var outside = point + normal * (Voxel.HALF_SIZE * 0.5f);
            if (_chem.Fluid != null && _chem.Fluid.WaterLevel((int)MathF.Round(outside.X / Voxel.SIZE), (int)MathF.Round(outside.Y / Voxel.SIZE), (int)MathF.Round(outside.Z / Voxel.SIZE)) > 0)
                return;                                     // under water there is no spark at all
            int lit = _chem.Strike(impact.Element, x, y, z, impact.Reach, ref rng);
            Struck?.Invoke(new ImpactStrike(point, normal, speed, impact.Element, lit));
        }
    }
}
