// Guns in the world and the map's decoration, part of the stand-in game. The bodies that only say "throw Graft.Missing" are the
// game's own code when the tests run (graft/Graft.cs).
using System.Collections.Generic;
using UnityEngine;

namespace InventorySystem.Items.Firearms
{
    /// <summary>A gun on the floor or in a hand. The game keeps one per serial number.</summary>
    public class FirearmWorldmodel : MonoBehaviour
    {
        public static readonly Dictionary<ushort, FirearmWorldmodel> Instances = new Dictionary<ushort, FirearmWorldmodel>();
        public Renderer[] Renderers { get; private set; }
        public FirearmWorldmodel() : this(new Renderer[0]) { }
        public FirearmWorldmodel(params Renderer[] parts) { Renderers = parts; }
    }
}

public class RoomLight : MonoBehaviour { }

#if SL15
public class AutoRotate : MonoBehaviour
{
    public class RotationSpeed
    {
        public Vector3 Value { get; private set; }
        public float Multiplier { get; private set; }
        public RotationSpeed(Vector3 value) { Value = value; Multiplier = 1f; }
    }

    private Transform _cachedTr;
    private Quaternion _initialLocalRotation;
    private Vector3 _localAxis;
    private float _degreesPerSecond;
    private float _angle;
    public RotationSpeed RotateDegreesPerSecond { get; private set; }
    public AutoRotate() { FakeStart(new Vector3(0, 90, 0)); }
    void FakeStart(Vector3 speed)
    {
        RotateDegreesPerSecond = new RotationSpeed(speed);
        _cachedTr = transform;
        _initialLocalRotation = _cachedTr.localRotation;
        _degreesPerSecond = speed.magnitude;
        _localAxis = speed / _degreesPerSecond;
    }
    private void Update() { throw Graft.Missing; }

    /// <summary>Harness: Unity's per-frame call.</summary>
    public void FakeFrame() { if (isActiveAndEnabled) Update(); }
}
#else
public class Rotate : MonoBehaviour
{
    private Vector3 speed = new Vector3(0, 90, 0);
    private void Update() { throw Graft.Missing; }

    /// <summary>Harness: Unity's per-frame call.</summary>
    public void FakeFrame() { if (isActiveAndEnabled) Update(); }
}
#endif
