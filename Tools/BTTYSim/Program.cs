using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYEngine;
using BTTYEngine.Animation;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Fluids;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;

namespace BTTYSim
{
    /// <summary>
    /// Headless command line tool for the engine's definitions and simulations. No window, no GPU.
    ///   validate PATH...            load definitions and run every check; exit code 1 on errors
    ///   explain A B  --defs PATH    why does A act on B (rules, effective chances)
    ///   rig validate FILE           load a rig .json (and the .vox models it names) or a baked .bvm and report every problem
    ///   rig info FILE [RIGID]       parts, joints, quads and bytes of a rig or baked model
    ///   rig bake FILE.json RIGID OUT.bvm   bake a rig into the compact, checked model format
    ///   rig export-vox FILE.json RIGID OUT.vox   write the rig's parts as named models for editing in MagicaVoxel
    ///   gait [--defs DIR] [--rig humanoid] [--speed 2.4] [--duty 0.62] [--out FILE]   generate a walk cycle with foot contacts from the rig's leg lengths (prints it, or writes a clips file)
    ///   feet [--defs DIR] [--rig humanoid|child|all] [--clips FILE]   measure foot placement (touchdown error, drift, penetration, floating, hip smoothness) over flat ground and stairs
    ///   run --defs PATH [--scenario grass-field] [--steps N] [--seed S] [--size N] [--dump FILE]
    ///                               run a chemistry scenario and print counters and the state hash
    /// PATH is a .json file or a directory (all *.json inside, in name order).
    /// </summary>
    static class Program
    {
        static int Main(string[] args)
        {
            if (args.Length == 0) return Usage();
            try
            {
                switch (args[0])
                {
                    case "validate": return Validate(args.Skip(1).ToArray());
                    case "explain": return Explain(args.Skip(1).ToArray());
                    case "run": return Run(args.Skip(1).ToArray());
                    case "water": return Water(args.Skip(1).ToArray());
                    case "osmosis": return OsmosisCommand(args.Skip(1).ToArray());
                    case "rig": return RigCommand(args.Skip(1).ToArray());
                    case "vox": return VoxCommand(args.Skip(1).ToArray());
                    case "feet": return FeetCommand(args.Skip(1).ToArray());
                    case "gait": return GaitCommand(args.Skip(1).ToArray());
                    default: return Usage();
                }
            }
            catch (ArgumentException ex) { Console.Error.WriteLine("error: " + ex.Message); return 2; }
        }

        // ---- .vox files ----

