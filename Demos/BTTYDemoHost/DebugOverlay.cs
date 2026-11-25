using System.Collections.Generic;
using BTTYEngine.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BTTYDemoHost
{
    /// <summary>
    /// SpriteBatch text overlay with a built-in 5x7 bitmap font, so demos need no content-pipeline font.
    /// Upper and lower case both draw as upper case.
    /// </summary>
    public sealed class DebugOverlay
    {
        readonly Texture2D _pixel;
        public int Scale = 2;
        public bool Visible = true;

        /// <summary>Widest a status line may be, in characters. Longer lines wrap onto the next row (indented), so the status column never runs under the help panel.</summary>
        public int MaxChars = int.MaxValue;

        /// <summary>The width in characters of the widest line of a panel, for sizing the status column next to it.</summary>
        public int CharsThatFit(int pixelWidth) => System.Math.Max(10, (pixelWidth - 16) / (6 * Scale));

        /// <summary>Wraps a line at spaces so no row is longer than <see cref="MaxChars"/>; continuation rows are indented two spaces.</summary>
        public IEnumerable<string> Wrap(string line)
        {
            if (line == null || line.Length <= MaxChars) { yield return line ?? ""; yield break; }
            string rest = line; bool first = true;
            while (rest.Length > 0)
            {
                int limit = first ? MaxChars : MaxChars - 2;
                if (rest.Length <= limit) { yield return (first ? "" : "  ") + rest; yield break; }
                int cut = rest.LastIndexOf(' ', limit);
                if (cut <= 0) cut = limit;
                yield return (first ? "" : "  ") + rest.Substring(0, cut);
                rest = rest.Substring(cut).TrimStart(' ');
                first = false;
            }
        }

        public DebugOverlay(GraphicsDevice gd)
        {
            _pixel = new Texture2D(gd, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        public void Draw(SpriteBatch sb, IEnumerable<string> lines, Telemetry telemetry = null, int eventLines = 6)
        {
            if (!Visible) return;
            var all = new List<string>();
            foreach (var l in lines) all.AddRange(Wrap(l));
            if (telemetry != null)
            {
                foreach (var c in telemetry.Counters()) all.Add($"{c.Key}: {c.Value}");
                foreach (var g in telemetry.Gauges()) all.Add($"{g.Key}: {g.Value:0.##}");
                all.Add("-- events --");
                var events = new List<TelemetryEvent>(telemetry.Events());
                for (int i = System.Math.Max(0, events.Count - eventLines); i < events.Count; i++)
                    all.Add($"{events[i].Tick} {events[i].Name} {events[i].Detail}");
            }

            int lineH = 9 * Scale;
            int maxChars = 0;
            foreach (var l in all) maxChars = System.Math.Max(maxChars, l.Length);
            sb.Draw(_pixel, new Rectangle(4, 4, maxChars * 6 * Scale + 8, all.Count * lineH + 8), Color.Black * 0.6f);
            int y = 8;
            foreach (var l in all) { DrawText(sb, l, 8, y, Color.White); y += lineH; }
        }

        /// <summary>Draws a right-aligned panel, one line each, for keyboard help ("KEY = Action").</summary>
        public void DrawPanel(SpriteBatch sb, IEnumerable<string> lines, int viewportWidth)
        {
            if (!Visible) return;
            var all = new List<string>(lines);
            int lineH = 9 * Scale, maxChars = 0;
            foreach (var l in all) maxChars = System.Math.Max(maxChars, l.Length);
            int w = maxChars * 6 * Scale + 16, x = viewportWidth - w - 4;
            sb.Draw(_pixel, new Rectangle(x, 4, w, all.Count * lineH + 8), Color.Black * 0.6f);
            int y = 8;
            foreach (var l in all) { DrawText(sb, l, x + 8, y, Color.White); y += lineH; }
        }

        public void DrawText(SpriteBatch sb, string text, int x, int y, Color color)
        {
            foreach (char ch in text)
            {
                char c = char.ToUpperInvariant(ch);
                if (c >= 32 && c <= 95)
                {
                    int g = (c - 32) * 5;
                    for (int col = 0; col < 5; col++)
                    {
                        byte bits = Font5x7[g + col];
                        for (int row = 0; row < 7; row++)
                            if ((bits & (1 << row)) != 0)
                                sb.Draw(_pixel, new Rectangle(x + col * Scale, y + row * Scale, Scale, Scale), color);
                    }
                }
                x += 6 * Scale;
            }
        }

        // Classic 5x7 column-major font, ASCII 32..95 (space to underscore). Bit 0 = top row.
        static readonly byte[] Font5x7 =
        {
            0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x5F,0x00,0x00, 0x00,0x07,0x00,0x07,0x00, 0x14,0x7F,0x14,0x7F,0x14,
            0x24,0x2A,0x7F,0x2A,0x12, 0x23,0x13,0x08,0x64,0x62, 0x36,0x49,0x55,0x22,0x50, 0x00,0x05,0x03,0x00,0x00,
            0x00,0x1C,0x22,0x41,0x00, 0x00,0x41,0x22,0x1C,0x00, 0x14,0x08,0x3E,0x08,0x14, 0x08,0x08,0x3E,0x08,0x08,
            0x00,0x50,0x30,0x00,0x00, 0x08,0x08,0x08,0x08,0x08, 0x00,0x60,0x60,0x00,0x00, 0x20,0x10,0x08,0x04,0x02,
            0x3E,0x51,0x49,0x45,0x3E, 0x00,0x42,0x7F,0x40,0x00, 0x42,0x61,0x51,0x49,0x46, 0x21,0x41,0x45,0x4B,0x31,
            0x18,0x14,0x12,0x7F,0x10, 0x27,0x45,0x45,0x45,0x39, 0x3C,0x4A,0x49,0x49,0x30, 0x01,0x71,0x09,0x05,0x03,
            0x36,0x49,0x49,0x49,0x36, 0x06,0x49,0x49,0x29,0x1E, 0x00,0x36,0x36,0x00,0x00, 0x00,0x56,0x36,0x00,0x00,
            0x08,0x14,0x22,0x41,0x00, 0x14,0x14,0x14,0x14,0x14, 0x00,0x41,0x22,0x14,0x08, 0x02,0x01,0x51,0x09,0x06,
            0x32,0x49,0x79,0x41,0x3E, 0x7E,0x11,0x11,0x11,0x7E, 0x7F,0x49,0x49,0x49,0x36, 0x3E,0x41,0x41,0x41,0x22,
            0x7F,0x41,0x41,0x22,0x1C, 0x7F,0x49,0x49,0x49,0x41, 0x7F,0x09,0x09,0x09,0x01, 0x3E,0x41,0x49,0x49,0x7A,
            0x7F,0x08,0x08,0x08,0x7F, 0x00,0x41,0x7F,0x41,0x00, 0x20,0x40,0x41,0x3F,0x01, 0x7F,0x08,0x14,0x22,0x41,
            0x7F,0x40,0x40,0x40,0x40, 0x7F,0x02,0x0C,0x02,0x7F, 0x7F,0x04,0x08,0x10,0x7F, 0x3E,0x41,0x41,0x41,0x3E,
            0x7F,0x09,0x09,0x09,0x06, 0x3E,0x41,0x51,0x21,0x5E, 0x7F,0x09,0x19,0x29,0x46, 0x46,0x49,0x49,0x49,0x31,
            0x01,0x01,0x7F,0x01,0x01, 0x3F,0x40,0x40,0x40,0x3F, 0x1F,0x20,0x40,0x20,0x1F, 0x3F,0x40,0x38,0x40,0x3F,
            0x63,0x14,0x08,0x14,0x63, 0x07,0x08,0x70,0x08,0x07, 0x61,0x51,0x49,0x45,0x43, 0x00,0x7F,0x41,0x41,0x00,
            0x02,0x04,0x08,0x10,0x20, 0x00,0x41,0x41,0x7F,0x00, 0x04,0x02,0x01,0x02,0x04, 0x40,0x40,0x40,0x40,0x40,
        };
    }
}
