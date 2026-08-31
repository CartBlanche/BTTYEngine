using Microsoft.Xna.Framework;

namespace Audio3D.Core.Audio;

public sealed class SpatialEmitter : IAudioEmitter
{
    public Vector3 Position { get; set; }
    public Vector3 Forward { get; set; } = Vector3.UnitX;
    public Vector3 Up { get; set; } = Vector3.Up;
    public Vector3 Velocity { get; set; } = Vector3.Zero;
}
