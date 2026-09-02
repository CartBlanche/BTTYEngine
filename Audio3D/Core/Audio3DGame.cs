using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Audio3D.Core.Audio;
using BTTYEngine;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Audio3D.Core;

public sealed class Audio3DGame : Game
{
    private struct VillageBackgroundPart
    {
        public VoxelSprite Sprite;
        public Vector3 Position;
        public float RotationYRadians;
        public float ScaleMultiplier;
        public string? AssetName;
        public string ObjectName;
    }

    private struct VillagePointLight
    {
        public float MapX;
        public float MapY;
        public float Height;
        public float Radius;
        public float Intensity;
    }

    private struct FireParticle
    {
        public bool Active;
        public bool Grounded;
        public bool Spark;
        public Vector3 Position;
        public Vector3 Velocity;
        public float Scale;
        public Color Color;
        public float AgeSeconds;
        public float LifeSeconds;
        public float GroundedSeconds;
    }

    private const int MaxFireParticles = 256;
    private const float DragonFlapIntervalSeconds = 1.2f;
    private const float DragonFireParticleEmissionSeconds = 5.0f;
    private const float DragonFireMouthForwardOffset = 5.2f;
    private const float DragonFireMouthHeightOffset = 0.20f;
    private const float DragonFireVelocityInheritance = 0.65f;
    private const float DragonFireLaunchSpeedMin = 10.0f;
    private const float DragonFireLaunchSpeedMax = 16.0f;
    private const float CameraSwivelOutSeconds = 0.95f;
    private const float CameraSwivelHoldSeconds = 0.30f;
    private const float CameraSwivelReturnSeconds = 0.95f;

    private readonly GraphicsDeviceManager graphics;

    private Audio3DManager audio = null!;

    private VoxelWorld world = null!;
    private FirstPersonCamera fpCamera = null!;
    private CameraTransitionManager cameraManager = null!;
    private VoxelEffect voxelEffect = null!;
    private BasicEffect debugLineEffect = null!;
    private VoxelSprite dragonVisualSprite = null!;
    private VoxelSprite villageVisualSprite = null!;

    private readonly List<VillageBackgroundPart> villageBackgroundParts = new();
    private readonly List<VillagePointLight> villagePointLights = new();
    private int villageVisualFrameIndex;
    private bool knightSlashActive;
    private float knightSlashElapsedSeconds;
    private float dragonVisualScaleMultiplier = 1f;
    private float dragonVisualRotationRadians;
    private float dragonFlightRadiusX = 22f;
    private float dragonFlightRadiusZ = 22f;
    private float dragonBankAngleDegrees;
    private bool dragonAutoBankEnabled;

    private const float VillageMapCenterX = 320f;
    private const float VillageMapCenterY = 25f;
    private const float VillageGroundY = Voxel.HALF_SIZE;

    private readonly SpatialEmitter frontEmitter = new();
    private readonly SpatialEmitter leftEmitter = new();
    private readonly SpatialEmitter rightEmitter = new();
    private readonly SpatialEmitter dragonNestEmitter = new();
    private readonly SpatialEmitter dragonFlightEmitter = new();

    private Vector3 listenerPosition = new(48f, 4f, 40f);
    private Vector3 listenerVelocity = Vector3.Zero;

    private bool dragonFlightActive;
    private float dragonAngle;
    private float dragonFlapTimer;
    private float dragonFireCooldownTimer;
    private bool dragonFirePhaseActive;
    private float dragonFirePhaseTimer;
    private float dragonFireParticleTimer;
    private float dragonFireSpawnTick;

    private float cameraYaw;
    private float cameraSwivelTargetYaw;
    private bool cameraSwivelActive;
    private bool cameraSwivelHolding;
    private bool cameraSwivelReturning;
    private float cameraSwivelTimer;

    private readonly FireParticle[] fireParticles = new FireParticle[MaxFireParticles];
    private VertexPositionNormalColor[] fireVerts = new VertexPositionNormalColor[MaxFireParticles * 24];
    private short[] fireIndexes = new short[MaxFireParticles * 36];
    private int fireActiveCount;
    private bool showVillageDebugMarkers = true;

    private KeyboardState previousKeyboard;
    private bool swivelBack;

    public Audio3DGame()
    {
        graphics = new GraphicsDeviceManager(this);
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
        Window.Title = "Voxel Audio3D Demo";
    }

    protected override void Initialize()
    {
        graphics.PreferredBackBufferWidth = 1280;
        graphics.PreferredBackBufferHeight = 720;
        graphics.ApplyChanges();

        world = new VoxelWorld(24, 8, 6);
        BuildFloor();

        ConfigureEmitters();

        fpCamera = new FirstPersonCamera(GraphicsDevice, GraphicsDevice.Viewport)
        {
            EyeOffset = new Vector3(0f, 1.25f, 0f),
            LookAheadDistance = 18f,
            MoveSpeed = 0.25f,
            Position = listenerPosition,
            Target = listenerPosition,
        };

        cameraManager = new CameraTransitionManager(fpCamera);

        base.Initialize();
    }

    protected override void LoadContent()
    {
        audio = new Audio3DManager(Content);
        audio.StartNightAmbienceLoop(0.32f);

        voxelEffect = new VoxelEffect(Content.Load<Effect>("VoxelEffect"));

        debugLineEffect = new BasicEffect(GraphicsDevice)
        {
            VertexColorEnabled = true,
            LightingEnabled = false,
        };

        dragonVisualSprite = new VoxelSprite(16, 16, 16);
        string dragonRelativePath = Path.Combine("Content", "Placeholders", "dragon.bvx");
        string dragonAbsolutePath = Path.Combine(AppContext.BaseDirectory, dragonRelativePath);
        if (!File.Exists(dragonAbsolutePath))
            throw new FileNotFoundException($"Missing placeholder asset: {dragonAbsolutePath}");
        BvxLoader.LoadSprite(dragonRelativePath, ref dragonVisualSprite);


        villageVisualSprite = new VoxelSprite(16, 16, 16);
        string villageRelativePath = Path.Combine("Content", "Placeholders", "village_scene.bvx");
        string villageAbsolutePath = Path.Combine(AppContext.BaseDirectory, villageRelativePath);
        if (File.Exists(villageAbsolutePath))
        {
            BvxLoader.LoadSprite(villageRelativePath, ref villageVisualSprite);
            villageVisualFrameIndex = FindMostDetailedFrameIndex(villageVisualSprite);
        }

        LoadVillageBackgroundFromTmx();
        UpdateEmitterAttachmentPositions();

        world.UpdateWorldMeshes();
    }

