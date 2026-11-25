using System;
using System.Collections.Generic;
using BTTYEngine;
using Microsoft.Xna.Framework;

namespace BTTYDemoHost
{
    /// <summary>
    /// A visual layer over the chemistry: each voxel it touches keeps its original colours and the displayed colour is composed from them.
    /// Wet tints blue, petrol purple, burning glows orange; the tint clears when the state does. Driven by the simulation's events and never
    /// feeds back into it.
    /// </summary>
    public sealed class VoxelTint
    {
        struct Look { public Color Top, Side; public byte Material; public bool Wet, Soaked, Burning; }
        delegate void Modify(ref Look look);

        readonly Dictionary<long, Look> _looks = new Dictionary<long, Look>();
        public Color WetColor = new Color(25, 55, 110);
        public Color SoakColor = new Color(70, 45, 95);
        public Color BurnColor = new Color(255, 110, 20);

        public int Count => _looks.Count;
        public void Clear() => _looks.Clear();

        static long K(int x, int y, int z) => (long)x | ((long)y << 21) | ((long)z << 42);

        public void Burning(VoxelWorld w, int x, int y, int z, bool on) => Update(w, x, y, z, (ref Look l) => l.Burning = on);
        public void Coating(VoxelWorld w, int x, int y, int z, bool wet, bool soaked) => Update(w, x, y, z, (ref Look l) => { l.Wet = wet; l.Soaked = soaked; });

        void Update(VoxelWorld w, int x, int y, int z, Modify change)
        {
            long key = K(x, y, z);
            var v = w.GetVoxel(x, y, z);
            if (!v.Active) { _looks.Remove(key); return; }
            if (!_looks.TryGetValue(key, out var look) || look.Material != v.Material)
                look = new Look { Top = new Color(v.TR, v.TG, v.TB), Side = new Color(v.SR, v.SG, v.SB), Material = v.Material };
            change(ref look);
            if (!look.Wet && !look.Soaked && !look.Burning) _looks.Remove(key); else _looks[key] = look;

            Color top = look.Top, side = look.Side;
            if (look.Wet) { top = Color.Lerp(top, WetColor, 0.45f); side = Color.Lerp(side, WetColor, 0.45f); }
            if (look.Soaked) { top = Color.Lerp(top, SoakColor, 0.5f); side = Color.Lerp(side, SoakColor, 0.5f); }
            if (look.Burning) { top = Color.Lerp(top, BurnColor, 0.65f); side = Color.Lerp(side, BurnColor, 0.55f); }
            w.SetVoxel(x, y, z, true, v.Destructable, v.Type, top, side, v.Material);
            w.QueueRebuild(x, y, z);
        }
    }
}
