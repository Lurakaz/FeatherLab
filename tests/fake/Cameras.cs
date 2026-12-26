// SCP-079's cameras in the stand-in game. Bodies that say "throw Graft.Missing" are the game's own code when the harness is built (graft/Graft.cs).
using System;
using System.Collections.Generic;
using UnityEngine;
#pragma warning disable 169, 649, 414

namespace PlayerRoles.PlayableScps.Scp079
{
    using PlayerRoles.PlayableScps.Scp079.Cameras;

    public partial class Scp079Role
    {
        public static readonly HashSet<Scp079Role> ActiveInstances = new HashSet<Scp079Role>();
        public static bool LocalInstanceActive { get { return false; } }
        public Scp079CurrentCameraSync CurrentCameraSync { get; private set; }
        /// <summary>14.2 asks the role itself.</summary>
        public Scp079Camera CurrentCamera { get { Scp079Camera c; return CurrentCameraSync != null && CurrentCameraSync.TryGetCurrentCamera(out c) ? c : null; } }
        /// <summary>Harness: an SCP-079 that can look through cameras.</summary>
        public void FakeStart() { CurrentCameraSync = new Scp079CurrentCameraSync(); ActiveInstances.Add(this); }
    }

    public abstract class Scp079InteractableBase : MonoBehaviour
    {
        public static readonly HashSet<Scp079InteractableBase> AllInstances = new HashSet<Scp079InteractableBase>();
    }
    /// <summary>Harness: something else SCP-079 can use.</summary>
    public class FakeSpeaker : Scp079InteractableBase { }
}

namespace PlayerRoles.PlayableScps.Scp079.GUI
{
    public class Scp079CursorManager { public static bool LockCameras { get { return false; } } }
}

namespace PlayerRoles.PlayableScps.Scp079.Cameras
{
    public class Scp079CurrentCameraSync
    {
        private Scp079Camera _camera;
        public bool TryGetCurrentCamera(out Scp079Camera cam) { cam = _camera; return cam != null; }
        /// <summary>Harness: SetCurrentCamera without the network.</summary>
        public void FakeTake(Scp079Camera cam)
        {
            _camera = cam;
            // An SCP-079 always looks through some camera; without one it is dead, and no longer in the list.
            foreach (Scp079Role role in new List<Scp079Role>(Scp079Role.ActiveInstances)) if (role.CurrentCameraSync == this && cam == null) Scp079Role.ActiveInstances.Remove(role);
            if (cam != null) cam.IsActive = true;
        }
    }

    public class Scp079Camera : Scp079InteractableBase
    {
        public static event Action<Scp079Camera> OnAnyCameraStateChanged;
        public CameraRotationAxis VerticalAxis = new CameraRotationAxis(), HorizontalAxis = new CameraRotationAxis();
        public CameraZoomAxis ZoomAxis = new CameraZoomAxis();
        public Transform CameraAnchor = new Transform();
        public bool IsToy { get; set; }
        private bool _isActive;
        public bool IsActive
        {
            get { return _isActive; }
            set { if (_isActive == value) return; _isActive = value; if (OnAnyCameraStateChanged != null) OnAnyCameraStateChanged(this); }
        }
        public bool IsUsedByLocalPlayer { get { return false; } }
        public Vector3 CameraPosition { get; private set; }
        public float VerticalRotation { get; private set; }
        public float HorizontalRotation { get; private set; }
        public float RollRotation { get; private set; }
        protected virtual void Update() { throw Graft.Missing; }

        public int FakeUpdates;
        public void FakeFrame() { if (!enabled) return; FakeUpdates++; Update(); }
        public string FakeState { get { return _isActive + " " + VerticalAxis.FakeState + " " + HorizontalAxis.FakeState + " " + ZoomAxis.FakeState + " " + CameraPosition.x; } }
    }

    public abstract class CameraAxisBase
    {
        private float _val;
        private bool _wasEverSet;
        private bool _wasMoving;
        private float _soundLerpSpeed = 5;
        private float _soundStopSpeed = 2;
        private float _localPlayerDiffLimiter = 1;
        private Vector2 _constraints = new Vector2(-90, 90);
        public AudioSource SoundEffectSource = new AudioSource();
        public AnimationCurve SpeedCurve = new AnimationCurve(new Keyframe(0, 60)), VolumeCurve = new AnimationCurve(new Keyframe(0, 0.8f)), PitchCurve = new AnimationCurve(new Keyframe(0, 1));
        public float CurValue { get; private set; }
        protected bool IsFirstperson { get { return false; } }
        protected bool IsSpectating { get { return false; } }
        protected virtual float SpectatorLerpMultiplier { get { return 0; } }
        public float TargetValue
        {
            get { return _val; }
            set
            {
                _val = Mathf.Clamp(value % 360f, _constraints.x, _constraints.y);
                if (_wasEverSet) return;
                CurValue = _val;
                _wasEverSet = true;
                _wasMoving = true;
                OnValueChanged(_val, null);
            }
        }
        internal virtual void Update(Scp079Camera cam) { throw Graft.Missing; }
        protected virtual void OnValueChanged(float newValue, Scp079Camera cam) { FakeTurned++; }
        public int FakeTurned;
        public string FakeState { get { return CurValue + "/" + _val + "/" + _wasMoving + "/" + SoundEffectSource.volume + "/" + SoundEffectSource.isPlaying + "/" + FakeTurned; } }
    }

    public class CameraRotationAxis : CameraAxisBase
    {
        private bool _isVertical;
        private float MouseInput { get { return 0; } }
        internal override void Update(Scp079Camera cam) { throw Graft.Missing; }
    }

    public class CameraZoomAxis : CameraAxisBase
    {
        public float CurrentZoom { get { return 1; } }
        private void UpdateInputs() { }
        internal override void Update(Scp079Camera cam) { throw Graft.Missing; }
    }
}

namespace UserSettings.ControlsSettings
{
    public static class SensitivitySettings { public static bool Invert { get { return false; } } public static float AdsReductionMultiplier { get { return 1; } } }
}

namespace Utils.NonAllocLINQ
{
    public static class HashsetExtensions
    {
        public static bool All<T>(this HashSet<T> target, Func<T, bool> condition, bool emptyResult = true)
        {
            foreach (T t in target) { if (!condition(t)) return false; emptyResult = true; }
            return emptyResult;
        }
    }
}
