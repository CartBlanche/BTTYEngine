using Microsoft.Xna.Framework;
using BTTYEngine.Sim;
using System;

namespace BTTYEngine
{
    public class FireEmitter
    {
        static readonly Color[] Palette =
        {
            new Color(7, 7, 7), new Color(31, 7, 7), new Color(47, 15, 7), new Color(71, 15, 7),
            new Color(87, 23, 7), new Color(103, 31, 7), new Color(119, 31, 7), new Color(143, 39, 7),
            new Color(159, 47, 7), new Color(175, 63, 7), new Color(191, 71, 7), new Color(199, 71, 7),
            new Color(223, 79, 7), new Color(223, 87, 7), new Color(223, 87, 7), new Color(215, 95, 7),
            new Color(215, 95, 7), new Color(215, 103, 15), new Color(207, 111, 15), new Color(207, 119, 15),
            new Color(207, 127, 15), new Color(207, 135, 23), new Color(199, 135, 23), new Color(199, 143, 23),
            new Color(199, 151, 31), new Color(191, 159, 31), new Color(191, 159, 31), new Color(191, 167, 39),
            new Color(191, 167, 39), new Color(191, 175, 47), new Color(183, 175, 47), new Color(183, 183, 47),
            new Color(183, 183, 55), new Color(207, 207, 111), new Color(223, 223, 159), new Color(239, 239, 199),
            new Color(255, 255, 255),
        };

        int[] firePixels;
        int[] scratchPixels;

        float particleBudget;

        int hottestIndex = -1;
        int hottestIntensity = 0;

        public readonly int Width;
        public readonly int Height;
        public readonly int DepthLayers;

        public bool Active = true;

        public Vector3 Position;
        public Vector3 AxisRight = Vector3.UnitX;
        public Vector3 AxisUp = Vector3.UnitY;
        public Vector3 AxisDepth = Vector3.UnitZ;

        public float CellWidth = Voxel.SIZE;
        public float CellHeight = Voxel.SIZE;
        public float LayerSpacing = Voxel.SIZE;

        public const float DefaultSourceStrength = 1f;
        public const int DefaultSourceJitter = 8;
        public const int DefaultDecayMax = 3;
        public const int DefaultHorizontalDrift = 1;
        public const float DefaultLayerBleed = 0.30f;
        public const float DefaultParticleSpawnRate = 70f;
        public const int DefaultMaxParticlesPerFrame = 12;
        public const int DefaultMinParticleIntensity = 8;
        public const float DefaultParticleScale = 0.20f;
        public const double DefaultParticleLifeMs = 800;
        public const float DefaultEmberLift = 0.028f;
        public const float DefaultEmberRandomX = 0.018f;
        public const float DefaultEmberRandomDepth = 0.018f;
        public const int DefaultMinLightIntensity = 12;
        public const float DefaultLightRadius = 12f;
        public const float DefaultLightRadiusOverdrive = 10f;
        public const float DefaultLightIntensity = 0.50f;
        public const float DefaultLightIntensityOverdrive = 0.70f;

        public float SourceStrength = DefaultSourceStrength;
        public int SourceJitter = DefaultSourceJitter;
        public int DecayMax = DefaultDecayMax;
        public int HorizontalDrift = DefaultHorizontalDrift;
        public float LayerBleed = DefaultLayerBleed;

        public float ParticleSpawnRate = DefaultParticleSpawnRate;     // particles/sec at full source strength
        public int MaxParticlesPerFrame = DefaultMaxParticlesPerFrame;
        public int MinParticleIntensity = DefaultMinParticleIntensity;
        public float ParticleScale = DefaultParticleScale;
        public double ParticleLifeMs = DefaultParticleLifeMs;
        public float EmberLift = DefaultEmberLift;
        public float EmberRandomX = DefaultEmberRandomX;
        public float EmberRandomDepth = DefaultEmberRandomDepth;

        public int MinLightIntensity = DefaultMinLightIntensity;
        public float LightRadius = DefaultLightRadius;
        public float LightRadiusOverdrive = DefaultLightRadiusOverdrive;
        public float LightIntensity = DefaultLightIntensity;
        public float LightIntensityOverdrive = DefaultLightIntensityOverdrive;

        /// <summary>Random source for all fire behaviour. Seed it for reproducible fire; default is seeded from Helper.Random.</summary>
        public SimRng Rng;

