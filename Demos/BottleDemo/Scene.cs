using System;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Characters;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BottleDemo
{
    /// <summary>
    /// Beat 9 as cues: the enemy comes up the plaza and rushes; the hero runs, takes the bottle off the planter, throws it and takes the dazed enemy as a
    /// shield; an archer is heard and steps into view; the hero swings the captive round to face them; an arrow from nowhere lands at their feet and the archer steps out with the next, which kills the
    /// captive; the hero shoves the body
    /// away and ducks into a store. Only the decisions are here; the grab, the flights, the glass, the stagger and the fall are the simulation's. Steps are 1/60 s.
    /// </summary>
    sealed class Scene
    {
        public readonly Timeline Cues = new Timeline();
        public readonly ScriptedIntent Hero = new ScriptedIntent();
        public readonly ScriptedIntent Enemy = new ScriptedIntent();
        public readonly ScriptedIntent Archer = new ScriptedIntent();

        public static readonly Vector3 HeroStart = new Vector3(23.15f, 0f, 14f);
        public static readonly Vector3 EnemyStart = new Vector3(24f, 0f, 41f);
        /// <summary>The archer waits behind the broken pillar, and shoots from beside it.</summary>
        public static readonly Vector3 ArcherHidden = new Vector3(15.4f, 0f, 49.2f);
        public static readonly Vector3 ArcherSpot = new Vector3(18.6f, 0f, 48.8f);

        /// <summary>Where the hero turns the captive to face, while there is somewhere.</summary>
        public Vector3? Face;
        /// <summary>Set by cues and taken by the game: an arrow from out of sight into the ground; the archer draws and holds; the archer lets go; a sound.</summary>
        public bool Ambush, Draw, Loose;
        public string Sound;

        enum Subject { Hero, Enemy, Archer }
        const int RunAt = 765;

        // Over the hero's left shoulder (+X is their left, facing north), closing in as they run.
        static readonly OrbitShot Opening = OrbitShot.Move(1.8f, MathF.PI - 0.34f, MathF.PI - 0.28f, 0.2f, 0.15f, 7.5f, 5.6f, new Vector3(0.55f, 2.3f, 2.2f));

        OrbitShot _shot;
        int _cutAt;
        Subject _on;
        bool _following;
        int _followStep;
        readonly ShoulderCamera _shoulder = new ShoulderCamera();

        public Scene()
        {
            const float South = MathF.PI, East = MathF.PI / 2f, West = MathF.PI * 1.5f;
            // Over the left shoulder, up to the grab.
            Cut(0, Subject.Hero, Opening);
            // From the side, low: the bottle taken off the planter without stopping.
            Cut(112, Subject.Hero, OrbitShot.Move(0.8f, West - 0.35f, West + 0.1f, 0.2f, 0.16f, 6.5f, 6f, new Vector3(0f, 1.9f, 0.6f)));
            // Over the shoulder for the throw.
            Cut(170, Subject.Hero, OrbitShot.Move(0.6f, South - 0.3f, South - 0.22f, 0.16f, 0.14f, 6f, 5.4f, new Vector3(0.2f, 2.4f, 2f)));
            // The blow, side on, the glass flying.
            Cut(196, Subject.Enemy, OrbitShot.Move(1.2f, East + 0.35f, East, 0.12f, 0.1f, 6.5f, 5.6f, new Vector3(0f, 2.2f, 0f)));
            // The capture, then held: over the left shoulder again, the pistol in view.
            Cut(262, Subject.Hero, OrbitShot.Move(2.8f, South - 1.25f, South - 0.4f, 0.24f, 0.18f, 5.6f, 5f, new Vector3(0.1f, 2.4f, 0.4f)));
            // From their left, feet in view: something snaps, and an arrow out of nowhere goes into the ground in front of them.
            Cut(405, Subject.Hero, OrbitShot.Hold(South - 1.35f, 0.2f, 6.4f, new Vector3(-0.3f, 1.6f, 0.6f)));
            // Only then the camera swivels, up past the left shoulder, to the archer stepping out with the bow already drawn.
            Cut(480, Subject.Hero, OrbitShot.Move(1.5f, South - 1.35f, South - 0.62f, 0.2f, 0.1f, 6.4f, 5.8f, new Vector3(-0.3f, 1.6f, 0.6f)));
            // The archer, holding the draw.
            Cut(572, Subject.Archer, OrbitShot.Move(0.8f, South - 0.55f, South - 0.45f, 0.05f, 0.04f, 5.4f, 5f, new Vector3(0f, 2f, 0f)));
            // The arrow arriving, from the side and in front.
            Cut(624, Subject.Enemy, OrbitShot.Move(1.4f, 0.95f, 0.75f, 0.1f, 0.14f, 5.4f, 5f, new Vector3(0f, 2f, 0f)));
            // Dead weight, over the shoulder.
            Cut(704, Subject.Hero, OrbitShot.Move(0.8f, South - 1.1f, South - 0.9f, 0.22f, 0.2f, 5.6f, 5.2f, new Vector3(0.1f, 2.2f, 0.4f)));
            // The run: over the shoulder, as in play, and in through the door after them.
            Cues.At(RunAt, () => _following = true);

            Cues.At(40, () => Enemy.WalkTo(23.8f, 28f))
                .At(0, () => Hero.WalkTo(23.15f, 34f, true))
                .At(118, () => Hero.PressInteract())
                .At(150, () => Enemy.WalkTo(23.8f, 28f, true))       // the rush
                .At(176, () => Hero.PressThrow())
                .At(214, () => Hero.Stop())
                .At(228, () => Hero.WalkTo(23.7f, 33.8f, true))
                .At(272, () => { Hero.Stop(); Hero.PressInteract(); })
                // Held, they struggle; the hero eases back, watching off to the left.
                .At(318, () => { Face = new Vector3(33f, 0f, 38f); Hero.WalkTo(23.7f, 32.4f); })
                // A snap, and an arrow into the ground at the captive's feet before anyone is seen.
                .At(415, () => Sound = "snap")
                .At(436, () => Ambush = true)
                .At(444, () => Draw = true)
                // The hero swings them round as the archer steps out.
                .At(482, () => { Face = ArcherSpot; Hero.WalkTo(23.9f, 31.8f); Archer.WalkTo(ArcherSpot.X, ArcherSpot.Z); })
                // The arrow that is meant.
                .At(622, () => Loose = true)
                // The shove, and away into the store.
                .At(739, () => { Face = null; Hero.PressDrop(); })
                .At(RunAt, () => Hero.WalkTo(27.5f, 28f, true))
                .At(823, () => Hero.WalkTo(31.5f, 25.5f, true))
                .At(877, () => Hero.WalkTo(34.5f, 25.5f, true))
                .At(938, () => Hero.WalkTo(44f, 25.5f, true));
            Cues.Length = 1170;
            Restart();
        }

        void Cut(int step, Subject on, OrbitShot shot) => Cues.At(step, () => { _shot = shot; _cutAt = step; _on = on; });

        public void Restart()
        {
            Cues.Restart(); Hero.Reset(); Enemy.Reset(); Archer.Reset();
            Face = null; Ambush = Draw = Loose = false; Sound = null; _following = false; _followStep = -1; _shoulder.Reset();
            // The first shot, so the scene can be shown waiting on it.
            _cutAt = 0; _on = Subject.Hero;
            _shot = Opening;
        }

        /// <summary>Points the camera: the current shot at the time the cues have reached, or over the hero's shoulder once it follows them.</summary>
        public void Aim(DemoCamera camera, Vector3 hero, float heroYaw, Vector3 enemy, Vector3 archer, VoxelWorld world)
        {
            camera.MinDistance = _following ? 0.3f : 5f;
            if (_following) { Follow(camera, hero, heroYaw, world); return; }
            var subject = _on == Subject.Hero ? hero : _on == Subject.Enemy ? enemy : archer;
            _shot.At(Math.Max(0, Cues.Step - _cutAt) / 60f, subject, out camera.Yaw, out camera.Pitch, out camera.Distance, out var target);
            camera.Target = target;
        }

        void Follow(DemoCamera camera, Vector3 hero, float heroYaw, VoxelWorld world)
        {
            float seconds = _followStep < 0 ? 0f : (Cues.Step - _followStep) / 60f;
            _followStep = Cues.Step;
            _shoulder.Update(seconds, hero, heroYaw, world);
            var back = _shoulder.Eye - _shoulder.LookAt;
            camera.Target = _shoulder.LookAt;
            camera.Distance = back.Length();
            camera.Yaw = MathF.Atan2(back.X, back.Z);
            camera.Pitch = MathF.Asin(back.Y / camera.Distance);
        }
    }
}
