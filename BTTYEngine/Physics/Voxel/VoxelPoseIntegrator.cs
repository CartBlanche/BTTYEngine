using BepuPhysics;
using BepuUtilities;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// Global gravity for the voxel adapter's own simulation. Per-body gravity scale and damping are applied by the adapter on the main thread
    /// before the step (a few dozen bodies), so nothing here looks a body up: this callback runs vectorised on worker threads.
    /// </summary>
    internal struct VoxelPoseIntegrator : IPoseIntegratorCallbacks
    {
        public Vector3 Gravity;
        Vector3Wide gravityWideDt;

        public VoxelPoseIntegrator(Vector3 gravity) { Gravity = gravity; gravityWideDt = default; }

        public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public readonly bool AllowSubstepsForUnconstrainedBodies => false;
        public readonly bool IntegrateVelocityForKinematics => false;

        public void Initialize(Simulation simulation) { }

        public void PrepareForIntegration(float dt) { gravityWideDt = Vector3Wide.Broadcast(Gravity * dt); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void IntegrateVelocity(System.Numerics.Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia,
            System.Numerics.Vector<int> integrationMask, int workerIndex, System.Numerics.Vector<float> dt, ref BodyVelocityWide velocity)
        {
            velocity.Linear += gravityWideDt;
        }
    }
}
