using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Inertialization: hides a hard cut. When the animation changes abruptly (a clip swap, a limb breaking, a pose reset) the sudden jump between the
    /// old output and the new pose is stored as an offset per joint, and the offset then decays to nothing with a critically damped spring. The new
    /// animation plays at full strength from the first frame, with no cross-fade (so no second animation has to run during the blend), and the
    /// character keeps moving smoothly instead of popping. Deterministic and allocation-free after construction.
    /// Approximation: the outgoing velocity is measured as the turn between the last two outputs, and the incoming animation's own velocity is not
    /// subtracted, which is slightly wrong for fast incoming motion; the velocity is clamped so the offset never swings past zero.
    /// </summary>
    public sealed class Inertializer
    {
        readonly int _n;
        readonly Vector3[] _x, _v;                  // per-joint rotation offset (a rotation vector) and its rate
        Vector3 _rootX, _rootV;
        readonly Quaternion[] _out1, _out2;         // the last two outputs
        Vector3 _rootOut1, _rootOut2;
        float _dt = 1f / 60f;
        int _history;                               // how many outputs have been recorded (0, 1, 2)
        bool _pending;
        bool _active;

        /// <summary>Seconds for the offset to halve. Smaller is snappier. About 0.1 to 0.2 suits most cuts.</summary>
        public float HalfLife { get; set; } = 0.12f;
        public bool IsActive => _active;

        public Inertializer(int jointCount)
        {
            _n = jointCount; _x = new Vector3[_n]; _v = new Vector3[_n]; _out1 = new Quaternion[_n]; _out2 = new Quaternion[_n];
        }

        /// <summary>Marks a cut: the next <see cref="Apply"/> measures the jump from the last output and starts hiding it.</summary>
        public void Cut() { _pending = true; }

        /// <summary>Advances the decay by one step. Call once per update.</summary>
        public void Advance(float dt)
        {
            _dt = Math.Max(1e-4f, dt);
            if (!_active) return;
            float w = 2f * MathF.Log(2f) / Math.Max(1e-3f, HalfLife);
            float e = MathF.Exp(-w * _dt);
            bool any = false;
            for (int i = 0; i < _n; i++)
            {
                var j = _v[i] + _x[i] * w;
                _x[i] = (_x[i] + j * _dt) * e; _v[i] = (_v[i] - j * (w * _dt)) * e;
                any |= _x[i].LengthSquared() > 1e-8f || _v[i].LengthSquared() > 1e-8f;
            }
            var jr = _rootV + _rootX * w;
            _rootX = (_rootX + jr * _dt) * e; _rootV = (_rootV - jr * (w * _dt)) * e;
            any |= _rootX.LengthSquared() > 1e-8f || _rootV.LengthSquared() > 1e-8f;
            if (!any) { _active = false; Array.Clear(_x); Array.Clear(_v); _rootX = _rootV = Vector3.Zero; }
        }

        /// <summary>Turns the new raw pose into the smoothed output pose in place. Call after the animation has produced <paramref name="pose"/>.</summary>
        public void Apply(Pose pose)
        {
            if (_pending && _history > 0)
            {
                float w = 2f * MathF.Log(2f) / Math.Max(1e-3f, HalfLife);
                for (int i = 0; i < _n; i++)
                {
                    var off = Quaternion.Concatenate(Quaternion.Inverse(pose.Rotations[i]), _out1[i]);     // raw then off gives the last output
                    var x0 = ToRotationVector(off);
                    Vector3 v0 = _history > 1 ? ToRotationVector(Quaternion.Concatenate(Quaternion.Inverse(_out2[i]), _out1[i])) / _dt : Vector3.Zero;
                    _x[i] = x0; _v[i] = ClampVelocity(x0, v0, w);
                }
                var rx = _rootOut1 - pose.RootTranslation;
                var rv = _history > 1 ? (_rootOut1 - _rootOut2) / _dt : Vector3.Zero;
                _rootX = rx; _rootV = ClampVelocity(rx, rv, w);
                _active = true;
            }
            _pending = false;

            if (_active)
            {
                for (int i = 0; i < _n; i++) pose.Rotations[i] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[i], FromRotationVector(_x[i])));
                pose.RootTranslation += _rootX;
            }

            // Remember the output (after smoothing) for the next cut.
            Array.Copy(_out1, _out2, _n); _rootOut2 = _rootOut1;
            Array.Copy(pose.Rotations, _out1, _n); _rootOut1 = pose.RootTranslation;
            if (_history < 2) _history++;
        }

        /// <summary>Forgets everything (a teleport or respawn): no smoothing, no history.</summary>
        public void Reset() { _active = false; _pending = false; _history = 0; Array.Clear(_x); Array.Clear(_v); _rootX = _rootV = Vector3.Zero; }

        // The offset must not swing through zero: for a critically damped spring that happens when the rate towards zero exceeds w times the offset.
        static Vector3 ClampVelocity(Vector3 x, Vector3 v, float w)
        {
            float len = x.Length();
            if (len < 1e-6f) return Vector3.Zero;
            var dir = x / len;
            float along = Vector3.Dot(v, dir);
            float floor = -w * len;
            return along < floor ? v + dir * (floor - along) : v;
        }

        static Vector3 ToRotationVector(Quaternion q)
        {
            q = Quaternion.Normalize(q);
            if (q.W < 0f) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);               // the shorter way round
            var xyz = new Vector3(q.X, q.Y, q.Z);
            float s = xyz.Length();
            if (s < 1e-7f) return xyz * 2f;
            return xyz / s * (2f * MathF.Atan2(s, q.W));
        }

        static Quaternion FromRotationVector(Vector3 r)
        {
            float a = r.Length();
            return a < 1e-7f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(r / a, a);
        }
    }
}
