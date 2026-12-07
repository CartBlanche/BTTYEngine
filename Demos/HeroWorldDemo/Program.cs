using System;
using System.Collections.Generic;
using System.IO;
using BTTYDemoHost;
using BTTYEngine;
using System.Linq;
using BTTYEngine.Animation;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Fluids;
using BTTYEngine.Sim;
using BTTYEngine.Osmosis;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace HeroWorldDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new HeroWorldDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// A hero in a small world: items and Osmosis, a stream, wetness, fire and grenades. A camera-relative walk over terrain with stairs (each foot is planted on whatever voxel it lands on, the
    /// body drops or rises to suit), a chair to sit in, and three items (pistol, rifle, torch stick) that are Osmosis packages: pick one up (F) and its
    /// capabilities, animation tags and grip sockets raise the arm(s) and put the hands on it; Space fires (rate from the package). One item in hand at a
    /// time: F beside another swaps, G drops. Later phases add a stream, wetness, fire and grenades; see EnginePlan_Master.md.
    /// </summary>
    sealed class HeroWorldDemoGame : DemoGame
    {
        const float Scale = 0.22f;            // rig units to world
        const float Speed = 2.4f;             // world units per second
        const float MaxStep = Voxel.SIZE * 1.05f;   // the tallest ledge the hero walks up: one voxel
        const int GroundTop = 4;                   // the ground is five voxels thick so a stream can be carved into it
        const int PlateauX = 30, PlateauZ0 = 22, PlateauZ1 = 42, PlateauTop = GroundTop + 3;   // voxel indices
        const int DryX0 = 13, DryX1 = 17, DryZ0 = 19, DryZ1 = 29;      // the dry grass patch (voxel indices), west of the campfire
        const int PoolSillZ = 42, PoolSillBed = 3;                   // the stream ends in a sill; the pool behind it (z 24 to 41) is hip-deep
        const int CampX = 20, CampZ = 24;                       // the campfire (voxel indices), on the grass between the start and the stairs
        const int StreamX = 8, StreamHalfWidth = 4;   // the stream runs north to south (along z) through the west side
        const int MapSize = 64;                                     // voxels along x and z (the world above)
        const float CrateRadius = 0.4f;
        const int WallZ = 53, WallHeight = 4, StoneWallX = 20, WoodWallX = 31, WallLength = 6;   // two walls to test blast cover, on the open ground at the south end (voxel indices)
        const int ChairX = 38, ChairZ = 32;                                         // seat centre voxel; the chair faces west (-X)

        sealed class Item
        {
            public string Id; public bool InBlast; public VoxelPart Part; public SourceInstance Source; public float HomeX, HomeZ; public bool Spent, Grenade, Flying; public float Pitch; public float Muzzle; public bool Gun; public float Mass = 1f;      // kilograms: the rigid body it becomes when thrown
            public Vector3? UseCells; public float UsePitch; public bool TwoHanded; public bool Chops; public bool Throwable = true; public float BallRadius = 0.14f; public int Ammo, MagSize; public float HomeHeading = 0.6f, Heading = 0.6f, RestLift = 0.07f; public Vector3? HoldCells;     // HoldCells: where it is carried, in the wearer's cells from the spine joint
            public PhysicsBody Rest; public Vector3 BoxCentre, BoxHalf;   // an item is a rigid body while it lies in the world
            public Dictionary<string, Vector3> Sockets;               // in cells, relative to the item's origin (the right hand's grip)
        }

        OsmosisRuntime _osmosis; OsmosisDb _db; CapabilityCooldowns _cooldowns;
        readonly HashSet<string> _flags = new HashSet<string>(StringComparer.Ordinal) { "grounded", "handsFree", "standing" };
        readonly List<Item> _items = new List<Item>();
        bool _reloading; double _reloadStart; float _reloadDuration;     // a reload takes the capability's cooldownSeconds
        // Picking up is a reach, not a teleport: walk up to the item, reach for it (the lean, the knee bend and the arm depend on how high it is), take it when the
        // hand arrives, then straighten up with it.
        enum PickPhase { None, Approach, Reach, Retract }
        // Putting something down is the pick-up in reverse: lean and crouch towards the ground with the item in the hands, let go at the bottom, straighten up.
        // Only a throw tumbles; a drop never spins.
        enum PlacePhase { None, Lower, Retract }
        PlacePhase _placePhase; float _placeT, _placeDuration;
        bool _placing => _placePhase != PlacePhase.None;
        PickPhase _pickPhase; Item _pickItem; float _pickT, _pickTimer, _reachW, _reachLean, _reachCrouch;
        bool _picking => _pickPhase >= PickPhase.Reach;
        float _chopTime = -1f;                          // seconds into the axe swing, negative when not swinging
        float _chopRaise, _chopDown;                    // the swing's pose weights
        Vector3? _chopAim; VoxelCutter _cutter; ChemistryImpactCoupler _strikes; BlastCoupler _blast;
        const float ChopRaiseEnd = 0.28f, ChopHitAt = 0.40f, ChopEnd = 0.65f, ChopEdgeSpeed = 7f;
        const int TreeX = 17, TreeZ = 37, TreeHeight = 10;         // a tree to chop (voxel indices): the leaves start above the hero's head
        int _trunkHeight; bool _burnTree;
        float _useBlend;                                // 0 to 1: the held item's use pose (the torch touching its flame to what is ahead)
        bool _footLock; float _curSpeed; Vector3 _rootVel; readonly TerrainGrade _grade = new TerrainGrade(); float _leanW = 1f;                                  // the stairs foot placement (S1): plant and lock, behind --foot-lock and the L key
        IGroundProbe _probe; readonly IContactSource _standing = new BothFeetPlanted();
        float _burden;                                  // 0 to 1, how far the hero has settled into carrying something heavy (the lean, the crouch)
        Vector3? _aimTarget, _aimScripted; float _aimPitch; ButtonState _prevLeft, _prevRight;
        Item _held; Matrix _heldWorld; bool _heldWorldValid; double _time;
        const float PickupReach = 1.3f;

        sealed class FireVisualSystem : ISimSystem
        {
            readonly HeroWorldDemoGame _g;
            public FireVisualSystem(HeroWorldDemoGame g) { _g = g; }
            public string Name => "fire-visual"; public int Divisor => 1;
            public void Step(in SimStep step) => _g._fire.Update(step.Dt * 1000.0, _g.Particles);
        }

        FireManager _fire; FireVisualAdapter _adapter; VoxelTint _tint;
        FireEmitter _campEmitter, _torchEmitter;
        static Vector3 CampPos => new Vector3(CampX * Voxel.SIZE, (GroundTop + 1) * Voxel.SIZE + Voxel.HALF_SIZE, CampZ * Voxel.SIZE);
        bool _torchLit; float _torchFuel; double _nextIgnite; const float TorchBurnSeconds = 90f;
        sealed class Crate { public ChemistryBody Body; public PhysicsBody Phys; }
        DefinitionDb _defs; FluidSim _fluid; FluidMesh _mesh; ChemistrySim _chem;
        readonly List<Crate> _crates = new List<Crate>();
        // Rigid bodies (crates, thrown items, grenades, scraps, the hero's capsule) live in the BEPU adapter; the demo keeps game state around them.
        VoxelPhysics _phys; PhysicsBody _heroPhys; Vector3 _heroPhysPrev; float _pushScale = 1f; Vector2 _pushDir;
        const float AdultPushStrength = 600f, ChildPushStrength = 250f;       // kilograms the character can push at a fifth of walk speed (first guess)
        const float AdultChestStrength = 70f, ChildChestStrength = 30f;       // the iron chest drags on its flat base, so it is far harder to shove than its mass says
        const float HeroRadius = 0.35f, HeroHeight = 2.9f;
        int _frame;
        float _waterDepth;                                           // water at the hero's feet, world units
        // Wetness: per rig part, 0 (dry) to 1 (soaked). A part gets wet while any sample point on it is under the water surface and dries slowly.
        // A part is drawn darker and bluer as it gets wetter, and wet parts drip. Game side for now; see the plan for promoting it into the engine.
        // Surface grip: each footfall is checked against the grip under it; the engine reports a slip, the game decides what it means (here only a message).
        ChemistryBody _heroBody; FireEmitter _heroFire; readonly PatDown _pat = new PatDown(); readonly AirField _air = new AirField(); HeatSystem _heat; PointHeat _campHeat, _torchHeat; readonly RunPosture _run = new RunPosture(); readonly SlipMonitor _slip = new SlipMonitor(); readonly FootfallDetector _footfalls = new FootfallDetector(); IGripProbe _grip; float _prevYaw, _turnRate;
        float[] _wet => Me.Wet; float _dt = 1f / 60f; SimRng _rng = SimRng.ForStream(5, "drips");      // not readonly: it is a struct, and a readonly one would repeat the same number
        const float DryTime = 30f;                                   // seconds for a soaked part to dry completely
        float AverageWet() { float t = 0; foreach (var w in _wet) t += w; return t / _wet.Length; }

        // One body: its rig, animation layers, Osmosis bridge, leg IK, pose buffers and wetness. The adult and the child are two of these; C swaps
        // which one is drawn and driven (the same packages, clips and bindings fit both, as in the Armed demo).
        sealed class Actor
        {
            public Skeleton Rig; public Animator Anim; public AnimLayer Idle, Walk, Sit, RestHands; public OsmosisAnimationBridge Bridge;
            public TwoBoneIk LegL, LegR; public Matrix[] Joints, Parts, Scratch; public Pose Pose; public float AnkleRest;   // ankle height above the sole, rig units
            public int Spine; public Vector3 ShoulderRCells; public float ArmCells; public float[] Wet;
            public TwoBoneIk ArmR, ArmL; public float ShoulderH, ArmLen;      // reach: the arms' IK chains, the shoulder's height above the root and an arm's length, in world units
            public IFootSolver FootSolver; public ClipContacts WalkContacts; public AnimationClip WalkClip; public ApproachPacer Pacer = new ApproachPacer(); public LandingPredictor Predictor;      // the stairs foot placement (stepping, S2)
            public AnimLayer Reload; public OneShotSource ReloadSource; public float ThighLen, PelvisDrop;      // thigh length, and how far the pelvis part's underside is below the hip joint, both in world units at the hero's scale
        }
        readonly RigBatcher _batcher = new RigBatcher();
        readonly List<Actor> _actors = new List<Actor>();
        int _who;                                   // 0 adult, 1 child
        Actor Me => _actors[_who];
        Skeleton _rig => Me.Rig;
        Animator _anim => Me.Anim;
        AnimLayer _idle => Me.Idle;
        AnimLayer _walk => Me.Walk;
        AnimLayer _sit => Me.Sit;
        AnimLayer _restHands => Me.RestHands;
        OsmosisAnimationBridge _bridge => Me.Bridge;
        TwoBoneIk _legL => Me.LegL;
        TwoBoneIk _legR => Me.LegR;
        Matrix[] _joints => Me.Joints;
        Matrix[] _parts => Me.Parts;
        Matrix[] _scratch => Me.Scratch;
        Pose _pose => Me.Pose;
        float _ankleRest => Me.AnkleRest;
        int _spine => Me.Spine;
        Vector3 _shoulderRCells => Me.ShoulderRCells;
        float _armCells => Me.ArmCells;

        Vector3 _pos; float _yaw = -MathF.PI / 2 + 0.6f, _lastGround;
        bool _moving;
        // Sitting is a sequence, not a switch: walk to a spot in front of the seat, turn round, lower onto it (the sit pose blends in with the lowering and the
        // hips travel back and down while the feet stay put), sit; standing up runs the lowering backwards.
        enum SitPhase { None, Approach, Turn, Lower, Seated, Raise }
        SitPhase _sitPhase; float _sitS, _sitTimer;                 // _sitS: 0 standing at the spot, 1 seated
        bool _sitting => _sitPhase >= SitPhase.Turn;                // committed: no free movement
        static float Ease(float s) => s * s * (3f - 2f * s);
        // Where the feet end up when seated (one thigh length in front of the hips), so they hardly slide as the hips lower.
        Vector3 StandPoint => new Vector3(SeatPos.X - Me.ThighLen, PlateauSurface, ChairZ * Voxel.SIZE);
        readonly HashSet<(int, int)> _blocked = new HashSet<(int, int)>();
        KeyboardState _prev;
        string _message = ""; int _messageTicks;
        int _ballAt = -1;
        float _stopX = float.NaN; int _exitAt = -1; float[] _camArgs; float _faceYaw = float.NaN; bool _trace; int[] _pressFAt = new int[0]; int _startAmmo = -1, _reloadAt = -1, _throwItemAt = -1, _throwAt = -1, _dropAt = -1, _resetAt = -1, _warmup = 1800; bool _aimPending, _startChild, _camFixed, _wade, _waterReport, _startWet, _startLit; Vector2 _walkDir; float _atX = float.NaN, _atZ; bool _startSeated, _auto, _autoFire; string _startHold; bool _wetStairs, _soapStairs, _runFlag; int _scrapsAt = -1, _wallBlastAt = -1; float _speedMul = 1f;

        protected override string Title => "BTTYEngine Hero World Demo";
        protected override Color ClearColor => new Color(150, 195, 235);
        protected override VoxelWorld CreateWorld() => new VoxelWorld(4, 2, 4);     // 64 x 32 x 64 voxels
        public HeroWorldDemoGame(string[] args) : base(args) { }

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--sit") { _startSeated = true; return true; }              // start in the chair (for screenshots)
            if (arg == "--water-report") { _waterReport = true; return true; }     // print water levels along the stream after the warm-up
            if (arg == "--at") { var c = next().Split(','); _atX = float.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture); _atZ = float.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture); return true; }   // start position x,z (world units)
            if (arg == "--walk") { var c = next().Split(','); _walkDir = new Vector2(float.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture)); return true; }   // keep walking in this world direction (for screenshots)
            if (arg == "--drop-at") { _dropAt = int.Parse(next()); return true; }   // drop the held item at this frame (for screenshots)
            if (arg == "--reset-at") { _resetAt = int.Parse(next()); return true; }   // reset the world at this frame (for screenshots)
            if (arg == "--warmup") { _warmup = int.Parse(next()); return true; }     // warm-up ticks (default 1200)
            if (arg == "--throw-item-at") { _throwItemAt = int.Parse(next()); return true; }   // throw the held item (not a grenade) at this frame (for screenshots)
            if (arg == "--throw-at") { _throwAt = int.Parse(next()); return true; }   // throw the held grenade at this frame (for screenshots)
            if (arg == "--face") { _faceYaw = float.Parse(next(), System.Globalization.CultureInfo.InvariantCulture); return true; }   // start facing this yaw (radians)
            if (arg == "--exit-at") { _exitAt = int.Parse(next()); return true; }       // quit cleanly at this frame (for scripted runs, so nothing has to be killed)
            if (arg == "--trace") { _trace = true; return true; }                // print the hero's position every 10 frames
            if (arg == "--lit") { _startLit = true; return true; }                // start with the torch lit
            if (arg == "--wet-stairs") { _wetStairs = true; return true; }         // keep the stairs wet (water lowers their grip; a fast footfall on them slips)
            if (arg == "--speed") { _speedMul = float.Parse(next(), System.Globalization.CultureInfo.InvariantCulture); return true; }   // walking speed multiplier (a test aid: there is no run yet)
            if (arg == "--balls-at") { _ballAt = int.Parse(next()); return true; }               // drop the bouncy balls at this frame (the Y key, for tests)
            if (arg == "--wall-blast") { _wallBlastAt = int.Parse(next()); return true; }   // set off the test blast by the nearest wall at this frame (the K key, for tests)
            if (arg == "--scraps") { _scrapsAt = int.Parse(next()); return true; }   // drop paper scraps over the campfire at this frame (the P key, for tests)
            if (arg == "--run") { _runFlag = true; return true; }                 // run all the time (Shift runs)
            if (arg == "--soap-stairs") { _soapStairs = true; return true; }       // keep the stairs soapy (grip lower still)
            if (arg == "--wet") { _startWet = true; return true; }                // start soaked (to watch the drying)
            if (arg == "--wade") { _wade = true; return true; }                    // start on the east bank and walk west through the stream (for screenshots)
            if (arg == "--child") { _startChild = true; return true; }              // start as the child
            if (arg == "--aim") { var c = next().Split(','); _aimScripted = new Vector3(float.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture), 0f, float.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture)); _aimPending = true; return true; }   // aim at this ground point x,z (for screenshots)
            if (arg == "--ammo") { _startAmmo = int.Parse(next()); return true; }      // rounds in the magazine at the start (for screenshots)
            if (arg == "--reload-at") { _reloadAt = int.Parse(next()); return true; }   // press reload at this frame (for screenshots)
            if (arg == "--press-f-at") { _pressFAt = Array.ConvertAll(next().Split(','), int.Parse); return true; }   // press F at these frames, e.g. 20,200 (for screenshots)
            if (arg == "--foot-lock") { _footLock = true; return true; }           // start with the experimental stepping foot placement (the stairs work); L toggles it
            if (arg == "--no-foot-lock") { _footLock = false; return true; }       // the default: the old sink-only feet
            if (arg == "--hold") { _startHold = next(); return true; }             // pistol1, rifle1 or stick1, picked up at the start
            if (arg == "--cam") { var c = next().Split(','); _camArgs = Array.ConvertAll(c, v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)); return true; }   // yaw,pitch,distance,x,z[,y]
            if (arg == "--burn-tree") { _burnTree = true; return true; }           // set the tree alight at the start
            if (arg == "--fire") { _autoFire = true; return true; }                // keep firing (for screenshots)
            if (arg == "--stop-x") { _stopX = float.Parse(next(), System.Globalization.CultureInfo.InvariantCulture); return true; }     // with --auto: stop walking once x passes this (world units)
            if (arg == "--auto") { _auto = true; return true; }                    // walk east towards the stairs and up them (for screenshots)
            return false;
        }

        Actor BuildActor(Skeleton rig, string defs)
        {
            var clips = ClipDb.LoadFromFiles(rig, Path.Combine(defs, "clips", "humanoid.clips.json"));
            if (!clips.Ok) throw new InvalidDataException("Clips are invalid:\n" + string.Join("\n", clips.Diagnostics));
            clips.Value.TryClip("idle", out var idle); clips.Value.TryClip("walk", out var walk); clips.Value.TryClip("sit", out var sit); clips.Value.TryClip("rest_hands", out var rest);
            var a = new Actor { Rig = rig, Anim = new Animator(rig) };
            a.Idle = a.Anim.Add(new AnimLayer("idle", new ClipSource(idle), LayerMode.Override, null, true) { BlendSeconds = 0.25f });
            a.Walk = a.Anim.Add(new AnimLayer("walk", new ClipSource(walk), LayerMode.Override, null, false) { BlendSeconds = 0.25f, DrivesPhase = true });
            // Posture and held items are separate layers. Sit is the legs only (a masked override, so the idle upper body keeps going underneath);
            // rest_hands puts the hands on the thighs; the Osmosis bridge adds item poses above both, so a held item wins the arms it needs.
            a.Sit = a.Anim.Add(new AnimLayer("sit", new ClipSource(sit), LayerMode.Override, BoneMask.Subtree(rig, "hipL", "hipR"), false) { BlendSeconds = 0.35f });
            a.RestHands = a.Anim.Add(new AnimLayer("rest_hands", new ClipSource(rest), LayerMode.Override, BoneMask.Subtree(rig, "shoulderL", "shoulderR"), false) { BlendSeconds = 0.35f });
            clips.Value.TryClip("reload", out var reloadClip);
            a.ReloadSource = new OneShotSource(reloadClip);
            a.Reload = a.Anim.Add(new AnimLayer("reload", a.ReloadSource, LayerMode.Override, BoneMask.Subtree(rig, "shoulderL"), false) { BlendSeconds = 0.18f });
            a.Anim.Add(new AnimLayer("breathing", new BreathingModifier(rig), LayerMode.Additive, null, true) { BlendSeconds = 0.25f });
            var binds = BindingDb.LoadFromFiles(rig, clips.Value, Path.Combine(defs, "clips", "humanoid.bindings.json"));
            if (!binds.Ok) throw new InvalidDataException("Bindings are invalid:\n" + string.Join("\n", binds.Diagnostics));
            a.Bridge = new OsmosisAnimationBridge(a.Anim, binds.Value);     // adds its layers above the base motion
            int sh = rig.IndexOf("shoulderR"); a.Spine = rig.IndexOf("spine");
            a.ShoulderRCells = rig.Joints[sh].Offset / Voxel.SIZE;
            a.ArmCells = (Math.Abs(rig.Joints[rig.IndexOf("elbowR")].Offset.Y) + Math.Abs(rig.Joints[rig.IndexOf("handR")].Offset.Y)) / Voxel.SIZE;
            a.LegL = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL"); a.LegR = new TwoBoneIk(rig, "hipR", "kneeR", "ankleR");
            a.WalkContacts = ClipContacts.Analyse(rig, walk, Scale); a.WalkClip = walk; a.Predictor = new LandingPredictor(rig, walk, a.WalkContacts); a.FootSolver = new FootStepSolver(rig) { ApproachAdjust = true };
            a.Wet = new float[rig.Parts.Count];
            a.ThighLen = Math.Abs(rig.Joints[rig.IndexOf("kneeL")].Offset.Y) * Scale;
            a.PelvisDrop = (rig.Parts[rig.Joints[rig.IndexOf("hips")].Part].Pivot.Y + 0.5f) * Voxel.SIZE * Scale;
            a.Joints = new Matrix[rig.JointCount]; a.Parts = new Matrix[rig.Parts.Count]; a.Scratch = new Matrix[rig.JointCount]; a.Pose = rig.NewPose();
            rig.EvaluateJoints(rig.NewPose(), Matrix.Identity, a.Scratch);
            a.AnkleRest = a.Scratch[rig.IndexOf("ankleL")].Translation.Y;
            a.ArmR = new TwoBoneIk(rig, "shoulderR", "elbowR", "handR"); a.ArmL = new TwoBoneIk(rig, "shoulderL", "elbowL", "handL");
            a.ShoulderH = a.Scratch[rig.IndexOf("shoulderR")].Translation.Y * Scale; a.ArmLen = a.ArmCells * Voxel.SIZE * Scale;
            return a;
        }

        // The voxel world as a ground probe: the top of the highest voxel in the column that is not above the search window.
        sealed class VoxelProbe : IGroundProbe
        {
            readonly HeroWorldDemoGame _g; public VoxelProbe(HeroWorldDemoGame g) { _g = g; }
            public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit)
            {
                int ix = (int)MathF.Round(x / Voxel.SIZE), iz = (int)MathF.Round(z / Voxel.SIZE);
                int y0 = Math.Min(_g.World.Y_SIZE - 1, (int)MathF.Floor(topY / Voxel.SIZE) + 1);
                for (int y = y0; y >= 0; y--)
                    if (_g.World.GetVoxel(ix, y, iz).Active)
                    {
                        float h = y * Voxel.SIZE + Voxel.HALF_SIZE;
                        if (h > topY) continue;
                        hit = new GroundHit(h, Vector3.UnitY); return h >= bottomY;
                    }
                hit = default; return false;
            }
        }

        // A pose source that plays a clip once, from a time the game sets (the reload layer is driven by the reload's progress, not by a clock of its own).
        sealed class OneShotSource : IPoseSource
        {
            readonly AnimationClip _clip; public float T;
            public OneShotSource(AnimationClip clip) { _clip = clip; }
            public float Duration => _clip.Duration;
            public void Evaluate(float time, float phase, Pose pose) => _clip.Sample(Math.Clamp(T, 0f, _clip.Duration), pose);
            public float CycleSeconds => 0f;
        }

        // ---------------------------------------------------------------- scene

        void LoadDefinitions()
        {
            string defs = Path.Combine(AppContext.BaseDirectory, "Defs");
            var loaded = DefinitionDb.LoadFromFiles(Directory.GetFiles(defs, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray());
            var diags = new List<Diagnostic>(loaded.Diagnostics);
            if (loaded.Value != null) diags.AddRange(ChemistryRules.Validate(loaded.Value));
            if (loaded.Value == null || diags.Any(d => d.Severity == Severity.Error))
                throw new InvalidDataException("Definitions are invalid:\n" + string.Join("\n", diags));
            _defs = loaded.Value;
        }

        // Bed height (voxel index of the topmost solid voxel) of the stream at a column: a V-shaped channel, one voxel higher in the north half so the
        // water steps down halfway along and keeps flowing.
        static int StreamBed(int x, int z)
        {
            int d = Math.Abs(x - StreamX);
            if (d > StreamHalfWidth) return GroundTop;
            int bed = Math.Min(GroundTop, Math.Max(0, d - 1));
            if (z >= PoolSillZ) return Math.Max(bed, PoolSillBed);                  // a sill at the south end dams the water into a deep pool above it
            return z < 24 ? Math.Min(GroundTop, bed + 1) : bed;
        }

        void StartStream()
        {
            _fluid.ClearSources(); _fluid.ClearDrains();
            _fluid.AddSource(StreamX, StreamBed(StreamX, 2) + 1, 2, 80);
            for (int dx = -StreamHalfWidth + 1; dx <= StreamHalfWidth - 1; dx++)                 // drains across the whole channel at the south end, so it never floods
                for (int z = MapSize - 3; z < MapSize; z++) _fluid.AddDrain(StreamX + dx, StreamBed(StreamX + dx, z) + 1, z);
            // The pool behind the sill starts full (it would take minutes to fill from the source), up to the sill's height.
            for (int z = 24; z < PoolSillZ; z++)
                for (int x = StreamX - 3; x <= StreamX + 3; x++)
                    for (int y = StreamBed(x, z) + 1; y <= PoolSillBed; y++) _fluid.AddWater(x, y, z, FluidSim.MaxLevel);
            _defs.TryMaterial("wood", out var wood);
            foreach (var (vx, vz) in new[] { (7, 8), (9, 14), (8, 20) })
            {
                var pos = new Vector3(vx * Voxel.SIZE, (StreamBed(vx, vz) + 2) * Voxel.SIZE, vz * Voxel.SIZE);
                var body = new ChemistryBody(pos, CrateRadius, wood.Id);
                _chem.AddBody(body);
                var phys = _phys.Create(BodySpec.Box(new Vector3(CrateRadius), pos) with { Material = wood.Id, Density = 600f, Chemistry = body, Owner = body });
                _crates.Add(new Crate { Body = body, Phys = phys });
            }
        }

        protected override void InitializeDemo()
        {
            string defs = Path.Combine(AppContext.BaseDirectory, "Defs");
            var rigs = RigDb.LoadFromFiles(Path.Combine(defs, "rigs", "humanoid.json"), Path.Combine(defs, "rigs", "child.json"));
            if (!rigs.Ok) throw new InvalidDataException("Rigs are invalid:\n" + string.Join("\n", rigs.Diagnostics));
            foreach (var id in new[] { "humanoid", "child" }) { rigs.Value.TryRig(id, out var rig); _actors.Add(BuildActor(rig, defs)); }
            _who = _startChild ? 1 : 0;
            var packs = OsmosisDb.LoadFromFiles(Path.Combine(defs, "osmosis", "packages.json"));
            if (!packs.Ok) throw new InvalidDataException("Osmosis packages are invalid:\n" + string.Join("\n", packs.Diagnostics));
            _db = packs.Value;
            // The stairs say how they want to be approached (entry marks, speed and lean): read from their package, applied to every body's solver and to the gradient sensor.
            if (_db.TryPackage("reaction.blast", out var blastPkg)) _stumble.Apply(blastPkg.Params);
            _groundHeight = HeightAt;
            var stairs = _db.TryPackage("environment.stairs.standard", out var stairsPkg) ? StairsSpec.From(stairsPkg.Params) : new StairsSpec();
            stairs.ApplyTo(_grade); stairs.ApplyTo(_slip.Model); foreach (var a in _actors) { stairs.ApplyTo((FootStepSolver)a.FootSolver); stairs.ApplyTo(a.Pacer); }
            _osmosis = new OsmosisRuntime(_db, Telemetry) { Flags = _flags };
            _osmosis.Contact = src => _held != null && src == _held.Source;       // items grant only while held
            Clock.Add(_osmosis);
            _cooldowns = new CapabilityCooldowns(_osmosis);
            _osmosis.AddSource("chair1", "environment.chair.basic", ChairX * Voxel.SIZE - 0.35f, (PlateauTop + 1) * Voxel.SIZE, ChairZ * Voxel.SIZE);

            World.AmbientColor = new Color(170, 170, 190); World.SunColor = new Color(220, 210, 185);
            LoadDefinitions();
            _probe = new VoxelProbe(this);
            BuildScene();
            BuildThroneProp();
            _fluid = new FluidSim(World, Telemetry);
            if (_defs.TryFluid("water", out var water)) _fluid.ApplyProfile(water);
            _fluid.FilmEvaporation = 1;       // a wide pool loses water from its partly full top layer; the default (4) would hold it well below the sill
            _mesh = new FluidMesh { ShallowColor = new Color(70, 170, 255, 190), DeepColor = new Color(10, 90, 230, 230) };
            _chem = new ChemistrySim(World, _defs, Telemetry) { Fluid = _fluid };
            _grip = new ChemistryGripProbe(World, _defs, _chem);
            _slip.Slipped += e => { Telemetry?.Count("slip.episodes"); Say($"SLIP! needed grip {e.Needed:0.00}, had {e.Grip:0.00} ({(e.Descending ? "going down" : "going up")} at {e.Speed:0.0})"); _messageTicks = 240; if (_trace) Console.WriteLine($"slip f{_frame} speed {e.Speed:0.00} needed {e.Needed:0.00} grip {e.Grip:0.00} down {e.Descending}"); };
            Clock.Add(_fluid);          // water first, then chemistry reads it
            Clock.Add(_chem);
            // Hot air: burning cells, the campfire and the lit torch heat the air above them; light bodies are carried up (the fire element's plume is data).
            if (_defs.TryElement("fire", out var fireEl)) _air.SetProfile(fireEl);
            _heat = new HeatSystem(_air, _chem); _heat.Add(new ChemistryHeat(_chem));
            _heat.Add(_campHeat = new PointHeat(CampPos + new Vector3(0f, 0.15f, 0f), 6f)); _heat.Add(_torchHeat = new PointHeat(Vector3.Zero, 2f) { Enabled = false });
            Clock.Add(_heat);
            _phys = new VoxelPhysics(World, _defs, null, Telemetry) { GripProbe = _grip, Fluid = _fluid, Air = _air };      // the engine floats, drags and blows the bodies
            _phys.Splashed += OnSplash;
            BuildThroneBodies();
            _blast = new BlastCoupler(World, _phys, _defs, _chem, _heat);
            _blast.DebrisThrown += OnBlastDebris;
            // What reached each body. The demo only traces it; a game would decide damage, sound or what shatters from this.
            _blast.Reached += h => { if (_trace) Console.WriteLine($"reached body {h.Body.Id} at {h.Distance:0.00} strength {h.Strength:0.0} speed {h.Velocity.Length():0.00} heat {h.Heat:0.0}"); };
            Clock.Add(_blast);
            Clock.Add(_phys);           // after water, chemistry and air: it reads what they settled this tick
            _strikes = new ChemistryImpactCoupler(_phys, _chem, _defs);
            _strikes.Struck += OnStrike;
            _cutter = new VoxelCutter(World, _defs);
            Clock.Add(_strikes);         // after the physics: it reads that step's impacts
            NewHeroBody();
            _chem.BodyBurningChanged += OnBodyBurning;
            _fire = new FireManager(Seed, setAsInstance: false); _adapter = new FireVisualAdapter(); _tint = new VoxelTint();
            _chem.BurningChanged += (x, y, z, on) => _tint.Burning(World, x, y, z, on);
            _chem.CoatingChanged += (x, y, z, wet, soaked) => _tint.Coating(World, x, y, z, wet, soaked);
            _chem.Steam += OnSteam;
            Clock.Add(new FireVisualSystem(this));
            _campEmitter = _fire.AddEmitter(3, 5, 3, CampPos);
            _campEmitter.CellWidth = _campEmitter.CellHeight = _campEmitter.LayerSpacing = 0.17f;
            _campEmitter.ParticleScale = 0.19f; _campEmitter.ParticleSpawnRate = 55f; _campEmitter.MaxParticlesPerFrame = 5;
            _campEmitter.LightRadius = 11f; _campEmitter.LightRadiusOverdrive = 6f; _campEmitter.LightIntensity = 0.7f; _campEmitter.LightIntensityOverdrive = 0.5f;
            _campEmitter.SourceStrength = 1f;
            StartStream();
            for (int i = 0; i < _warmup; i++) Clock.Advance(1.0 / 60.0);        // 20 s: let the stream fill and flow before the player arrives
            if (_waterReport)
                for (int z = 0; z < MapSize; z += 2)
                {
                    var sb = new System.Text.StringBuilder($"z{z,2} bed {StreamBed(StreamX, z)}:");
                    for (int dx = -5; dx <= 16; dx++) { int tot = 0; for (int y = 0; y < 10; y++) tot += _fluid.Level(StreamX + dx, y, z); sb.Append($" {tot * 100 / FluidSim.MaxLevel,4}"); }
                    Console.WriteLine(sb);
                }

            AddItem("pistol1", "weapon.pistol.basic", 11f, 18f, 0f, 5f, true, VoxelPart.Box("pistol", 1, 3, 5, new Color(70, 72, 80), new Vector3(0, 2, 0)),
                ("grip_r", new Vector3(0, 0, 0)), ("support_l", new Vector3(0, -0.5f, 1.5f)));
            AddItem("rifle1", "weapon.rifle.basic", 18f, 12f, 0f, 11f, true, VoxelPart.Box("rifle", 1, 2, 11, new Color(95, 78, 55), new Vector3(0, 1, 2)),
                ("grip_r", new Vector3(0, 0, 0)), ("foregrip_l", new Vector3(0, 0.5f, 4f)));
            // The stick lies flat and is held upright-ish: its far end (charred) is the end that will be lit in a later phase.
            AddItem("stick1", "tool.torch.stick", 8f, 12.5f, -0.95f, 0f, false, VoxelPart.Box("stick", 1, 1, 10, new Color(120, 82, 48), new Vector3(0, 0, 2),
                new[] { (0, 0, 9, new Color(45, 38, 34)), (0, 0, 8, new Color(70, 52, 38)) }),
                ("grip_r", new Vector3(0, 0, 0)));
            { var stick = _items[_items.Count - 1]; stick.HoldCells = new Vector3(3.5f, 2.5f, 6.5f); stick.Pitch = -0.38f; stick.UseCells = new Vector3(3f, -2.5f, 9f); stick.UsePitch = 1.2f; }     // carried forward at the waist, tip up a little; used, it dips to touch the ground ahead
            // The axe: a wooden handle along z, the steel head at the far end with its edge downwards, which leads when it is swung.
            var haft = new Color(132, 90, 50); var head = new Color(150, 156, 168); var edge = new Color(214, 220, 230);
            var axeVoxels = new List<(int, int, int, Color)>();
            for (int z = 0; z < 11; z++) axeVoxels.Add((0, 3, z, z >= 8 ? head : haft));
            for (int z = 8; z < 11; z++) for (int y = 0; y < 3; y++) axeVoxels.Add((0, y, z, y == 0 ? edge : head));
            AddItem("axe1", "tool.axe.basic", 10.4f, 15.6f, -0.5f, 0f, false, VoxelPart.FromVoxels("axe", 1, 4, 11, axeVoxels, new Vector3(0, 3, 2)),
                ("grip_r", new Vector3(0, 0, 0)));
            { var axe = _items[_items.Count - 1]; axe.Chops = true; axe.HoldCells = new Vector3(3.5f, 2.5f, 5.5f); axe.BallRadius = 0.2f; }
            var grenadePart = VoxelPart.Box("grenade", 3, 4, 3, new Color(70, 92, 58), new Vector3(1, 1, 1), new[] { (1, 3, 1, new Color(190, 190, 195)) });
            for (int g = 0; g < 3; g++)
            {
                AddItem("grenade" + (g + 1), "weapon.grenade.frag", 11.6f + 0.55f * g, 19.2f - 0.3f * g, 0f, 0f, false, grenadePart, ("grip_r", new Vector3(0, 0, 0)));
                _items[_items.Count - 1].Grenade = true;
            }
            // One more behind each wall: cover decides whether a blast on the near side sets it off.
            for (int g = 0; g < 2; g++)
            {
                int wallX = g == 0 ? StoneWallX : WoodWallX;
                AddItem("grenade" + (g + 4), "weapon.grenade.frag", (wallX + (WallLength - 1) * 0.5f) * Voxel.SIZE, (WallZ + 1.6f) * Voxel.SIZE, 0f, 0f, false, grenadePart, ("grip_r", new Vector3(0, 0, 0)));
                _items[_items.Count - 1].Grenade = true;
            }
            // A treasure chest: an iron-bound strongbox with a domed lid, gold corner studs and a lock. Metal, so it does not burn, and it sinks. It is
            // carried in both hands against the belly, slows the hero, arches the back, and cannot be thrown. Its front (the lock) faces away from the carrier.
            AddItem("chest1", "carry.chest.large", 10.2f, 19.4f, 0f, 0f, false, BuildChestPart(),
                ("grip_r", new Vector3(6.8f, -0.5f, -2f)), ("grip_l", new Vector3(-6.8f, -0.5f, -2f)));      // on the sides, towards the body, so the elbows bend
            { var chest = _items[_items.Count - 1]; chest.Throwable = false; chest.HomeHeading = chest.Heading = 0.6f + MathF.PI; chest.TwoHanded = true; chest.RestLift = 5.5f * PropCell + 0.02f; chest.HoldCells = new Vector3(0f, 1.5f, 8f); chest.Pitch = 0.30f; chest.BallRadius = 0.55f; }     // pitched forward to cancel the arched back
            foreach (var it in _items) if (it.Gun) { it.MagSize = it.Id == "rifle1" ? 24 : 8; it.Ammo = _startAmmo >= 0 ? Math.Min(_startAmmo, it.MagSize) : it.MagSize; }
            foreach (var d in _osmosis.Diagnostics) Telemetry.Event("error", d.ToString());
            _pos = new Vector3(9.5f, HeightAt(9.5f, 16f), 16f); _yaw = MathF.PI / 2;
            if (_wade) { _pos = new Vector3(7.2f, HeightAt(7.2f, 15f), 15f); _yaw = -MathF.PI / 2; } _lastGround = _pos.Y;
            if (!float.IsNaN(_atX)) { _pos = new Vector3(_atX, HeightAt(_atX, _atZ), _atZ); _lastGround = _pos.Y; }
            if (!float.IsNaN(_faceYaw)) _yaw = _faceYaw;
            if (_aimPending) _aimScripted = new Vector3(_aimScripted.Value.X, HeightAt(_aimScripted.Value.X, _aimScripted.Value.Z), _aimScripted.Value.Z);
            if (_startWet) Array.Fill(_wet, 1f);
            if (_startLit) { _torchLit = true; _torchFuel = TorchBurnSeconds; }
            if (_startHold != null) { var it = _items.FirstOrDefault(i => i.Id == _startHold); if (it != null) Take(it); }
            if (_startSeated) Sit();
            Camera.ZoomInKey = Keys.Z; Camera.ZoomOutKey = Keys.X;       // W and S walk here
            Camera.Target = _pos + new Vector3(0, 1.2f, 0); Camera.Distance = 15f; Camera.Yaw = -2.2f; Camera.Pitch = 0.6f;
            if (_camArgs != null) { Camera.Yaw = _camArgs[0]; Camera.Pitch = _camArgs[1]; Camera.Distance = _camArgs[2]; Camera.Target = new Vector3(_camArgs[3], _camArgs.Length > 5 ? _camArgs[5] : 1f, _camArgs[4]); _camFixed = true; }
        }

        static VoxelPart BuildChestPart()
        {
            var iron = new Color(86, 94, 108); var band = new Color(46, 50, 60); var gold = new Color(206, 168, 64); var rim = new Color(64, 70, 82);
            var voxels = new List<(int, int, int, Color)>();
            for (int x = 0; x < 13; x++) for (int z = 0; z < 10; z++)
                for (int y = 0; y <= 10; y++)
                {
                    if (y >= 7) { int k = y - 7; if (z < k || z > 9 - k) continue; }      // the lid is a dome: each row steps in one voxel from the front and the back
                    bool strap = x == 2 || x == 3 || x == 9 || x == 10;
                    Color c = iron;
                    int speck = (x * 7 + y * 13 + z * 5) % 11;
                    if (speck == 0) c = new Color(98, 106, 122); else if (speck == 5) c = new Color(76, 83, 96);
                    if (strap) c = band;
                    if (x == 0 || x == 12 || y == 0 || y == 7) c = rim;                   // the frame: the sides, the base and the line where the lid meets the body
                    voxels.Add((x, y, z, c));
                }
            // Gold: studs at the corners and on the straps, a lock plate with a keyhole on the front (the +z face).
            var gold3 = new HashSet<(int, int, int)>();
            foreach (int x in new[] { 0, 12 }) foreach (int z in new[] { 0, 9 }) foreach (int y in new[] { 1, 5 }) gold3.Add((x, y, z));
            foreach (int x in new[] { 2, 3, 9, 10 }) { gold3.Add((x, 2, 9)); gold3.Add((x, 5, 9)); gold3.Add((x, 2, 0)); gold3.Add((x, 5, 0)); }
            for (int x = 5; x <= 7; x++) for (int y = 4; y <= 8; y++) gold3.Add((x, y, 9));
            voxels = voxels.Select(v => gold3.Contains((v.Item1, v.Item2, v.Item3)) ? (v.Item1, v.Item2, v.Item3, gold) : v).ToList();
            voxels = voxels.Select(v => v.Item1 == 6 && v.Item2 == 6 && v.Item3 == 9 ? (v.Item1, v.Item2, v.Item3, new Color(30, 28, 24)) : v).ToList();     // the keyhole
            return VoxelPart.FromVoxels("chest", 13, 11, 10, voxels, new Vector3(6, 5, 4.5f));
        }

        // Kilograms. The torch stick is a wooden pole, the pistol and rifle are steel and wood, a frag grenade is under half a kilo, the chest is iron bound and full.
        static float ItemMass(string id) => id.StartsWith("grenade") ? 0.45f : id switch { "pistol1" => 1.1f, "rifle1" => 3.8f, "stick1" => 0.9f, "axe1" => 1.8f, "chest1" => 60f, _ => 1f };

        void AddItem(string id, string package, float x, float z, float pitch, float muzzle, bool gun, VoxelPart part, params (string, Vector3)[] sockets)
        {
            var src = _osmosis.AddSource(id, package, x, HeightAt(x, z) + 0.1f, z);
            _items.Add(new Item { HomeX = x, HomeZ = z, Id = id, Part = part, Source = src, Pitch = pitch, Muzzle = muzzle, Gun = gun, Mass = ItemMass(id), Sockets = sockets.ToDictionary(t => t.Item1, t => t.Item2) });
        }

        void PutTrunk(int y) => Put(TreeX, y, TreeZ, new Color(186, 146, 96), new Color(112, 78, 46), "wood");

        // Leaves overhead are not ground: the hero walks under them, and aiming and crater depth look through them.
        bool IsLeaves(int x, int y, int z) { var v = World.GetVoxel(x, y, z); return v.Active && v.Material == MaterialId("leaves"); }

        // Four layers of leaves round the top of the trunk.
        void PutCanopy()
        {
            int top = GroundTop + _trunkHeight;
            for (int layer = -2; layer <= 1; layer++)
                for (int dx = -2; dx <= 2; dx++)
                    for (int dz = -2; dz <= 2; dz++)
                    {
                        int far = Math.Abs(dx) + Math.Abs(dz), y = top + layer;
                        if (far > (layer == 1 ? 1 : layer == -1 ? 3 : 2 + Math.Abs(dx * dz) % 2)) continue;
                        if (dx == 0 && dz == 0 && layer <= 0) continue;                 // the trunk
                        int shade = Speckle(dx, y, dz) % 36 - 18;
                        Put(TreeX + dx, y, TreeZ + dz, new Color(70 + shade, 140 + shade, 58 + shade), new Color(48 + shade, 104 + shade, 42 + shade), "leaves");
                    }
        }

        // The blade lands. Something solid at waist height ahead is struck from the side (the trunk, a wall); otherwise the floor at the aimed spot.
        void ChopHit()
        {
            var forward = new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw));
            int x = 0, y = 0, z = 0; Vector3 point = default, normal = default; bool found = false;
            for (float d = 0.3f; d <= 1.2f && !found; d += 0.1f)
            {
                var p = new Vector3(_pos.X, _lastGround + 0.75f, _pos.Z) + forward * d;
                x = (int)MathF.Round(p.X / Voxel.SIZE); y = (int)MathF.Round(p.Y / Voxel.SIZE); z = (int)MathF.Round(p.Z / Voxel.SIZE);
                if (!World.GetVoxel(x, y, z).Active) continue;
                point = p; found = true;
                normal = MathF.Abs(forward.X) > MathF.Abs(forward.Z) ? new Vector3(-MathF.Sign(forward.X), 0f, 0f) : new Vector3(0f, 0f, -MathF.Sign(forward.Z));
            }
            if (!found)
            {
                float reach = _chopAim.HasValue ? Math.Clamp(Vector2.Distance(new Vector2(_chopAim.Value.X, _chopAim.Value.Z), new Vector2(_pos.X, _pos.Z)), 0.5f, 1.2f) : 0.9f;
                var p = _pos + forward * reach;
                float top = HeightAt(p.X, p.Z);
                if (top > _lastGround + 0.8f || top < _lastGround - 0.8f) return;        // out of the swing's reach
                x = (int)MathF.Round(p.X / Voxel.SIZE); y = (int)MathF.Round((top - Voxel.HALF_SIZE) / Voxel.SIZE); z = (int)MathF.Round(p.Z / Voxel.SIZE);
                point = new Vector3(p.X, top, p.Z); normal = Vector3.Up;
            }
            var v = World.GetVoxel(x, y, z);
            if (!v.Active) return;
            _strikes.Report(MaterialId("steel"), v.Material, point, normal, ChopEdgeSpeed);
            var cut = _cutter.Hit(x, y, z);
            if (_trace) Console.WriteLine($"chop f{_frame} cell {x},{y},{z} material {v.Material} {cut}");
            if (cut == CutResult.None) return;
            for (int i = 0; i < (cut == CutResult.Removed ? 12 : 4); i++)
                SpawnDebris(point + normal * 0.08f, normal * _rng.NextFloat(0.6f, 1.8f) + new Vector3(_rng.NextFloat(-1f, 1f), _rng.NextFloat(0.8f, 2.4f), _rng.NextFloat(-1f, 1f)),
                    new Color(186, 146, 96), _rng.NextFloat(0.06f, 0.1f), 1.1f, true);
            if (cut != CutResult.Removed) return;
            Say("chopped through");
            TrunkCut(x, y, z, v.Material);
        }

        // A block cut out of the tree by the axe or a bullet.
        void TrunkCut(int x, int y, int z, byte material)
        {
            // The rest of the tree settles by one voxel (there is no felling yet); after the third block the leaves come apart and fall. What is left of a
            // burnt tree settles the same way, so charred wood stays charred and burnt-off leaves stay gone.
            if (x != TreeX || z != TreeZ || (material != MaterialId("wood") && material != MaterialId("charcoal"))) return;
            int highest = y;
            while (highest + 1 < 31 && World.GetVoxel(x, highest + 1, z).Active && !IsLeaves(x, highest + 1, z)) highest++;
            for (int yy = y; yy < highest; yy++) MoveDown(x, yy + 1, z);
            _trunkHeight--;
            int cutSoFar = TreeHeight - _trunkHeight;
            bool burst = cutSoFar == 3, hadLeaves = false;
            for (int ly = GroundTop + 1; ly < 31; ly++)
                for (int lx = TreeX - 2; lx <= TreeX + 2; lx++)
                    for (int lz = TreeZ - 2; lz <= TreeZ + 2; lz++)
                    {
                        if (!IsLeaves(lx, ly, lz)) continue;
                        hadLeaves = true;
                        if (burst) World.SetVoxelActive(lx, ly, lz, false);
                        else if (!World.GetVoxel(lx, ly - 1, lz).Active) MoveDown(lx, ly, lz);
                    }
            if (burst && hadLeaves)
                for (int i = 0; i < 60; i++)
                    SpawnDebris(new Vector3(TreeX * Voxel.SIZE + _rng.NextFloat(-1.2f, 1.2f), (GroundTop + _trunkHeight) * Voxel.SIZE + _rng.NextFloat(-0.8f, 0.8f), TreeZ * Voxel.SIZE + _rng.NextFloat(-1.2f, 1.2f)),
                        new Vector3(_rng.NextFloat(-1f, 1f), _rng.NextFloat(-0.5f, 1.5f), _rng.NextFloat(-1f, 1f)), new Color(70, 140, 58), _rng.NextFloat(0.1f, 0.18f), 1.8f, true);
        }

        // Moves one voxel of the tree down a cell, keeping its colour, material and whether it is burning.
        void MoveDown(int x, int y, int z)
        {
            var v = World.GetVoxel(x, y, z);
            bool burning = _chem.IsBurning(x, y, z);
            World.SetVoxelActive(x, y, z, false);
            World.SetVoxel(x, y - 1, z, true, v.Destructable, v.Type, new Color(v.TR, v.TG, v.TB), new Color(v.SR, v.SG, v.SB), v.Material);
            World.QueueRebuild(x, y - 1, z);
            if (burning) _chem.Apply("fire", x, y - 1, z);
        }

        void Put(int x, int y, int z, Color top, Color? side = null, string material = null)
        {
            byte id = 0;
            if (material != null && _defs.TryMaterial(material, out var m)) id = m.Id;
            World.SetVoxel(x, y, z, true, 1, VoxelType.Ground, top, side ?? top * 0.75f, id);
        }

        void BuildScene()
        {
            var rng = new Random(7);
            for (int x = 0; x < MapSize; x++) for (int z = 0; z < MapSize; z++)
            {
                int j = rng.Next(-8, 9);
                int bedTop = StreamBed(x, z);
                for (int y = 0; y <= bedTop; y++)
                {
                    bool dry = y == bedTop && bedTop == GroundTop && x >= DryX0 && x <= DryX1 && z >= DryZ0 && z <= DryZ1;     // a brown patch beside the campfire
                    Put(x, y, z, dry ? new Color(168 + j, 150 + j, 85 + j) : y == bedTop ? (bedTop < GroundTop ? new Color(150 + j, 130 + j, 95 + j) : new Color(88 + j, 140 + j, 70 + j)) : new Color(120, 90, 60), new Color(120, 90, 60),
                        dry ? "dry_grass" : y == bedTop && bedTop == GroundTop ? "grass" : "dirt");
                }
            }
            // A stone slab along the north edge of the dry patch, to strike sparks on, and a tree to chop.
            for (int x = DryX0; x <= CampX + 2; x++) for (int z = DryZ1 + 1; z <= DryZ1 + 4; z++) Put(x, GroundTop, z, new Color(150, 148, 140), new Color(110, 108, 100), "stone");
            _trunkHeight = TreeHeight;
            for (int y = 1; y <= TreeHeight; y++) PutTrunk(GroundTop + y);
            PutCanopy();
            // A plateau reached by stairs on its west side: two steps of two voxels' depth, then the top.
            for (int x = PlateauX; x < 46; x++) for (int z = PlateauZ0; z < PlateauZ1; z++)
                for (int y = GroundTop + 1; y <= PlateauTop; y++)
                    Put(x, y, z, y == PlateauTop ? new Color(165, 160, 150) : new Color(120, 112, 100), null, "stone");
            for (int s = 1; s <= 2; s++)
                for (int x = PlateauX - 2 * (3 - s); x < PlateauX - 2 * (3 - s) + 2; x++) for (int z = 28; z < 36; z++)
                    for (int y = GroundTop + 1; y <= GroundTop + s; y++) Put(x, y, z, y == GroundTop + s ? new Color(175, 170, 158) : new Color(125, 118, 105), null, "stone");
            // A campfire: a 5 x 5 stone pad (so the grass round it does not catch) with crossed logs. The logs are not a flammable material: the fire is
            // a permanent heat source, not a burning voxel, so it never burns out. A real fuel and burn-out model is a later step.
            for (int dx = -2; dx <= 2; dx++) for (int dz = -2; dz <= 2; dz++) Put(CampX + dx, GroundTop, CampZ + dz, new Color(150, 148, 140), new Color(110, 108, 100), "stone");
            var log = new Color(96, 62, 34);
            for (int d = -1; d <= 1; d++) { Put(CampX + d, GroundTop + 1, CampZ, log); Put(CampX, GroundTop + 1, CampZ + d, log); _blocked.Add((CampX + d, CampZ)); _blocked.Add((CampX, CampZ + d)); }
            // Cover to test blasts against: a stone wall and a wooden one, each one voxel thick.
            for (int i = 0; i < WallLength; i++)
                for (int y = GroundTop + 1; y <= GroundTop + WallHeight; y++)
                {
                    int shade = ((i + y) & 1) == 0 ? 0 : 14;
                    Put(StoneWallX + i, y, WallZ, new Color(92 - shade, 92 - shade, 96 - shade), new Color(70 - shade, 70 - shade, 76 - shade), "stone");
                    int plank = (i & 1) == 0 ? 0 : 16;
                    Put(WoodWallX + i, y, WallZ, new Color(120 - plank, 84 - plank, 50 - plank), new Color(96 - plank, 64 - plank, 36 - plank), "wood");
                }
            BuildThroneBlocks();
        }

        // ---------------------------------------------------------------- the throne

        // The Iron Throne is a prop, not terrain: it is modelled in the hero's own cell size (a world voxel is 0.5 units; a hero cell is 0.5 x 0.22 = 0.11, about
        // 4.5 times finer), so its spikes can be one or two cells thick like the pixel-art reference, and it is cut into tiles of at most 32 cells a side (the
        // part limit) and drawn like a held item. Near-black steel with a blue cast, speckled so it reads as dense metal. In the world it leaves only an
        // invisible footprint for walking; the sitting rules read the seat height and front edge below, not any voxels. Prop space: x from the front edge of the
        // seat towards the back (west to east), y up from the plateau, z across.
        const float PropCell = Voxel.SIZE * Scale;
        const int SeatCellsH = 5;                                    // the seat slab is 9 cells deep and 5 high: 1.0 by 0.55 units
        static float PlateauSurface => PlateauTop * Voxel.SIZE + Voxel.HALF_SIZE;
        static Vector3 ThroneOrigin => new Vector3((ChairX - 0.5f) * Voxel.SIZE, PlateauSurface, ChairZ * Voxel.SIZE);
        readonly List<VoxelPart> _throneParts = new List<VoxelPart>();
        readonly HashSet<long> _throneSolid = new HashSet<long>();     // every cell of the prop, so bullets can hit it
        static long TKey(int x, int y, int z) => ((long)(x + 1024) << 40) | ((long)(y + 1024) << 20) | (long)(z + 1024);

        static int Speckle(int x, int y, int z) { unchecked { int h = x * 73856093 ^ y * 19349663 ^ z * 83492791; h ^= h >> 13; h *= 1274126177; return (h ^ (h >> 16)) & 0x7fffffff; } }
        static Color ThroneDark(int x, int y, int z)
        {
            int r = Speckle(x, y, z) % 100;
            if (r < 6) return new Color(70, 76, 92); if (r < 26) return new Color(50, 54, 66); if (r < 66) return new Color(39, 42, 52); return new Color(30, 32, 40);
        }

        // The footprint the hero cannot walk through, in world voxels: the seat, the armrests and the dome.
        void BuildThroneBlocks()
        {
            for (int dx = 0; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++) _blocked.Add((ChairX + dx, ChairZ + dz));
            for (int dx = -1; dx <= 2; dx++) for (int w = 2; w <= 3; w++) { _blocked.Add((ChairX + dx, ChairZ + w)); _blocked.Add((ChairX + dx, ChairZ - w)); }
            for (int dx = 2; dx <= 5; dx++) for (int dz = -8; dz <= 8; dz++) _blocked.Add((ChairX + dx, ChairZ + dz));
        }

        void BuildThroneProp()
        {
            var cells = new Dictionary<(int x, int y, int z), Color>();
            _throneSolid.Clear();
            void Cell(int x, int y, int z) { cells[(x, y, z)] = ThroneDark(x, y, z); }
            void Box(int x0, int x1, int y0, int y1, int z0, int z1) { for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++) Cell(x, y, z); }
            // Stamps a small round blob in the (z, y) plane, a few cells deep in x: one point of a spike.
            void Blob(float cz, float cy, float radius, int x0, int depth)
            {
                int r = (int)MathF.Ceiling(radius);
                for (int dz = -r; dz <= r; dz++) for (int dy = -r; dy <= r; dy++)
                    if (dz * dz + dy * dy <= radius * radius + 0.3f) for (int x = x0; x < x0 + depth; x++) Cell(x, (int)MathF.Round(cy) + dy, (int)MathF.Round(cz) + dz);
            }

            Box(0, 8, 0, SeatCellsH - 1, -7, 7);                                                     // the seat slab
            foreach (int side in new[] { -1, 1 })                                                    // broad armrests, 6 cells wide and 10 high
                Box(-4, 12, 0, 9, side > 0 ? 8 : -14, side > 0 ? 14 : -8);
            const int A = 34, B = 50, BaseY = SeatCellsH;                                           // the dome: an ellipse 69 cells wide and 50 high above the seat
            for (int z = -A; z <= A; z++)
            {
                int h = (int)MathF.Round(B * MathF.Sqrt(Math.Max(0f, 1f - (z / (float)A) * (z / (float)A))));
                int depth = Math.Abs(z) <= 18 ? 14 : 9;
                Box(9, 9 + depth - 1, 0, BaseY + h, z, z);
            }
            int n = 0;                                                                                // the halo: spikes rooted on the rim, along the outward normal
            for (int deg = -84; deg <= 84; deg += 6, n++)
            {
                float phi = deg * MathF.PI / 180f, rz = A * MathF.Sin(phi), ry = BaseY + B * MathF.Cos(phi);
                var normal = Vector2.Normalize(new Vector2(MathF.Sin(phi) / (A * (float)A), MathF.Cos(phi) / (B * (float)B)));
                float length = 13f + 17f * MathF.Cos(phi) * MathF.Cos(phi);
                int bx = 12 + (n & 1) * 4;                                                            // alternate spikes front to back for depth
                for (float t = 0f; t <= length; t += 0.5f)
                    Blob(rz + normal.X * t, ry + normal.Y * t, 1.7f - 1.2f * (t / length), bx, 2);
            }
            for (int z = -25; z <= 25; z += 5)                                                        // the crown: tall, straight, separate
            {
                int baseH = BaseY + (int)MathF.Round(B * MathF.Sqrt(1f - (z / (float)A) * (z / (float)A)));
                int len = 36 - (int)(Math.Abs(z) * 0.55f);
                for (int h = 0; h <= len; h++)
                {
                    float k = h / (float)len; int half = (int)MathF.Round(1.4f * (1f - k)); int depth = k < 0.75f ? 3 : 1;
                    for (int dz = -half; dz <= half; dz++) for (int x = 12; x < 12 + depth; x++) Cell(x, baseH + h, z + dz);
                }
            }
            foreach (int side in new[] { -1, 1 })                                                     // spikes bristling out of the sides, pointing out and a little down
                for (int k = 0; k < 4; k++)
                {
                    float rowY = 6 + k * 9; int len = 18 - k * 2; int bx = 2 + (k & 1) * 4;
                    for (float t = 0; t <= len; t += 0.5f)
                        Blob(side * (15 + t), rowY - t * 0.22f, 1.5f - 0.9f * (t / len), bx, 3);
                }

            int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
            foreach (var key in cells.Keys) { minX = Math.Min(minX, key.x); maxX = Math.Max(maxX, key.x); minY = Math.Min(minY, key.y); maxY = Math.Max(maxY, key.y); minZ = Math.Min(minZ, key.z); maxZ = Math.Max(maxZ, key.z); }
            int ox = -minX, oy = -minY, oz = -minZ;                                                   // array index = prop cell + offset
            for (int tx = 0; tx <= (maxX - minX) / 32; tx++) for (int ty = 0; ty <= (maxY - minY) / 32; ty++) for (int tz = 0; tz <= (maxZ - minZ) / 32; tz++)
            {
                var voxels = new List<(int, int, int, Color)>();
                foreach (var kv in cells)
                {
                    int ix = kv.Key.x + ox - tx * 32, iy = kv.Key.y + oy - ty * 32, iz = kv.Key.z + oz - tz * 32;
                    if (ix >= 0 && ix < 32 && iy >= 0 && iy < 32 && iz >= 0 && iz < 32) voxels.Add((ix, iy, iz, kv.Value));
                }
                if (voxels.Count == 0) continue;
                // The pivot is the prop's origin cell in this tile's own coordinates, so a tile draws in prop space with no extra offset.
                _throneParts.Add(VoxelPart.FromVoxels($"throne{tx}{ty}{tz}", 32, 32, 32, voxels, new Vector3(ox - tx * 32, oy - ty * 32, oz - tz * 32)));
            }
            foreach (var key in cells.Keys) _throneSolid.Add(TKey(key.x, key.y, key.z));
            Telemetry.Event("throne", $"{cells.Count} cells in {_throneParts.Count} tiles");
        }

        // The throne is a prop, so the terrain colliders know nothing of it: a few fixed boxes (in prop cells) make it solid to rigid bodies. The seat, the two
        // armrests, the tall middle of the back and its two lower sides; the spikes are left open. Bullets still test the exact cells (ThroneSolidAt).
        void BuildThroneBodies()
        {
            void Solid(int x0, int x1, int y0, int y1, int z0, int z1)
            {
                var half = new Vector3(x1 - x0 + 1, y1 - y0 + 1, z1 - z0 + 1) * (PropCell * 0.5f);
                var centre = ThroneOrigin + new Vector3(x0 + x1, y0 + y1, z0 + z1) * (PropCell * 0.5f);
                _phys.Create(BodySpec.Box(half, centre) with { Kinematic = true, Material = MaterialId("steel") });
            }
            Solid(0, 8, 0, SeatCellsH - 1, -7, 7);
            Solid(-4, 12, 0, 9, 8, 14);
            Solid(-4, 12, 0, 9, -14, -8);
            Solid(9, 22, 0, 47, -18, 18);
            Solid(9, 17, 0, 33, 19, 28);
            Solid(9, 17, 0, 33, -28, -19);
        }

        void DrawThrone()
        {
            VoxelFx.SetTint(Vector3.One);
            foreach (var part in _throneParts)
            {
                var world = Matrix.CreateTranslation(-part.PivotInMesh) * Matrix.CreateScale(Scale) * Matrix.CreateTranslation(ThroneOrigin);
                VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, part.Vertices, 0, part.VertexCount, part.Indices, 0, part.Indices.Length / 3);
            }
        }

        // Surface height at a world position: the top of the highest voxel in that column.
        float HeightAt(float wx, float wz)
        {
            int ix = (int)MathF.Round(wx / Voxel.SIZE), iz = (int)MathF.Round(wz / Voxel.SIZE);
            return ColumnTop(ix, iz);
        }

        float ColumnTop(int ix, int iz)
        {
            for (int y = 31; y >= 0; y--) if (World.GetVoxel(ix, y, iz).Active && !IsLeaves(ix, y, iz)) return y * Voxel.SIZE + Voxel.HALF_SIZE;
            return 0f;
        }

        bool Walkable(float wx, float wz, float fromGround)
        {
            int ix = (int)MathF.Round(wx / Voxel.SIZE), iz = (int)MathF.Round(wz / Voxel.SIZE);
            if (ix < 1 || iz < 1 || ix > MapSize - 2 || iz > MapSize - 2) return false;
            if (_blocked.Contains((ix, iz))) return false;
            return ColumnTop(ix, iz) - fromGround <= MaxStep;
        }

        // ---------------------------------------------------------------- hero

        // Where the hips go on the seat. The knees should land just past the front edge so the shins hang clear of the seat: that puts the hips one thigh
        // length (less half a shin's width) back from the front edge. A shorter-legged body (the child) therefore sits nearer the front of the seat, with the
        // torso off the backrest; a longer one is held back by the backrest. A chair that is deep for a body could instead let the legs stretch out along the
        // seat (a data option for later); here the rule is always "knees at the edge".
        static float FrontEdgeX => (ChairX - 0.5f) * Voxel.SIZE;
        Vector3 SeatPos => new Vector3(FrontEdgeX + Math.Clamp(Me.ThighLen - 0.16f, 0.2f, 0.62f), PlateauSurface + SeatCellsH * PropCell, ChairZ * Voxel.SIZE);
        bool Granted(string capability) { foreach (var g in _osmosis.Resolved.Grants) if (g.CapabilityId == capability) return true; return false; }

        void Sit() { _sitPhase = SitPhase.Seated; _sitS = 1f; _flags.Remove("standing"); _flags.Add("seated"); _pos = SeatPos; _yaw = -MathF.PI / 2; _lastGround = _pos.Y; }      // instant (the --sit flag)
        void StartApproach() { _sitPhase = SitPhase.Approach; _sitTimer = 0f; }
        void BeginSeating() { _sitPhase = SitPhase.Lower; _sitS = 0f; _flags.Remove("standing"); _flags.Add("seated"); }
        void StartRaise() { _sitPhase = SitPhase.Raise; }
        void FinishRaise()
        {
            _sitPhase = SitPhase.None; _sitS = 0f; _flags.Remove("seated"); _flags.Add("standing");
            var sp = StandPoint; _pos = sp; _pos.Y = HeightAt(sp.X, sp.Z); _lastGround = _pos.Y;
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            if (_exitAt >= 0 && _frame >= _exitAt) { Exit(); return; }
            var k = Keyboard.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prev.IsKeyDown(key);
            float dt = Math.Min(0.1f, (float)gameTime.ElapsedGameTime.TotalSeconds);
            SyncHero();

            // Camera-relative movement: W goes away from the camera, A to its left.
            var fwd = new Vector2(-MathF.Sin(Camera.Yaw), -MathF.Cos(Camera.Yaw));
            var right = new Vector2(-fwd.Y, fwd.X);
            var move = Vector2.Zero;
            if (k.IsKeyDown(Keys.W)) move += fwd; if (k.IsKeyDown(Keys.S)) move -= fwd;
            if (k.IsKeyDown(Keys.D)) move += right; if (k.IsKeyDown(Keys.A)) move -= right;

            if (_auto) move = !float.IsNaN(_stopX) && _pos.X >= _stopX ? Vector2.Zero : new Vector2(1f, 0f);
            if (_wade) move = new Vector2(-1f, 0f);
            if (_walkDir != Vector2.Zero) move = _walkDir;
            if (Granted("movement.burdened")) _flags.Add("burdened"); else _flags.Remove("burdened");
            _burden += ((Granted("carry.heavy") ? 1f : 0f) - _burden) * Math.Min(1f, 5f * dt);
            // B wets the stairs, N makes them soapy, V dries them (and stops the keeping-wet). Wet and soap are kept topped up so they last while testing.
            // P drops paper scraps above the campfire (light: the hot air carries them up). A scrap is 4 grams and 20 cm across; the crates are heavy and stay put.
            if (Pressed(Keys.P) || (_scrapsAt >= 0 && _frame == _scrapsAt)) SpawnScraps();
            if (Pressed(Keys.K) || (_wallBlastAt >= 0 && _frame == _wallBlastAt)) WallBlast();
            if (Pressed(Keys.B)) { _wetStairs = true; _soapStairs = false; CoatStairs("water"); Say("stairs: wet (B wet, N soap, V dry)"); }
            if (Pressed(Keys.N)) { _wetStairs = true; _soapStairs = true; CoatStairs("water"); CoatStairs("soap"); Say("stairs: soapy"); }
            if (Pressed(Keys.V)) { _wetStairs = false; _soapStairs = false; CoatStairs(null); Say("stairs: dry"); }
            if (Pressed(Keys.Y) || (_ballAt >= 0 && _frame == _ballAt)) DropBalls();
            if (Pressed(Keys.L)) { _footLock = !_footLock; foreach (var a in _actors) a.FootSolver.Reset(); Say(_footLock ? "foot placement: stepping (experimental)" : "foot placement: standard"); }
            if (Pressed(Keys.C)) { _who = 1 - _who; if (_sitPhase == SitPhase.Seated) _pos = SeatPos; Say(_who == 0 ? "now the adult" : "now the child"); }
            if (Pressed(Keys.Back) || (_resetAt >= 0 && _frame == _resetAt)) { ResetWorld(); Say("world reset"); return; }
            if (_held != null && _held.Gun && (Pressed(Keys.R) || (_reloadAt >= 0 && _frame == _reloadAt)))
            {
                float need = 0f; foreach (var g in _osmosis.Resolved.Grants) if (g.CapabilityId == "weapon.reload") need = g.Capability.CooldownSeconds;
                if (_reloading) Say("already reloading");
                else if (!Granted("weapon.reload")) Say("cannot reload this");
                else if (_held.Ammo >= _held.MagSize) Say("magazine is full");
                else if (_cooldowns.TryUse("weapon.reload", _time)) { _reloading = true; _reloadStart = _time; _reloadDuration = Math.Max(0.2f, need); Say("reloading"); }
            }
            if (_reloading && (_held == null || _time - _reloadStart >= _reloadDuration))
            {
                if (_held != null) { _held.Ammo = _held.MagSize; Say("reloaded"); }
                _reloading = false;
            }
            bool userMove = k.IsKeyDown(Keys.W) || k.IsKeyDown(Keys.A) || k.IsKeyDown(Keys.S) || k.IsKeyDown(Keys.D);
            if (!_reeling && (Pressed(Keys.F) || Array.IndexOf(_pressFAt, _frame) >= 0))
            {
                var near = _items.Where(i => !i.Spent && !i.Flying).OrderBy(Dist).First();
                if (!_sitting && _pickPhase == PickPhase.None && Dist(near) <= PickupReach && near != _held)
                {
                    StartPick(near); Say($"reaching for {near.Id}");
                }
                else if (_sitPhase == SitPhase.Seated) { StartRaise(); Say("standing up"); }
                else if (_sitPhase == SitPhase.Approach) { _sitPhase = SitPhase.None; Say("never mind"); }
                else if (_sitPhase == SitPhase.None && Granted("interact.sit")) { StartApproach(); Say("going to sit"); }
                else if (!_sitting) Say("nothing to use here");
            }
            else if (_sitPhase == SitPhase.Seated && userMove) { StartRaise(); }

            // The sitting sequence.
            switch (_sitPhase)
            {
                case SitPhase.Approach:
                {
                    var to = StandPoint - _pos; to.Y = 0f; float d = to.Length();
                    _sitTimer += dt;
                    if (userMove || _sitTimer > 5f) { _sitPhase = SitPhase.None; Say("never mind"); }
                    else if (d < 0.1f) _sitPhase = SitPhase.Turn;
                    else move = new Vector2(to.X, to.Z) / d;                       // walk there with the normal walk (collisions and all)
                    break;
                }
                case SitPhase.Turn:
                {
                    float diff = MathHelper.WrapAngle(-MathF.PI / 2 - _yaw);
                    _yaw += Math.Clamp(diff, -8f * dt, 8f * dt);
                    if (MathF.Abs(diff) < 0.05f) BeginSeating();
                    break;
                }
                case SitPhase.Lower: _sitS = Math.Min(1f, _sitS + dt / 0.9f); if (_sitS >= 1f) _sitPhase = SitPhase.Seated; break;
                case SitPhase.Raise: _sitS = Math.Max(0f, _sitS - dt / 0.8f); if (_sitS <= 0f) FinishRaise(); break;
            }
            if (_sitPhase == SitPhase.Lower || _sitPhase == SitPhase.Seated || _sitPhase == SitPhase.Raise)
            {
                float e = Ease(_sitS); var sp = StandPoint; var seat = SeatPos;
                _pos = new Vector3(MathHelper.Lerp(sp.X, seat.X, e), MathHelper.Lerp(sp.Y, seat.Y, e), MathHelper.Lerp(sp.Z, seat.Z, e));
            }
            if (!_reeling && (Pressed(Keys.G) || (_dropAt >= 0 && _frame == _dropAt)) && _held != null && !_sitting && !_picking && !_placing)
            {
                bool heavy = _held.TwoHanded;
                _reachLean = heavy ? 0.85f : 0.75f; _reachCrouch = 1f; _placePhase = PlacePhase.Lower; _placeT = 0f; _placeDuration = heavy ? 0.55f : 0.35f;
            }

            // The reach sequence.
            switch (_pickPhase)
            {
                case PickPhase.Approach:
                {
                    var it = _pickItem; var to = new Vector3(it.Source.X - _pos.X, 0f, it.Source.Z - _pos.Z); float d = to.Length();
                    _pickTimer += dt;
                    if (userMove || _pickTimer > 3f || it.Flying || it.Spent || _sitting) _pickPhase = PickPhase.None;
                    else if (d <= (it.TwoHanded ? 0.8f : 0.55f)) BeginReach();
                    else move = new Vector2(to.X, to.Z) / d;
                    break;
                }
                case PickPhase.Reach:
                {
                    var it = _pickItem;
                    float diff = MathHelper.WrapAngle(MathF.Atan2(it.Source.X - _pos.X, it.Source.Z - _pos.Z) - _yaw);
                    _yaw += Math.Clamp(diff, -10f * dt, 10f * dt);
                    _pickT += dt / 0.6f; _reachW = Ease(Math.Min(1f, _pickT / 0.8f));
                    if (_pickT >= 1f)                                              // the hand arrives: take it
                    {
                        if (_held != null) Drop();                                 // swapping: the held item goes down first
                        Take(it); Say($"picked up {it.Id}"); _pickPhase = PickPhase.Retract; _pickT = 0f;
                    }
                    break;
                }
                case PickPhase.Retract:
                    _pickT += dt / 0.4f; _reachW = 1f - Ease(Math.Min(1f, _pickT));
                    if (_pickT >= 1f) { _pickPhase = PickPhase.None; _reachW = 0f; }
                    break;
            }
            // The put-down sequence.
            switch (_placePhase)
            {
                case PlacePhase.Lower:
                    _placeT += dt / _placeDuration; _reachW = Ease(Math.Min(1f, _placeT));
                    if (_held == null) _placePhase = PlacePhase.None;
                    else if (_placeT >= 1f) { var it = _held; Drop(); Say($"put down {it.Id}"); _placePhase = PlacePhase.Retract; _placeT = 0f; }
                    break;
                case PlacePhase.Retract:
                    _placeT += dt / (_placeDuration * 0.7f); _reachW = 1f - Ease(Math.Min(1f, _placeT));
                    if (_placeT >= 1f) { _placePhase = PlacePhase.None; _reachW = 0f; }
                    break;
            }
            if (_picking || _placing) move = Vector2.Zero;                         // committed to the reach or the put-down
            if (_reeling) move = Vector2.Zero;

            // Aiming: while a gun is fired or a grenade held and thrown, the hero turns to the point on the terrain under the mouse and the gun tilts to it.
            var mouse = Mouse.GetState();
            bool throwKey = k.IsKeyDown(Keys.T) || mouse.RightButton == ButtonState.Pressed || (_throwItemAt >= 0 && _frame >= _throwItemAt - 3 && _frame <= _throwItemAt);
            bool chopping = _held != null && _held.Chops && (_chopTime >= 0f || k.IsKeyDown(Keys.Space) || mouse.LeftButton == ButtonState.Pressed || _autoFire);
            bool wantsAim = chopping || _held != null && (((_held.Gun || _held.Grenade) && (k.IsKeyDown(Keys.Space) || mouse.LeftButton == ButtonState.Pressed || _autoFire)) || (throwKey && _held.Throwable));
            Vector3? aimAt = null;
            if (wantsAim)
            {
                if (_aimScripted.HasValue) aimAt = _aimScripted;
                else if (GraphicsDevice.Viewport.Bounds.Contains(mouse.Position) && PickGround(mouse, out var hit)) aimAt = hit;
            }
            if (_chopTime >= 0f && _chopAim.HasValue) aimAt = _chopAim;          // a swing keeps the direction it started with
            if (_reeling) aimAt = null;
            _aimTarget = aimAt;
            bool aiming = aimAt.HasValue;

            // Shift runs: the walk played faster with a forward lean and bent elbows. Not while sitting, burdened, picking up or wading deep.
            _run.Update(dt, (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift) || _runFlag) && move != Vector2.Zero && !_sitting && !_picking && !_placing && !Granted("movement.burdened") && _waterDepth < 0.5f);
            _moving = false; var posBefore = _pos;
            _grade.Update(_probe, _pos, new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw)), dt);                     // the gradient ahead: stairs flags, speed factor, lean
            if (!_sitting && move != Vector2.Zero)
            {
                move.Normalize();
                float target = MathF.Atan2(move.X, move.Y);
                float diff = MathHelper.WrapAngle(target - _yaw);
                if (!aiming) _yaw += Math.Clamp(diff, -9f * dt, 9f * dt);
                if (aiming || MathF.Abs(diff) < 1.2f)
                {
                    _moving = true;
                    float surface = WaterSurfaceAt(_pos.X, _pos.Z);
                    _waterDepth = surface < 0 ? 0f : Math.Max(0f, surface - _lastGround);
                    _curSpeed = Speed * _speedMul * _run.Scale * (1f - 0.45f * Math.Min(1f, _waterDepth / 1.2f)) * (Granted("movement.burdened") ? 0.55f : 1f) * (_footLock ? _grade.SpeedFactor : 1f) * _stumble.Control;
                    var step = move * _curSpeed * dt;
                    // Only the part of the step that goes into the thing being pushed is slowed, so he can always step back or past it.
                    float into = Vector2.Dot(step, _pushDir);
                    if (_pushScale < 1f && into > 0f) { step -= _pushDir * (into * (1f - _pushScale)); _curSpeed = step.Length() / Math.Max(1e-5f, dt); }      // wading is slower the deeper it gets
                    // Try the full move, then each axis alone so the hero slides along walls.
                    if (Walkable(_pos.X + step.X, _pos.Z + step.Y, _lastGround)) { _pos.X += step.X; _pos.Z += step.Y; }
                    else if (Walkable(_pos.X + step.X, _pos.Z, _lastGround)) _pos.X += step.X;
                    else if (Walkable(_pos.X, _pos.Z + step.Y, _lastGround)) _pos.Z += step.Y;
                    else _moving = false;
                }
            }
            _rootVel = dt > 0f ? new Vector3((_pos.X - posBefore.X) / dt, 0f, (_pos.Z - posBefore.Z) / dt) : Vector3.Zero;
            if (aimAt.HasValue && !_sitting)
            {
                var to = aimAt.Value - _pos;
                _yaw += Math.Clamp(MathHelper.WrapAngle(MathF.Atan2(to.X, to.Z) - _yaw), -14f * dt, 14f * dt);
            }
            if (aimAt.HasValue && _held != null && _held.Gun)
            {
                float horizontal = MathF.Sqrt((aimAt.Value.X - _pos.X) * (aimAt.Value.X - _pos.X) + (aimAt.Value.Z - _pos.Z) * (aimAt.Value.Z - _pos.Z));
                float muzzleY = _heldWorldValid ? _heldWorld.Translation.Y : _pos.Y + 2.2f;
                float want = Math.Clamp(MathF.Atan2(muzzleY - aimAt.Value.Y, Math.Max(0.5f, horizontal)), -0.3f, 1.0f);     // positive tilts the muzzle down
                _aimPitch += (want - _aimPitch) * Math.Min(1f, 14f * dt);
            }
            else _aimPitch += (0f - _aimPitch) * Math.Min(1f, 10f * dt);
            {
                float surface = WaterSurfaceAt(_pos.X, _pos.Z);
                _waterDepth = surface < 0 ? 0f : Math.Max(0f, surface - HeightAt(_pos.X, _pos.Z));
                if (_waterDepth > 0.4f && !_sitting)
                {
                    // The current carries the hero a little once the water is deeper than the knee.
                    var cur = _fluid.CurrentAt((int)MathF.Round(_pos.X / Voxel.SIZE), (int)MathF.Round(_pos.Y / Voxel.SIZE) + 1, (int)MathF.Round(_pos.Z / Voxel.SIZE));
                    var drift = new Vector2(cur.X, cur.Z) * 0.35f * dt;
                    if (Walkable(_pos.X + drift.X, _pos.Z + drift.Y, _lastGround)) { _pos.X += drift.X; _pos.Z += drift.Y; }
                }
            }
            if (!_sitting)
            {
                float ground = HeightAt(_pos.X, _pos.Z);
                _lastGround = ground;
                _pos.Y += (ground - _pos.Y) * Math.Min(1f, 14f * dt);       // the body eases up or down steps
            }
            _time += dt; _dt = dt;
            if (_burnTree && _frame == 2) _chem.Apply("fire", TreeX, GroundTop + 1, TreeZ);
            if (_trace && _burnTree && _frame % 300 == 0)
            {
                int leaves = 0, wood = 0, charred = 0;
                for (int x = TreeX - 2; x <= TreeX + 2; x++) for (int z = TreeZ - 2; z <= TreeZ + 2; z++) for (int y = GroundTop + 1; y < 31; y++)
                {
                    var tv = World.GetVoxel(x, y, z);
                    if (!tv.Active) continue;
                    if (tv.Material == MaterialId("leaves")) leaves++; else if (tv.Material == MaterialId("wood")) wood++; else if (tv.Material == MaterialId("charcoal")) charred++;
                }
                Console.WriteLine($"tree f{_frame} leaves {leaves} wood {wood} charcoal {charred}");
            }
            bool trigger = !_reeling && (k.IsKeyDown(Keys.Space) || mouse.LeftButton == ButtonState.Pressed || _autoFire);
            UpdateChop(trigger, dt);
            bool using_ = trigger && _held != null && _held.UseCells.HasValue && Granted("tool.ignite") && !_sitting && !_picking && !_placing;
            _useBlend += ((using_ ? 1f : 0f) - _useBlend) * Math.Min(1f, 8f * dt);
            if (trigger && _held != null && _held.Gun && !_reloading)
            {
                if (_held.Ammo <= 0) { if (Pressed(Keys.Space) || (mouse.LeftButton == ButtonState.Pressed && _prevLeft == ButtonState.Released)) Say("empty: press R to reload"); }
                else if (_cooldowns.TryUse("weapon.fire", _time)) { _held.Ammo--; Fire(); }
            }
            if (!_reeling && (Pressed(Keys.Space) || (mouse.LeftButton == ButtonState.Pressed && _prevLeft == ButtonState.Released) || (_autoFire && _held != null && _held.Grenade)) && _held != null && _held.Grenade && _cooldowns.TryUse("weapon.throw", _time)) Throw();
            if (_throwAt >= 0 && _frame == _throwAt && _held != null && _held.Grenade) Throw();
            if (!_reeling && _held != null && ((Pressed(Keys.T) || (mouse.RightButton == ButtonState.Pressed && _prevRight == ButtonState.Released)) || (_throwItemAt >= 0 && _frame == _throwItemAt)))
            {
                if (_held.Grenade) { if (_cooldowns.TryUse("weapon.throw", _time)) Throw(); }
                else if (!_held.Throwable) Say("too heavy to throw");
                else ThrowItem();
            }
            UpdateGrenades(dt); UpdateThrown(dt); UpdateDebris(dt); UpdateStumble(dt);
            if (_trace && _ballAt >= 0 && _frame >= _ballAt) foreach (var d in _debris) if (d.Ball) { Console.WriteLine($"ball f{_frame} y {d.P.Y:0.000}"); break; }
            _prev = k; _prevLeft = mouse.LeftButton; _prevRight = mouse.RightButton;
            if (_messageTicks > 0) _messageTicks--;
            _osmosis.CharacterPosition = _pos;
            if (_held != null) { _held.Source.X = _pos.X; _held.Source.Y = _pos.Y; _held.Source.Z = _pos.Z; }
            _bridge.Update(_osmosis.Resolved, dt);
            foreach (var other in _actors) if (other != Me) other.Bridge.Update(null, dt);          // the body not in use stands down

            _idle.Enabled = !_moving; _walk.Enabled = _moving && !_sitting;
            // With the foot lock the walk plays at the rate that stands the planted foot still at the speed the hero is going; without it, as before.
            // The approach pacer (standard feet only): the last step or two before stairs is a little longer or shorter so the first foot lands where it should. The stepping solver has its own.
            if (!_footLock && _moving && !_sitting && !_picking && !_placing && Me.WalkContacts.NaturalSpeed > 0.01f) Me.Pacer.Update(_dt, _probe, Me.Predictor, Me.WalkContacts, Root, _walk.Time, Math.Max(0.1f, _walk.TimeScale), _rootVel, Scale, true);
            else Me.Pacer.Reset();
            UpdateSlip();
            foreach (var actor in _actors) actor.Walk.TimeScale = (actor == Me && !_footLock ? actor.Pacer.RateScale * _run.Scale : 1f) * ( _footLock && actor.WalkContacts.NaturalSpeed > 0.01f ? Math.Clamp(_curSpeed / actor.WalkContacts.NaturalSpeed, 0.35f, 2.2f) * (_moving ? actor.FootSolver.RateScale : 1f) : 1f);
            // The sit layers follow the lowering (legs first, then the hands settle on the thighs) instead of easing in on their own clock.
            bool sitLayers = _sitPhase >= SitPhase.Lower; float es = Ease(_sitS), hands = Math.Clamp((es - 0.55f) / 0.45f, 0f, 1f); hands = hands * hands * (3f - 2f * hands);
            float sitBlend = _sitPhase == SitPhase.Seated ? 0.35f : 0.04f;
            _sit.Enabled = sitLayers; _sit.TargetWeight = es; _sit.BlendSeconds = sitBlend;
            _restHands.Enabled = sitLayers; _restHands.TargetWeight = hands; _restHands.BlendSeconds = sitBlend;
            foreach (var actor in _actors)
            {
                actor.Anim.Layers.Remove(actor.Reload); actor.Anim.Layers.Add(actor.Reload);        // keep it above the layers the Osmosis bridge adds
                actor.Reload.Enabled = actor == Me && _reloading;
                actor.ReloadSource.T = _reloading && _reloadDuration > 0f ? (float)((_time - _reloadStart) / _reloadDuration) * actor.ReloadSource.Duration : 0f;
            }
            _anim.Update(dt);
            if (!_camFixed) Camera.Target += (_pos + new Vector3(0, 1.2f, 0) - Camera.Target) * Math.Min(1f, 6f * dt);
            if (_trace && _frame % 10 == 0) foreach (var t in _thrown) Console.WriteLine($"  {t.It.Id} at {t.Pos.X:0.00},{t.Pos.Y:0.00},{t.Pos.Z:0.00} vel {t.Vel.X:0.0},{t.Vel.Y:0.0},{t.Vel.Z:0.0}");
            if (_trace && _frame % 30 == 0 && _heroBody != null) Console.WriteLine($"hero f{_frame} pos {_pos.X:0.00},{_pos.Z:0.00} wet {_heroBody.Wet} exposure {_heroBody.Exposure:0.00} heat {_heroBody.Heat:0.00} burning {_heroBody.IsBurning} level {_heroBody.FireLevel:0.00} pat {_pat.Weight:0.00} depth {_waterDepth:0.00}");
            if (_trace && _frame % 20 == 0 && _scrapsAt >= 0 && _frame >= _scrapsAt) { float top = -9f, sum = 0f; int n = 0; foreach (var d in _debris) if (d.Air) { top = Math.Max(top, d.P.Y); sum += d.P.Y; n++; } if (n > 0) Console.WriteLine($"scraps f{_frame} n {n} mean y {sum / n:0.00} top {top:0.00} campTop {CampPos.Y:0.00}"); }
            if (_trace && _frame % 10 == 0) Console.WriteLine($"f{_frame} pos {_pos.X:0.00},{_pos.Y:0.00},{_pos.Z:0.00} ground {_lastGround:0.00} water {_waterDepth:0.00} moving {_moving}");
            SyncHeroPhysics(dt);
            SyncRestingItems();
            PushCrates();
            UpdateCrates(dt);
            UpdateTorch(dt);
            _adapter.Update(_chem, _fire);
            if (++_frame % 2 == 0) _mesh.Update(_fluid);
        }

        // ---------------------------------------------------------------- grenades, explosions, debris

        sealed class Grenade { public bool InBlast; public Vector3 Pos, Vel; public float Fuse, Spin, Beep; public PhysicsBody Phys; }
        sealed class Debris { public Vector3 P, V; public Color C; public float Size, Life, MaxLife; public bool Gravity, Air, Ball, Ripple; public PhysicsBody Phys; }       // With a body it follows the physics; without one it is only a particle for the eye. Air: a paper scrap
        readonly List<Grenade> _grenades = new List<Grenade>();
        readonly List<Debris> _debris = new List<Debris>();
        float _flash; Vector3 _flashPos; VoxelPart _grenadePart;
        const float GrenadeRadius = 0.16f, FuseSeconds = 2.2f;
        const float GrenadeArea = 0.015f;       // what wind and blasts push on: a real grenade's, as the drawn one is far bigger than its weight suggests

        void DropDebris(int i) { var d = _debris[i]; if (!d.Phys.IsNone && _phys.IsAlive(d.Phys)) _phys.Remove(d.Phys); _debris.RemoveAt(i); }

        // A piece the blast threw out: the engine made the body, the demo draws it and takes it away after a while.
        void OnBlastDebris(PhysicsBody body, Voxel v)
        {
            if (_debris.Count >= MaxDebris) DropDebris(0);
            float life = _rng.NextFloat(1.2f, 2.2f);
            _debris.Add(new Debris { P = _phys.GetPosition(body), C = new Color(v.TR, v.TG, v.TB), Size = _rng.NextFloat(0.07f, 0.14f), Life = life, MaxLife = life, Gravity = true, Phys = body });
        }

        // After a blast: where trunk blocks have gone, what was above comes down and the leaves come apart.
        void SettleTree()
        {
            bool IsTrunk(int y) { var v = World.GetVoxel(TreeX, y, TreeZ); return v.Active && (v.Material == MaterialId("wood") || v.Material == MaterialId("charcoal")); }
            int trunk = 0, highest = GroundTop;
            for (int y = GroundTop + 1; y < 31; y++) if (IsTrunk(y)) { trunk++; highest = y; }
            if (trunk >= _trunkHeight) return;
            int bottom = GroundTop;
            while (bottom > 1 && !World.GetVoxel(TreeX, bottom, TreeZ).Active) bottom--;      // the crater may have taken the ground under it
            for (int y = bottom + 1, to = bottom + 1; y <= highest; y++)
                if (IsTrunk(y)) { for (int k = y; k > to; k--) MoveDown(TreeX, k, TreeZ); to++; }
            _trunkHeight = trunk;
            for (int y = GroundTop + 1; y < 31; y++)
                for (int x = TreeX - 2; x <= TreeX + 2; x++)
                    for (int z = TreeZ - 2; z <= TreeZ + 2; z++)
                    {
                        if (!IsLeaves(x, y, z)) continue;
                        World.SetVoxelActive(x, y, z, false);
                        if (Speckle(x, y, z) % 2 == 0) SpawnDebris(new Vector3(x, y, z) * Voxel.SIZE, new Vector3(_rng.NextFloat(-1f, 1f), _rng.NextFloat(-0.5f, 1.5f), _rng.NextFloat(-1f, 1f)), new Color(70, 140, 58), _rng.NextFloat(0.1f, 0.18f), 1.8f, true);
                    }
        }

        void ClearPhysics()
        {
            foreach (var c in _crates) if (_phys.IsAlive(c.Phys)) _phys.Remove(c.Phys);
            foreach (var g in _grenades) if (_phys.IsAlive(g.Phys)) _phys.Remove(g.Phys);
            foreach (var t in _thrown) if (_phys.IsAlive(t.Phys)) _phys.Remove(t.Phys);
            foreach (var d in _debris) if (!d.Phys.IsNone && _phys.IsAlive(d.Phys)) _phys.Remove(d.Phys);
            foreach (var it in _items) { if (!it.Rest.IsNone && _phys.IsAlive(it.Rest)) _phys.Remove(it.Rest); it.Rest = default; }
            _heroPhys = default;
        }

        // Something has hit the water: two rings of voxel tiles spread out over the surface, and drops are thrown up when it came in fast.
        void OnSplash(Splash splash)
        {
            float surface = WaterSurfaceAt(splash.Position.X, splash.Position.Z);
            if (surface < 0f) return;
            float strength = Math.Clamp(splash.Speed / 6f, 0.35f, 1.2f), start = Math.Clamp(splash.Radius, 0.12f, 0.6f);
            var centre = new Vector3(splash.Position.X, surface + 0.02f, splash.Position.Z);
            const int tiles = 18;
            for (int ring = 0; ring < 2; ring++)
                for (int i = 0; i < tiles; i++)
                {
                    float a = MathF.Tau * (i + ring * 0.5f) / tiles;
                    var outward = new Vector3(MathF.Sin(a), 0f, MathF.Cos(a));
                    SpawnDebris(centre + outward * start * (ring == 0 ? 1f : 0.5f), outward * strength * (ring == 0 ? 1.4f : 0.8f), new Color(215, 238, 255), 0.07f + 0.05f * strength, 0.8f + 0.5f * ring, false);
                    _debris[_debris.Count - 1].Ripple = true;
                }
            for (int i = 0; i < (int)(10f * strength); i++)
                SpawnDebris(centre, new Vector3(_rng.NextFloat(-1f, 1f), _rng.NextFloat(1.2f, 3f) * strength, _rng.NextFloat(-1f, 1f)), new Color(150, 200, 255), 0.04f, 0.6f, true);
            if (_trace) Console.WriteLine($"splash f{_frame} at {centre.X:0.00},{centre.Y:0.00},{centre.Z:0.00} speed {splash.Speed:0.0}");
        }

        void SpawnDebris(Vector3 p, Vector3 v, Color c, float size, float life, bool gravity)
        {
            if (_debris.Count >= MaxDebris) DropDebris(0);
            _debris.Add(new Debris { P = p, V = v, C = c, Size = size, Life = life, MaxLife = life, Gravity = gravity });
        }

        // Throws the held grenade: it leaves the hand on an arc, bounces off the voxels and goes off when the fuse runs out.
        void Throw()
        {
            var it = _held;
            var from = Vector3.Transform(new Vector3(0, 0.5f, 1.5f) * Voxel.SIZE, _heldWorld);
            var fwd = new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw));
            var vel = fwd * 6.5f + new Vector3(0f, 4.2f, 0f);
            if (_aimTarget.HasValue)                      // thrown at the point under the mouse: a 45 degree arc whose speed fits the distance (capped)
            {
                var to = new Vector3(_aimTarget.Value.X - from.X, 0f, _aimTarget.Value.Z - from.Z); float d = Math.Min(to.Length(), 14f);
                if (d > 0.1f) { float v = MathF.Sqrt(d * 9.8f), c = MathF.Sqrt(0.5f); vel = Vector3.Normalize(to) * v * c + new Vector3(0f, v * c, 0f); }
            }
            _grenades.Add(new Grenade { Pos = from, Vel = vel, Fuse = FuseSeconds, Phys = _phys.Create(BodySpec.Sphere(GrenadeRadius, from) with { Velocity = vel, Mass = it.Mass, DragArea = GrenadeArea, Material = MaterialId("steel"), Continuous = true, LinearDamping = 0.05f, AngularDamping = 0.6f, Owner = it }) });
            _grenadePart = it.Part;
            it.Spent = true; it.Source.X = -999f; _held = null; _flags.Add("handsFree");
            Say("grenade away");
        }

        bool ThroneSolidAt(Vector3 p)
        {
            var o = ThroneOrigin;
            return _throneSolid.Contains(TKey((int)MathF.Round((p.X - o.X) / PropCell), (int)MathF.Round((p.Y - o.Y) / PropCell), (int)MathF.Round((p.Z - o.Z) / PropCell)));
        }

        void UpdateGrenades(float dt)
        {
            for (int i = _grenades.Count - 1; i >= 0; i--)
            {
                var g = _grenades[i];
                g.Fuse -= dt; g.Spin += 6f * dt; g.Beep -= dt;
                if (g.Beep <= 0f) { g.Beep = 0.3f; SpawnDebris(g.Pos + new Vector3(0, 0.2f, 0), new Vector3(0, 0.6f, 0), new Color(255, 200, 80), 0.03f, 0.25f, false); }
                if (_phys.IsAlive(g.Phys))
                {
                    g.Pos = _phys.GetPosition(g.Phys); g.Vel = _phys.GetVelocity(g.Phys);
                }
                if (_trace && (int)(g.Fuse * 10) % 3 == 0) Console.WriteLine($"grenade {g.Pos.X:0.00},{g.Pos.Y:0.00},{g.Pos.Z:0.00} vel {g.Vel.X:0.0},{g.Vel.Y:0.0},{g.Vel.Z:0.0}");
                if (g.Fuse <= 0f) { if (_phys.IsAlive(g.Phys)) _phys.Remove(g.Phys); Explode(g.Pos); _grenades.RemoveAt(i); }
            }
        }

        // ---------------------------------------------------------------- throwing what is carried

        sealed class Thrown { public Item It; public Vector3 Pos, Vel; public float Spin, Heading, Age; public bool NoSpin; public PhysicsBody Phys; }
        readonly List<Thrown> _thrown = new List<Thrown>();

        Vector3 ThrowVelocity(Vector3 from)
        {
            var fwd = new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw));
            var vel = fwd * 6.5f + new Vector3(0f, 4.2f, 0f);
            if (_aimTarget.HasValue)                      // thrown at the point under the mouse: a 45 degree arc whose speed fits the distance (capped)
            {
                var to = new Vector3(_aimTarget.Value.X - from.X, 0f, _aimTarget.Value.Z - from.Z); float d = Math.Min(to.Length(), 14f);
                if (d > 0.1f) { float v = MathF.Sqrt(d * 9.8f), c = MathF.Sqrt(0.5f); vel = Vector3.Normalize(to) * v * c + new Vector3(0f, v * c, 0f); }
            }
            return vel;
        }

        // Almost anything carried can be thrown: it tumbles through the air, bounces off the terrain and the throne, and comes to rest where it can be picked up again.
        // A lit torch keeps burning and will light what it lands on; a heavy crate cannot be thrown (Item.Throwable).
        void ThrowItem()
        {
            var it = _held;
            var from = Vector3.Transform(new Vector3(0, 0.5f, 1.5f) * Voxel.SIZE, _heldWorld);
            var vel = ThrowVelocity(from);
            _reloading = false;
            it.Flying = true; it.Source.X = from.X; it.Source.Y = from.Y; it.Source.Z = from.Z;
            AddThrown(it, from, vel, MathF.Atan2(vel.X, vel.Z), false);
            _held = null; _flags.Add("handsFree");
            Say($"threw {it.Id}");
        }

        byte MaterialId(string name) => _defs.TryMaterial(name, out var m) ? m.Id : (byte)0;

        // The item's box in mesh units, from its vertices: the body is the box, and the drawing puts the box's centre on the body.
        static void MeshBox(VoxelPart part, out Vector3 centre, out Vector3 half)
        {
            Vector3 min = new Vector3(float.MaxValue), max = new Vector3(float.MinValue);
            for (int i = 0; i < part.VertexCount; i++) { min = Vector3.Min(min, part.Vertices[i].position); max = Vector3.Max(max, part.Vertices[i].position); }
            centre = (min + max) * 0.5f; half = (max - min) * (0.5f * Scale);
        }

        // Gives every lying item its body and takes it away while the item is held, thrown, spent or being walked up to (so the hero does not shove away
        // the thing he is about to pick up). The item's source follows the body, so picking up and the capability rules see where it really is.
        void SyncRestingItems()
        {
            foreach (var it in _items)
            {
                bool wants = !it.Spent && !it.Flying && it != _held && !(_pickPhase != PickPhase.None && _pickItem == it);
                bool has = !it.Rest.IsNone && _phys.IsAlive(it.Rest);
                if (!wants) { if (has) _phys.Remove(it.Rest); it.Rest = default; continue; }
                if (it.BoxHalf == Vector3.Zero) MeshBox(it.Part, out it.BoxCentre, out it.BoxHalf);
                var half = it.BoxHalf;
                if (!has)
                {
                    var at = new Vector3(it.Source.X, RestBase(it) + half.Y + 0.002f, it.Source.Z);
                    it.Rest = _phys.Create(BodySpec.Box(half, at) with { Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, it.Heading), Mass = it.Mass, DragArea = it.Grenade ? GrenadeArea : 0f, Material = MaterialId(it.Id == "stick1" ? "wood" : "steel"), Owner = it });
                    continue;
                }
                var pos = _phys.GetPosition(it.Rest);
                var forward = Vector3.Transform(Vector3.UnitZ, _phys.GetOrientation(it.Rest));
                if (forward.X * forward.X + forward.Z * forward.Z > 0.01f) it.Heading = MathF.Atan2(forward.X, forward.Z);
                it.Source.X = pos.X; it.Source.Y = pos.Y - half.Y + 0.1f; it.Source.Z = pos.Z;
            }
        }

        // The height an item lies at: the ground, or higher when it is afloat (its source follows its body, 0.1 above its underside).
        float RestBase(Item it) => Math.Max(HeightAt(it.Source.X, it.Source.Z), it.Source.Y - 0.1f);

        void AddThrown(Item it, Vector3 pos, Vector3 vel, float heading, bool noSpin)
        {
            var body = _phys.Create(BodySpec.Sphere(it.BallRadius, pos) with { Velocity = vel, Mass = it.Mass, Material = MaterialId(it.Id == "stick1" ? "wood" : "steel"), Continuous = true, Expendable = true, AngularDamping = 0.4f, Owner = it });
            _thrown.Add(new Thrown { It = it, Pos = pos, Vel = vel, Heading = heading, NoSpin = noSpin, Phys = body });
        }

        void UpdateThrown(float dt)
        {
            for (int i = _thrown.Count - 1; i >= 0; i--)
            {
                var t = _thrown[i]; t.Age += dt;
                bool alive = _phys.IsAlive(t.Phys);
                if (alive)
                {
                    t.Pos = _phys.GetPosition(t.Phys); t.Vel = _phys.GetVelocity(t.Phys);
                }
                bool resting = alive && t.Age > 0.4f && t.Vel.LengthSquared() < 0.36f;
                if (!resting && !t.NoSpin) t.Spin += 9f * dt;
                else t.Spin += (MathF.Round(t.Spin / MathF.PI) * MathF.PI - t.Spin) * Math.Min(1f, 8f * dt);
                t.It.Source.X = t.Pos.X; t.It.Source.Y = t.Pos.Y; t.It.Source.Z = t.Pos.Z;
                if (resting || !alive || t.Age > 8f)
                {
                    bool wet = alive && _phys.GetSubmerged(t.Phys) > 0f;       // in water it settles where it is, so a floating thing stays up
                    if (alive) _phys.Remove(t.Phys);
                    t.It.Flying = false; t.It.Heading = t.Heading; t.It.Source.X = t.Pos.X; t.It.Source.Z = t.Pos.Z;
                    t.It.Source.Y = (wet ? Math.Max(HeightAt(t.Pos.X, t.Pos.Z), t.Pos.Y - t.It.BallRadius) : HeightAt(t.Pos.X, t.Pos.Z)) + 0.1f;
                    _thrown.RemoveAt(i);
                }
            }
        }

        // K: a blast at a fixed spot in front of whichever test wall is nearer, so cover can be tried without having to land a throw.
        void WallBlast()
        {
            float stone = (StoneWallX + (WallLength - 1) * 0.5f) * Voxel.SIZE, wood = (WoodWallX + (WallLength - 1) * 0.5f) * Voxel.SIZE;
            float x = Math.Abs(_pos.X - stone) <= Math.Abs(_pos.X - wood) ? stone : wood, z = WallZ * Voxel.SIZE - 1.5f;
            Explode(new Vector3(x, HeightAt(x, z) + 0.16f, z));
        }

        // A blast sets off the grenades near it, a moment apart, so a pile goes off as a chain: lying ones become live, live ones lose their fuse.
        // Cover shields them, and one held in the hand is left alone.
        const float ChainRadius = 2.8f;

        Vector3 GrenadeAt(Item it) => !it.Rest.IsNone && _phys.IsAlive(it.Rest) ? _phys.GetPosition(it.Rest) : new Vector3(it.Source.X, it.Source.Y, it.Source.Z);

        // Which grenades the blast gets to. Asked before it goes off, so a wall it is about to break still counts as cover.
        void MarkGrenades(BlastDef blast, Vector3 p)
        {
            var centre = p + new Vector3(0f, 0.15f, 0f);
            bool Reached(Vector3 at) => Vector3.Distance(at, p) < ChainRadius && _blast.Exposure(blast, centre, at) > 0f;
            foreach (var g in _grenades) g.InBlast = Reached(g.Pos);
            foreach (var it in _items) it.InBlast = it.Grenade && !it.Spent && it != _held && Reached(GrenadeAt(it));
        }

        void SetOffGrenades(Vector3 p)
        {
            foreach (var g in _grenades)
                if (g.InBlast) g.Fuse = Math.Min(g.Fuse, _rng.NextFloat(0.08f, 0.22f));
            foreach (var it in _items)
            {
                if (!it.InBlast) continue;
                var at = GrenadeAt(it);                      // the blast may just have thrown it
                var vel = !it.Rest.IsNone && _phys.IsAlive(it.Rest) ? _phys.GetVelocity(it.Rest) : Vector3.Zero;      // and it keeps the push it was given, if any
                if (!it.Rest.IsNone && _phys.IsAlive(it.Rest)) _phys.Remove(it.Rest);
                it.Rest = default;
                for (int i = _thrown.Count - 1; i >= 0; i--)
                    if (_thrown[i].It == it) { if (_phys.IsAlive(_thrown[i].Phys)) _phys.Remove(_thrown[i].Phys); _thrown.RemoveAt(i); }
                if (_picking && _pickItem == it) { _pickPhase = PickPhase.None; _reachW = 0f; }
                var from = at + new Vector3(0f, 0.05f, 0f);
                _grenades.Add(new Grenade { Pos = from, Vel = vel, Fuse = _rng.NextFloat(0.1f, 0.3f), Phys = _phys.Create(BodySpec.Sphere(GrenadeRadius, from) with { Velocity = vel, Mass = it.Mass, DragArea = GrenadeArea, Material = MaterialId("steel"), Continuous = true, LinearDamping = 0.05f, AngularDamping = 0.6f, Owner = it }) });
                _grenadePart = it.Part;
                it.Spent = true; it.Flying = false; it.Source.X = -999f;
            }
        }

        // The engine's blast does the work (push by mass, cover, crater, thrown pieces, fire, heat); the demo adds what is its own: the chain of grenades,
        // the knock on the hero, the tree and the flash.
        void Explode(Vector3 p)
        {
            _defs.TryBlast("frag", out var frag);
            var chest = _pos + new Vector3(0f, 1.4f, 0f);
            var hit = _blast.Reach(frag, p, chest, _who == 0 ? 75f : 30f);          // asked before the cover is blown away
            bool near = Vector3.Distance(p, chest) < frag.Radius;
            int cx = (int)MathF.Round(p.X / Voxel.SIZE), cz = (int)MathF.Round(p.Z / Voxel.SIZE);
            MarkGrenades(frag, p);
            int removed = _blast.Detonate(frag, p);
            SetOffGrenades(p);
            SettleTree();
            // Fireball and smoke.
            for (int i = 0; i < 26; i++)
            {
                var d = new Vector3(_rng.NextFloat(-1f, 1f), _rng.NextFloat(0.1f, 1.2f), _rng.NextFloat(-1f, 1f));
                SpawnDebris(p, d * _rng.NextFloat(1.5f, 4.5f), i % 2 == 0 ? new Color(255, 190, 60) : new Color(255, 100, 30), _rng.NextFloat(0.08f, 0.16f), _rng.NextFloat(0.3f, 0.6f), false);
            }
            for (int i = 0; i < 14; i++)
                SpawnDebris(p + new Vector3(0, 0.3f, 0), new Vector3(_rng.NextFloat(-0.8f, 0.8f), _rng.NextFloat(0.8f, 2.2f), _rng.NextFloat(-0.8f, 0.8f)), new Color(70, 68, 66), _rng.NextFloat(0.14f, 0.24f), _rng.NextFloat(1.0f, 1.8f), false);
            if (!_sitting) Stumble(hit.Velocity);                      // seated on the throne, the hero stays put
            if (near) Say($"blast: {hit.Exposure * 100f:0}% reached the hero");
            if (_trace) Console.WriteLine($"hero exposure {hit.Exposure:0.00} near {near} strength {hit.Strength:0.0} heat {hit.Heat:0.0} delay {hit.Delay * 1000f:0}ms");
            _flash = 1f; _flashPos = p + new Vector3(0, 0.4f, 0);
            Telemetry.Event("explosion", $"{cx},{cz} removed {removed} at {p.X:0.00},{p.Y:0.00},{p.Z:0.00}");
            if (_trace) Console.WriteLine($"explosion f{_frame} at {p.X:0.00},{p.Y:0.00},{p.Z:0.00} removed {removed}");
        }

        // ---------------------------------------------------------------- blown back
        // The blast reports a knock; BlastStumble (engine) turns it into a stagger or a hard stumble and the reaction package is the hero's for as long as it lasts.

        readonly BlastStumble _stumble = new BlastStumble(); Func<float, float, float> _groundHeight; SourceInstance _reaction;
        const string ReactionId = "blast_reaction";
        bool _reeling => _stumble.Kind == StumbleKind.Hard && _stumble.Control < 0.5f;      // no say at all: no walking, aiming, using or picking up

        void Stumble(Vector3 knock)
        {
            var kind = _stumble.Hit(knock);
            if (_trace) Console.WriteLine($"stumble f{_frame} knock {knock.Length():0.00} {kind}");
            if (kind == StumbleKind.None) return;
            _pickPhase = PickPhase.None; _placePhase = PlacePhase.None; _reachW = 0f;
            if (_sitPhase == SitPhase.Approach) _sitPhase = SitPhase.None;
            if (kind == StumbleKind.Hard)
            {
                _reloading = false; _chopTime = -1f; _chopRaise = _chopDown = 0f;
                if (_held != null) { Say($"{_held.Id} knocked out of the hero's hands"); Drop(); }
            }
            _reaction ??= _osmosis.AddSource(ReactionId, "reaction.blast", _pos.X, _pos.Y, _pos.Z);
            _flags.Add("staggered");
        }

        void UpdateStumble(float dt)
        {
            if (!_stumble.Active) return;
            var step = _stumble.Velocity * dt;
            // Carried, but not through walls: the whole step, else each axis alone.
            if (Walkable(_pos.X + step.X, _pos.Z + step.Z, _lastGround + MaxStep * 2f)) { _pos.X += step.X; _pos.Z += step.Z; }
            else if (Walkable(_pos.X + step.X, _pos.Z, _lastGround + MaxStep * 2f)) _pos.X += step.X;
            else if (Walkable(_pos.X, _pos.Z + step.Z, _lastGround + MaxStep * 2f)) _pos.Z += step.Z;
            if (_reaction != null) { _reaction.X = _pos.X; _reaction.Y = _pos.Y; _reaction.Z = _pos.Z; }
            _stumble.Update(dt);
            if (!_stumble.Active) EndStumble();
        }

        void EndStumble()
        {
            _stumble.Reset();
            if (_reaction != null) { _osmosis.RemoveSource(ReactionId); _reaction = null; }
            _flags.Remove("staggered");
        }

        void UpdateDebris(float dt)
        {
            if (_flash > 0f) _flash = Math.Max(0f, _flash - 3.5f * dt);
            for (int i = _debris.Count - 1; i >= 0; i--)
            {
                var d = _debris[i];
                d.Life -= dt;
                if (d.Life <= 0f) { DropDebris(i); continue; }
                if (!d.Phys.IsNone)
                {
                    if (!_phys.IsAlive(d.Phys)) { _debris.RemoveAt(i); continue; }
                    d.P = _phys.GetPosition(d.Phys); d.V = _phys.GetVelocity(d.Phys);
                    continue;
                }
                if (d.Gravity) d.V.Y -= 9.8f * dt;
                d.P += d.V * dt;
                if (d.Ripple && WaterSurfaceAt(d.P.X, d.P.Z) < 0f) { DropDebris(i); continue; }      // a ring stops at the bank
                if (d.Gravity)
                {
                    float ground = HeightAt(d.P.X, d.P.Z) + d.Size;
                    if (d.P.Y < ground) { d.P.Y = ground; d.V = new Vector3(d.V.X * 0.55f, -d.V.Y * 0.3f, d.V.Z * 0.55f); }
                }
            }
        }

        // A ball is a voxel sphere (9 across) with a white band, so it matches the round collision shape and its rolling can be seen.
        VoxelPart _ballPart; Vector3 _ballCentre; float _ballMeshRadius;
        static VoxelPart BuildBallPart()
        {
            const int N = 9; const float C = 4f, R = 4.4f;
            var voxels = new List<(int, int, int, Color)>();
            for (int x = 0; x < N; x++) for (int y = 0; y < N; y++) for (int z = 0; z < N; z++)
                if ((x - C) * (x - C) + (y - C) * (y - C) + (z - C) * (z - C) <= R * R)
                    voxels.Add((x, y, z, y == 4 || x == 4 ? new Color(240, 238, 230) : new Color(230, 70, 60)));
            return VoxelPart.FromVoxels("ball", N, N, N, voxels, new Vector3(C, C, C));
        }

        void DrawBalls()
        {
            foreach (var d in _debris)
            {
                if (!d.Ball || d.Phys.IsNone || !_phys.IsAlive(d.Phys)) continue;
                if (_ballPart == null)
                {
                    _ballPart = BuildBallPart();
                    MeshBox(_ballPart, out _ballCentre, out var half);
                    _ballMeshRadius = half.X / Scale;
                }
                float fade = Math.Min(1f, d.Life / Math.Max(0.001f, d.MaxLife * 0.4f));
                var world = Matrix.CreateTranslation(-_ballCentre) * Matrix.CreateScale(d.Size / _ballMeshRadius * (0.4f + 0.6f * fade))
                    * Matrix.CreateFromQuaternion(_phys.GetOrientation(d.Phys)) * Matrix.CreateTranslation(d.P);
                VoxelFx.SetTint(Vector3.One); VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _ballPart.Vertices, 0, _ballPart.VertexCount, _ballPart.Indices, 0, _ballPart.Indices.Length / 3);
            }
        }

        // A crate is a voxel model (plank sides inside darker corner braces) of the size of its box body, turned with it. Wet and burning are a tint.
        VoxelPart _cratePart; Vector3 _crateCentre; float _crateMeshHalf;
        static VoxelPart BuildCratePart()
        {
            const int N = 8;
            var voxels = new List<(int, int, int, Color)>();
            for (int x = 0; x < N; x++) for (int y = 0; y < N; y++) for (int z = 0; z < N; z++)
            {
                int edges = (x == 0 || x == N - 1 ? 1 : 0) + (y == 0 || y == N - 1 ? 1 : 0) + (z == 0 || z == N - 1 ? 1 : 0);
                if (edges == 0) continue;                                                   // hollow: only the shell is drawn
                var plank = (y / 2) % 2 == 0 ? new Color(160, 106, 52) : new Color(142, 92, 45);
                voxels.Add((x, y, z, edges >= 2 ? new Color(96, 62, 32) : plank));
            }
            return VoxelPart.FromVoxels("crate", N, N, N, voxels, new Vector3((N - 1) * 0.5f));
        }

        void DrawCrates()
        {
            if (_cratePart == null)
            {
                _cratePart = BuildCratePart();
                MeshBox(_cratePart, out _crateCentre, out var half);
                _crateMeshHalf = half.X / Scale;
            }
            var wood = new Color(150, 98, 48).ToVector3();
            foreach (var c in _crates)
            {
                if (c.Body.Burnt || !_phys.IsAlive(c.Phys)) continue;
                var shade = c.Body.IsBurning ? new Color(255, 130, 40) : c.Body.Wet > 0 ? Color.Lerp(new Color(150, 98, 48), new Color(30, 60, 100), 0.4f * c.Body.Wet / 255f) : new Color(150, 98, 48);
                var world = Matrix.CreateTranslation(-_crateCentre) * Matrix.CreateScale(CrateRadius / _crateMeshHalf)
                    * Matrix.CreateFromQuaternion(_phys.GetOrientation(c.Phys)) * Matrix.CreateTranslation(_phys.GetPosition(c.Phys));
                VoxelFx.SetTint(shade.ToVector3() / wood); VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _cratePart.Vertices, 0, _cratePart.VertexCount, _cratePart.Indices, 0, _cratePart.Indices.Length / 3);
            }
            VoxelFx.SetTint(Vector3.One);
        }

        // Debris, sparks, smoke and paper are small voxel models: a few white shapes built once, tinted with each piece's colour and written into one buffer
        // (one draw call, nothing allocated while playing). A game could swap sprites in here later.
        enum DebrisShape { Chunk, Spark, Puff, Paper, Ripple }
        VoxelPart[] _debrisShapes; Vector3[] _shapeCentre; float[] _shapeHalf;
        VertexPositionNormalColor[] _debrisVerts; short[] _debrisIdx;
        const int MaxDebris = 320;

        static VoxelPart BuildDebrisShape(DebrisShape shape)
        {
            var v = new List<(int, int, int, Color)>();
            Color light = Color.White, dark = new Color(205, 205, 205);
            void Add(int x, int y, int z) => v.Add((x, y, z, (x + y + z) % 2 == 0 ? light : dark));
            switch (shape)
            {
                case DebrisShape.Chunk:                                    // a lumpy broken block
                    Add(0, 0, 0); Add(1, 0, 0); Add(2, 0, 1); Add(0, 0, 1); Add(1, 0, 1); Add(1, 1, 0); Add(1, 1, 1); Add(0, 1, 1); Add(2, 0, 0); Add(1, 2, 1); Add(1, 0, 2);
                    return VoxelPart.FromVoxels("chunk", 3, 3, 3, v, new Vector3(1f));
                case DebrisShape.Spark:                                    // a short streak along z, pointed along its flight
                    Add(0, 0, 0); Add(0, 0, 1); Add(0, 0, 2);
                    return VoxelPart.FromVoxels("spark", 1, 1, 3, v, new Vector3(0f, 0f, 1f));
                case DebrisShape.Puff:                                     // a rounded cloud for fire and smoke
                    for (int x = 0; x < 3; x++) for (int y = 0; y < 3; y++) for (int z = 0; z < 3; z++)
                        if (Math.Abs(x - 1) + Math.Abs(y - 1) + Math.Abs(z - 1) <= 2) Add(x, y, z);
                    return VoxelPart.FromVoxels("puff", 3, 3, 3, v, new Vector3(1f));
                case DebrisShape.Ripple:                                   // a flat tile of a ring on the water
                    Add(0, 0, 0); Add(1, 0, 0); Add(2, 0, 0);
                    return VoxelPart.FromVoxels("ripple", 3, 1, 1, v, new Vector3(1f, 0f, 0f));
                default:                                                   // a flat torn scrap of paper
                    for (int x = 0; x < 3; x++) for (int z = 0; z < 4; z++) if (!((x == 2 && z == 3) || (x == 0 && z == 0))) Add(x, 0, z);
                    return VoxelPart.FromVoxels("paper", 3, 1, 4, v, new Vector3(1f, 0f, 1.5f));
            }
        }

        void BuildDebrisShapes()
        {
            int count = Enum.GetValues<DebrisShape>().Length, verts = 0, indices = 0;
            _debrisShapes = new VoxelPart[count]; _shapeCentre = new Vector3[count]; _shapeHalf = new float[count];
            for (int i = 0; i < count; i++)
            {
                _debrisShapes[i] = BuildDebrisShape((DebrisShape)i);
                MeshBox(_debrisShapes[i], out _shapeCentre[i], out var half);
                _shapeHalf[i] = Math.Max(half.X, Math.Max(half.Y, half.Z)) / Scale;
                verts = Math.Max(verts, _debrisShapes[i].VertexCount); indices = Math.Max(indices, _debrisShapes[i].Indices.Length);
            }
            _debrisVerts = new VertexPositionNormalColor[MaxDebris * verts]; _debrisIdx = new short[MaxDebris * indices];
        }

        void DrawDebris()
        {
            if (_debrisShapes == null) BuildDebrisShapes();
            int nv = 0, ni = 0, drawn = 0;
            foreach (var d in _debris)
            {
                if (drawn >= MaxDebris) break;
                if (d.Ball) continue;
                var shape = d.Ripple ? DebrisShape.Ripple : d.Air ? DebrisShape.Paper : d.Size < 0.05f ? DebrisShape.Spark : d.Gravity ? DebrisShape.Chunk : DebrisShape.Puff;
                int k = (int)shape;
                var part = _debrisShapes[k];
                if (nv + part.VertexCount > short.MaxValue) break;                  // 16 bit indices
                Quaternion turn;
                if (!d.Phys.IsNone && _phys.IsAlive(d.Phys)) turn = _phys.GetOrientation(d.Phys);
                else if (shape == DebrisShape.Spark && d.V.LengthSquared() > 0.01f)
                {
                    var f = Vector3.Normalize(d.V);
                    turn = Quaternion.CreateFromYawPitchRoll(MathF.Atan2(f.X, f.Z), -MathF.Asin(MathHelper.Clamp(f.Y, -1f, 1f)), 0f);
                }
                else if (shape == DebrisShape.Ripple) turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(d.V.X, d.V.Z));       // lies across its way out
                else turn = Quaternion.CreateFromYawPitchRoll(d.P.X * 4f, d.P.Y * 3f, d.P.Z * 4f);        // tumbles as it travels, still when it stops
                float fade = Math.Min(1f, d.Life / Math.Max(0.001f, d.MaxLife * 0.4f));
                float scale = d.Size * (0.4f + 0.6f * fade) / _shapeHalf[k] * (shape == DebrisShape.Spark ? 2f : 1f);
                var tint = d.C.ToVector3();
                var source = part.Vertices; var idx = part.Indices;
                for (int i = 0; i < part.VertexCount; i++)
                {
                    ref var to = ref _debrisVerts[nv + i];
                    to.position = d.P + Vector3.Transform((source[i].position - _shapeCentre[k]) * scale, turn);
                    to.normal = Vector3.Transform(source[i].normal, turn);
                    to.color = new Color(source[i].color.ToVector3() * tint);
                }
                for (int i = 0; i < idx.Length; i++) _debrisIdx[ni + i] = (short)(nv + idx[i]);
                nv += part.VertexCount; ni += idx.Length; drawn++;
            }
            if (nv > 0)
            {
                VoxelFx.SetTint(Vector3.One); VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _debrisVerts, 0, nv, _debrisIdx, 0, ni / 3);
            }
        }

        void DrawGrenadesAndDebris()
        {
            if (_grenadePart != null)
                foreach (var g in _grenades)
                {
                    var world = Matrix.CreateTranslation(-_grenadePart.PivotInMesh) * Matrix.CreateScale(Scale) * Matrix.CreateRotationX(g.Spin) * Matrix.CreateTranslation(g.Pos);
                    VoxelFx.SetTint(Vector3.One); VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
                    GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _grenadePart.Vertices, 0, _grenadePart.VertexCount, _grenadePart.Indices, 0, _grenadePart.Indices.Length / 3);
                }
            DrawBalls();
            DrawDebris();
        }

        // Rebuilds everything: terrain (burnt grass, a burnt chair), water, crates, items, torch, wetness and the hero.
        void ResetWorld()
        {
            _run.Reset();
            if (_sitPhase != SitPhase.None) { _sitPhase = SitPhase.None; _sitS = 0f; _flags.Remove("seated"); _flags.Add("standing"); }
            _held = null; _flags.Add("handsFree"); _pickPhase = PickPhase.None; _reachW = 0f;
            for (int x = 0; x < World.X_SIZE; x++) for (int y = 0; y < World.Y_SIZE; y++) for (int z = 0; z < World.Z_SIZE; z++)
                if (World.GetVoxel(x, y, z).Active) World.SetVoxel(x, y, z, false, 0, VoxelType.Ground, Color.Black, Color.Black, 0);
            _tint.Clear(); _adapter.Clear(_fire); _fire.Reset();
            if (_torchEmitter != null) { _fire.RemoveEmitter(_torchEmitter); _torchEmitter = null; }
            _torchLit = false; _torchHeat.Enabled = false;
            foreach (var b in new List<ChemistryBody>(_chem.Bodies)) _chem.RemoveBody(b);
            if (_heroFire != null) { _fire.RemoveEmitter(_heroFire); _heroFire = null; }
            _flags.Remove("burning"); _flags.Remove("patting"); _pat.Reset();
            _chem.Reset(); _fluid.Reset(); ClearPhysics(); _crates.Clear(); _grenades.Clear(); _thrown.Clear(); _debris.Clear(); EndStumble(); _flash = 0f;
            _blocked.Clear(); BuildScene(); World.UpdateWorldMeshes();
            NewHeroBody();
            StartStream();
            for (int i = 0; i < 1200; i++) Clock.Advance(1.0 / 60.0);
            foreach (var it in _items) { it.Spent = false; it.Flying = false; it.Heading = it.HomeHeading; it.Source.X = it.HomeX; it.Source.Z = it.HomeZ; it.Source.Y = HeightAt(it.HomeX, it.HomeZ) + 0.1f; }
            Array.Clear(_wet, 0, _wet.Length);
            _pos = new Vector3(9.5f, HeightAt(9.5f, 16f), 16f); _yaw = MathF.PI / 2; _lastGround = _pos.Y;
        }

        readonly Dictionary<long, double> _steamLast = new Dictionary<long, double>();
        void OnSteam(int x, int y, int z)
        {
            // Fire beside water is put out and re-lit again and again (a torch keeps applying fire), so limit steam to one puff per column per 0.6 s.
            long key = (long)(uint)x | ((long)(uint)z << 20);
            if (_steamLast.TryGetValue(key, out double last) && _time - last < 0.6) return;
            _steamLast[key] = _time;
            if (_steamLast.Count > 400) _steamLast.Clear();
            Particles.Spawn(new Vector3((x + 0.5f) * Voxel.SIZE, (y + 1.2f) * Voxel.SIZE, (z + 0.5f) * Voxel.SIZE), new Vector3(0f, 0.03f, 0f), 0.25f, new Color(215, 220, 230), 800, false);
        }

        protected override void RegisterLights(VoxelWorld world)
        {
            if (_flash > 0f) world.AddPointLight(new VoxelWorld.PointLight { Position = _flashPos, Color = new Color(255, 170, 70), Radius = 14f, Intensity = 1.3f * _flash });
            _campEmitter?.RegisterPointLight(world);
            _torchEmitter?.RegisterPointLight(world);
            _adapter.RegisterPointLights(world);
        }

        // Where the held (or dropped) stick's free end is, in the world.
        Vector3 TorchTip()
        {
            var it = _items.First(i => i.Id == "stick1");
            if (it == _held) return Vector3.Transform(new Vector3(0, 0, 10.5f) * Voxel.SIZE, _heldWorld);
            var flying = it.Flying ? _thrown.Find(t => t.It == it) : null;
            if (flying != null) return flying.Pos + new Vector3(MathF.Sin(flying.Heading), 0f, MathF.Cos(flying.Heading)) * 0.5f;
            return new Vector3(it.Source.X, HeightAt(it.Source.X, it.Source.Z) + 0.1f, it.Source.Z) + new Vector3(MathF.Sin(it.Heading), 0f, MathF.Cos(it.Heading)) * 0.8f;
        }

        // The torch lights from the campfire, burns for a while, goes out in water, and sets fire to whatever flammable thing its flame touches.
        void UpdateTorch(float dt)
        {
            if (_held != null && !_heldWorldValid) return;      // the held item's frame is built during the first draw
            var tip = TorchTip();
            if (!_torchLit)
            {
                if (_held?.Id == "stick1" && Vector2.Distance(new Vector2(tip.X, tip.Z), new Vector2(CampPos.X, CampPos.Z)) < 1.1f && tip.Y < CampPos.Y + 2.8f && tip.Y > CampPos.Y - 0.7f) { _torchLit = true; _torchFuel = TorchBurnSeconds; Say("the torch catches"); }
            }
            else
            {
                _torchFuel -= dt;
                float surface = WaterSurfaceAt(tip.X, tip.Z);
                if (surface > 0f && tip.Y < surface) { _torchLit = false; Say("the water puts the torch out"); }
                else if (_torchFuel <= 0f) { _torchLit = false; Say("the torch burns out"); }
            }
            if (_torchLit && _torchEmitter == null)
            {
                _torchEmitter = _fire.AddEmitter(3, 4, 3, tip);
                _torchEmitter.CellWidth = _torchEmitter.CellHeight = _torchEmitter.LayerSpacing = 0.085f;
                _torchEmitter.ParticleScale = 0.1f; _torchEmitter.ParticleSpawnRate = 45f; _torchEmitter.MaxParticlesPerFrame = 4;
                _torchEmitter.LightRadius = 7f; _torchEmitter.LightRadiusOverdrive = 4f; _torchEmitter.LightIntensity = 0.5f; _torchEmitter.LightIntensityOverdrive = 0.4f;
                _torchEmitter.SourceStrength = 0.8f;
            }
            else if (!_torchLit && _torchEmitter != null) { _fire.RemoveEmitter(_torchEmitter); _torchEmitter = null; _torchHeat.Enabled = false; }
            if (_torchEmitter != null)
            {
                _torchEmitter.Position = tip; _torchHeat.Position = tip; _torchHeat.Enabled = true;
                if (_time >= _nextIgnite)
                {
                    _nextIgnite = _time + 0.4;
                    int ix = (int)MathF.Round(tip.X / Voxel.SIZE), iy = (int)MathF.Round(tip.Y / Voxel.SIZE), iz = (int)MathF.Round(tip.Z / Voxel.SIZE);
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 0; dy++) for (int dz = -1; dz <= 1; dz++) _chem.Apply("fire", ix + dx, iy + dy, iz + dz);
                    foreach (var c in _crates) if (!c.Body.Burnt && Vector3.Distance(c.Body.Position, tip) < CrateRadius + 0.25f) _chem.ApplyToBody("fire", c.Body);
                }
            }
        }


        // Surface of the water in the column under a world position, or -1 when there is none.
        float WaterSurfaceAt(float wx, float wz)
        {
            int ix = (int)MathF.Round(wx / Voxel.SIZE), iz = (int)MathF.Round(wz / Voxel.SIZE);
            for (int y = 31; y >= 0; y--)
            {
                int level = _fluid.Level(ix, y, iz);
                if (level > 0) return (y - 0.5f) * Voxel.SIZE + level / (float)FluidSim.MaxLevel * Voxel.SIZE;
                if (World.GetVoxel(ix, y, iz).Active) break;
            }
            return -1f;
        }

        // The hero is a kinematic capsule in the physics world. It carries himself along with _pos (the walk stays his own); the engine pushes what he walks into,
        // and reports every body he presses on so his speed can drop with the mass (PushResistance, design decision 4).
        void SyncHeroPhysics(float dt)
        {
            float halfLength = (HeroHeight - 2f * HeroRadius) * 0.5f;
            var centre = _pos + new Vector3(0f, HeroHeight * 0.5f, 0f);
            if (_heroPhys.IsNone || !_phys.IsAlive(_heroPhys))
            {
                _heroPhys = _phys.Create(BodySpec.Capsule(HeroRadius, halfLength, centre) with { Kinematic = true });
                _heroPhysPrev = centre;
            }
            var vel = dt > 0f ? (centre - _heroPhysPrev) / dt : Vector3.Zero;
            _heroPhysPrev = centre;
            _phys.SetPose(_heroPhys, centre, Quaternion.Identity); _phys.SetVelocity(_heroPhys, vel);
        }

        // How much the heavy things in front of him slow him. Judged just before he touches them (not from the contacts after): a kinematic body shoves anything at its
        // full speed on first touch, and the thing then slides out of contact, so reacting late lets him bat even a very heavy chest along.
        void PushCrates()
        {
            bool adult = _who == 0; _pushScale = 1f; _pushDir = Vector2.Zero;
            foreach (var c in _crates)
                if (!c.Body.Burnt && _phys.IsAlive(c.Phys)) Resist(c.Phys, new Vector3(CrateRadius), adult ? AdultPushStrength : ChildPushStrength);
            foreach (var it in _items)
                if (it.Id == "chest1" && !it.Rest.IsNone && _phys.IsAlive(it.Rest)) Resist(it.Rest, it.BoxHalf, adult ? AdultChestStrength : ChildChestStrength);
            if (_trace && _frame % 30 == 0 && _pushScale < 1f) Console.WriteLine($"push scale {_pushScale:0.00}");
        }

        void Resist(PhysicsBody body, Vector3 half, float strength)
        {
            const float Reach = 0.12f;                                          // a few steps of walking: slowed before the capsule arrives
            var centre = _phys.GetPosition(body);
            if (centre.Y + half.Y < _pos.Y + 0.05f || centre.Y - half.Y > _pos.Y + HeroHeight) return;       // under his feet or over his head
            var q = _phys.GetOrientation(body);
            var at = new Vector3(_pos.X, MathHelper.Clamp(centre.Y, _pos.Y + HeroRadius, _pos.Y + HeroHeight - HeroRadius), _pos.Z);
            var local = Vector3.Transform(at - centre, Quaternion.Conjugate(q));
            var closest = centre + Vector3.Transform(Vector3.Clamp(local, -half, half), q);
            var flat = new Vector2(closest.X - at.X, closest.Z - at.Z);
            if (flat.Length() - HeroRadius > Reach) return;
            if (flat.LengthSquared() < 1e-4f) flat = new Vector2(centre.X - at.X, centre.Z - at.Z);
            if (flat.LengthSquared() < 1e-6f) return;
            float s = PushResistance.SpeedScale(_phys.GetMass(body), strength);
            if (s < _pushScale) { _pushScale = s; _pushDir = Vector2.Normalize(flat); }
        }

        // Crates: the physics does gravity, contact and friction; the water adds buoyancy and drag (the fluid coupler) as an impulse each frame.
        // The water and the air act on the crates inside the engine; only burning them away is the game's.
        void UpdateCrates(float dt)
        {
            foreach (var c in _crates)
                if (c.Body.Burnt && _phys.IsAlive(c.Phys)) _phys.Remove(c.Phys);
        }

        // Where the mouse ray first meets the terrain (the surface point, not the voxel centre).
        bool PickGround(MouseState m, out Vector3 hit)
        {
            var vp = GraphicsDevice.Viewport;
            var near = vp.Unproject(new Vector3(m.X, m.Y, 0f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var far = vp.Unproject(new Vector3(m.X, m.Y, 1f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var dir = Vector3.Normalize(far - near);
            for (float t = 0f; t < 250f; t += 0.1f)
            {
                var p = near + dir * t;
                int x = (int)MathF.Round(p.X / Voxel.SIZE), y = (int)MathF.Round(p.Y / Voxel.SIZE), z = (int)MathF.Round(p.Z / Voxel.SIZE);
                if (x < 0 || y < 0 || z < 0 || x >= World.X_SIZE || y >= World.Y_SIZE || z >= World.Z_SIZE) continue;
                if (World.GetVoxel(x, y, z).Active && !IsLeaves(x, y, z)) { hit = p; return true; }
            }
            hit = Vector3.Zero; return false;
        }

        // Where a socket of a lying item is in the world (the item rests heading-rotated on the ground at its lift).
        Vector3 LyingSocket(Item it, string socket)
        {
            var cells = it.Sockets.TryGetValue(socket, out var c) ? c : Vector3.Zero;
            return Vector3.Transform(cells * Voxel.SIZE, Matrix.CreateScale(Scale) * Matrix.CreateRotationY(it.Heading) * Matrix.CreateTranslation(it.Source.X, RestBase(it) + it.RestLift, it.Source.Z));
        }

        void StartPick(Item it) { _pickItem = it; _pickPhase = PickPhase.Approach; _pickTimer = 0f; }

        // Sets how far to lean and crouch from how high the item is against the shoulder. A table-height item needs the arm and a lean but no knee bend; a floor item
        // needs both. (extra: how much lower than a comfortable reach the hand must go.)
        void BeginReach()
        {
            var it = _pickItem;
            float itemH = RestBase(it) + it.RestLift - _pos.Y;
            float extra = Math.Max(0f, (Me.ShoulderH - itemH) - Me.ArmLen * 0.8f);
            _reachLean = Math.Clamp(extra / 0.9f, 0f, 1f) * (it.TwoHanded ? 0.85f : 0.75f);
            _reachCrouch = Math.Clamp((extra - 0.5f) / 0.8f, 0f, 1f);
            _pickPhase = PickPhase.Reach; _pickT = 0f;
            Telemetry.Event("reach", $"{it.Id} height {itemH:0.00} lean {_reachLean:0.00} crouch {_reachCrouch:0.00}");
        }

        // A row of rubber balls and a crate with the same bounce, dropped from 3 m in front of the hero, to compare the two bounce modes.
        void DropBalls()
        {
            var fwd = new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw)); var side = new Vector3(fwd.Z, 0f, -fwd.X);
            var centre = _pos + fwd * 1.6f + new Vector3(0f, 3f, 0f);
            for (int i = -1; i <= 1; i++)
            {
                var at = centre + side * (i * 0.7f);
                _debris.Add(new Debris { P = at, C = new Color(230, 70, 60), Size = 0.2f, Life = 12f, MaxLife = 12f, Gravity = true, Ball = true,
                    Phys = _phys.Create(BodySpec.Sphere(0.2f, at) with { Mass = 0.5f, Displacement = 4f / 3f * MathF.PI * 0.008f, Material = MaterialId("rubber"), Expendable = true, AngularDamping = 0.3f }) });
            }
        }

        // The sparks you see; what they light is decided by the chemistry (the coupler has already done it).
        void OnStrike(ImpactStrike k)
        {
            for (int i = 0; i < 8; i++)
                SpawnDebris(k.Point + k.Normal * 0.05f, k.Normal * _rng.NextFloat(0.8f, 2.2f) + new Vector3(_rng.NextFloat(-1.6f, 1.6f), _rng.NextFloat(0.3f, 2f), _rng.NextFloat(-1.6f, 1.6f)), new Color(255, 230, 150), 0.03f, 0.35f, true);
            Telemetry.Event("spark", $"{k.Point.X:0.00},{k.Point.Y:0.00},{k.Point.Z:0.00} speed {k.ApproachSpeed:0.0} lit {k.Lit}");
            if (_trace) Console.WriteLine($"spark at {k.Point.X:0.00},{k.Point.Y:0.00},{k.Point.Z:0.00} speed {k.ApproachSpeed:0.0} lit {k.Lit}");
            if (k.Lit > 0) Say("a spark caught");
        }

        void Say(string text) { _message = text; _messageTicks = 90; }
        float Dist(Item i) => MathF.Sqrt((i.Source.X - _pos.X) * (i.Source.X - _pos.X) + (i.Source.Z - _pos.Z) * (i.Source.Z - _pos.Z));

        void Take(Item it)
        {
            _reloading = false; _held = it; _heldWorldValid = false; it.Source.X = _pos.X; it.Source.Y = _pos.Y; it.Source.Z = _pos.Z; _flags.Remove("handsFree");
        }

        void Drop()
        {
            _reloading = false;
            var it = _held; _held = null;
            float x = _pos.X + MathF.Sin(_yaw) * 0.8f, z = _pos.Z + MathF.Cos(_yaw) * 0.8f;
            if (!Walkable(x, z, _lastGround)) { x = _pos.X; z = _pos.Z; }
            // A dropped item falls from the hands like anything else: it drops through the air, sinks through water (with drag) and settles on whatever is below.
            var start = new Vector3(x, _pos.Y + Math.Max(1.0f, it.BallRadius + 0.6f), z);
            it.Flying = true; it.Source.X = start.X; it.Source.Y = start.Y; it.Source.Z = start.Z;
            AddThrown(it, start, new Vector3(MathF.Sin(_yaw) * 0.3f, 0f, MathF.Cos(_yaw) * 0.3f), _yaw, true);
            _flags.Add("handsFree");
        }

        // A shot: a muzzle flash, then the bullet is traced along the barrel in small steps until it meets terrain, a crate or water. The rate comes from
        // the package's cooldown, not from this code. What a hit does is local: chips and sparks and a scorch on terrain (and sometimes a flame on grass),
        // a shove and splinters on a crate, a splash on water. The tracer particle flies exactly as far as the bullet did.
        void Fire()
        {
            var muzzle = Vector3.Transform(new Vector3(0, 0.5f, _held.Muzzle) * Voxel.SIZE, _heldWorld);
            var dir = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, _heldWorld));
            Particles.Spawn(muzzle, Vector3.Zero, 0.35f, new Color(255, 220, 120), 70, false);
            const float Range = 40f, Step = 0.12f;
            float travelled = Range;
            for (float t = 0.2f; t < Range; t += Step * 0.7f)
            {
                var p = muzzle + dir * t;
                int ix = (int)MathF.Round(p.X / Voxel.SIZE), iy = (int)MathF.Round(p.Y / Voxel.SIZE), iz = (int)MathF.Round(p.Z / Voxel.SIZE);
                if (ix < 0 || iy < 0 || iz < 0 || ix >= World.X_SIZE || iy >= World.Y_SIZE || iz >= World.Z_SIZE) { travelled = t; break; }
                Crate hitCrate = null;
                foreach (var c in _crates) if (!c.Body.Burnt && Vector3.Distance(p, c.Body.Position) < CrateRadius) { hitCrate = c; break; }
                if (hitCrate != null) { travelled = t; ShotHitsCrate(hitCrate, p, dir); break; }
                if (World.GetVoxel(ix, iy, iz).Active) { travelled = t; ShotHitsVoxel(ix, iy, iz, p, dir); break; }
                if (ThroneSolidAt(p)) { travelled = t; ShotHitsThrone(p, dir); break; }
                float surface = WaterSurfaceAt(p.X, p.Z);
                if (surface > 0f && p.Y < surface) { travelled = t; ShotHitsWater(p); break; }
            }
            Particles.Spawn(muzzle, dir * 0.5f, 0.14f, new Color(255, 245, 190), Math.Max(40.0, travelled / 30.0 * 1000.0), false);      // particle speeds are per frame
        }

        void ShotHitsVoxel(int ix, int iy, int iz, Vector3 p, Vector3 dir)
        {
            var v = World.GetVoxel(ix, iy, iz);
            var colour = new Color(v.TR, v.TG, v.TB);
            for (int i = 0; i < 4; i++)                                                      // bright sparks, thrown back off the surface
                SpawnDebris(p, -dir * 1.2f + new Vector3(_rng.NextFloat(-1.5f, 1.5f), _rng.NextFloat(0.5f, 2.2f), _rng.NextFloat(-1.5f, 1.5f)), new Color(255, 225, 140), 0.03f, 0.25f, true);
            for (int i = 0; i < 3; i++)                                                      // chips of whatever it hit, in its own colour
                SpawnDebris(p, -dir * 0.8f + new Vector3(_rng.NextFloat(-1.2f, 1.2f), _rng.NextFloat(0.6f, 2.0f), _rng.NextFloat(-1.2f, 1.2f)), colour, 0.05f, 0.9f, true);
            // What the axe can cut, bullets wear away too (the material's chopHits; the damage is shared).
            var cut = _cutter.Hit(ix, iy, iz);
            if (_trace) Console.WriteLine($"shot f{_frame} cell {ix},{iy},{iz} material {v.Material} {cut}");
            if (cut == CutResult.Removed)
            {
                for (int i = 0; i < 8; i++)
                    SpawnDebris(p, dir * _rng.NextFloat(0.5f, 1.5f) + new Vector3(_rng.NextFloat(-1f, 1f), _rng.NextFloat(0.4f, 1.8f), _rng.NextFloat(-1f, 1f)), colour, _rng.NextFloat(0.06f, 0.1f), 1.1f, true);
                Telemetry.Event("shot hit", $"voxel {ix},{iy},{iz} removed");
                TrunkCut(ix, iy, iz, v.Material);
                return;
            }
            bool burning = _chem.IsBurning(ix, iy, iz) || _chem.WetLevel(ix, iy, iz) > 0;
            if (!burning && v.TR + v.TG + v.TB > 150)                                       // a scorch mark: the voxel darkens a little with every hit
                World.SetVoxel(ix, iy, iz, true, v.Destructable, v.Type,
                    new Color((int)(v.TR * 0.8f), (int)(v.TG * 0.8f), (int)(v.TB * 0.8f)), new Color((int)(v.SR * 0.8f), (int)(v.SG * 0.8f), (int)(v.SB * 0.8f)), v.Material);
            if (_rng.NextFloat() < 0.25f) _chem.Apply("fire", ix, iy, iz);                  // grass and wood sometimes catch (the rules decide what can)
            Telemetry.Event("shot hit", $"voxel {ix},{iy},{iz}");
        }

        void ShotHitsThrone(Vector3 p, Vector3 dir)
        {
            for (int i = 0; i < 6; i++)                                                      // bright sparks off the steel; it is not scarred
                SpawnDebris(p, -dir * 1.4f + new Vector3(_rng.NextFloat(-1.8f, 1.8f), _rng.NextFloat(0.5f, 2.4f), _rng.NextFloat(-1.8f, 1.8f)), new Color(255, 235, 170), 0.03f, 0.3f, true);
            Telemetry.Event("shot hit", "throne");
        }

        void ShotHitsCrate(Crate c, Vector3 p, Vector3 dir)
        {
            if (_phys.IsAlive(c.Phys)) _phys.ApplyImpulse(c.Phys, dir * (2.5f * _phys.GetMass(c.Phys)));
            for (int i = 0; i < 5; i++)
                SpawnDebris(p, -dir * 0.6f + new Vector3(_rng.NextFloat(-1.2f, 1.2f), _rng.NextFloat(0.5f, 2.0f), _rng.NextFloat(-1.2f, 1.2f)), new Color(150, 98, 48), 0.05f, 0.9f, true);
            Telemetry.Event("shot hit", "crate");
        }

        void ShotHitsWater(Vector3 p)
        {
            for (int i = 0; i < 7; i++)
                SpawnDebris(p, new Vector3(_rng.NextFloat(-0.8f, 0.8f), _rng.NextFloat(1.2f, 2.8f), _rng.NextFloat(-0.8f, 0.8f)), new Color(150, 200, 255), 0.04f, 0.55f, true);
            Telemetry.Event("shot hit", "water");
        }

        // Click (or hold) to swing: the axe goes up, comes down fast, and eases back. The blade lands at ChopHitAt.
        void UpdateChop(bool trigger, float dt)
        {
            bool able = _held != null && _held.Chops && !_sitting && !_picking && !_placing;
            if (!able) { _chopTime = -1f; _chopRaise = _chopDown = 0f; return; }
            if (_chopTime < 0f && trigger && Granted("tool.chop") && _cooldowns.TryUse("tool.chop", _time)) { _chopTime = 0f; _chopAim = _aimTarget; }
            if (_chopTime < 0f) return;
            float before = _chopTime; _chopTime += dt;
            if (before < ChopHitAt && _chopTime >= ChopHitAt) ChopHit();
            float t = _chopTime;
            _chopRaise = t < ChopRaiseEnd ? MathHelper.SmoothStep(0f, 1f, t / ChopRaiseEnd) : t < ChopHitAt ? 1f - (t - ChopRaiseEnd) / (ChopHitAt - ChopRaiseEnd) : 0f;
            _chopDown = t < ChopRaiseEnd ? 0f : t < ChopHitAt ? (t - ChopRaiseEnd) / (ChopHitAt - ChopRaiseEnd) : 1f - MathHelper.SmoothStep(0f, 1f, (t - ChopHitAt) / (ChopEnd - ChopHitAt));
            if (_chopTime >= ChopEnd) { _chopTime = -1f; _chopRaise = _chopDown = 0f; }
        }

        // The item's frame while held: a ready position in front of the chest, riding on the spine joint.
        Matrix HeldFrame(Item it, Matrix root)
        {
            _rig.EvaluateJoints(_pose, root, _scratch);
            float f = _armCells / 10f;
            var origin = (it.HoldCells.HasValue ? it.HoldCells.Value * f : new Vector3(_shoulderRCells.X * 0.35f, _shoulderRCells.Y - 2f * f, 5f * f)) * Voxel.SIZE;
            float pitch = it.Pitch + (it.Gun ? _aimPitch : 0f);
            if (it.UseCells.HasValue && _useBlend > 0.001f) { origin = Vector3.Lerp(origin, it.UseCells.Value * f * Voxel.SIZE, _useBlend); pitch = MathHelper.Lerp(pitch, it.UsePitch, _useBlend); }
            if (it.Chops && _chopTime >= 0f)
            {
                var raised = new Vector3(3f, 9f, 2f) * f * Voxel.SIZE; var struck = new Vector3(3f, -1.5f, 8.5f) * f * Voxel.SIZE;
                var from = origin;
                origin = from + (raised - from) * _chopRaise + (struck - from) * _chopDown;
                pitch += (-1.9f - it.Pitch) * _chopRaise + (0.9f - it.Pitch) * _chopDown;
            }
            return Matrix.CreateRotationX(pitch) * Matrix.CreateTranslation(origin) * _scratch[_spine];
        }

        Matrix Root => Matrix.CreateScale(Scale) * Matrix.CreateRotationY(_yaw) * Matrix.CreateTranslation(_pos);

        // Plants each foot on the voxel surface beneath it. A foot that would sink is lifted onto the surface with IK; the body drops first
        // if the leg cannot reach.
        // Stepping down, the foot about to land on a lower step points its toes at it and lands on them, the heel rolling down after: the pitch follows the drop to the step
        // below (38 degrees for a half unit), builds over the last quarter second before the clip puts the foot down and rolls off over a tenth after it.
        readonly float[] _toesPitch = new float[2];
        // The stairs of the demo (two steps, voxel indices), for the wet and soapy test flags.
        // The hero as something that can burn: a cloth body that follows him. His wetness stays per part (it tints each part), and the average is what the body sees.
        void NewHeroBody()
        {
            if (!_defs.TryMaterial("cloth", out var cloth)) return;
            _heroBody = new ChemistryBody(_pos + new Vector3(0f, 1.45f, 0f), 0.4f, cloth.Id) { Height = 2.9f, WetManaged = true, Tag = "hero" };
            _chem.AddBody(_heroBody);
            if (_torchHeat != null) _torchHeat.Owner = _heroBody;      // the torch he holds never warms him
        }

        void SyncHero()
        {
            if (_heroBody == null) return;
            float h = _who == 0 ? 2.9f : 2.0f;
            _heroBody.Height = h; _heroBody.Radius = _who == 0 ? 0.4f : 0.3f;
            _heroBody.Position = _pos + new Vector3(0f, h * 0.5f, 0f);
            _heroBody.Wet = (byte)Math.Clamp((int)MathF.Round(AverageWet() * 255f), 0, 255);
            if (_heroBody.IsBurning && _waterDepth > 0.5f) { _chem.ApplyToBody("water", _heroBody); Say("the water puts him out"); }
            _pat.Update(_dt, _heroBody.IsBurning && !_sitting, _heroBody.FireLevel);
            if (_pat.Patting) _flags.Add("patting"); else _flags.Remove("patting");
            if (_heroFire != null) _heroFire.Position = _pos + new Vector3(0f, Math.Max(0.3f, _heroBody.FireLevel * h * 0.9f), 0f);
        }

        void OnBodyBurning(ChemistryBody b, bool on)
        {
            if (b != _heroBody) return;
            if (on)
            {
                _flags.Add("burning"); Say("HE IS ON FIRE! Into the stream!");
                _heroFire = _fire.AddEmitter(3, 4, 3, _heroBody.Position);
                _heroFire.CellWidth = _heroFire.CellHeight = _heroFire.LayerSpacing = 0.1f;
                _heroFire.ParticleScale = 0.12f; _heroFire.ParticleSpawnRate = 60f; _heroFire.MaxParticlesPerFrame = 4;
                _heroFire.LightRadius = 6f; _heroFire.LightRadiusOverdrive = 3f; _heroFire.LightIntensity = 0.45f; _heroFire.LightIntensityOverdrive = 0.35f; _heroFire.SourceStrength = 0.9f;
            }
            else
            {
                _flags.Remove("burning"); if (!_heroBody.Burnt) Say("the fire is out");
                if (_heroFire != null) { _fire.RemoveEmitter(_heroFire); _heroFire = null; }
            }
        }

        void SpawnScraps()
        {
            for (int i = 0; i < 14; i++)
            {
                var o = new Vector3((_rng.NextFloat() - 0.5f) * 0.6f, 0.2f + _rng.NextFloat() * 0.5f, (_rng.NextFloat() - 0.5f) * 0.6f);
                if (_debris.Count >= MaxDebris) DropDebris(0);
                var at = CampPos + o;
                var scrap = _phys.Create(BodySpec.Sphere(0.07f, at) with { Mass = 0.004f, DragArea = 0.04f, Expendable = true, LinearDamping = 0.2f, AngularDamping = 0.5f });
                _debris.Add(new Debris { P = at, V = Vector3.Zero, C = new Color(238, 232, 214), Size = 0.07f, Life = 30f, MaxLife = 30f, Gravity = true, Air = true, Phys = scrap });
            }
        }

        void CoatStairs(string element)
        {
            for (int s = 1; s <= 2; s++)
                for (int x = PlateauX - 2 * (3 - s); x < PlateauX - 2 * (3 - s) + 2; x++) for (int z = 28; z < 36; z++)
                    if (element == null) _chem.Dry(x, GroundTop + s, z); else _chem.Apply(element, x, GroundTop + s, z);
        }

        // One check per footfall: the foot that has just touched down, the speed and turn the hero has, the slope there and the grip there.
        void UpdateSlip()
        {
            if (_frame % 10 == 0) { if (_wetStairs) CoatStairs("water"); if (_soapStairs) CoatStairs("soap"); }
            _turnRate = _dt > 0f ? MathHelper.WrapAngle(_yaw - _prevYaw) / _dt : 0f; _prevYaw = _yaw;
            var c = Me.WalkContacts;
            if (!_moving || _sitting || c == null || c.CycleSeconds < 0.1f) { _footfalls.Reset(); return; }
            if (!_footfalls.Update(c, _walk.Time, out bool left, out bool right)) return;
            float speed = _rootVel.Length(); if (speed < 0.05f) return;
            // Where the foot that has just landed is (last frame's pose is close enough at the moment of touchdown).
            _rig.EvaluateJoints(_pose, Root, _scratch);
            var foot = _scratch[_rig.IndexOf(left ? "ankleL" : "ankleR")].Translation;
            var dir = _rootVel / speed; float h = HeightAt(foot.X, foot.Z);
            float mu = _grip.TryGrip(foot.X, foot.Z, h, out float g) ? g : 0f;
            _slip.Footfall((float)_time, speed, _turnRate, GroundSlope.Down(_probe, new Vector3(foot.X, h, foot.Z), dir, 1f), mu);
        }

        void ToesFirstLanding(Matrix root)
        {
            var c = Me.WalkContacts; if (c == null || c.CycleSeconds < 0.1f) return;
            float rate = Math.Max(0.1f, _walk.TimeScale); var inv = Matrix.Invert(root);
            _rig.EvaluateJoints(_pose, root, _scratch);
            var anklePos = new[] { _scratch[_rig.IndexOf("ankleL")].Translation, _scratch[_rig.IndexOf("ankleR")].Translation };
            var pitches = _toesPitch;
            for (int f = 0; f < 2; f++)
            {
                pitches[f] = 0f; bool left = f == 0; float to = c.SecondsToPlanted(left, _walk.Time) / rate;
                if (float.IsInfinity(to) || to <= 0f) to = c.Planted(left, _walk.Time) ? -c.SecondsSincePlanted(left, _walk.Time) / rate : to;
                if (float.IsInfinity(to)) continue;
                var a = anklePos[f]; var o = anklePos[1 - f];
                float mine = HeightAt(a.X + _rootVel.X * Math.Max(0f, to), a.Z + _rootVel.Z * Math.Max(0f, to)), other = HeightAt(o.X, o.Z);       // the step this foot will land on, and the step the other foot stands on
                pitches[f] = FootPitch.DescentDegrees(other - mine, to);
            }
            for (int f = 0; f < 2; f++)
            {
                if (pitches[f] < 0.5f) continue;
                int ankle = _rig.IndexOf(f == 0 ? "ankleL" : "ankleR"), knee = _rig.IndexOf(f == 0 ? "kneeL" : "kneeR");
                // Never so far that the toe goes into the step: back off until it clears (the ankle is not moved).
                float deg = pitches[f], ar = _ankleRest * Scale;
                for (int tries = 0; tries < 8; tries++)
                {
                    FootPitch.Set(_rig, _pose, root, _scratch, knee, ankle, MathHelper.ToRadians(deg), 1f);
                    _rig.EvaluateJoints(_pose, root, _scratch);
                    var j = _scratch[ankle]; var toe = Vector3.Transform(new Vector3(0f, -_ankleRest, FootPitch.ToeRig), j); var heel = Vector3.Transform(new Vector3(0f, -_ankleRest, FootPitch.HeelRig), j);
                    if (toe.Y >= HeightAt(toe.X, toe.Z) - 0.005f && heel.Y >= HeightAt(heel.X, heel.Z) - 0.005f) break;
                    deg *= 0.7f;
                }
            }
        }

        void PlantFeet(Matrix root)
        {
            var legs = new[] { (ik: _legL, ankle: _rig.IndexOf("ankleL"), hip: _rig.IndexOf("hipL")), (ik: _legR, ankle: _rig.IndexOf("ankleR"), hip: _rig.IndexOf("hipR")) };
            var targets = new Vector3?[2]; float drop = 0f;
            for (int l = 0; l < 2; l++)
            {
                _rig.EvaluateJoints(_pose, root, _scratch);
                var a = _scratch[legs[l].ankle].Translation;
                float ground = HeightAt(a.X, a.Z) + _ankleRest * Scale;
                if (a.Y >= ground) continue;
                targets[l] = new Vector3(a.X, ground, a.Z);
                drop = Math.Max(drop, legs[l].ik.DropNeeded(_pose, root, targets[l].Value, _scratch));
            }
            if (drop > 0f) _pose.RootTranslation += new Vector3(0, -drop / Scale, 0);
            var inv = Matrix.Invert(root);
            for (int l = 0; l < 2; l++)
            {
                if (targets[l] == null) continue;
                _rig.EvaluateJoints(_pose, root, _scratch);
                var hipLocal = Vector3.Transform(_scratch[legs[l].hip].Translation, inv);
                var pole = Vector3.Transform(hipLocal + new Vector3(0, -0.3f, 3f), root);
                legs[l].ik.Solve(_pose, root, targets[l].Value, pole, 1f, _scratch);
            }
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            var root = Root;
            _anim.Evaluate(_pose);
            if (_sitting)
            {
                // The hips travel from standing height to the pelvis resting on the seat as the lowering progresses; the feet are planted below (the legs fold
              // as the sit layer fades in) and the body leans forward during the move, the way people do.
                float e = Ease(_sitS);
                _rig.EvaluateJoints(_pose, root, _scratch);
                float hipsY = _scratch[_rig.IndexOf("hips")].Translation.Y;
                float standHips = PlateauSurface + (hipsY - _pos.Y);
                float wanted = MathHelper.Lerp(standHips, SeatPos.Y + Me.PelvisDrop, e);
                _pose.RootTranslation += new Vector3(0, (wanted - hipsY) / Scale, 0);
                int sp = _spine;
                _pose.Rotations[sp] = Quaternion.Normalize(Quaternion.Concatenate(_pose.Rotations[sp], Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.34f * MathF.Sin(MathF.PI * e))));
            }
            if (_useBlend > 0.001f && _held != null && _held.UseCells.HasValue)
            {
                // Touching the torch to the ground: a lean and a little bend of the knees to get it down there.
                float u = _useBlend;
                void BendU(string joint, float angle) { int j = _rig.IndexOf(joint); _pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(_pose.Rotations[j], Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle))); }
                BendU("spine", 0.38f * u); BendU("neck", -0.2f * u);
                foreach (var side in new[] { "L", "R" }) { BendU("hip" + side, -0.45f * u); BendU("knee" + side, 0.9f * u); BendU("ankle" + side, -0.42f * u); }
                _pose.RootTranslation += new Vector3(0, -0.5f * u, 0);
            }
            if (_chopRaise + _chopDown > 0.001f)
            {
                // The swing: back as the axe goes up, over and a little down as it lands.
                void BendC(string joint, float angle) { int j = _rig.IndexOf(joint); _pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(_pose.Rotations[j], Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle))); }
                BendC("spine", 0.45f * _chopDown - 0.18f * _chopRaise);
                foreach (var side in new[] { "L", "R" }) { BendC("hip" + side, -0.2f * _chopDown); BendC("knee" + side, 0.4f * _chopDown); BendC("ankle" + side, -0.2f * _chopDown); }
                _pose.RootTranslation += new Vector3(0, -0.2f * _chopDown, 0);
            }
            if (_burden > 0.001f)
            {
                // Carrying something heavy: the knees bend, the hips go forward a little and the ankles tilt to keep the feet flat, and the body drops to match
                // (the arched back and the arms come from the carry_heavy animation tag). Added to whatever the walk or idle is doing.
                foreach (var (joint, angle) in new[] { ("hipL", -0.30f), ("hipR", -0.30f), ("kneeL", 0.62f), ("kneeR", 0.62f), ("ankleL", -0.28f), ("ankleR", -0.28f) })
                {
                    int j = _rig.IndexOf(joint);
                    _pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(_pose.Rotations[j], Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle * _burden)));
                }
                _pose.RootTranslation += new Vector3(0, -0.36f * _burden, 0);
            }
            if ((_picking && _pickItem != null || _placing) && _reachW > 0.001f)
            {
                // Reaching or putting down: the spine leans in proportion to how far down the item is; the knees bend only when it is low (a table-height item gets the lean and the
                // arm but no crouch); the head stays looking at the item; the body drops with the knees.
                float lean = _reachLean * _reachW, crouch = _reachCrouch * _reachW;
                void Bend(string joint, float angle) { int j = _rig.IndexOf(joint); _pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(_pose.Rotations[j], Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle))); }
                Bend("spine", lean); Bend("neck", -lean * 0.55f);
                if (crouch > 0.001f)
                {
                    foreach (var side in new[] { "L", "R" }) { Bend("hip" + side, -0.80f * crouch); Bend("knee" + side, 1.55f * crouch); Bend("ankle" + side, -0.75f * crouch); }
                    _pose.RootTranslation += new Vector3(0, -1.2f * crouch, 0);
                }
            }
            if (!_sitting) _run.Apply(_pose, _spine, _rig.IndexOf("elbowL"), _rig.IndexOf("elbowR"), _held == null);
            if (!_sitting) _pat.ApplyBend(_pose, _spine);
            _stumble.ApplyBody(_pose, _spine, _rig.IndexOf("neck"), _yaw);
            _leanW += ((_footLock && ((FootStepSolver)Me.FootSolver).FeetOnOneStep ? 0f : 1f) - _leanW) * Math.Min(1f, _dt / 0.25f);       // feet together on a step is standing on the flat: no lean
            if (_footLock && !_sitting && MathF.Abs(_grade.LeanPitch * _leanW) > 1e-4f)
            {
                // The gradient lean: forward going up, a little back going down (slopes and stairs alike), added to whatever the spine is doing.
                int sp = _spine; _pose.Rotations[sp] = Quaternion.Normalize(Quaternion.Concatenate(_pose.Rotations[sp], Quaternion.CreateFromAxisAngle(Vector3.UnitX, _grade.LeanPitch * _leanW)));
            }
            if (_stumble.Active)
            {
                Me.FootSolver.Reset();
                _stumble.ApplyLegs(_rig, _pose, root, _scratch, _legL, _legR, _groundHeight, _ankleRest * Scale, Scale, _dt);
            }
            else if (_footLock && !_sitting)
            {
                // Plant and lock: while walking the contacts come from the walk clip's own data at the walk layer's time; standing still, both feet are planted.
                var contacts = _moving ? (IContactSource)Me.WalkContacts : _standing;
                Me.FootSolver.Apply(_pose, new FootFrame(root, _probe, Scale, _dt, _walk.Time, _walk.TimeScale, contacts, Me.WalkClip, _rootVel), _scratch);
            }
            else { if (_footLock) Me.FootSolver.Reset(); PlantFeet(root); if (_moving && !_sitting) ToesFirstLanding(root); }
            if (_trace && _frame % 30 == 0)
            {
                _rig.EvaluateJoints(_pose, root, _scratch);
                float Knee(string side) { var h = _scratch[_rig.IndexOf("hip" + side)].Translation; var k = _scratch[_rig.IndexOf("knee" + side)].Translation; var an = _scratch[_rig.IndexOf("ankle" + side)].Translation; return MathHelper.ToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(k - h), Vector3.Normalize(an - k)), -1f, 1f))); }
                Console.WriteLine($"legs f{_frame} footPlacement {_footLock} kneeL {Knee("L"):0} kneeR {Knee("R"):0} hips above ground {_scratch[_rig.IndexOf("hips")].Translation.Y - _lastGround:0.000} ankleL above ground {_scratch[_rig.IndexOf("ankleL")].Translation.Y - _lastGround:0.000} fwd {Vector3.Dot(_scratch[_rig.IndexOf("ankleL")].Translation - _scratch[_rig.IndexOf("hipL")].Translation, new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw))):0.00} hipJointAbove {_scratch[_rig.IndexOf("hipL")].Translation.Y - _lastGround:0.000} toesDeg {_toesPitch[0]:0}/{_toesPitch[1]:0} pacer {Me.Pacer.RateScale:0.000} edge {(Me.Pacer.Edge.Found ? Me.Pacer.Edge.Distance.ToString("0.00") : "-")} err {Me.Pacer.Error:0.00} moving {_moving} burden {_burden:0.00} feet {((FootStepSolver)Me.FootSolver).Describe()} grade {_grade.Gradient:0.00} stairs {_grade.OnStairs} up {_grade.Ascending} down {_grade.Descending} speed {_grade.SpeedFactor:0.00} lean {_grade.LeanPitch:0.00}");
            }
            if (_pat.Patting && !_stumble.Active && !_sitting && !_picking) _pat.ApplyHands(_rig, _pose, root, _scratch, Me.ArmL, Me.ArmR, leftFree: _held == null || !_held.TwoHanded, rightFree: _held == null);       // a hand that holds an item does not pat: one-handed items sit in the right hand, heavy ones need both
            if (_picking && _pickItem != null && _reachW > 0.001f)
            {
                // The hand (both hands for a heavy item) reaches the item's grip. One arm for a light item: the one on the item's side.
                var it = _pickItem;
                var rightDir = new Vector3(MathF.Cos(_yaw), 0f, -MathF.Sin(_yaw)); var fwdDir = new Vector3(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw));
                float lateral = Vector3.Dot(new Vector3(it.Source.X - _pos.X, 0f, it.Source.Z - _pos.Z), rightDir);
                void Reach(TwoBoneIk arm, string shoulder, Vector3 target, float side)
                {
                    _rig.EvaluateJoints(_pose, root, _scratch);
                    var sh = _scratch[_rig.IndexOf(shoulder)].Translation;
                    arm.Solve(_pose, root, target, sh + rightDir * side * 0.45f + new Vector3(0f, -0.3f, 0f) - fwdDir * 0.15f, _reachW, _scratch);
                }
                if (it.TwoHanded) { Reach(Me.ArmR, "shoulderR", LyingSocket(it, "grip_r"), 1f); Reach(Me.ArmL, "shoulderL", LyingSocket(it, "grip_l"), -1f); }
                else if (lateral >= 0f) Reach(Me.ArmR, "shoulderR", LyingSocket(it, "grip_r"), 1f);
                else Reach(Me.ArmL, "shoulderL", LyingSocket(it, "grip_r"), -1f);
            }
            _stumble.ApplyArms(_rig, _pose, root, _scratch, Me.ArmL, Me.ArmR, leftFree: _held == null || !_held.TwoHanded, rightFree: _held == null);
            if (_held != null) { _heldWorld = HeldFrame(_held, root); _heldWorldValid = true; }
            _bridge.SolveIk(_pose, root, name =>
            {
                if (_held == null || (_reloading && (name == "support_l" || name == "foregrip_l")) || !_held.Sockets.TryGetValue(name, out var cells)) return null;      // the support hand lets go of the gun to fetch a magazine
                return Vector3.Transform(cells * Voxel.SIZE, _heldWorld);
            }, _scratch);
            _rig.Evaluate(_pose, root, _joints, _parts);
            UpdateWetness();
            _flags.Remove("wet"); if (AverageWet() > 0.3f) _flags.Add("wet");
            // One draw per part so each can carry its own wetness tint (darker and bluer as it soaks).
            for (int p = 0; p < _rig.Parts.Count; p++)
            {
                float w = _wet[p];
                VoxelFx.SetTint(Vector3.Lerp(Vector3.One, new Vector3(0.50f, 0.58f, 0.78f), w));
                VoxelFx.Apply(_parts[p], Camera.ViewMatrix, Camera.ProjectionMatrix);
                var part = _rig.Parts[p];
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, part.Vertices, 0, part.VertexCount, part.Indices, 0, part.Indices.Length / 3);
            }
            VoxelFx.SetTint(Vector3.One);
            foreach (var it in _items)
            {
                if (it.Spent) continue;
                var thrown = it.Flying ? _thrown.Find(t => t.It == it) : null;
                bool lying = it != _held && !it.Rest.IsNone && _phys.IsAlive(it.Rest);
                Matrix world = lying ? Matrix.CreateTranslation(-it.BoxCentre) * Matrix.CreateScale(Scale) * Matrix.CreateFromQuaternion(_phys.GetOrientation(it.Rest)) * Matrix.CreateTranslation(_phys.GetPosition(it.Rest))
                    : it == _held ? Matrix.CreateTranslation(-it.Part.PivotInMesh) * _heldWorld
                    : thrown != null ? Matrix.CreateTranslation(-it.Part.PivotInMesh) * Matrix.CreateScale(Scale) * Matrix.CreateRotationX(thrown.Spin) * Matrix.CreateRotationY(thrown.Heading) * Matrix.CreateTranslation(thrown.Pos)
                    : Matrix.CreateTranslation(-it.Part.PivotInMesh) * Matrix.CreateScale(Scale) * Matrix.CreateRotationY(it.Heading) * Matrix.CreateTranslation(it.Source.X, RestBase(it) + it.RestLift, it.Source.Z);
                VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, it.Part.Vertices, 0, it.Part.VertexCount, it.Part.Indices, 0, it.Part.Indices.Length / 3);
            }
            DrawThrone();
            DrawGrenadesAndDebris();
            DrawCrates();
            if (_mesh.BatchCount > 0)
            {
                var old = GraphicsDevice.BlendState;
                GraphicsDevice.BlendState = BlendState.NonPremultiplied;
                VoxelFx.SetTint(Vector3.One);
                VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
                for (int i = 0; i < _mesh.BatchCount; i++)
                {
                    var bt = _mesh.Batches[i];
                    if (bt.VertexCount > 0) GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, bt.Vertices, 0, bt.VertexCount, bt.Indices, 0, bt.QuadCount * 2);
                }
                GraphicsDevice.BlendState = old;
            }
        }

        // Raises the wetness of every part with a sample point under the water, dries the rest, and lets wet parts drip.
        void UpdateWetness()
        {
            float dt = _dt;
            for (int p = 0; p < _rig.Parts.Count; p++)
            {
                var part = _rig.Parts[p];
                var size = new Vector3(part.SizeX, part.SizeY, part.SizeZ) * Voxel.SIZE;
                int under = 0;
                for (int k = 0; k < 3; k++)
                {
                    var pt = Vector3.Transform(new Vector3(size.X * 0.5f, size.Y * (0.15f + 0.35f * k), size.Z * 0.5f), _parts[p]);
                    float surface = WaterSurfaceAt(pt.X, pt.Z);
                    if (surface > 0f && pt.Y < surface) under++;
                }
                if (under > 0) _wet[p] = Math.Min(1f, _wet[p] + (0.35f + 0.65f * under / 3f) * 2.5f * dt);
                else
                {
                    float heat = _air.Heat.RadiantAt(Vector3.Transform(new Vector3(size.X * 0.5f, size.Y * 0.5f, size.Z * 0.5f), _parts[p]), _heroBody);       // any fire dries him, faster the closer
                    _wet[p] = Math.Max(0f, _wet[p] - dt / DryTime * (1f + 9f * heat));       // up to ten times faster beside the fire
                    if (heat > 0.15f && _wet[p] > 0.1f && _rng.NextFloat() < heat * 2.5f * dt)
                    {
                        var at = Vector3.Transform(new Vector3(size.X * 0.5f, size.Y * 0.5f, size.Z * 0.5f), _parts[p]);
                        Particles.Spawn(at, new Vector3(0f, 0.04f, 0f), 0.2f, new Color(225, 230, 240), 900, false);      // steam rising off wet clothes
                    }
                }
                // Drips: the wetter the part, the more often a drop falls from its lower end.
                if (_wet[p] > 0.25f && under == 0 && _rng.NextFloat() < _wet[p] * 3f * dt)
                {
                    var at = Vector3.Transform(new Vector3(size.X * 0.5f, 0.05f, size.Z * 0.5f), _parts[p]);
                    SpawnDebris(at, new Vector3(0f, -0.3f, 0f), new Color(120, 175, 255), 0.03f, 0.9f, true);
                }
            }
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "W A S D = Move";
            yield return "F = Pick up / swap / sit";
            yield return "G = Drop";
            yield return "MOUSE = Aim (hold SPACE or click)";
            yield return "SPACE = Fire / use grenade / chop";
            yield return "T / RIGHT-CLICK = Throw";
            yield return "C = Adult / child";
            yield return "L = Foot lock on / off";
            yield return "Y = Drop bouncy balls";
            yield return "K = Test blast by a wall";
            yield return "R = Reload";
            yield return "BACKSPACE = Reset world";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "HERO WORLD (stairs, items, water, fire)";
            yield return _sitPhase switch { SitPhase.Approach => "walking to the chair (F or move to cancel)", SitPhase.Turn => "turning to sit", SitPhase.Lower => "sitting down", SitPhase.Raise => "standing up", SitPhase.Seated => "sitting (F or move to stand)", _ => Granted("interact.sit") ? "chair in reach: F to sit" : _moving ? (_run.Running ? "running" : "walking") : "standing" };
            yield return $"body: {(_who == 0 ? "adult" : "child")}   " + (_held != null ? $"holding {_held.Id}" : "hands free");
            yield return $"torch: {(_items.Any(i => i.Id == "stick1") && _torchLit ? $"lit ({_torchFuel:0}s)" : "unlit")}   fire cells {_adapter.ActiveEmitters}";
            yield return $"water {_waterDepth:0.00}  wetness {AverageWet():0.00}{(_flags.Contains("wet") ? " (wet)" : "")}";
            yield return $"clothes: wet {AverageWet():0.00}  radiant heat {_heroBody?.Exposure ?? 0f:0.00}  heat {_heroBody?.Heat ?? 0f:0.00}{(_heroBody != null && _heroBody.IsBurning ? $"  ON FIRE up to {_heroBody.FireLevel * 100f:0}% of his height" : "")}{(_heroBody != null && _heroBody.Burnt ? "  (clothes burnt out)" : "")}";
            yield return $"hot air above the campfire {_air.VelocityAt(CampPos + new Vector3(0f, 0.8f, 0f)).Y:0.0}, above the hero {_air.VelocityAt(_pos + new Vector3(0f, 2f, 0f)).Y:0.0}   (P drops paper scraps over the fire)";
            yield return $"stairs: {(_soapStairs ? "soapy" : _wetStairs ? "wet" : "dry")}   (B wet, N soap, V dry; Shift runs)   slips so far {_slip.Episodes}";
            if (_slip.HasLast) yield return $"last footfall: speed {_slip.Last.Speed:0.0}, needed grip {_slip.Last.Needed:0.00}, grip {_slip.Last.Grip:0.00}{(_slip.Last.Slipped ? "  SLIP" : "")}";
            if (_messageTicks > 0) yield return _message;
            yield return "granted:";
            var res = _osmosis.Resolved.Grants;
            if (res.Count == 0) yield return "  nothing";
            foreach (var g in res) yield return $"  {g.CapabilityId}{(g.Lingering ? " (lingering)" : "")}";
            if (_held != null && _held.Grenade) { float r = _cooldowns.Remaining("weapon.throw", _time); yield return r > 0 ? $"throw: ready in {r:0.00} s" : "throw: ready (fuse 2.2 s)"; }
            if (_held != null && _held.Gun)
            {
                yield return _reloading ? $"ammo {_held.Ammo}/{_held.MagSize}  RELOADING {Math.Min(1f, (float)((_time - _reloadStart) / _reloadDuration)):P0}" : $"ammo {_held.Ammo}/{_held.MagSize}" + (_held.Ammo == 0 ? "  (R to reload)" : "");
                float r = _cooldowns.Remaining("weapon.fire", _time);
                yield return r < 0 ? "fire: not granted" : r > 0 ? $"fire: ready in {r:0.00} s" : "fire: ready";
            }
            var tags = _bridge.ActiveTags.ToList();
            if (tags.Count > 0) yield return "animation tags: " + string.Join(", ", tags);
            if (_bridge.UnboundTags.Count > 0) yield return "no art for: " + string.Join(", ", _bridge.UnboundTags);
        }
    }
}
