using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;

namespace Audio3D.Core.Audio;

public sealed class Audio3DManager : IDisposable
{
    public const string CuePlayerSlash = "player.slash";
    public const string CueDog = "dog";
    public const string CueCat = "cat";
    public const string CueDragonCry = "dragon.cry";
    public const string CueDragonFlap = "dragon.flap";
    public const string CueDragonFire = "dragon.fire";
    public const string CueNightAmbience = "night.ambience";

    private readonly AudioListener listener = new();
    private readonly AudioEmitter scratchEmitter = new();
    private readonly ContentManager content;

    private readonly Dictionary<string, SoundEffect> sounds = new();
    private readonly List<ActiveSound> activeSounds = new();
    private SoundEffectInstance? ambienceInstance;

    public Audio3DManager(ContentManager content)
    {
        this.content = content;

        SoundEffect.DistanceScale = 24f;
        SoundEffect.DopplerScale = 0.08f;

        sounds[CuePlayerSlash] = LoadOrFallback(content, "Audio/sword-swing", () => TestToneFactory.CreateSine(1240f, 0.09f, 0.35f));

        sounds[CueDog] = content.Load<SoundEffect>("Audio/DogSound");
        sounds[CueCat] = content.Load<SoundEffect>("Audio/CatSound");
        sounds[CueDragonCry] = content.Load<SoundEffect>("Audio/dragon-studio-epic-dragon-roar-364481");
        sounds[CueDragonFlap] = content.Load<SoundEffect>("Audio/dragon-studio-dragon-wings-flap");
        sounds[CueDragonFire] = content.Load<SoundEffect>("Audio/dragon-studio-dragon-breath-fire-epic-sound");
        sounds[CueNightAmbience] = LoadOrFallback(content, "Audio/night-ambience", () => TestToneFactory.CreateSine(220f, 0.35f, 0.0f));
    }

    public void StartNightAmbienceLoop(float volume = 0.35f)
    {
        if (!sounds.TryGetValue(CueNightAmbience, out SoundEffect? ambience))
            return;

        ambienceInstance?.Stop();
        ambienceInstance?.Dispose();

        ambienceInstance = ambience.CreateInstance();
        ambienceInstance.IsLooped = true;
        ambienceInstance.Volume = MathHelper.Clamp(volume, 0f, 1f);
        ambienceInstance.Play();
    }

    public void StopNightAmbienceLoop()
    {
        ambienceInstance?.Stop();
        ambienceInstance?.Dispose();
        ambienceInstance = null;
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
        if (!sounds.TryGetValue(key, out SoundEffect? sound))
            return;

        SoundEffectInstance instance = sound.CreateInstance();
        instance.IsLooped = false;
        //instance.Pitch = MathHelper.Clamp(pitch, -1f, 1f);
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
        StopNightAmbienceLoop();

        foreach (ActiveSound active in activeSounds)
            active.Instance.Dispose();
        activeSounds.Clear();

        foreach (SoundEffect sound in sounds.Values)
            sound.Dispose();
        sounds.Clear();

        content.Unload();
    }

    private static SoundEffect LoadOrFallback(ContentManager content, string assetName, Func<SoundEffect> fallbackFactory)
    {
        try
        {
            return content.Load<SoundEffect>(assetName);
        }
        catch
        {
            return fallbackFactory();
        }
    }

    private sealed class ActiveSound
    {
        public required SoundEffectInstance Instance { get; init; }
        public required IAudioEmitter Emitter { get; init; }
    }
}
