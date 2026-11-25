using Microsoft.Xna.Framework;

namespace BTTYEngine
{
    /// <summary>Where simulation code sends visual particles. Lets fire and chemistry run headless (tests, validators).</summary>
    public interface IParticleSink
    {
        void Spawn(Vector3 pos, Vector3 speed, float scale, Color col, double life, bool gravity);
    }
}
