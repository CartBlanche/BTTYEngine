using BTTYEngine;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace BTTYDemoHost
{
    /// <summary>Orbit camera for demos: arrows rotate, W/S zoom, Q/E raise and lower the target.</summary>
    public sealed class DemoCamera : ICamera
    {
        readonly float _aspect;
        /// <summary>Keys that zoom in and out. A demo that needs W and S for something else (walking) can change them.</summary>
        public Keys ZoomInKey = Keys.W, ZoomOutKey = Keys.S;
        public float Yaw = 0.6f, Pitch = 0.45f, Distance = 40f;
        /// <summary>The closest the camera may come to what it looks at.</summary>
        public float MinDistance = 5f;

        public Matrix WorldMatrix { get; private set; } = Matrix.Identity;
        public Matrix ViewMatrix { get; private set; }
        public Matrix ProjectionMatrix { get; private set; }
        public BoundingFrustum BoundingFrustum { get; private set; }
        public Vector3 Position { get; set; }
        public Vector3 Target { get; set; }

        public DemoCamera(float aspect, Vector3 target)
        {
            _aspect = aspect;
            Target = target;
            ProjectionMatrix = Matrix.CreatePerspectiveFieldOfView(MathHelper.PiOver4, aspect, 0.1f, 400f);
            Rebuild();
            BoundingFrustum = new BoundingFrustum(ViewMatrix * ProjectionMatrix);
        }

        void Rebuild()
        {
            Pitch = MathHelper.Clamp(Pitch, -1.4f, 1.4f);
            Distance = MathHelper.Clamp(Distance, MinDistance, 200f);
            var dir = new Vector3(
                (float)(System.Math.Cos(Pitch) * System.Math.Sin(Yaw)),
                (float)System.Math.Sin(Pitch),
                (float)(System.Math.Cos(Pitch) * System.Math.Cos(Yaw)));
            Position = Target + dir * Distance;
            ViewMatrix = Matrix.CreateLookAt(Position, Target, Vector3.Up);
        }

        public void Update(GameTime gameTime, VoxelWorld world)
        {
            float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
            var k = Keyboard.GetState();
            if (k.IsKeyDown(Keys.Left)) Yaw -= 1.5f * dt;
            if (k.IsKeyDown(Keys.Right)) Yaw += 1.5f * dt;
            if (k.IsKeyDown(Keys.Up)) Pitch += 1.0f * dt;
            if (k.IsKeyDown(Keys.Down)) Pitch -= 1.0f * dt;
            if (k.IsKeyDown(ZoomInKey)) Distance -= 30f * dt;
            if (k.IsKeyDown(ZoomOutKey)) Distance += 30f * dt;
            if (k.IsKeyDown(Keys.Q)) Target += Vector3.Up * 10f * dt;
            if (k.IsKeyDown(Keys.E)) Target -= Vector3.Up * 10f * dt;
            Rebuild();
            BoundingFrustum.Matrix = ViewMatrix * ProjectionMatrix;
        }

        public void TriggerShake(float amplitude) { }
    }
}