    protected override void Update(GameTime gameTime)
    {
        KeyboardState keyboard = Keyboard.GetState();
        if (keyboard.IsKeyDown(Keys.Escape))
        {
            Exit();
            return;
        }

        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        listenerVelocity = Vector3.Zero;

        cameraManager.Position = listenerPosition;
        cameraManager.Target = listenerPosition;

        cameraManager.Update(gameTime, world);
        world.Update(gameTime, cameraManager);
        UpdateEmitterAttachmentPositions();

        UpdateCameraSwivel(dt);
        Vector3 listenerForward = Vector3.Transform(Vector3.UnitX, Matrix.CreateRotationY(cameraYaw));
        audio.SetListener(listenerPosition, listenerForward, Vector3.Up, listenerVelocity);

        if (Pressed(keyboard, Keys.D1))
        {
            audio.PlayOneShot(Audio3DManager.CuePlayerSlash, frontEmitter);
            StartKnightSlashAnimation();
        }
        if (Pressed(keyboard, Keys.D2))
        {
            audio.PlayOneShot(Audio3DManager.CueDog, leftEmitter);
            StartCameraSwivelToward(leftEmitter.Position);
            swivelBack = true;
        }
#if DEBUG
        if (Pressed(keyboard, Keys.D))
        {
            audio.PlayOneShot(Audio3DManager.CueDog, leftEmitter);
            StartCameraSwivelToward(leftEmitter.Position);
            swivelBack = false;
        }
#endif
        if (Pressed(keyboard, Keys.D3))
        {
            audio.PlayOneShot(Audio3DManager.CueCat, rightEmitter);
            StartCameraSwivelToward(rightEmitter.Position);
            swivelBack = true;
        }
#if DEBUG
        if (Pressed(keyboard, Keys.C))
        {
            audio.PlayOneShot(Audio3DManager.CueCat, rightEmitter);
            StartCameraSwivelToward(rightEmitter.Position);
            swivelBack = false;
        }
#endif
        if (Pressed(keyboard, Keys.D4))
        {
            audio.PlayOneShot(Audio3DManager.CueDragonCry, dragonFlightEmitter);
            StartDragonFlight();
        }

        if (Pressed(keyboard, Keys.R))
        {
            LoadVillageBackgroundFromTmx();
            UpdateEmitterAttachmentPositions();
        }

        if (Pressed(keyboard, Keys.F9))
            showVillageDebugMarkers = !showVillageDebugMarkers;

        UpdateDragonFlight(dt);
        UpdateKnightSlashAnimation(dt);
        UpdateFireParticles(dt);
        audio.Update();

        Window.Title = "Voxel Audio3D Demo | 1 Player Slash(Front) 2 Dog(Left) 3 Cat(Right) 4 Dragon(Behind->Fly) R Reload TMX #if DEBUG D Dog C Cat | Player Fixed";

        previousKeyboard = keyboard;
        base.Update(gameTime);
    }

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.Clear(new Color(10, 14, 20));
        GraphicsDevice.DepthStencilState = DepthStencilState.Default;
        GraphicsDevice.BlendState = BlendState.Opaque;

        ConfigureVillageLighting();

        voxelEffect.Apply(cameraManager.WorldMatrix, cameraManager.ViewMatrix, cameraManager.ProjectionMatrix);
        for (int z = 0; z < world.Z_CHUNKS; z++)
        {
            for (int y = 0; y < world.Y_CHUNKS; y++)
            {
                for (int x = 0; x < world.X_CHUNKS; x++)
                {
                    Chunk? chunk = world.Chunks[x, y, z];
                    if (chunk == null || !chunk.Visible || chunk.VertexArray == null || chunk.QuadCount == 0)
                        continue;

                    GraphicsDevice.DrawUserIndexedPrimitives(
                        PrimitiveType.TriangleList,
                        chunk.VertexArray,
                        0,
                        chunk.QuadCount * 4,
                        chunk.IndexArray,
                        0,
                        chunk.QuadCount * 2);
                }
            }
        }

        DrawVillageBackground();
        DrawVillageGroundDebugMarkers();
        DrawDragonVisual();
        DrawFireRainParticles();

