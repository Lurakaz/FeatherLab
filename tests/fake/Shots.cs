// The types of the game's shot code FeatherLab's hit registration takes part in, part of the fake game. Here only the switching on and
// off is tested, with the plugin's other parts; what it does to a shot is tested in tests/hits, with the game's own code.
using System;
using UnityEngine;

public class MovementTracer
{
    public MovementTracer(byte size, byte cooldown, float teleportDistance) { }
    public void Record(Vector3 plyPosition) { }
    public Bounds GenerateBounds(float time, bool ignoreTeleports) { return default(Bounds); }
}

public interface IDestructible
{
    uint NetworkId { get; }
    Vector3 CenterOfMass { get; }
}

namespace PlayerRoles.FirstPersonControl
{
    public class FpcBacktracker : IDisposable
    {
        public FpcBacktracker(ReferenceHub hub, Vector3 claimedPos, Quaternion claimedRot, float backtrack, float forecast, bool ignoreTp, bool restoreUponDeath) { }
        public FpcBacktracker(ReferenceHub attacker, Vector3 claimedPos, Quaternion claimedRot, float backtrack, float forecast) { }
        public FpcBacktracker(ReferenceHub target, Vector3 claimedPos, float backtrack) { }
        public void RestorePosition() { }
        public void Dispose() { }
    }
}

namespace InventorySystem.Items.Firearms.Modules.Misc
{
    public class HitscanResult { }
}

namespace InventorySystem.Items.Firearms.Modules
{
    using InventorySystem.Items.Firearms.Modules.Misc;

    public abstract class HitscanHitregModuleBase : MonoBehaviour
    {
        protected void ServerAppendPrescan(Ray targetRay, HitscanResult toAppend) { }
        protected virtual bool ValidateTarget(IDestructible target, HitscanResult resultThusFar) { return true; }
    }
}
