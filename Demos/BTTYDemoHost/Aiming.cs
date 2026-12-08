using System;
using BTTYEngine;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace BTTYDemoHost
{
    /// <summary>Where on the ground a player is aiming, from the mouse or a right stick.</summary>
    public static class Aiming
    {
        public const float StickNear = 2f, StickFar = 12f;

        /// <summary>The first solid voxel under the mouse pointer. <paramref name="seeThrough"/> is a material looked through (leaves), or -1.</summary>
        public static bool PickGround(VoxelWorld world, Viewport viewport, ICamera camera, MouseState mouse, int seeThrough, out Vector3 hit)
        {
            var near = viewport.Unproject(new Vector3(mouse.X, mouse.Y, 0f), camera.ProjectionMatrix, camera.ViewMatrix, Matrix.Identity);
            var far = viewport.Unproject(new Vector3(mouse.X, mouse.Y, 1f), camera.ProjectionMatrix, camera.ViewMatrix, Matrix.Identity);
            var dir = Vector3.Normalize(far - near);
            for (float t = 0f; t < 250f; t += 0.1f)
            {
                var p = near + dir * t;
                int x = (int)MathF.Round(p.X / Voxel.SIZE), y = (int)MathF.Round(p.Y / Voxel.SIZE), z = (int)MathF.Round(p.Z / Voxel.SIZE);
                if (x < 0 || y < 0 || z < 0 || x >= world.X_SIZE || y >= world.Y_SIZE || z >= world.Z_SIZE) continue;
                var v = world.GetVoxel(x, y, z);
                if (v.Active && v.Material != seeThrough) { hit = p; return true; }
            }
            hit = Vector3.Zero; return false;
        }

        /// <summary>The point on the ground a right stick aims at: further the further it is pushed.</summary>
        public static Vector3 Stick(Vector3 from, Vector2 stick, ICharacterTerrain terrain)
        {
            float push = stick.Length(), reach = MathHelper.Lerp(StickNear, StickFar, MathHelper.Clamp((push - HeroControls.StickDeadzone) / (1f - HeroControls.StickDeadzone), 0f, 1f));
            float x = from.X + stick.X / push * reach, z = from.Z + stick.Y / push * reach;
            return new Vector3(x, terrain.HeightAt(x, z), z);
        }
    }
}
