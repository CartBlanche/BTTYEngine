using Microsoft.Xna.Framework;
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

        public float SourceStrength = 1f;
        public int SourceJitter = 8;
        public int DecayMax = 3;
        public int HorizontalDrift = 1;
        public float LayerBleed = 0.30f;

        public float ParticleSpawnRate = 70f;     // particles/sec at full source strength
        public int MaxParticlesPerFrame = 12;
        public int MinParticleIntensity = 8;
        public float ParticleScale = 0.20f;
        public double ParticleLifeMs = 800;
        public float EmberLift = 0.028f;
        public float EmberRandomX = 0.018f;
        public float EmberRandomDepth = 0.018f;

        public int MinLightIntensity = 12;
        public float LightRadius = 12f;
        public float LightRadiusOverdrive = 10f;
        public float LightIntensity = 0.50f;
        public float LightIntensityOverdrive = 0.70f;

        int MaxIntensity => Palette.Length - 1;

        public FireEmitter(int width, int height, int depthLayers, Vector3 position)
        {
            if (width < 2) throw new ArgumentOutOfRangeException(nameof(width));
            if (height < 2) throw new ArgumentOutOfRangeException(nameof(height));
            if (depthLayers < 1) throw new ArgumentOutOfRangeException(nameof(depthLayers));

            Width = width;
            Height = height;
            DepthLayers = depthLayers;
            Position = position;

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

        public void EmitParticles(GameTime gameTime, ParticleController particles)
        {
            if (!Active || particles == null) return;

            float source = MathHelper.Clamp(SourceStrength, 0f, 1f);
            particleBudget += (float)gameTime.ElapsedGameTime.TotalSeconds * ParticleSpawnRate * source;
            int spawnCount = Math.Min(MaxParticlesPerFrame, (int)particleBudget);
            if (spawnCount <= 0) return;
            particleBudget -= spawnCount;

            int attempts = spawnCount * 8;
            for (int i = 0; i < attempts && spawnCount > 0; i++)
            {
                int x = Helper.Random.Next(0, Width);
                int y = Helper.Random.Next(0, Height);
                int layer = Helper.Random.Next(0, DepthLayers);
                int idx = ToIndex(x, y, layer);
                int intensity = firePixels[idx];
                if (intensity < MinParticleIntensity) continue;
                if (Helper.Random.Next(MaxIntensity + 1) > intensity) continue;

                Vector3 pos = GetCellWorldPosition(x, y, layer);
                Vector3 speed = new Vector3(
                    Helper.RandomFloat(-EmberRandomX, EmberRandomX),
                    -EmberLift + Helper.RandomFloat(-EmberLift * 0.25f, EmberLift * 0.25f),
                    Helper.RandomFloat(-EmberRandomDepth, EmberRandomDepth));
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
                    int jitter = Helper.Random.Next(0, SourceJitter + 1);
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

                        int decay = Helper.Random.Next(0, DecayMax + 1);
                        int newIntensity = below - decay;
                        if (newIntensity <= 0) continue;

                        int drift = Helper.Random.Next(-HorizontalDrift, HorizontalDrift + 1);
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