        /// <summary>Restores every tuning value to its default and clears the grid (used when an emitter is reused from a pool).</summary>
        public void ResetTuning()
        {
            Active = true;
            AxisRight = Vector3.UnitX; AxisUp = Vector3.UnitY; AxisDepth = Vector3.UnitZ;
            CellWidth = Voxel.SIZE; CellHeight = Voxel.SIZE; LayerSpacing = Voxel.SIZE;
            SourceStrength = DefaultSourceStrength; SourceJitter = DefaultSourceJitter; DecayMax = DefaultDecayMax;
            HorizontalDrift = DefaultHorizontalDrift; LayerBleed = DefaultLayerBleed;
            ParticleSpawnRate = DefaultParticleSpawnRate; MaxParticlesPerFrame = DefaultMaxParticlesPerFrame;
            MinParticleIntensity = DefaultMinParticleIntensity; ParticleScale = DefaultParticleScale;
            ParticleLifeMs = DefaultParticleLifeMs; EmberLift = DefaultEmberLift;
            EmberRandomX = DefaultEmberRandomX; EmberRandomDepth = DefaultEmberRandomDepth;
            MinLightIntensity = DefaultMinLightIntensity; LightRadius = DefaultLightRadius;
            LightRadiusOverdrive = DefaultLightRadiusOverdrive; LightIntensity = DefaultLightIntensity;
            LightIntensityOverdrive = DefaultLightIntensityOverdrive;
            Clear();
        }

        public int HottestIntensity => hottestIntensity;

        /// <summary>Fingerprint of the fire grid, for determinism tests and the headless runner.</summary>
        public ulong StateHash()
        {
            var h = SimHash.Create();
            for (int i = 0; i < firePixels.Length; i++) h.Add(firePixels[i]);
            return h.Value;
        }

        int MaxIntensity => Palette.Length - 1;

        public FireEmitter(int width, int height, int depthLayers, Vector3 position, ulong? seed = null)
        {
            if (width < 2) throw new ArgumentOutOfRangeException(nameof(width));
            if (height < 2) throw new ArgumentOutOfRangeException(nameof(height));
            if (depthLayers < 1) throw new ArgumentOutOfRangeException(nameof(depthLayers));

            Width = width;
            Height = height;
            DepthLayers = depthLayers;
            Position = position;
            Rng = new SimRng(seed ?? (ulong)Helper.Random.NextInt64());

            int pixelCount = Width * Height * DepthLayers;
            firePixels = new int[pixelCount];
            scratchPixels = new int[pixelCount];
        }

        public void Clear()
        {
            Array.Clear(firePixels, 0, firePixels.Length);
            Array.Clear(scratchPixels, 0, scratchPixels.Length);
            hottestIndex = -1;
            hottestIntensity = 0;
            particleBudget = 0f;
        }

        public void Step()
        {
            if (!Active) return;

            Array.Clear(scratchPixels, 0, scratchPixels.Length);
            WriteSourceRow();
            PropagateUpward();
            ApplyLayerBleed();
            UpdateHotspot();
        }

        public void EmitParticles(GameTime gameTime, IParticleSink particles)
            => EmitParticles(gameTime.ElapsedGameTime.TotalSeconds, particles);

        public void EmitParticles(double elapsedSeconds, IParticleSink particles)
        {
            if (!Active || particles == null) return;

            float source = MathHelper.Clamp(SourceStrength, 0f, 1f);
            particleBudget += (float)elapsedSeconds * ParticleSpawnRate * source;
            int spawnCount = Math.Min(MaxParticlesPerFrame, (int)particleBudget);
            if (spawnCount <= 0) return;
            particleBudget -= spawnCount;

            int attempts = spawnCount * 8;
            for (int i = 0; i < attempts && spawnCount > 0; i++)
            {
                int x = Rng.NextInt(0, Width);
                int y = Rng.NextInt(0, Height);
                int layer = Rng.NextInt(0, DepthLayers);
                int idx = ToIndex(x, y, layer);
                int intensity = firePixels[idx];
                if (intensity < MinParticleIntensity) continue;
                if (Rng.NextInt(MaxIntensity + 1) > intensity) continue;

                Vector3 pos = GetCellWorldPosition(x, y, layer);
                Vector3 speed = new Vector3(
                    Rng.NextFloat(-EmberRandomX, EmberRandomX),
                    -EmberLift + Rng.NextFloat(-EmberLift * 0.25f, EmberLift * 0.25f),
                    Rng.NextFloat(-EmberRandomDepth, EmberRandomDepth));
                particles.Spawn(pos, speed, ParticleScale, Palette[intensity], ParticleLifeMs, false);
                spawnCount--;
            }
        }