        static int VoxCommand(string[] a)
        {
            if (a.Length == 4 && a[0] == "render") return VoxRender(a[1], int.Parse(a[2]), a[3]);
            if (a.Length != 2 || a[0] != "info") return Usage();
            var r = VoxFile.ReadFile(a[1]);
            foreach (var d in r.Diagnostics) Console.WriteLine(d);
            if (r.Value == null) { Console.WriteLine("could not read the file"); return 1; }
            Console.WriteLine($"{r.Value.Count} model(s):");
            foreach (var m in r.Value)
            {
                int n = m.Voxels.Count; var colours = m.Voxels.Select(v => v.color.PackedValue).Distinct().Count();
                var set = new HashSet<(int, int, int)>(m.Voxels.Select(v => (v.x, v.y, v.z))); int faces = 0;
                foreach (var v in m.Voxels) foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) }) if (!set.Contains((v.x + dx, v.y + dy, v.z + dz))) faces++;
                Console.WriteLine($"  '{m.Name}'  {m.SizeX} x {m.SizeY} x {m.SizeZ} (x, up, forward)  {n} voxels, {colours} colours, {faces} exposed faces (a part mesh holds at most 16383 quads)");
                if (n > 0)
                {
                    int minY = m.Voxels.Min(v => v.y), maxY = m.Voxels.Max(v => v.y), minZ = m.Voxels.Min(v => v.z), maxZ = m.Voxels.Max(v => v.z);
                    Console.WriteLine($"    occupied: y {minY} to {maxY}, z {minZ} to {maxZ}");
                }
            }
            return r.Ok ? 0 : 1;
        }

        // Draws model N from the front as the engine's default camera sees it (viewer on the +Z side looking at -Z, +X to the viewer's right, Y up), twice:
        // left with the importer's rotation, right with the swap (x, y, z) to (x, z, y) that the older VoxToBvx tool uses. For checking handedness and facing.
        static int VoxRender(string file, int model, string outPng)
        {
            var r = VoxFile.ReadFile(file); foreach (var d in r.Diagnostics) Console.WriteLine(d);
            if (r.Value == null || model < 0 || model >= r.Value.Count) { Console.WriteLine("cannot read that model"); return 1; }
            var m = r.Value[model];
            // Importer axes are (x, up, forward). The older tool's axes: engine (x, up, z) = vox (x, z, y). The importer's engine z = size.y - 1 - vox y,
            // so the older tool's z is the importer's z mirrored: zOld = (SizeZ - 1) - z.
            var left = m.Voxels.Select(v => (v.x, v.y, v.z, v.color)).ToList();
            var right = m.Voxels.Select(v => (v.x, v.y, m.SizeZ - 1 - v.z, v.color)).ToList();
            const int S = 12, Pad = 10;
            int w = m.SizeX * S, h = m.SizeY * S, W = w * 2 + Pad * 3, H = h + Pad * 2;
            var px = new byte[W * H * 3]; for (int i = 0; i < px.Length; i += 3) { px[i] = 150; px[i + 1] = 195; px[i + 2] = 235; }
            void Panel(List<(int x, int y, int z, Color color)> vox, int ox)
            {
                var best = new Dictionary<(int, int), (int z, Color c)>();
                foreach (var v in vox) if (!best.TryGetValue((v.x, v.y), out var b) || v.z > b.z) best[(v.x, v.y)] = (v.z, v.color);   // nearest to a viewer on +Z is the largest z
                foreach (var kv in best)
                {
                    var (x, y) = kv.Key; var c = kv.Value.c;
                    float shade = 0.7f + 0.3f * kv.Value.z / Math.Max(1, m.SizeZ - 1);
                    for (int dy = 0; dy < S; dy++) for (int dx = 0; dx < S; dx++)
                    {
                        int X = ox + x * S + dx, Y = Pad + (m.SizeY - 1 - y) * S + dy; int o = (Y * W + X) * 3;
                        px[o] = (byte)(c.R * shade); px[o + 1] = (byte)(c.G * shade); px[o + 2] = (byte)(c.B * shade);
                    }
                }
            }
            Panel(left, Pad); Panel(right, Pad * 2 + w);
            File.WriteAllBytes(outPng, EncodePng(px, W, H));
            Console.WriteLine($"wrote {outPng}: left = importer (rotation), right = old (x, z, y) swap; both seen from the engine's default camera side");
            return 0;
        }

        static byte[] EncodePng(byte[] rgb, int w, int h)
        {
            using var ms = new MemoryStream();
            void Chunk(string type, byte[] data)
            {
                var len = BitConverter.GetBytes(data.Length); Array.Reverse(len); ms.Write(len);
                var td = new byte[4 + data.Length]; System.Text.Encoding.ASCII.GetBytes(type).CopyTo(td, 0); data.CopyTo(td, 4); ms.Write(td);
                uint crc = 0xFFFFFFFF; foreach (var b in td) { crc ^= b; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1; }
                var cb = BitConverter.GetBytes(~crc); Array.Reverse(cb); ms.Write(cb);
            }
            ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            var ihdr = new byte[13]; BitConverter.GetBytes(w).Reverse().ToArray().CopyTo(ihdr, 0); BitConverter.GetBytes(h).Reverse().ToArray().CopyTo(ihdr, 4); ihdr[8] = 8; ihdr[9] = 2;
            Chunk("IHDR", ihdr);
            using var raw = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.Optimal, true))
                for (int y = 0; y < h; y++) { z.WriteByte(0); z.Write(rgb, y * w * 3, w * 3); }
            Chunk("IDAT", raw.ToArray()); Chunk("IEND", Array.Empty<byte>());
            return ms.ToArray();
        }

        // ---- rigs and baked models ----

        static LoadResult<Skeleton> LoadRig(string file, string rigId, List<Diagnostic> diags)
        {
            if (file.EndsWith(".bvm", StringComparison.OrdinalIgnoreCase))
            {
                var m = ModelBinary.ReadFile(file); diags.AddRange(m.Diagnostics); return m;
            }
            var db = RigDb.LoadFromFiles(file); diags.AddRange(db.Diagnostics);
            if (db.Value == null) return new LoadResult<Skeleton>(null, diags);
            var pick = rigId != null ? (db.Value.TryRig(rigId, out var one) ? one : null) : db.Value.Rigs.Count == 1 ? db.Value.Rigs.First() : null;
            if (pick == null)
            {
                diags.Add(new Diagnostic(Severity.Error, "ANM000", rigId == null ? $"The file holds {db.Value.Rigs.Count} rigs; name one: {string.Join(", ", db.Value.Rigs.Select(r => r.Id))}." : $"No rig '{rigId}' in the file.", file));
                return new LoadResult<Skeleton>(null, diags);
            }
            return new LoadResult<Skeleton>(pick, diags);
        }

        static int RigCommand(string[] a)
        {
            if (a.Length < 2) return Usage();
            var diags = new List<Diagnostic>();
            switch (a[0])
            {
                case "validate":
                case "info":
                {
                    var r = LoadRig(a[1], a.Length > 2 ? a[2] : null, diags);
                    foreach (var d in diags) Console.WriteLine(d);
                    int errors = diags.Count(d => d.Severity == Severity.Error);
                    if (r.Value != null && a[0] == "info")
                    {
                        var rig = r.Value; int quads = rig.Parts.Sum(p => p.QuadCount);
                        Console.WriteLine($"rig '{rig.Id}': {rig.Parts.Count} parts, {rig.JointCount} joints, {quads} quads, {rig.Joints.Count(j => j.Limits != null)} joints with limits");
                        foreach (var p in rig.Parts) Console.WriteLine($"  part {p.Name,-12} {p.SizeX} x {p.SizeY} x {p.SizeZ}  {p.QuadCount} quads");
                        var bytes = ModelBinary.Write(rig, out var bd); foreach (var d in bd) Console.WriteLine(d);
                        if (bytes != null) Console.WriteLine($"baked size: {bytes.Length} bytes");
                    }
                    Console.WriteLine($"{errors} error(s), {diags.Count(d => d.Severity == Severity.Warning)} warning(s)");
                    return errors > 0 ? 1 : 0;
                }
                case "bake":
                {
                    if (a.Length != 4) return Usage();
                    var r = LoadRig(a[1], a[2], diags);
                    if (r.Value == null) { foreach (var d in diags) Console.WriteLine(d); return 1; }
                    var bytes = ModelBinary.Write(r.Value, out var bd); foreach (var d in diags.Concat(bd)) Console.WriteLine(d);
                    if (bytes == null) return 1;
                    File.WriteAllBytes(a[3], bytes);
                    var back = ModelBinary.Read(bytes);                    // never ship a file that does not load back
                    if (!back.Ok) { foreach (var d in back.Diagnostics) Console.WriteLine(d); return 1; }
                    Console.WriteLine($"wrote {a[3]}: {bytes.Length} bytes, {r.Value.Parts.Count} parts, {r.Value.JointCount} joints (checked: loads back)");
                    return 0;
                }
                case "export-vox":
                {
                    if (a.Length != 4) return Usage();
                    var r = LoadRig(a[1], a[2], diags);
                    if (r.Value == null) { foreach (var d in diags) Console.WriteLine(d); return 1; }
                    var models = r.Value.Parts.Select(p => new VoxModel { Name = p.Name, SizeX = p.SizeX, SizeY = p.SizeY, SizeZ = p.SizeZ, Voxels = p.ActiveVoxels().ToList() }).ToList();
                    var bytes = VoxFile.Write(models, out var vd); foreach (var d in vd) Console.WriteLine(d);
                    if (bytes == null) return 1;
                    File.WriteAllBytes(a[3], bytes);
                    Console.WriteLine($"wrote {a[3]}: {models.Count} named models. Point each rig part at its model with \"vox\": {{ \"file\": \"{Path.GetFileName(a[3])}\", \"model\": \"<part name>\" }} and drop its size, color and marks.");
                    return 0;
                }
                default: return Usage();
            }
        }

        // ---- foot placement measurements ----

        static int FeetCommand(string[] a)
        {
            string defs = null, which = "all", clipsFile = null; bool sweep = false, approach = false, angles = false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] == "--defs" && i + 1 < a.Length) defs = a[++i];
                else if (a[i] == "--clips" && i + 1 < a.Length) clipsFile = a[++i];
                else if (a[i] == "--rig" && i + 1 < a.Length) which = a[++i];
                else if (a[i] == "--sweep") sweep = true;
                else if (a[i] == "--approach") approach = true;
                else if (a[i] == "--angles") angles = true;
                else throw new ArgumentException("unknown argument " + a[i]);
            }
            if (defs == null)
            {
                var dir = AppContext.BaseDirectory;
                while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
                if (dir == null) throw new ArgumentException("could not find Demos/Defs; pass --defs DIR");
                defs = Path.Combine(dir, "Demos", "Defs");
            }
            var rigs = RigDb.LoadFromFiles(Path.Combine(defs, "rigs", "humanoid.json"), Path.Combine(defs, "rigs", "child.json"));
            if (!rigs.Ok) { foreach (var d in rigs.Diagnostics) Console.Error.WriteLine(d); return 1; }
            foreach (var id in new[] { "humanoid", "child" })
            {
                if (which != "all" && which != id) continue;
                rigs.Value.TryRig(id, out var rig);
                var clips = ClipDb.LoadFromFiles(rig, clipsFile ?? Path.Combine(defs, "clips", "humanoid.clips.json"));
                if (!clips.Ok) { foreach (var d in clips.Diagnostics) Console.Error.WriteLine(d); return 1; }
                foreach (var d in clips.Diagnostics) Console.WriteLine("   " + d);
                clips.Value.TryClip("walk", out var walk);
                var harness = new LocomotionHarness(rig, walk);
                Console.WriteLine($"== {id}: walk clip cycle {harness.Contacts.Cycle:0.00} s, planted {harness.Contacts.PlantedFractionLeft:P0} / {harness.Contacts.PlantedFractionRight:P0}, " +
                                  $"the planted foot is still when the body moves at {harness.Contacts.NaturalSpeed:0.00} units/s (the demo walks at 2.40; the speed column is ground/natural)");
                var derived = ClipContacts.Analyse(rig, walk, harness.Scale, preferAuthored: false);
                Console.WriteLine($"   contacts {(harness.Contacts.Authored ? "authored in the clip file" : "derived from foot motion (none authored)")}; left {harness.Contacts.Describe(true)}, right {harness.Contacts.Describe(false)}" +
                                  (harness.Contacts.Authored ? $"   (motion suggests left {derived.Describe(true)}, right {derived.Describe(false)})" : ""));
                if (angles)
                {
                    // The same stairs approached and climbed at an angle to their axis (0 is square on; the risers run across X).
                    Console.WriteLine($"   heading to the stairs' axis (degrees), foot step (S2){(approach ? " with the approach adjustment" : "")}; first riser at 3.0 and 3.5:");
                    Console.WriteLine($"   {"angle",6} {"riser",5} | {"up td",6} {"up float",8} {"up pen",7} {"up accel",8} | {"dn td",6} {"dn float",8} {"dn pen",7} {"dn accel",8}");
                    foreach (float deg in new[] { 0f, 20f, 45f, 70f, -45f })
                        foreach (float off in new[] { 0f, 0.5f })
                        {
                            float h = deg * MathF.PI / 180f, secs = 12f / (2.4f * MathF.Cos(h));
                            var up = harness.Run(new FootScenario { Name = "up", Ground = StairProfile.Up(3f + off, 0.5f, 1.0f, 6), StartX = 0f, Speed = 2.4f, Seconds = secs, Heading = h }, new FootStepSolver(rig) { ApproachAdjust = approach });
                            var dn = harness.Run(new FootScenario { Name = "down", Ground = StairProfile.Down(3f + off, 0.5f, 1.0f, 6), StartX = 0f, Speed = 2.4f, Seconds = secs, Heading = h }, new FootStepSolver(rig) { ApproachAdjust = approach });
                            Console.WriteLine($"   {deg,6:0} {3f + off,5:0.0} | {FootReport.Cm(up.TouchdownErrorMax),6:0.0} {FootReport.Cm(up.FloatPlantedMax),8:0.0} {FootReport.Cm(up.PenetrationMax),7:0.0} {up.PelvisAccelMax,8:0} | {FootReport.Cm(dn.TouchdownErrorMax),6:0.0} {FootReport.Cm(dn.FloatPlantedMax),8:0.0} {FootReport.Cm(dn.PenetrationMax),7:0.0} {dn.PelvisAccelMax,8:0}");
                        }
                    continue;
                }
                if (sweep)
                {
                    // How the stepping depends on where the stairs are in the clip's phase: the same walk towards stairs that start a little nearer or further away.
                    Console.WriteLine($"   offset of the first riser (units), foot step (S2){(approach ? " with the approach adjustment" : "")}:");
                    Console.WriteLine($"   {"offset",6} {"up td",6} {"up float",8} {"up bob",7} {"up accel",8} | {"dn td",6} {"dn float",8} {"dn bob",7} {"dn accel",8}");
                    for (float off = 0f; off <= 1.101f; off += 0.1f)
                    {
                        var up = harness.Run(new FootScenario { Name = "up", Ground = StairProfile.Up(3f + off, 0.5f, 1.0f, 6), StartX = 0f, Speed = 2.4f, Seconds = 12f / 2.4f }, new FootStepSolver(rig) { ApproachAdjust = approach });
                        var dn = harness.Run(new FootScenario { Name = "down", Ground = StairProfile.Down(3f + off, 0.5f, 1.0f, 6), StartX = 0f, Speed = 2.4f, Seconds = 12f / 2.4f }, new FootStepSolver(rig) { ApproachAdjust = approach });
                        Console.WriteLine($"   {off,6:0.0} {FootReport.Cm(up.TouchdownErrorMax),6:0.0} {FootReport.Cm(up.FloatPlantedMax),8:0.0} {FootReport.Cm(up.PelvisBob),7:0.0} {up.PelvisAccelMax,8:0} | {FootReport.Cm(dn.TouchdownErrorMax),6:0.0} {FootReport.Cm(dn.FloatPlantedMax),8:0.0} {FootReport.Cm(dn.PelvisBob),7:0.0} {dn.PelvisAccelMax,8:0}");
                    }
                    continue;
                }
                var all = new List<FootReport>();
                all.AddRange(harness.RunAll(new SinkOnlyFootPlanter(rig)));
                all.AddRange(harness.RunAll(new FootLockSolver(rig)));
                all.AddRange(harness.RunAll(new FootStepSolver(rig)));
                Console.Write(LocomotionHarness.Table(all));
                Console.WriteLine("(distances in centimetres at human scale, 60 cm to the world unit; accel is hip height acceleration in units/s^2; stretch is the largest leg bone length change)");
            }
            return 0;
        }

        static int GaitCommand(string[] a)
        {
            string defs = null, rigId = "humanoid", outFile = null; var o = new GaitOptions();
            for (int i = 0; i < a.Length; i++)
            {
                switch (a[i])
                {
                    case "--defs": defs = a[++i]; break;
                    case "--rig": rigId = a[++i]; break;
                    case "--speed": o.Speed = float.Parse(a[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--duty": o.Duty = float.Parse(a[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--out": outFile = a[++i]; break;
                    default: throw new ArgumentException("unknown argument " + a[i]);
                }
            }
            if (defs == null)
            {
                var dir = AppContext.BaseDirectory;
                while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
                if (dir == null) throw new ArgumentException("could not find Demos/Defs; pass --defs DIR");
                defs = Path.Combine(dir, "Demos", "Defs");
            }
            var rigs = RigDb.LoadFromFiles(Path.Combine(defs, "rigs", "humanoid.json"), Path.Combine(defs, "rigs", "child.json"));
            if (!rigs.Ok) { foreach (var d in rigs.Diagnostics) Console.Error.WriteLine(d); return 1; }
            if (!rigs.Value.TryRig(rigId, out var rig)) throw new ArgumentException("no rig " + rigId);
            var entry = GaitGenerator.Generate(rig, o, out float amplitude, out float natural);
            Console.WriteLine($"// {rigId}: cycle {entry.Duration:0.00} s, thigh swing {amplitude:0.0} degrees either side of {0.15f * amplitude:0.0}, natural speed {natural:0.000} (asked {o.Speed:0.00}), each foot down {o.Duty:P0} of the cycle");
            if (outFile != null) { File.WriteAllText(outFile, GaitGenerator.ToJson(entry, wrapFile: false).Insert(0, "{ \"clips\": [\n").TrimEnd() + "\n] }\n"); Console.WriteLine("// wrote " + outFile); }
            else Console.WriteLine(GaitGenerator.ToJson(entry));
            return 0;
        }

        static int Usage()
        {
            Console.Error.WriteLine("usage: BTTYSim validate PATH... | explain A B --defs PATH | run --defs PATH [--scenario grass-field] [--steps N] [--seed S] [--size N] [--dump FILE] | osmosis lint PATH... | osmosis trace PATH --source ID:PACKAGE@x,y,z [--source ...] --at x,y,z [--flags a,b] [--walk x,y,z] [--steps N] | vox info FILE.vox | vox render FILE.vox MODEL OUT.png | feet [--defs DIR] [--rig humanoid|child|all] | rig validate FILE | rig info FILE [RIGID] | rig bake FILE.json RIGID OUT.bvm | rig export-vox FILE.json RIGID OUT.vox | water [--steps N] [--rate N] [--iterations N] [--film N] [--prefill 1] [--probe X,Z] [--map 1]");
            return 2;
        }

        static string[] Expand(IEnumerable<string> paths)
        {
            var files = new List<string>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p)) files.AddRange(Directory.GetFiles(p, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal));
                else files.Add(p);
            }
            return files.ToArray();
        }

        static LoadResult<DefinitionDb> Load(IEnumerable<string> paths, out List<Diagnostic> all)
        {
            var files = Expand(paths);
            if (files.Length == 0) throw new ArgumentException("no definition files found");
            var r = DefinitionDb.LoadFromFiles(files);
            all = new List<Diagnostic>(r.Diagnostics);
            if (r.Value != null) all.AddRange(ChemistryRules.Validate(r.Value));
            return r;
        }

        static int Validate(string[] paths)
        {
            var r = Load(paths, out var diags);
            foreach (var d in diags) Console.WriteLine(d);
            int errors = diags.Count(d => d.Severity == Severity.Error), warnings = diags.Count(d => d.Severity == Severity.Warning);
            if (r.Value != null)
                Console.WriteLine($"{r.Value.Elements.Count} elements, {r.Value.Materials.Count} materials, {r.Value.Rules.Count} rules, {r.Value.Fluids.Count} fluids, {r.Value.Tags.Count} tags");
            Console.WriteLine($"{errors} error(s), {warnings} warning(s)");
            return errors > 0 ? 1 : 0;
        }

        static int Explain(string[] a)
        {
            var (pos, opts) = Split(a);
            if (pos.Count != 2 || !opts.TryGetValue("--defs", out var defs)) return Usage();
            var r = Load(new[] { defs }, out var diags);
            if (r.Value == null) { foreach (var d in diags) Console.WriteLine(d); return 1; }
            var db = r.Value;
            bool srcOk = db.TryElement(pos[0], out var src);
            if (!srcOk)
            {
                Console.WriteLine(db.TryMaterial(pos[0], out _)
                    ? $"'{pos[0]}' is a material. Materials never act on other things (rule 3); only elements do."
                    : $"'{pos[0]}' is not defined.");
                return 1;
            }
            bool tm = db.TryMaterial(pos[1], out var mat), te = db.TryElement(pos[1], out var el);
            if (!tm && !te) { Console.WriteLine($"'{pos[1]}' is not defined."); return 1; }
            var rules = db.Rules.Where(x => x.SourceElement == src.Id && (tm ? x.TargetMaterial == mat.Id : x.TargetElement == el.Id)).ToList();
            if (rules.Count == 0) { Console.WriteLine($"{pos[0]} has no effect on {pos[1]}."); return 0; }
            foreach (var x in rules)
            {
                Console.Write($"{x.Name}: {pos[0]} {Verb(x.Effect)} {pos[1]}, rule chance {x.Chance:0.##}");
                if (tm && x.Effect == ChemistryEffects.Ignite)
                {
                    float p = x.Chance * mat.Flammability;
                    Console.Write($", flammability {mat.Flammability:0.##}, so {p:P0} per step per burning neighbour (before direction and wind), burns {mat.BurnTicks} steps");
                    if (mat.BurnsInto != 0) Console.Write($", leaves {db.Material(mat.BurnsInto).Name}"); else Console.Write(", leaves nothing");
                }
                Console.WriteLine();
            }
            return 0;
        }

        static string Verb(string effect) => effect.EndsWith("sh") || effect.EndsWith("ch") ? effect + "es" : effect + "s";

        static (List<string> pos, Dictionary<string, string> opts) Split(string[] a)
        {
            var pos = new List<string>(); var opts = new Dictionary<string, string>();
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].StartsWith("--"))
                {
                    if (i + 1 >= a.Length) throw new ArgumentException("missing value for " + a[i]);
                    opts[a[i]] = a[++i];
                }
                else pos.Add(a[i]);
            }
            return (pos, opts);
        }

        /// <summary>Headless cellular water benchmark: a spring on a hill runs to a lake and an outlet. Prints cost per step and a state hash.</summary>
        static int Water(string[] a)
        {
            var (_, o) = Split(a);
            int steps = int.Parse(o.GetValueOrDefault("--steps", "3000"));
            int rate = int.Parse(o.GetValueOrDefault("--rate", "120"));
            int iterations = int.Parse(o.GetValueOrDefault("--iterations", "3"));
            int film = int.Parse(o.GetValueOrDefault("--film", "5"));
            var world = new VoxelWorld(2, 2, 1);
            int Height(int x, int z) => BTTYDemoHost.RiverTerrain.Height(x, z);
            var c = new Color(100, 100, 100);
            for (int x = 0; x < 32; x++) for (int z = 0; z < 32; z++) for (int y = 0; y < Height(x, z); y++) world.SetVoxel(x, y, z, true, 1, VoxelType.Ground, c, c);
            var sim = new FluidSim(world) { FilmEvaporation = film, SpreadIterations = iterations };
            var sp = BTTYDemoHost.RiverTerrain.Spring; var ou = BTTYDemoHost.RiverTerrain.Outlet;
            if (o.ContainsKey("--prefill")) BTTYDemoHost.RiverTerrain.FillLake((x, y, z) => sim.AddWater(x, y, z, FluidSim.MaxLevel));
            sim.AddSource(sp.x, Height(sp.x, sp.z) + 1, sp.z, rate);
            sim.AddDrain(ou.x, Height(ou.x, ou.z), ou.z);
            var cells = new List<FluidCell>();
            long alloc0 = GC.GetAllocatedBytesForCurrentThread();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double worst = 0; long last = sw.ElapsedTicks;
            for (int t = 0; t < steps; t++)
            {
                sim.Step(new SimStep(t * 2, 1f / 60f, 0));
                long now = sw.ElapsedTicks; double ms = (now - last) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; last = now;
                if (t > 10) worst = Math.Max(worst, ms);
            }
            sw.Stop();
            long alloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
            Console.WriteLine($"steps {steps} rate {rate} iterations {iterations}");
            Console.WriteLine($"cells {sim.CellCount} pending {sim.PendingCount} volume {sim.Volume / (double)FluidSim.MaxLevel:0.0} cells' worth");
            Console.WriteLine($"avg {sw.Elapsed.TotalMilliseconds / steps:0.000} ms/step, worst {worst:0.000} ms, allocated {alloc / steps} bytes/step");
            Console.WriteLine($"hash {sim.StateHash():x16}");
            if (o.TryGetValue("--probe", out var probe))
            {
                var xz = probe.Split(',');
                int px = int.Parse(xz[0]), pz = int.Parse(xz[1]);
                Console.WriteLine($"column ({px},{pz}) terrain height {Height(px, pz)}: " + string.Join(" ", Enumerable.Range(0, 10).Select(y => $"y{y}={sim.Level(px, y, pz)}")));
            }
            if (o.ContainsKey("--map"))
            {
                // Top-down view: water depth per column (total level), '#' = terrain with no water, one row per z.
                sim.GetCells(cells);
                var depth = new int[32, 32];
                foreach (var cell in cells) depth[cell.X, cell.Z] += cell.Level;
                for (int z = 0; z < 32; z++)
                {
                    var row = new char[32];
                    for (int x = 0; x < 32; x++)
                    {
                        int d = depth[x, z];
                        row[x] = d == 0 ? '#' : d < FluidSim.MaxLevel / 8 ? '.' : d < FluidSim.MaxLevel / 2 ? 'o' : d < FluidSim.MaxLevel ? 'O' : '@';
                    }
                    Console.WriteLine(new string(row));
                }
            }
            return 0;
        }

        /// <summary>Osmosis tools. lint: validate packages (exit 1 on errors). trace: place sources, put a character somewhere (or walk it) and print who won each capability and why.</summary>
        static int OsmosisCommand(string[] a)
        {
            if (a.Length == 0) return Usage();
            string sub = a[0];
            var rest = a.Skip(1).ToArray();
            if (sub == "lint")
            {
                var files = Expand(rest);
                if (files.Length == 0) throw new ArgumentException("no package files found");
                var r = OsmosisDb.LoadFromFiles(files);
                foreach (var d in r.Diagnostics) Console.WriteLine(d);
                int errors = r.Diagnostics.Count(d => d.Severity == Severity.Error);
                if (r.Value != null) Console.WriteLine($"{r.Value.Packages.Count} packages, {r.Value.CapabilityRegistry.Count} registered capabilities, {r.Value.FlagRegistry.Count} registered flags");
                Console.WriteLine($"{errors} error(s), {r.Diagnostics.Count(d => d.Severity == Severity.Warning)} warning(s)");
                return errors > 0 ? 1 : 0;
            }
            if (sub != "trace") return Usage();

            var paths = new List<string>(); var sources = new List<string>();
            string at = "0,0,0", walkTo = null, flags = ""; int steps = 30;
            for (int i = 0; i < rest.Length; i++)
            {
                string Next() => i + 1 < rest.Length ? rest[++i] : throw new ArgumentException("missing value for " + rest[i]);
                switch (rest[i])
                {
                    case "--source": sources.Add(Next()); break;
                    case "--at": at = Next(); break;
                    case "--walk": walkTo = Next(); break;
                    case "--flags": flags = Next(); break;
                    case "--steps": steps = int.Parse(Next()); break;
                    default: if (rest[i].StartsWith("--")) throw new ArgumentException("unknown option " + rest[i]); paths.Add(rest[i]); break;
                }
            }
            var files2 = Expand(paths);
            if (files2.Length == 0) throw new ArgumentException("no package files found");
            var load = OsmosisDb.LoadFromFiles(files2);
            if (load.Value == null) { foreach (var d in load.Diagnostics) Console.WriteLine(d); return 1; }

            var tel = new Telemetry(256);
            var rt = new OsmosisRuntime(load.Value, tel);
            rt.Flags = new HashSet<string>(flags.Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
            foreach (var spec in sources)
            {
                // id:package@x,y,z
                int colon = spec.IndexOf(':'), atIdx = spec.IndexOf('@');
                if (colon < 0 || atIdx < colon) throw new ArgumentException($"bad --source '{spec}', expected id:package@x,y,z");
                var p = ParseVec(spec.Substring(atIdx + 1));
                rt.AddSource(spec.Substring(0, colon), spec.Substring(colon + 1, atIdx - colon - 1), p.X, p.Y, p.Z);
            }
            foreach (var d in rt.Diagnostics) Console.WriteLine(d);

            var start = ParseVec(at); var end = walkTo != null ? ParseVec(walkTo) : start;
            var clock = new SimClock(1); clock.Add(rt);
            rt.GrantChanged += (cap, src, why) => Console.WriteLine($"  tick {clock.Tick}: {cap} from {src}: {why}");
            for (int s = 0; s < steps; s++)
            {
                float t = steps <= 1 ? 1f : s / (float)(steps - 1);
                rt.CharacterPosition = Vector3.Lerp(start, end, t);
                for (int k = 0; k < rt.Divisor; k++) clock.StepOne();
            }

            Console.WriteLine($"character at {rt.CharacterPosition.X:0.##},{rt.CharacterPosition.Y:0.##},{rt.CharacterPosition.Z:0.##} flags [{string.Join(",", rt.Flags.OrderBy(x => x, StringComparer.Ordinal))}]");
            Console.WriteLine($"candidates {rt.Candidates.Count}, grants {rt.Resolved.Grants.Count}");
            foreach (var g in rt.Resolved.Grants) Console.WriteLine($"  GRANT {g.CapabilityId} <- {g.SourceId} ({g.PackageId}){(g.Additive ? " additive" : "")}{(g.Lingering ? " lingering" : "")}");
            foreach (var t in rt.Resolved.Trace) Console.WriteLine($"  {t.Outcome,-20} {t.CapabilityId} <- {t.SourceId} [{t.Group}]{(t.Detail != null ? " " + t.Detail : "")}");
            return 0;
        }

        static Vector3 ParseVec(string s)
        {
            var p = s.Split(',');
            if (p.Length != 3) throw new ArgumentException($"expected x,y,z but got '{s}'");
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return new Vector3(float.Parse(p[0], inv), float.Parse(p[1], inv), float.Parse(p[2], inv));
        }

        static int Run(string[] a)
        {
            var (_, o) = Split(a);
            if (!o.TryGetValue("--defs", out var defs)) return Usage();
            string scenario = o.GetValueOrDefault("--scenario", "grass-field");
            int steps = int.Parse(o.GetValueOrDefault("--steps", "300"));
            ulong seed = ulong.Parse(o.GetValueOrDefault("--seed", "1"));
            int size = int.Parse(o.GetValueOrDefault("--size", "24"));
            if (scenario != "grass-field") throw new ArgumentException("unknown scenario '" + scenario + "' (known: grass-field)");

            var r = Load(new[] { defs }, out var diags);
            if (r.Value == null || diags.Any(d => d.Severity == Severity.Error)) { foreach (var d in diags) Console.WriteLine(d); return 1; }
            var db = r.Value;
            foreach (var n in new[] { "grass", "stone", "fire" })
                if (!db.TryMaterial(n, out _) && !db.TryElement(n, out _)) throw new ArgumentException($"scenario needs '{n}' in the definitions");

            var world = new VoxelWorld(2, 2, 2);
            var tel = new Telemetry(1024);
            StreamWriter dump = null; JsonLinesSink sink = null;
            if (o.TryGetValue("--dump", out var dumpPath)) { dump = new StreamWriter(dumpPath); sink = new JsonLinesSink(dump); sink.Attach(tel); }

            db.TryMaterial("grass", out var grass); db.TryMaterial("stone", out var stone);
            var c = new Color(60, 120, 60);
            for (int x = 0; x < size; x++)
                for (int z = 0; z < size; z++)
                {
                    bool border = x == 0 || z == 0 || x == size - 1 || z == size - 1;
                    world.SetVoxel(x, 2, z, true, 1, VoxelType.Ground, c, c, border ? stone.Id : grass.Id);
                }

            var sim = new ChemistrySim(world, db, tel);
            var clock = new SimClock(seed);
            clock.Add(sim);
            sim.Apply("fire", size / 2, 2, size / 2);
            tel.Event("ignite", $"{size / 2},2,{size / 2}");

            var hash = SimHash.Create();
            int chemSteps = 0;
            // Advance in 1/60 s frames, like a 60 fps game; each frame is 2 clock ticks, a chemistry step every 2 frames.
            while (chemSteps < steps)
            {
                clock.Advance(1.0 / 60);
                tel.Tick = clock.Tick;
                if (clock.Tick / sim.Divisor > chemSteps)
                {
                    chemSteps = (int)(clock.Tick / sim.Divisor);
                    hash.Add(sim.StateHash());
                }
            }
            sink?.WriteSnapshot(tel); sink?.Dispose();

            Console.WriteLine($"scenario {scenario} seed {seed} size {size} steps {chemSteps}");
            Console.WriteLine($"ignitions {sim.TotalIgnitions}, burnouts {sim.TotalBurnouts}, burning now {sim.BurningCount}");
            Console.WriteLine($"hash {hash.Value:x16}");
            return 0;
        }
    }
}
