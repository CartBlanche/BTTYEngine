using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;

namespace BTTYEngine;

public sealed class Audio3DManager : IDisposable
{
    private readonly AudioListener listener = new();
    private readonly AudioEmitter scratchEmitter = new();
    private readonly ContentManager content;
    private readonly Dictionary<string, SoundEffect> sounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ActiveSound> activeSounds = new();
    private SoundEffectInstance ambientLoopInstance;

    public Audio3DManager(ContentManager content)
    {
        this.content = content ?? throw new ArgumentNullException(nameof(content));

        SoundEffect.DistanceScale = 24f;
        SoundEffect.DopplerScale = 0.08f;
    }

    public void RegisterSound(string key, SoundEffect sound)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("A sound key is required.", nameof(key));

        sounds[key] = sound ?? throw new ArgumentNullException(nameof(sound));
    }

    public void RegisterSound(string key, string assetName)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("A sound key is required.", nameof(key));

        if (string.IsNullOrWhiteSpace(assetName))
            throw new ArgumentException("An asset name is required.", nameof(assetName));

        sounds[key] = content.Load<SoundEffect>(assetName);
    }

    public void RegisterSound(string key, string assetName, Func<SoundEffect> fallbackFactory)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("A sound key is required.", nameof(key));

        try
        {
            RegisterSound(key, assetName);
        }
        catch
        {
            if (fallbackFactory is null)
                throw;

            sounds[key] = fallbackFactory();
        }
    }

    public void StartAmbientLoop(string key, float volume = 0.35f)
    {
        if (!sounds.TryGetValue(key, out SoundEffect ambientSound))
            return;

        if (ambientLoopInstance != null)
        {
            ambientLoopInstance.Stop();
            ambientLoopInstance.Dispose();
        }

        ambientLoopInstance = ambientSound.CreateInstance();
        ambientLoopInstance.IsLooped = true;
        ambientLoopInstance.Volume = MathHelper.Clamp(volume, 0f, 1f);
        ambientLoopInstance.Play();
    }

    public void StopAmbientLoop()
    {
        if (ambientLoopInstance != null)
        {
            ambientLoopInstance.Stop();
            ambientLoopInstance.Dispose();
            ambientLoopInstance = null;
        }
    }

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up, Vector3 velocity)
    {
        listener.Position = position;
        listener.Forward = forward;
        listener.Up = up;
        listener.Velocity = velocity;
    }

    public void PlayOneShot(string key, IAudioEmitter emitter, float pitch = 0f, float volume = 1f)
    {
        if (!sounds.TryGetValue(key, out SoundEffect sound))
            return;

        SoundEffectInstance instance = sound.CreateInstance();
        instance.IsLooped = false;
        instance.Pitch = MathHelper.Clamp(
            pitch + ((Random.Shared.NextSingle() * 2f - 1f) * 0.08f),
            -1f,
            1f);
        instance.Volume = MathHelper.Clamp(volume, 0f, 1f);

        ActiveSound active = new()
        {
            Instance = instance,
            Emitter = emitter,
        };

        Apply3D(active);
        instance.Play();
        activeSounds.Add(active);
    }

    public void Update()
    {
        int index = 0;
        while (index < activeSounds.Count)
        {
            ActiveSound active = activeSounds[index];
            if (active.Instance.State == SoundState.Stopped)
            {
                active.Instance.Dispose();
                activeSounds.RemoveAt(index);
                continue;
            }

            Apply3D(active);
            index++;
        }
    }

    private void Apply3D(ActiveSound active)
    {
        scratchEmitter.Position = active.Emitter.Position;
        scratchEmitter.Forward = active.Emitter.Forward;
        scratchEmitter.Up = active.Emitter.Up;
        scratchEmitter.Velocity = active.Emitter.Velocity;
        active.Instance.Apply3D(listener, scratchEmitter);
    }

    public void Dispose()
    {
        StopAmbientLoop();

        foreach (ActiveSound active in activeSounds)
            active.Instance.Dispose();

        activeSounds.Clear();

        foreach (SoundEffect sound in sounds.Values)
            sound.Dispose();

        sounds.Clear();
    }

    private sealed class ActiveSound
    {
        public required SoundEffectInstance Instance { get; init; }
        public required IAudioEmitter Emitter { get; init; }
    }
}
