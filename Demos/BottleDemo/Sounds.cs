using System;
using BTTYEngine;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;

namespace BottleDemo
{
    /// <summary>The beat's three sounds, made from noise and tones (there are no recordings yet), played from where they happen. Nothing here touches the simulation.</summary>
    sealed class Sounds : IDisposable
    {
        const int Rate = 44100;
        readonly Audio3DManager _audio;
        // One emitter per sound, moved to wherever it is played.
        readonly SpatialEmitter _snap = new SpatialEmitter(), _twang = new SpatialEmitter(), _thud = new SpatialEmitter();

        public Sounds(ContentManager content)
        {
            _audio = new Audio3DManager(content);
            // A dry stick breaking: two sharp bursts of noise.
            _audio.RegisterSound("snap", Make(0.32f, (t, n) => n * (MathF.Exp(-t * 90f) + (t > 0.09f ? 0.7f * MathF.Exp(-(t - 0.09f) * 60f) : 0f))));
            // A string let go: a low tone that dies fast, with a breath of noise.
            _audio.RegisterSound("twang", Make(0.4f, (t, n) => (MathF.Sin(MathF.Tau * (150f - 60f * t) * t) + 0.5f * MathF.Sin(MathF.Tau * 310f * t) + 0.2f * n) * MathF.Exp(-t * 11f) * 0.7f));
            // Something going into a body: deep and short.
            _audio.RegisterSound("thud", Make(0.22f, (t, n) => (MathF.Sin(MathF.Tau * 85f * t) + 0.4f * n * MathF.Exp(-t * 40f)) * MathF.Exp(-t * 22f)));
        }

        static SoundEffect Make(float seconds, Func<float, float, float> wave)
        {
            var pcm = new byte[(int)(seconds * Rate) * 2];
            var noise = new Random(7);
            for (int i = 0; i < pcm.Length / 2; i++)
            {
                short v = (short)(Math.Clamp(wave(i / (float)Rate, noise.NextSingle() * 2f - 1f), -1f, 1f) * 0.8f * short.MaxValue);
                pcm[i * 2] = (byte)v; pcm[i * 2 + 1] = (byte)(v >> 8);
            }
            return new SoundEffect(pcm, Rate, AudioChannels.Mono);
        }

        public void Play(string sound, Vector3 at)
        {
            var emitter = sound == "snap" ? _snap : sound == "twang" ? _twang : _thud;
            emitter.Position = at;
            _audio.PlayOneShot(sound, emitter);
        }

        public void Update(Vector3 listener, Vector3 target)
        {
            var forward = target - listener;
            if (forward.LengthSquared() > 0.01f) _audio.SetListener(listener, Vector3.Normalize(forward), Vector3.Up, Vector3.Zero);
            _audio.Update();
        }

        public void Dispose() => _audio.Dispose();
    }
}
