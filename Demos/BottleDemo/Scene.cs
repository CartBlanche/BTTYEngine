using System;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Characters;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BottleDemo
{
    /// <summary>
    /// Beat 9 up to the arrow, as cues: the enemy comes up the plaza and rushes, the hero runs, takes the bottle off the planter, throws it and walks up
    /// to the dazed enemy and takes them as a shield. Only the decisions are here; the grab, the flight, the glass and the stagger are the simulation's. Steps are 1/60 s.
    /// </summary>
    sealed class Scene
    {
        public readonly Timeline Cues = new Timeline();
        public readonly ScriptedIntent Hero = new ScriptedIntent();
        public readonly ScriptedIntent Enemy = new ScriptedIntent();

        public static readonly Vector3 HeroStart = new Vector3(23.15f, 0f, 14f);
        public static readonly Vector3 EnemyStart = new Vector3(24f, 0f, 41f);

        // Over the hero's left shoulder (+X is their left, facing north), closing in as they run.
        static readonly OrbitShot Opening = OrbitShot.Move(1.8f, MathF.PI - 0.34f, MathF.PI - 0.28f, 0.2f, 0.15f, 7.5f, 5.6f, new Vector3(0.55f, 2.3f, 2.2f));

        OrbitShot _shot;
        int _cutAt;
        bool _onEnemy;

        public Scene()
        {
            const float South = MathF.PI, East = MathF.PI / 2f, West = MathF.PI * 1.5f;
            // Over the left shoulder, up to the grab.
            Cut(0, false, Opening);
            // From the side, low: the bottle taken off the planter without stopping.
            Cut(112, false, OrbitShot.Move(0.8f, West - 0.35f, West + 0.1f, 0.2f, 0.16f, 6.5f, 6f, new Vector3(0f, 1.9f, 0.6f)));
            // Over the shoulder for the throw.
            Cut(170, false, OrbitShot.Move(0.6f, South - 0.3f, South - 0.22f, 0.16f, 0.14f, 6f, 5.4f, new Vector3(0.2f, 2.4f, 2f)));
            // The blow, side on, the glass flying.
            Cut(196, true, OrbitShot.Move(1.2f, East + 0.35f, East, 0.12f, 0.1f, 6.5f, 5.6f, new Vector3(0f, 2.2f, 0f)));
            // The capture, then held: over the left shoulder again, the pistol in view.
            Cut(262, false, OrbitShot.Move(3.5f, South - 1.25f, South - 0.8f, 0.24f, 0.18f, 5.6f, 4.8f, new Vector3(0.1f, 2.4f, 0.4f)));

            Cues.At(40, () => Enemy.WalkTo(23.8f, 28f))
                .At(0, () => Hero.WalkTo(23.15f, 34f, true))
                .At(118, () => Hero.PressInteract())
                .At(150, () => Enemy.WalkTo(23.8f, 28f, true))       // the rush
                .At(176, () => Hero.PressThrow())
                .At(214, () => Hero.Stop())
                .At(228, () => Hero.WalkTo(23.7f, 33.8f, true))
                .At(272, () => { Hero.Stop(); Hero.PressInteract(); });
            Cues.Length = 480;
            Restart();
        }

        void Cut(int step, bool onEnemy, OrbitShot shot) => Cues.At(step, () => { _shot = shot; _cutAt = step; _onEnemy = onEnemy; });

        public void Restart()
        {
            Cues.Restart(); Hero.Reset(); Enemy.Reset();
            // The first shot, so the scene can be shown waiting on it.
            _cutAt = 0; _onEnemy = false;
            _shot = Opening;
        }

        /// <summary>Points the camera: the current shot at the time the cues have reached.</summary>
        public void Aim(DemoCamera camera, Vector3 hero, Vector3 enemy)
        {
            _shot.At(Math.Max(0, Cues.Step - _cutAt) / 60f, _onEnemy ? enemy : hero, out camera.Yaw, out camera.Pitch, out camera.Distance, out var target);
            camera.Target = target;
        }
    }
}
