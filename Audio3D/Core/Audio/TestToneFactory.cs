using System;
using Microsoft.Xna.Framework.Audio;

namespace Audio3D.Core.Audio;

public static class TestToneFactory
{
    public static SoundEffect CreateSine(float frequencyHz, float seconds, float amplitude = 0.35f, int sampleRate = 44100)
    {
        int sampleCount = Math.Max(1, (int)(seconds * sampleRate));
        short[] samples = new short[sampleCount];
        double step = 2.0 * Math.PI * frequencyHz / sampleRate;

        for (int i = 0; i < sampleCount; i++)
        {
            double env = Math.Min(1.0, i / (sampleRate * 0.02));
            env *= Math.Min(1.0, (sampleCount - i) / (sampleRate * 0.05));
            double value = Math.Sin(step * i) * amplitude * env;
            samples[i] = (short)(value * short.MaxValue);
        }

        byte[] pcm = new byte[samples.Length * sizeof(short)];
        Buffer.BlockCopy(samples, 0, pcm, 0, pcm.Length);

        return new SoundEffect(pcm, sampleRate, AudioChannels.Mono);
    }
}
