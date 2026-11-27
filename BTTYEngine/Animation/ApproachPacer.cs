using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Nudges the walk clip's playback rate on the approach to stairs so the first foot that meets them lands where it should: going down, the toes close to the far edge of the lower
    /// step; going up, wholly on the first tread. The hero is never steered or moved, only the length of the last step or two changes. It owns one output, <see cref="RateScale"/>, a
    /// multiplier the caller applies to the walk layer's time scale; it reads the ground, the walk's predicted landings and the body's velocity and changes nothing else.
    /// See Design_ApproachPacer.md.
    /// </summary>
    public sealed class ApproachPacer
    {
        /// <summary>How far ahead along the heading to look for the stairs, in world units.</summary>
        public float Range { get; set; } = 4f;
        /// <summary>The largest change to the playback rate (0.15 is 15 percent either way).</summary>
        public float MaxScale { get; set; } = 0.15f;
        /// <summary>Seconds for the rate to cover half the way to a new target.</summary>
        public float HalfLife { get; set; } = 0.12f;
        /// <summary>Going down: how far short of the far edge of the lower step the toe tip should land.</summary>
        public float EntryMargin { get; set; } = 0.08f;
        /// <summary>Going up: where in the free run of the first tread the foot should lie (0 as far back as it can, 1 as far forward, 0.5 centred).</summary>
        public float FootFraction { get; set; } = 0.5f;
        /// <summary>Degrees off square at which the nudge starts to weaken, and at which it is gone.</summary>
        public float AngleFadeStart { get; set; } = 40f;
        public float AngleFadeEnd { get; set; } = 70f;
        /// <summary>Slower than this (units a second) the pacer does nothing.</summary>
        public float MinSpeed { get; set; } = 0.3f;
        /// <summary>The ground must be level this far behind the walker for the approach to count (so the stairs themselves, once on them, are not another approach).</summary>
        public float LevelBehind { get; set; } = 1.2f;

        /// <summary>The multiplier for the walk layer's time scale (1 when there is nothing to do).</summary>
        public float RateScale { get; private set; } = 1f;
        /// <summary>How much of the nudge is applied because of the angle: 1 square on, 0 at <see cref="AngleFadeEnd"/>.</summary>
        public float Weight { get; private set; }
        /// <summary>The edge being approached, when there is one.</summary>
        public EdgeInfo Edge { get; private set; }
        /// <summary>The landing error the pacer is correcting (how far past the mark the chosen landing would fall), for diagnostics.</summary>
        public float Error { get; private set; }

        public void Reset() { RateScale = 1f; Weight = 0f; Edge = default; Error = 0f; }

        static float GroundAt(IGroundProbe g, float x, float z, float y) => g.TryGround(x, z, y + StairsAhead.Window, y - StairsAhead.Window, out var h) ? h.Height : float.NaN;
        static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }

        /// <param name="rate">The walk layer's time scale as applied now (including this pacer's own <see cref="RateScale"/>).</param>
        /// <param name="bodyScale">The body's scale, which sets the foot's length in the world.</param>
        /// <param name="enabled">False while something else owns the walk (a pick-up, a put-down, sitting).</param>
        public void Update(float dt, IGroundProbe ground, LandingPredictor predictor, IContactSource contacts, in Matrix root, float clipTime, float rate, Vector3 velocity, float bodyScale, bool enabled)
        {
            float target = 1f; Weight = 0f; Edge = default; Error = 0f;
            velocity.Y = 0f; float speed = velocity.Length();
            if (enabled && speed > MinSpeed && contacts.CycleSeconds > 0.1f && rate > 1e-3f)
            {
                var heading = velocity / speed; var from = root.Translation;
                bool level = true; float y0 = from.Y, h0 = GroundAt(ground, from.X, from.Z, y0);
                for (float d = 0.1f; d <= LevelBehind && level; d += 0.1f) { float h = GroundAt(ground, from.X - heading.X * d, from.Z - heading.Z * d, y0); if (float.IsNaN(h) || MathF.Abs(h - h0) > 0.06f) level = false; }
                var edge = level ? StairsAhead.Find(ground, from, heading, Range) : EdgeInfo.None;
                if (edge.Found && edge.AngleKnown)
                {
                    Edge = edge;
                    float deg = MathF.Abs(edge.Angle) * 180f / MathF.PI;
                    Weight = 1f - Smooth((deg - AngleFadeStart) / Math.Max(1f, AngleFadeEnd - AngleFadeStart));
                    float toe = FootPitch.ToeRig * bodyScale, heel = -FootPitch.HeelRig * bodyScale, margin = 0.03f;
                    // Where the first landing should lie, as the ankle's distance past the edge.
                    // At an angle the foot lies along the heading, so what matters is the depth of the step along the heading, which is the square depth over cos(angle).
                    float depth = edge.TreadDepth > 0f ? edge.TreadDepth / Math.Max(0.3f, MathF.Cos(edge.Angle)) : 0f, tanA = MathF.Tan(edge.Angle); var side = new Vector3(heading.Z, 0f, -heading.X);
                    float markRel;
                    if (edge.Rise < 0f) markRel = depth > toe + heel ? depth - toe - EntryMargin : 0.27f;       // a drop: toe tip near the far edge (without a known depth, the old fixed mark)
                    else
                    {
                        float lo = heel + margin, hi = depth > 0f ? depth - toe - margin : lo + 0.3f;
                        markRel = hi >= lo ? lo + FootFraction * (hi - lo) : depth * 0.5f;                                  // a tread too short for the foot: as central as it can be
                    }
                    float cyc = contacts.CycleSeconds / rate, along = Vector3.Dot(velocity, heading), step = along * cyc * 0.5f;        // real seconds a cycle takes; the distance of one step
                    float bestTime = float.MaxValue, bestErr = 0f;
                    for (int f = 0; f < 2; f++)
                    {
                        var p = predictor.Predict(f == 0, root, clipTime, rate, velocity);
                        if (!p.Valid) continue;
                        float s0 = Vector3.Dot(p.Ankle - from, heading);
                        float edgeHere = edge.Distance + Vector3.Dot(p.Ankle - from, side) * tanA;      // the edge is diagonal: nearer or further for this foot's side of the body
                        for (int j = 0; j < 4; j++)
                        {
                            float t = p.Seconds + j * cyc, s = s0 + j * along * cyc;
                            if (s - edgeHere < markRel - step * 0.5f) continue;                                               // short of the stairs: not the landing that meets them
                            if (t < bestTime) { bestTime = t; bestErr = s - edgeHere - markRel; }
                            break;
                        }
                    }
                    if (bestTime < float.MaxValue && bestTime > 0.05f)
                    {
                        Error = bestErr;
                        if (MathF.Abs(bestErr) > 0.02f)
                        {
                            float tNew = Math.Max(0.05f, bestTime - bestErr / along);              // landing nearer the start means earlier, further means later
                            float baseRate = rate / RateScale;                                    // the rate without this pacer
                            float want = (bestTime * rate) / tNew / baseRate;                       // the clip has bestTime * rate seconds to go; do them in tNew
                            target = 1f + (Math.Clamp(want, 1f - MaxScale, 1f + MaxScale) - 1f) * Weight;
                        }
                    }
                }
            }
            RateScale += (target - RateScale) * (1f - MathF.Pow(0.5f, dt / Math.Max(HalfLife, 1e-3f)));
            if (MathF.Abs(RateScale - 1f) < 1e-4f && target == 1f) RateScale = 1f;
        }
    }
}