        base.Draw(gameTime);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            audio.Dispose();
            voxelEffect?.Effect.Dispose();
            debugLineEffect?.Dispose();
        }

        base.Dispose(disposing);
    }

    private bool Pressed(KeyboardState current, Keys key)
        => current.IsKeyDown(key) && previousKeyboard.IsKeyUp(key);

    private void ConfigureEmitters()
    {
        UpdateEmitterAttachmentPositions();
        dragonNestEmitter.Position = listenerPosition + new Vector3(-18f, 0f, 0f);
        dragonFlightEmitter.Position = dragonNestEmitter.Position;

        frontEmitter.Forward = Vector3.UnitX;
        leftEmitter.Forward = Vector3.UnitX;
        rightEmitter.Forward = Vector3.UnitX;
        dragonNestEmitter.Forward = Vector3.UnitX;
        dragonFlightEmitter.Forward = Vector3.UnitX;
    }

    private void UpdateEmitterAttachmentPositions()
    {
        frontEmitter.Position = GetVillageAssetEmitterPosition("knight", listenerPosition + new Vector3(18f, 0f, 0f));
        leftEmitter.Position = GetVillageAssetEmitterPosition("dog", listenerPosition + new Vector3(0f, 0f, -30f));
        rightEmitter.Position = GetVillageAssetEmitterPosition("cat", listenerPosition + new Vector3(0f, 0f, 30f));

        frontEmitter.Forward = Vector3.UnitX;
        leftEmitter.Forward = Vector3.UnitX;
        rightEmitter.Forward = Vector3.UnitX;
    }

    private Vector3 GetVillageAssetEmitterPosition(string assetName, Vector3 fallback)
    {
        foreach (VillageBackgroundPart part in villageBackgroundParts)
        {
            if (!string.Equals(part.AssetName, assetName, StringComparison.OrdinalIgnoreCase))
                continue;

            Vector3 backdropOrigin = new(listenerPosition.X, VillageGroundY, listenerPosition.Z);
            return backdropOrigin + new Vector3(
                (part.Position.X - VillageMapCenterX) * 0.18f,
                0f,
                (part.Position.Z - VillageMapCenterY) * 0.18f);
        }

        return fallback;
    }

    private void StartDragonFlight()
    {
        dragonFlightActive = true;
        dragonAngle = MathF.PI;
        dragonFlapTimer = DragonFlapIntervalSeconds;

        dragonFirePhaseActive = false;
        dragonFirePhaseTimer = 0f;
        dragonFireParticleTimer = 0f;
        dragonFireSpawnTick = 0f;
        dragonFireCooldownTimer = 1.6f;

        dragonFlightEmitter.Position = dragonNestEmitter.Position;
        dragonFlightEmitter.Velocity = Vector3.Zero;
    }

    private void StartCameraSwivel(float targetYaw)
    {
        cameraSwivelTargetYaw = targetYaw;
        cameraSwivelActive = true;
        cameraSwivelHolding = false;
        cameraSwivelReturning = false;
        cameraSwivelTimer = 0f;
    }

    private void StartCameraSwivelToward(Vector3 worldTarget)
    {
        Vector3 toTarget = worldTarget - listenerPosition;
        toTarget.Y = 0f;
        if (toTarget.LengthSquared() <= 0.0001f)
            return;

        // Camera yaw offset uses opposite sign from world-space atan2 yaw.
        float targetYaw = -MathF.Atan2(toTarget.Z, toTarget.X);
        StartCameraSwivel(targetYaw);
    }

    private void UpdateCameraSwivel(float dt)
    {
        if (!cameraSwivelActive)
            return;

        cameraSwivelTimer += dt;
        if (!cameraSwivelReturning)
        {
            if (cameraSwivelHolding)
            {
                cameraYaw = cameraSwivelTargetYaw;
                if (cameraSwivelTimer >= CameraSwivelHoldSeconds)
                {
                    cameraSwivelHolding = false;
                    cameraSwivelTimer = 0f;

                    if (!swivelBack)
                    {
                        cameraSwivelActive = false;
                        cameraSwivelReturning = false;
                        fpCamera.YawOffsetRadians = cameraYaw;
                        return;
                    }

                    cameraSwivelReturning = true;
                }

                fpCamera.YawOffsetRadians = cameraYaw;
                return;
            }

            float t = MathHelper.Clamp(cameraSwivelTimer / CameraSwivelOutSeconds, 0f, 1f);
            float s = t * t * (3f - 2f * t);
            cameraYaw = MathHelper.Lerp(0f, cameraSwivelTargetYaw, s);
            if (t >= 1f)
            {
                cameraSwivelHolding = true;
                cameraSwivelTimer = 0f;
            }
        }
        else
        {
            float t = MathHelper.Clamp(cameraSwivelTimer / CameraSwivelReturnSeconds, 0f, 1f);
            float s = t * t * (3f - 2f * t);
            cameraYaw = MathHelper.Lerp(cameraSwivelTargetYaw, 0f, s);
            if (t >= 1f)
            {
                cameraYaw = 0f;
                cameraSwivelActive = false;
                cameraSwivelHolding = false;
                cameraSwivelReturning = false;
                cameraSwivelTimer = 0f;
            }
        }

        fpCamera.YawOffsetRadians = cameraYaw;
    }

    private void UpdateDragonFlight(float dt)
    {
        if (!dragonFlightActive)
            return;

        const float angularSpeed = 0.78f;

        dragonAngle += angularSpeed * dt;
        Vector3 newPos = listenerPosition + new Vector3(MathF.Cos(dragonAngle) * dragonFlightRadiusX, 2.5f, MathF.Sin(dragonAngle) * dragonFlightRadiusZ);
        Vector3 velocity = dt > 0f ? (newPos - dragonFlightEmitter.Position) / dt : Vector3.Zero;
        dragonFlightEmitter.Velocity = velocity;
        dragonFlightEmitter.Position = newPos;
        if (velocity != Vector3.Zero)
            dragonFlightEmitter.Forward = Vector3.Normalize(velocity);

        if (!dragonFirePhaseActive)
        {
            dragonFlapTimer -= dt;
            if (dragonFlapTimer <= 0f)
            {
                float flapPitch = Helper.RandomFloat(-0.08f, 0.05f);
                float flapVolume = Helper.RandomFloat(0.68f, 0.94f);
                audio.PlayOneShot(Audio3DManager.CueDragonFlap, dragonFlightEmitter, flapPitch, flapVolume);
                dragonFlapTimer = DragonFlapIntervalSeconds;
            }
        }

        if (dragonFirePhaseActive)
        {
            dragonFirePhaseTimer -= dt;
            dragonFireParticleTimer -= dt;

            if (dragonFireParticleTimer > 0f)
            {
                dragonFireSpawnTick -= dt;
                while (dragonFireSpawnTick <= 0f)
                {
                    SpawnDragonFireRain();
                    dragonFireSpawnTick += 0.12f;
                }
            }

            if (dragonFirePhaseTimer <= 0f)
            {
                dragonFirePhaseActive = false;
                dragonFireCooldownTimer = Helper.RandomFloat(6f, 10f);
            }
        }
        else
        {
            dragonFireCooldownTimer -= dt;
            if (dragonFireCooldownTimer <= 0f)
            {
                dragonFirePhaseActive = true;
                dragonFirePhaseTimer = 7f;
                dragonFireParticleTimer = DragonFireParticleEmissionSeconds;
                dragonFireSpawnTick = 0f;
                audio.PlayOneShot(Audio3DManager.CueDragonFire, dragonFlightEmitter);
            }
        }
    }

    private void SpawnDragonFireRain()
    {
        Vector3 forward = dragonFlightEmitter.Forward;
        if (forward == Vector3.Zero)
            forward = Vector3.UnitX;

        Vector3 spawnCenter = GetDragonFireMouthPosition(forward);

        for (int i = 0; i < 12; i++)
        {
            int slot = FindInactiveFireParticle();
            if (slot < 0)
                return;

            float spreadX = Helper.RandomFloat(-0.8f, 0.8f);
            float spreadY = Helper.RandomFloat(-0.25f, 0.35f);
            float spreadZ = Helper.RandomFloat(-0.8f, 0.8f);
            float forwardSpeed = Helper.RandomFloat(DragonFireLaunchSpeedMin, DragonFireLaunchSpeedMax);
            float upwardKick = Helper.RandomFloat(1.0f, 3.0f);
            Vector3 inheritedVelocity = dragonFlightEmitter.Velocity * DragonFireVelocityInheritance;

            fireParticles[slot] = new FireParticle
            {
                Active = true,
                Grounded = false,
                Spark = false,
                Position = spawnCenter + new Vector3(spreadX, spreadY, spreadZ),
                Velocity = inheritedVelocity + (forward * forwardSpeed) + new Vector3(Helper.RandomFloat(-1.2f, 1.2f), upwardKick, Helper.RandomFloat(-1.2f, 1.2f)),
                Scale = Helper.RandomFloat(0.08f, 0.16f),
                Color = new Color(1f, Helper.RandomFloat(0.28f, 0.62f), 0.05f),
                AgeSeconds = 0f,
                LifeSeconds = Helper.RandomFloat(1.2f, 2.0f),
                GroundedSeconds = 0f,
            };
        }
    }

    private int FindInactiveFireParticle()
    {
        for (int i = 0; i < fireParticles.Length; i++)
        {
            if (!fireParticles[i].Active)
                return i;
        }

        return -1;
    }

    private void UpdateFireParticles(float dt)
    {
        fireActiveCount = 0;

        for (int i = 0; i < fireParticles.Length; i++)
        {
            if (!fireParticles[i].Active)
                continue;

            FireParticle p = fireParticles[i];
            p.AgeSeconds += dt;
            if (!p.Grounded)
            {
                p.Velocity += new Vector3(0f, -12.5f, 0f) * dt;
                p.Position += p.Velocity * dt;

                bool hitGround = p.Position.Y <= 0.25f;
                if (!hitGround)
                {
                    Voxel groundProbe = world.GetVoxel(p.Position + new Vector3(0f, -0.12f, 0f));
                    hitGround = groundProbe.Active && world.CanCollideWith(groundProbe.Type);
                }

                if (hitGround)
                {
                    p.Position.Y = 0.25f;
                    p.Grounded = true;
                    p.Velocity = Vector3.Zero;
                    p.GroundedSeconds = 0f;
                    p.Color = new Color(255, 120, 36);
                    p.Scale = MathF.Max(p.Scale, 0.09f);
                    p.LifeSeconds = MathF.Max(p.LifeSeconds, p.AgeSeconds + Helper.RandomFloat(0.7f, 1.3f));
                    SpawnFireSparks(p.Position);
                }
            }
            else
            {
                p.GroundedSeconds += dt;
                p.Scale = MathF.Max(0.035f, p.Scale - (0.018f * dt));
                p.Color = Color.Lerp(new Color(255, 120, 36), new Color(110, 30, 10), MathHelper.Clamp(p.GroundedSeconds / 1.2f, 0f, 1f));
                p.Position.Y = 0.25f;
                p.Velocity = Vector3.Zero;
            }

            if (p.AgeSeconds >= p.LifeSeconds)
            {
                p.Active = false;
            }
            else
            {
                fireActiveCount++;
            }

            fireParticles[i] = p;
        }
    }

    private void ConfigureVillageLighting()
    {
        voxelEffect.SetSun(
            new Vector3(0.4f, -0.8f, -0.2f),
            new Color(120, 120, 112),
            new Color(20, 20, 28));

        int lightIndex = 0;
        lightIndex = RegisterLampPostLights(lightIndex);
        lightIndex = RegisterDragonFireLights(lightIndex);
        voxelEffect.CommitPointLights(lightIndex);
        voxelEffect.SetTint(Vector3.One);
    }

    private int RegisterLampPostLights(int lightIndex)
    {
        if (villagePointLights.Count > 0)
        {
            for (int i = 0; i < villagePointLights.Count && lightIndex < 8; i++)
            {
                VillagePointLight pointLight = villagePointLights[i];
                Vector3 lightPosition = GetVillagePointLightWorldPosition(pointLight);
                float radius = Math.Max(pointLight.Radius, 0.1f);
                float intensity = Math.Max(pointLight.Intensity, 0f);
                voxelEffect.SetPointLight(lightIndex++, lightPosition, new Color(255, 214, 132), radius, intensity);
            }

            return lightIndex;
        }

        for (int i = 0; i < villageBackgroundParts.Count && lightIndex < 8; i++)
        {
            VillageBackgroundPart part = villageBackgroundParts[i];
            if (!string.Equals(part.AssetName, "lamp_post", StringComparison.OrdinalIgnoreCase))
                continue;

            Vector3 lampPosition = GetVillagePartBaseWorldPosition(part) + new Vector3(0f, 3.0f * Math.Max(part.ScaleMultiplier, 0.5f), 0f);
            voxelEffect.SetPointLight(lightIndex++, lampPosition, new Color(255, 214, 132), 18f, 1.0f);
        }

        return lightIndex;
    }

    private int RegisterDragonFireLights(int lightIndex)
    {
        if (lightIndex >= 8)
            return lightIndex;

        if (dragonFirePhaseActive)
        {
            Vector3 forward = dragonFlightEmitter.Forward;
            if (forward == Vector3.Zero)
                forward = Vector3.UnitX;

            Vector3 fireOrigin = GetDragonFireMouthPosition(forward);
            voxelEffect.SetPointLight(lightIndex++, fireOrigin, new Color(255, 130, 48), 24f, 1.2f);
        }

        for (int i = 0; i < fireParticles.Length && lightIndex < 8; i++)
        {
            FireParticle p = fireParticles[i];
            if (!p.Active || !p.Grounded)
                continue;

            voxelEffect.SetPointLight(lightIndex++, p.Position + new Vector3(0f, 0.08f, 0f), new Color(255, 110, 36), 10f, 0.8f);
        }

        return lightIndex;
    }

    private Vector3 GetDragonFireMouthPosition(Vector3 forward)
    {
        return dragonFlightEmitter.Position
             + (forward * DragonFireMouthForwardOffset)
             + new Vector3(0f, DragonFireMouthHeightOffset, 0f);
    }

    private void SpawnFireSparks(Vector3 impactPosition)
    {
        for (int i = 0; i < 4; i++)
        {
            int slot = FindInactiveFireParticle();
            if (slot < 0)
                return;

            Vector3 sparkVelocity = new Vector3(
                Helper.RandomFloat(-2.0f, 2.0f),
                Helper.RandomFloat(1.8f, 4.8f),
                Helper.RandomFloat(-2.0f, 2.0f));

            fireParticles[slot] = new FireParticle
            {
                Active = true,
                Grounded = false,
                Spark = true,
                Position = impactPosition + new Vector3(Helper.RandomFloat(-0.12f, 0.12f), 0.04f, Helper.RandomFloat(-0.12f, 0.12f)),
                Velocity = sparkVelocity,
                Scale = Helper.RandomFloat(0.03f, 0.05f),
                Color = new Color(255, Helper.Random.Next(120, 210), 36),
                AgeSeconds = 0f,
                LifeSeconds = Helper.RandomFloat(0.18f, 0.42f),
                GroundedSeconds = 0f,
            };
        }
    }

    private void BuildFloor()
    {
        for (int x = 0; x < world.X_SIZE; x++)
        {
            for (int z = 0; z < world.Z_SIZE; z++)
            {
                Color top = GetGroundTopColor(x, z);
                Color side = GetGroundSideColor(x, z);
                world.SetVoxel(x, 0, z, true, 0, VoxelType.Ground, top, side);
            }
        }
    }

    private static Color GetGroundTopColor(int x, int z)
    {
        float noise = ComputeGroundNoise(x, z);
        int r = Math.Clamp((int)(138 + (noise * 28f)), 110, 170);
        int g = Math.Clamp((int)(108 + (noise * 24f)), 88, 150);
        int b = Math.Clamp((int)(74 + (noise * 18f)), 56, 102);
        return new Color(r, g, b);
    }

    private static Color GetGroundSideColor(int x, int z)
    {
        float noise = ComputeGroundNoise(x + 13, z + 19);
        int r = Math.Clamp((int)(88 + (noise * 18f)), 70, 112);
        int g = Math.Clamp((int)(68 + (noise * 16f)), 52, 94);
        int b = Math.Clamp((int)(42 + (noise * 12f)), 30, 58);
        return new Color(r, g, b);
    }

    private static float ComputeGroundNoise(int x, int z)
    {
        float n1 = ValueNoise2D(x * 0.19f, z * 0.19f);
        float n2 = ValueNoise2D((x + 8.3f) * 0.08f, (z + 12.7f) * 0.08f);
        float n3 = ValueNoise2D((x + 27.4f) * 0.04f, (z + 39.1f) * 0.04f);
        return Math.Clamp((n1 * 0.65f) + (n2 * 0.25f) + (n3 * 0.10f), 0f, 1f);
    }

    private static float ValueNoise2D(float x, float z)
    {
        int x0 = (int)MathF.Floor(x);
        int z0 = (int)MathF.Floor(z);
        float tx = x - x0;
        float tz = z - z0;

        float a = Hash2D(x0, z0);
        float b = Hash2D(x0 + 1, z0);
        float c = Hash2D(x0, z0 + 1);
        float d = Hash2D(x0 + 1, z0 + 1);

        float u = Smoothstep(tx);
        float v = Smoothstep(tz);

        float ab = MathHelper.Lerp(a, b, u);
        float cd = MathHelper.Lerp(c, d, u);
        return MathHelper.Lerp(ab, cd, v);
    }

    private static float Hash2D(int x, int z)
    {
        int value = (x * 374761393 + z * 668265263);
        value = (value ^ (value >> 13)) * 1274126177;
        uint bits = unchecked((uint)value);
        return (bits & 0xFFFFFF) / 16777216f;
    }

    private static float Smoothstep(float t)
    {
        return t * t * (3f - 2f * t);
    }

    private int FindMostDetailedFrameIndex(VoxelSprite sprite)
    {
        int bestIndex = 0;
        int bestScore = -1;

        for (int i = 0; i < sprite.AnimChunks.Count; i++)
        {
            AnimChunk chunk = sprite.AnimChunks[i];
            int score = (chunk.VertexArray?.Length ?? 0) + (chunk.IndexArray?.Length ?? 0);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private void LoadVillageBackgroundFromTmx()
    {
        string tmxPath = GetVillageSceneTmxPath();
        if (!File.Exists(tmxPath))
            return;

        villageBackgroundParts.Clear();
        villagePointLights.Clear();
        dragonVisualScaleMultiplier = 1f;
        dragonVisualRotationRadians = 0f;
        dragonFlightRadiusX = 22f;
        dragonFlightRadiusZ = 22f;
        dragonBankAngleDegrees = 0f;
        dragonAutoBankEnabled = false;

        try
        {
            XDocument xdoc = XDocument.Load(tmxPath);
            foreach (XElement obj in xdoc.Descendants("object"))
            {
                try
                {
                    string? name = (string?)obj.Attribute("name");
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    string? assetName = ((string?)obj.Attribute("asset"))?.Trim();
                    float scaleMultiplier = ReadObjectFloatAttribute(obj, "scale", ReadObjectFloatProperty(obj, "scale", 1f));
                    float rotationDegrees = ReadObjectFloatProperty(obj, "rotationY", ReadObjectFloatAttribute(obj, "rotation", 0f));
                    if (string.Equals(assetName, "dragon", StringComparison.OrdinalIgnoreCase))
                    {
                        dragonVisualScaleMultiplier = scaleMultiplier;
                        dragonVisualRotationRadians = MathHelper.ToRadians(rotationDegrees);
                        float legacyRadius = Math.Max(ReadObjectFloatProperty(obj, "flightRadius", dragonFlightRadiusX), 1f);
                        dragonFlightRadiusX = Math.Max(ReadObjectFloatProperty(obj, "flightRadiusX", legacyRadius), 1f);
                        dragonFlightRadiusZ = Math.Max(ReadObjectFloatProperty(obj, "flightRadiusZ", legacyRadius), 1f);
                        dragonBankAngleDegrees = ReadObjectFloatProperty(obj, "bankAngleDeg", dragonBankAngleDegrees);
                        dragonAutoBankEnabled = ReadObjectBoolProperty(obj, "autoBank", dragonAutoBankEnabled);
                    }

                    // Parse point light objects
                    if (string.Equals(assetName, "point_light_1", StringComparison.OrdinalIgnoreCase))
                    {
                        float plX = ReadObjectFloatAttribute(obj, "x", 0f);
                        float plY = ReadObjectFloatAttribute(obj, "y", 0f);
                        float height = ReadObjectFloatProperty(obj, "height", 1.5f);
                        float radius = ReadObjectFloatProperty(obj, "radius", 15f);
                        float intensity = ReadObjectFloatProperty(obj, "intensity", 1f);

                        villagePointLights.Add(new VillagePointLight
                        {
                            MapX = plX,
                            MapY = plY,
                            Height = height,
                            Radius = radius,
                            Intensity = intensity,
                        });
                        continue;
                    }

                    if (!ReadObjectBoolAttribute(obj, "visible", true))
                        continue;

                    string? modelRelativePath = ResolveVillageAssetRelativePath(assetName, name);
                    if (modelRelativePath == null)
                        continue;

                    string modelAbsolutePath = Path.Combine(AppContext.BaseDirectory, modelRelativePath);
                    if (!File.Exists(modelAbsolutePath))
                        continue;

                    var sprite = new VoxelSprite(16, 16, 16);
                    BvxLoader.LoadSprite(modelRelativePath, ref sprite);
                    if (sprite.AnimChunks.Count == 0)
                        continue;

                    float x = ReadObjectFloatAttribute(obj, "x", 0f);
                    float y = ReadObjectFloatAttribute(obj, "y", 0f);
                    villageBackgroundParts.Add(new VillageBackgroundPart
                    {
                        Sprite = sprite,
                        Position = new Vector3(x, 0f, y),
                        RotationYRadians = MathHelper.ToRadians(rotationDegrees),
                        ScaleMultiplier = scaleMultiplier,
                        AssetName = assetName,
                        ObjectName = name,
                    });
                }
                catch
                {
                    continue;
                }
            }
        }
        catch
        {
        }
    }

    private static string GetVillageSceneTmxPath()
    {
#if DEBUG
        const string devTmxPath = "/Users/dominique/Projects/VoxelShooter/Audio3D/Core/Content/Placeholders/Village/village_scene.tmx";
        if (File.Exists(devTmxPath))
            return devTmxPath;
#endif

        return Path.Combine(AppContext.BaseDirectory, "Content", "Placeholders", "Village", "village_scene.tmx");
    }

    private static float ReadObjectFloatAttribute(XElement obj, string attributeName, float fallback)
    {
        string? value = (string?)obj.Attribute(attributeName);
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        value = value.Trim();
        if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedInvariant))
            return parsedInvariant;

        if (float.TryParse(value, out float parsedCurrent))
            return parsedCurrent;

        return fallback;
    }

    private static float ReadObjectFloatProperty(XElement obj, string propertyName, float fallback)
    {
        XElement? properties = obj.Element("properties");
        if (properties == null)
            return fallback;

        foreach (XElement property in properties.Elements("property"))
        {
            string? name = (string?)property.Attribute("name");
            if (!string.Equals(name, propertyName, StringComparison.OrdinalIgnoreCase))
                continue;

            string? value = (string?)property.Attribute("value") ?? property.Value;
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedInvariant))
                return parsedInvariant;

            if (float.TryParse(value, out float parsedCurrent))
                return parsedCurrent;

            return fallback;
        }

        return fallback;
    }

    private static bool ReadObjectBoolAttribute(XElement obj, string attributeName, bool fallback)
    {
        string? value = (string?)obj.Attribute(attributeName);
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        value = value.Trim();
        if (value == "1")
            return true;
        if (value == "0")
            return false;

        if (bool.TryParse(value, out bool parsedBool))
            return parsedBool;

        return fallback;
    }

    private static bool ReadObjectBoolProperty(XElement obj, string propertyName, bool fallback)
    {
        XElement? properties = obj.Element("properties");
        if (properties == null)
            return fallback;

        foreach (XElement property in properties.Elements("property"))
        {
            string? name = (string?)property.Attribute("name");
            if (!string.Equals(name, propertyName, StringComparison.OrdinalIgnoreCase))
                continue;

            string? value = (string?)property.Attribute("value") ?? property.Value;
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            value = value.Trim();
            if (value == "1")
                return true;
            if (value == "0")
                return false;

            if (bool.TryParse(value, out bool parsedBool))
                return parsedBool;

            return fallback;
        }

        return fallback;
    }

    private static string? ResolveVillageAssetRelativePath(string? assetName, string objectName)
    {
        if (!string.IsNullOrWhiteSpace(assetName))
        {
            string normalizedAsset = assetName.Trim().ToLowerInvariant();
            return normalizedAsset switch
            {
                "knight" => Path.Combine("Content", "Placeholders", "knight.bvx"),
                "dog" => Path.Combine("Content", "Placeholders", "dog.bvx"),
                "cat" => Path.Combine("Content", "Placeholders", "cat.bvx"),
                "dragon" => Path.Combine("Content", "Placeholders", "dragon.bvx"),
                "fence" => Path.Combine("Content", "Placeholders", "Village", "fence.bvx"),
                "lamp_post" => Path.Combine("Content", "Placeholders", "Village", "lamp_post.bvx"),
                "barral_1" => Path.Combine("Content", "Placeholders", "Village", "barral_1.bvx"),
                "barrel" => Path.Combine("Content", "Placeholders", "Village", "barral_1.bvx"),
                "bridge_1" => Path.Combine("Content", "Placeholders", "Village", "bridge_1.bvx"),
                "house_1" => Path.Combine("Content", "Placeholders", "Village", "house_1.bvx"),
                "house_2" => Path.Combine("Content", "Placeholders", "Village", "house_2.bvx"),
                "house_3" => Path.Combine("Content", "Placeholders", "Village", "house_3.bvx"),
                "house_4" => Path.Combine("Content", "Placeholders", "Village", "house_4.bvx"),
                "house_5" => Path.Combine("Content", "Placeholders", "Village", "house_5.bvx"),
                "rock_1" => Path.Combine("Content", "Placeholders", "Village", "rock_1.bvx"),
                "rock_2" => Path.Combine("Content", "Placeholders", "Village", "rock_2.bvx"),
                "stall_1" => Path.Combine("Content", "Placeholders", "Village", "stall_1.bvx"),
                "stall_2" => Path.Combine("Content", "Placeholders", "Village", "stall_2.bvx"),
                "stall_3" => Path.Combine("Content", "Placeholders", "Village", "stall_3.bvx"),
                "person_1" => Path.Combine("Content", "Placeholders", "Village", "person_1.bvx"),
                "person_2" => Path.Combine("Content", "Placeholders", "Village", "person_2.bvx"),
                "person_3" => Path.Combine("Content", "Placeholders", "Village", "person_3.bvx"),
                "person_4" => Path.Combine("Content", "Placeholders", "Village", "person_4.bvx"),
                _ when normalizedAsset.StartsWith("tree_", StringComparison.OrdinalIgnoreCase) => Path.Combine("Content", "Placeholders", "Village", normalizedAsset + ".bvx"),
                _ when normalizedAsset.StartsWith("crate_", StringComparison.OrdinalIgnoreCase) => Path.Combine("Content", "Placeholders", "Village", normalizedAsset + ".bvx"),
                _ when normalizedAsset.StartsWith("block_", StringComparison.OrdinalIgnoreCase) => Path.Combine("Content", "Placeholders", "Village", normalizedAsset + ".bvx"),
                _ => null,
            };
        }

        Match match = Regex.Match(objectName, @"model_(\d+)", RegexOptions.IgnoreCase);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out int modelIndex))
            return null;

        string modelFileName = $"village_scene_model_{modelIndex:D3}.bvx";
        return Path.Combine("Content", "Placeholders", "Village", modelFileName);
    }

    private static float ComputeChunkGroundLift(AnimChunk chunk, float scale)
    {
        VertexPositionNormalColor[]? verts = chunk.VertexArray;
        if (verts == null || verts.Length == 0)
            return 0f;

        float minY = float.MaxValue;
        for (int i = 0; i < verts.Length; i++)
        {
            float y = verts[i].position.Y;
            if (y < minY)
                minY = y;
        }

        if (minY == float.MaxValue)
            return 0f;

        // Ground against the currently rendered chunk/frame.
        return -minY * scale;
    }

    private void DrawVillageBackground()
    {
        if (villageBackgroundParts.Count > 0)
        {
            Vector3 backdropOrigin = new(listenerPosition.X, VillageGroundY, listenerPosition.Z);

            foreach (VillageBackgroundPart part in villageBackgroundParts)
            {
                VoxelSprite sprite = part.Sprite;
                if (sprite.AnimChunks.Count == 0)
                    continue;

                int frameIndex = GetVillagePartFrameIndex(part, sprite);
                AnimChunk visualChunk = sprite.AnimChunks[frameIndex];
                if (visualChunk.VertexArray == null || visualChunk.VertexArray.Length == 0)
                    continue;

                float maxExtent = Math.Max(Math.Max(visualChunk.X_SIZE, visualChunk.Y_SIZE), visualChunk.Z_SIZE);
                float baseScale = Math.Clamp(0.30f / Math.Max(maxExtent / 20f, 1f), 0.07f, 0.50f);
                float scale = Math.Clamp(baseScale * Math.Max(part.ScaleMultiplier, 0.01f), 0.03f, 1.50f);
                // Anchor TMX-authored objects to their footprint center on the ground plane.
                Vector3 localCenter = new Vector3(
                    visualChunk.X_SIZE * 0.5f,
                    0f,
                    visualChunk.Z_SIZE * 0.5f);

                Vector3 wPos = backdropOrigin + new Vector3(
                    (part.Position.X - VillageMapCenterX) * 0.18f,
                    0f,
                    (part.Position.Z - VillageMapCenterY) * 0.18f);
                // Ground from the chunk actually being rendered (works across mixed-source pivots/frames).
                wPos.Y += ComputeChunkGroundLift(visualChunk, scale);
                float facingYaw = GetVillagePartFacingYaw(part);
                Matrix worldMatrix = Matrix.CreateTranslation(-localCenter)
                                  * Matrix.CreateScale(scale)
                                  * Matrix.CreateRotationY(facingYaw)
                                  * Matrix.CreateTranslation(wPos);

                voxelEffect.Apply(worldMatrix, cameraManager.ViewMatrix, cameraManager.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(
                    PrimitiveType.TriangleList,
                    visualChunk.VertexArray,
                    0,
                    visualChunk.VertexArray.Length,
                    visualChunk.IndexArray,
                    0,
                    visualChunk.VertexArray.Length / 2);
            }

            return;
        }

        if (villageVisualSprite.AnimChunks.Count == 0)
            return;

        int frameIndex2 = Math.Clamp(villageVisualFrameIndex, 0, villageVisualSprite.AnimChunks.Count - 1);
        AnimChunk visualChunk2 = villageVisualSprite.AnimChunks[frameIndex2];
        if (visualChunk2.VertexArray == null || visualChunk2.VertexArray.Length == 0)
            return;

        float maxExtent2 = Math.Max(Math.Max(visualChunk2.X_SIZE, visualChunk2.Y_SIZE), visualChunk2.Z_SIZE);
        float scale2 = Math.Clamp(260f / Math.Max(maxExtent2, 1f), 0.14f, 0.70f);
        Vector3 localCenter2 = new Vector3(
            visualChunk2.X_SIZE * 0.5f,
            visualChunk2.Y_SIZE * 0.5f,
            visualChunk2.Z_SIZE * 0.5f);

        Vector3 cameraForward2 = Vector3.Transform(Vector3.UnitX, Matrix.CreateRotationY(cameraYaw));
        cameraForward2 = Vector3.Normalize(cameraForward2 == Vector3.Zero ? Vector3.UnitX : cameraForward2);

        Vector3 backdropPos = listenerPosition + new Vector3(0f, 0.5f, 0f);
        Matrix worldMatrix2 = Matrix.CreateTranslation(-localCenter2)
                           * Matrix.CreateScale(scale2)
                           * Matrix.CreateRotationY(MathHelper.Pi)
                           * Matrix.CreateTranslation(backdropPos);

        voxelEffect.Apply(worldMatrix2, cameraManager.ViewMatrix, cameraManager.ProjectionMatrix);
        GraphicsDevice.DrawUserIndexedPrimitives(
            PrimitiveType.TriangleList,
            visualChunk2.VertexArray,
            0,
            visualChunk2.VertexArray.Length,
            visualChunk2.IndexArray,
            0,
            visualChunk2.VertexArray.Length / 2);
    }

    private Vector3 GetVillagePartBaseWorldPosition(VillageBackgroundPart part)
    {
        Vector3 backdropOrigin = new(listenerPosition.X, VillageGroundY, listenerPosition.Z);
        return backdropOrigin + new Vector3(
            (part.Position.X - VillageMapCenterX) * 0.18f,
            0f,
            (part.Position.Z - VillageMapCenterY) * 0.18f);
    }

    private Vector3 GetVillagePointLightWorldPosition(VillagePointLight pointLight)
    {
        Vector3 backdropOrigin = new(listenerPosition.X, VillageGroundY, listenerPosition.Z);
        return backdropOrigin + new Vector3(
            (pointLight.MapX - VillageMapCenterX) * 0.18f,
            pointLight.Height,
            (pointLight.MapY - VillageMapCenterY) * 0.18f);
    }

    private static void AddDebugLine(List<VertexPositionColor> lines, Vector3 from, Vector3 to, Color color)
    {
        lines.Add(new VertexPositionColor(from, color));
        lines.Add(new VertexPositionColor(to, color));
    }

    private static void AddDebugCross(List<VertexPositionColor> lines, Vector3 center, float radius, Color color)
    {
        AddDebugLine(lines, center + new Vector3(-radius, 0f, 0f), center + new Vector3(radius, 0f, 0f), color);
        AddDebugLine(lines, center + new Vector3(0f, 0f, -radius), center + new Vector3(0f, 0f, radius), color);
    }

    private static void AddDebugAsterisk(List<VertexPositionColor> lines, Vector3 center, float radius, Color color)
    {
        AddDebugLine(lines, center + new Vector3(-radius, 0f, 0f), center + new Vector3(radius, 0f, 0f), color);
        AddDebugLine(lines, center + new Vector3(0f, 0f, -radius), center + new Vector3(0f, 0f, radius), color);
        AddDebugLine(lines, center + new Vector3(-radius, 0f, -radius), center + new Vector3(radius, 0f, radius), color);
        AddDebugLine(lines, center + new Vector3(-radius, 0f, radius), center + new Vector3(radius, 0f, -radius), color);
    }

    private void DrawVillageGroundDebugMarkers()
    {
        if (!showVillageDebugMarkers || (villageBackgroundParts.Count == 0 && villagePointLights.Count == 0))
            return;

        var lines = new List<VertexPositionColor>((villageBackgroundParts.Count * 10) + (villagePointLights.Count * 12));
        for (int i = 0; i < villageBackgroundParts.Count; i++)
        {
            VillageBackgroundPart part = villageBackgroundParts[i];
            VoxelSprite sprite = part.Sprite;
            if (sprite.AnimChunks.Count == 0)
                continue;

            int frameIndex = GetVillagePartFrameIndex(part, sprite);
            AnimChunk visualChunk = sprite.AnimChunks[frameIndex];
            if (visualChunk.VertexArray == null || visualChunk.VertexArray.Length == 0)
                continue;

            float maxExtent = Math.Max(Math.Max(visualChunk.X_SIZE, visualChunk.Y_SIZE), visualChunk.Z_SIZE);
            float baseScale = Math.Clamp(0.30f / Math.Max(maxExtent / 20f, 1f), 0.07f, 0.50f);
            float scale = Math.Clamp(baseScale * Math.Max(part.ScaleMultiplier, 0.01f), 0.03f, 1.50f);

            Vector3 groundAnchor = GetVillagePartBaseWorldPosition(part);
            Vector3 renderOrigin = groundAnchor + new Vector3(0f, ComputeChunkGroundLift(visualChunk, scale), 0f);

            AddDebugCross(lines, groundAnchor, 0.22f, Color.Gold);
            AddDebugCross(lines, renderOrigin, 0.16f, Color.Cyan);
            AddDebugLine(lines, groundAnchor, renderOrigin, Color.OrangeRed);
        }

#if DEBUG
        for (int i = 0; i < villagePointLights.Count; i++)
        {
            VillagePointLight pointLight = villagePointLights[i];
            if (pointLight.Intensity <= 0f || pointLight.Radius <= 0f)
                continue;

            Vector3 lightPosition = GetVillagePointLightWorldPosition(pointLight);
            Vector3 groundAnchor = new(lightPosition.X, VillageGroundY, lightPosition.Z);
            float markerRadius = Math.Clamp(pointLight.Radius * 0.03f, 0.12f, 0.45f);

            AddDebugAsterisk(lines, lightPosition, markerRadius, Color.Yellow);
            AddDebugCross(lines, groundAnchor, 0.10f, Color.YellowGreen);
            AddDebugLine(lines, groundAnchor, lightPosition, Color.YellowGreen);
        }
#endif

        if (lines.Count == 0)
            return;

        debugLineEffect.World = Matrix.Identity;
        debugLineEffect.View = cameraManager.ViewMatrix;
        debugLineEffect.Projection = cameraManager.ProjectionMatrix;

        foreach (EffectPass pass in debugLineEffect.CurrentTechnique.Passes)
        {
            pass.Apply();
            GraphicsDevice.DrawUserPrimitives(
                PrimitiveType.LineList,
                lines.ToArray(),
                0,
                lines.Count / 2);
        }
    }

    private void StartKnightSlashAnimation()
    {
        if (!TryGetKnightBackgroundPart(out VillageBackgroundPart knightPart))
            return;

        if (knightPart.Sprite.AnimChunks.Count < 2)
            return;

        knightSlashActive = true;
        knightSlashElapsedSeconds = 0f;
    }

    private void UpdateKnightSlashAnimation(float dt)
    {
        if (!knightSlashActive)
            return;

        if (!TryGetKnightBackgroundPart(out VillageBackgroundPart knightPart) || knightPart.Sprite.AnimChunks.Count < 2)
        {
            knightSlashActive = false;
            knightSlashElapsedSeconds = 0f;
            return;
        }

        float frameRate = knightPart.Sprite.FrameRate > 0 ? knightPart.Sprite.FrameRate : 12f;
        float animationDuration = knightPart.Sprite.AnimChunks.Count / frameRate;

        knightSlashElapsedSeconds += dt;
        if (knightSlashElapsedSeconds >= animationDuration)
        {
            knightSlashActive = false;
            knightSlashElapsedSeconds = 0f;
        }
    }

    private int GetVillagePartFrameIndex(VillageBackgroundPart part, VoxelSprite sprite)
    {
        if (!knightSlashActive || !string.Equals(part.AssetName, "knight", StringComparison.OrdinalIgnoreCase) || sprite.AnimChunks.Count < 2)
            return 0;

        float frameRate = sprite.FrameRate > 0 ? sprite.FrameRate : 12f;
        int frameIndex = (int)(knightSlashElapsedSeconds * frameRate);
        return Math.Clamp(frameIndex, 0, sprite.AnimChunks.Count - 1);
    }

    private bool TryGetKnightBackgroundPart(out VillageBackgroundPart knightPart)
    {
        foreach (VillageBackgroundPart part in villageBackgroundParts)
        {
            if (string.Equals(part.AssetName, "knight", StringComparison.OrdinalIgnoreCase))
            {
                knightPart = part;
                return true;
            }
        }

        knightPart = default;
        return false;
    }

    private void DrawDragonVisual()
    {
        if (dragonVisualSprite.AnimChunks.Count == 0)
            return;

        AnimChunk visualChunk = dragonVisualSprite.AnimChunks[0];
        if (visualChunk.VertexArray == null || visualChunk.VertexArray.Length == 0)
            return;

        Vector3 pos = dragonFlightActive ? dragonFlightEmitter.Position : dragonNestEmitter.Position;
        Vector3 forward = dragonFlightActive ? dragonFlightEmitter.Forward : dragonNestEmitter.Forward;
        if (forward == Vector3.Zero)
            forward = Vector3.UnitX;

        float yaw = MathF.Atan2(forward.Z, forward.X);
        float scale = 0.8f * Math.Max(dragonVisualScaleMultiplier, 0.01f);
        float bankDegrees = dragonBankAngleDegrees;
        if (dragonFlightActive && dragonAutoBankEnabled)
            bankDegrees *= MathF.Abs(MathF.Cos(dragonAngle));

        float bankRadians = dragonFlightActive ? MathHelper.ToRadians(bankDegrees) : 0f;
        Matrix worldMatrix = Matrix.CreateScale(scale)
                          * Matrix.CreateRotationX(bankRadians)
                          * Matrix.CreateRotationY(dragonVisualRotationRadians - yaw)
                          * Matrix.CreateTranslation(pos + new Vector3(0f, 2.5f, 0f));

        voxelEffect.Apply(worldMatrix, cameraManager.ViewMatrix, cameraManager.ProjectionMatrix);
        GraphicsDevice.DrawUserIndexedPrimitives(
            PrimitiveType.TriangleList,
            visualChunk.VertexArray,
            0,
            visualChunk.VertexArray.Length,
            visualChunk.IndexArray,
            0,
            visualChunk.VertexArray.Length / 2);
    }

    private void DrawFireRainParticles()
    {
        if (fireActiveCount == 0)
            return;

        int partNum = 0;
        for (int i = 0; i < fireParticles.Length; i++)
        {
            if (!fireParticles[i].Active)
                continue;

            FireParticle p = fireParticles[i];
            ParticleCube.Create(ref fireVerts, ref fireIndexes, p.Position, partNum, p.Scale, p.Color);
            partNum++;
        }

        voxelEffect.SetFullbright();
        voxelEffect.Apply(cameraManager.WorldMatrix, cameraManager.ViewMatrix, cameraManager.ProjectionMatrix);
        GraphicsDevice.DrawUserIndexedPrimitives(
            PrimitiveType.TriangleList,
            fireVerts,
            0,
            partNum * 24,
            fireIndexes,
            0,
            partNum * 12);
    }

    private static float GetVillagePartFacingYaw(VillageBackgroundPart part)
    {
        // Legacy generated model_* scenery was authored around a flipped forward axis.
        // Keep that behavior for now, but make named assets face directly from authoring data.
        float baseYaw = part.RotationYRadians;

        if (string.IsNullOrWhiteSpace(part.AssetName))
            return MathHelper.Pi + baseYaw;

        return baseYaw + GetAssetFacingOffsetRadians(part.AssetName);
    }

    private static float GetAssetFacingOffsetRadians(string? assetName)
    {
        if (string.IsNullOrWhiteSpace(assetName))
            return 0f;

        string normalized = assetName.Trim().ToLowerInvariant();
        return normalized switch
        {
            // Named assets are authored to face correctly in MagicaVoxel.
            // Keep zero here so TMX rotation is easy to reason about.
            "knight" => 0f,
            "dog" => 0f,
            "cat" => 0f,
            "dragon" => 0f,
            _ => 0f,
        };
    }

}