        public void RegisterPointLight(VoxelWorld world)
        {
            if (!Active || hottestIndex < 0 || hottestIntensity < MinLightIntensity) return;
            ToCoordinates(hottestIndex, out int x, out int y, out int layer);

            float t = hottestIntensity / (float)MaxIntensity;
            world.AddPointLight(new VoxelWorld.PointLight
            {
                Position = GetCellWorldPosition(x, y, layer),
                Color = Palette[hottestIntensity],
                Radius = LightRadius + (LightRadiusOverdrive * t),
                Intensity = LightIntensity + (LightIntensityOverdrive * t),
            });
        }

        void WriteSourceRow()
        {
            int sourceBase = (int)Math.Round(MathHelper.Clamp(SourceStrength, 0f, 1f) * MaxIntensity);
            for (int layer = 0; layer < DepthLayers; layer++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int jitter = Rng.NextInt(0, SourceJitter + 1);
                    int sourceIntensity = Math.Max(0, sourceBase - jitter);
                    int sourceIndex = ToIndex(x, Height - 1, layer);
                    firePixels[sourceIndex] = sourceIntensity;
                    scratchPixels[sourceIndex] = sourceIntensity;
                }
            }
        }

        void PropagateUpward()
        {
            for (int layer = 0; layer < DepthLayers; layer++)
            {
                for (int y = 0; y < Height - 1; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        int below = firePixels[ToIndex(x, y + 1, layer)];
                        if (below <= 0) continue;

                        int decay = Rng.NextInt(0, DecayMax + 1);
                        int newIntensity = below - decay;
                        if (newIntensity <= 0) continue;

                        int drift = Rng.NextInt(-HorizontalDrift, HorizontalDrift + 1);
                        int targetX = Math.Clamp(x + drift, 0, Width - 1);
                        int target = ToIndex(targetX, y, layer);

                        if (scratchPixels[target] < newIntensity)
                            scratchPixels[target] = newIntensity;
                    }
                }
            }
        }

        void ApplyLayerBleed()
        {
            Array.Copy(scratchPixels, firePixels, scratchPixels.Length);

            if (LayerBleed <= 0f || DepthLayers == 1) return;

            float bleedFactor = MathHelper.Clamp(LayerBleed, 0f, 1f);
            for (int layer = 0; layer < DepthLayers; layer++)
            {
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        int idx = ToIndex(x, y, layer);
                        int intensity = scratchPixels[idx];
                        if (intensity <= 0) continue;

                        int bleed = Math.Max(0, (int)(intensity * bleedFactor) - 1);
                        if (bleed == 0) continue;

                        if (layer > 0)
                        {
                            int left = ToIndex(x, y, layer - 1);
                            if (firePixels[left] < bleed) firePixels[left] = bleed;
                        }
                        if (layer + 1 < DepthLayers)
                        {
                            int right = ToIndex(x, y, layer + 1);
                            if (firePixels[right] < bleed) firePixels[right] = bleed;
                        }
                    }
                }
            }
        }

        void UpdateHotspot()
        {
            hottestIndex = -1;
            hottestIntensity = 0;
            for (int i = 0; i < firePixels.Length; i++)
            {
                int intensity = firePixels[i];
                if (intensity > hottestIntensity)
                {
                    hottestIntensity = intensity;
                    hottestIndex = i;
                }
            }
        }

        int ToIndex(int x, int y, int layer) => x + (y * Width) + (layer * Width * Height);

        void ToCoordinates(int index, out int x, out int y, out int layer)
        {
            int layerArea = Width * Height;
            layer = index / layerArea;
            int local = index - (layer * layerArea);
            y = local / Width;
            x = local - (y * Width);
        }

        Vector3 GetCellWorldPosition(int x, int y, int layer)
        {
            float localX = (x - ((Width - 1) * 0.5f)) * CellWidth;
            float localY = (Height - 1 - y) * CellHeight;
            float localZ = (layer - ((DepthLayers - 1) * 0.5f)) * LayerSpacing;
            return Position + (AxisRight * localX) + (AxisUp * localY) + (AxisDepth * localZ);
        }
    }
}
