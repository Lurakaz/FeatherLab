using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using MapGeneration;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers;
using PlayerStatsSystem;
using UnityEngine;
#if SL15
using UnityEngine.Playables;
#endif

namespace FeatherLab
{
    /// <summary>
    /// The server's own animation of the players' models. Nobody sees it; it is there because the hit boxes hang on the
    /// models' bones. It is also the most expensive thing a server does per player: a human's animator has 18 layers and moves
    /// 275 to 700 bones, about 0.14 ms of processor time per player and frame on a fast PC, most of it on the worker threads the
    /// main thread then waits for. Every player's game animates the players it sees by itself; none of this is sent.
    /// <para>
    /// player_animation_every_frames (15.0 only, AnimationRate.cs): 14.2's servers worked each player's animation out in every
    /// fourth frame, or 13 times a second if that was more often (CullingSubcontroller.SkipAnimationUpdate with the default
    /// quality). 15.0 does it in every frame. FeatherLab goes most of the way back: every third frame, a third of the players in each,
    /// and as in 14.2 always once a thirteenth of a second has passed. It is worked out with all the time that has passed, so
    /// nothing plays slower. The players' positions are not touched, they are up to date in every frame; only the pose of arms,
    /// legs and head can be two frames old.
    /// </para>
    /// <para>
    /// rest_unseen_players: a human nobody could hurt does not need hit boxes in the right pose. The animation of a human pauses
    /// while no player who could hurt them (another side, or anyone with friendly fire) is within a distance well beyond what the
    /// game's fog and position messages let anyone see, and goes on in the same frame when one comes near, caught up with. SCP-939
    /// counts from further away: it hears footsteps, and the game takes those from the animation.
    /// </para>
    /// <para>
    /// Only humans with the game's ordinary model, and only on a dedicated server. A player at rest is paused with the switch the
    /// game uses itself: in 15.0 the animator is switched off, and runs faster for the one frame in which it catches up, as
    /// CullingSubcontroller does it; in 14.2 it is the component that drives the animator.
    /// </para>
    /// </summary>
    internal sealed partial class PlayerAnimation
    {
        /// <summary>Who is near whom is worked out this often (seconds). A sprinting player gets less than a meter further.</summary>
        internal const double ScanInterval = 0.1;

        /// <summary>A new model rests at the earliest after this long (seconds): the role is being set up, the player gets their items.</summary>
        internal const double Settle = 5;

        /// <summary>... and is animated in every frame this long (seconds).</summary>
        internal const double FullRate = 2;

        /// <summary>The animation goes on this long after the last enemy went out of range (seconds).</summary>
        internal const double Hold = 3;

        /// <summary>
        /// Enemies nearer than this (meters) keep a human's animation going. The game sends a player's position only within 36 m
        /// in the facility, and on the surface within 100 m (15.0) or 70 m (14.2): nobody can aim at a player further away.
        /// </summary>
        internal const float Near = 44f;
#if SL15
        internal const float NearSurface = 122f;
#else
        internal const float NearSurface = 86f;
#endif

        /// <summary>After an unexpected error everything is given back, and tried again this much later (seconds); the third error is the last.</summary>
        internal const double RetryAfter = 10, ForgiveAfter = 900;
        internal const int MaxErrors = 3;

        /// <summary>SCP-939 hears the footsteps of a sprinting Chaos Insurgent from 60 m.</summary>
        internal const float Near939 = 75f;

        private sealed class Entry
        {
            public ReferenceHub Hub;
            public PlayerRoleBase Role;
            public AnimatedCharacterModel Model;
            public CullingSubcontroller Culler;
            public double Since, LastNear;
            public bool Resting;
            public int Seen;
#if SL15
            public Animator Animator;

            /// <summary>The frame time (Time.timeAsDouble) at which its animation was last worked out.</summary>
            public double Updated;

            /// <summary>How FeatherLab keeps it from being worked out now, if it does.</summary>
            public Way Held;
            public PlayableGraph Graph;

            /// <summary>It runs faster than normal to catch up; the game itself pauses it.</summary>
            public bool Fast, Paused;

            public int Offset;
#endif
        }

        /// <summary>A living player with a body, as someone who could be a danger.</summary>
        private struct Body
        {
            public ReferenceHub Hub;
            public Vector3 Position;
            public Team Team;
            public bool Surface, Hears, Wild;
        }

        private readonly Dictionary<ReferenceHub, Entry> _byHub = new Dictionary<ReferenceHub, Entry>(RefEq<ReferenceHub>.Instance);
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly bool?[] _harms = new bool?[256];
        private Body[] _bodies = new Body[64];
        private int _count, _generation, _errors;
        private double _nextScan, _nextPatchCheck, _retryAt, _errorAt;
        private bool _on, _broken, _everybody, _friendly, _listening;
        private bool? _dedicated;
        private string _why;
        private GameCode.Expected[] _code;

        /// <summary>Humans whose animation is paused now, and all humans FeatherLab looks after.</summary>
        public int Resting { get; private set; }

        public int Humans
        {
            get { return _entries.Count; }
        }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            bool rest = s.RestUnseenPlayers;
#if SL15
            int every = s.PlayerAnimationEvery;
#else
            const int every = 1;
#endif
            if (!rest && every <= 1)
            {
                if (_on) Restore();
                return;
            }
            if (now < _retryAt) return;
            try
            {
                if (_dedicated == null) _dedicated = Dedicated();
                if (_dedicated == false) return;
                if (!_on && !Start()) return;
                if (now >= _nextPatchCheck)
                {
                    _nextPatchCheck = now + 10;
                    if (!CheckOthers()) return;
                }
                if (now >= _nextScan)
                {
                    _nextScan = now + ScanInterval;
                    Scan(rest, now);
                }
#if SL15
                Animate(rest, every, now);
#endif
            }
            catch (Exception e)
            {
                Stumble(e, now);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Dedicated()
        {
            return ServerStatic.IsDedicated;
        }

        // ---- who may rest --------------------------------------------------------------------------------------------------------

        private void Scan(bool rest, double now)
        {
            _generation++;
            Array.Clear(_harms, 0, _harms.Length);
            HashSet<ReferenceHub> hubs = ReferenceHub.AllHubs;
            if (hubs.Count > _bodies.Length) _bodies = new Body[hubs.Count + 16];
            int n = 0;
            foreach (ReferenceHub hub in hubs)
            {
                PlayerRoleManager manager = hub.roleManager;
                PlayerRoleBase role = (object)manager == null ? null : manager.CurrentRole;
                var fpc = role as IFpcRole;
                FirstPersonMovementModule module = fpc == null ? null : fpc.FpcModule;
                if ((object)module == null) continue;
                Team team = role.Team;
                CharacterModel model = module.CharacterModelInstance;
                bool human = team != Team.SCPs && team != Team.Dead && (object)model != null && model.GetType() == typeof(AnimatedCharacterModel);
                Body b;
                b.Hub = hub;
                b.Position = module.Position;
                b.Team = team;
                b.Surface = hub.GetCurrentZone() == FacilityZone.Surface;
                b.Hears = role.RoleTypeId == RoleTypeId.Scp939;
                // Neither an SCP nor an ordinary human (an event's marshmallow man): takes no sides.
                b.Wild = !human && team != Team.SCPs;
                _bodies[n++] = b;
                if (human) Note(hub, role, (AnimatedCharacterModel)model, now);
            }
            for (int i = n; i < _count; i++) _bodies[i].Hub = null;
            _count = n;
            bool footsteps = rest && FootstepsWanted();
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (e.Seen != _generation)
                {
                    RemoveAt(i);
                    continue;
                }
                if (!rest || footsteps || IsNear(e))
                {
                    e.LastNear = now;
                    if (e.Resting) Wake(e);
                }
                else if (!e.Resting && now - e.LastNear >= Hold && now - e.Since >= Settle && !Watched(e))
                {
                    e.Resting = true;
                    Resting++;
#if !SL15
                    e.Culler.enabled = false;
#endif
                }
            }
        }

        private void Note(ReferenceHub hub, PlayerRoleBase role, AnimatedCharacterModel model, double now)
        {
            Entry e;
            if (_byHub.TryGetValue(hub, out e))
            {
                if (ReferenceEquals(e.Role, role) && ReferenceEquals(e.Model, model))
                {
                    e.Seen = _generation;
                    return;
                }
                RemoveAt(_entries.IndexOf(e));
            }
            // Set up in another frame: seen again at the next scan.
            if (model.Pooled || !ReferenceEquals(model.OwnerHub, hub)) return;
            var culler = model.GetComponentInChildren<CullingSubcontroller>(true);
            if (!culler) return;
            e = new Entry { Hub = hub, Role = role, Model = model, Culler = culler, Since = now, LastNear = now, Seen = _generation };
#if SL15
            e.Animator = _animatorOf(model);
            if (!e.Animator) return;
            e.Updated = Time.timeAsDouble;
            e.Offset = _nextOffset++ & 0xFFFF;
#endif
            _byHub[hub] = e;
            _entries.Add(e);
        }

        /// <summary>The one player whose animation is the proof for all the others (15.0) does not rest in the middle of it.</summary>
        private bool Watched(Entry e)
        {
#if SL15
            return ReferenceEquals(e, _subject);
#else
            return false;
#endif
        }

        /// <summary>Whether anyone who could hurt this human is close enough to matter.</summary>
        private bool IsNear(Entry e)
        {
            int self = -1;
            for (int i = 0; i < _count && self < 0; i++)
                if (ReferenceEquals(_bodies[i].Hub, e.Hub)) self = i;
            if (self < 0) return true;
            Vector3 at = _bodies[self].Position;
            Team team = _bodies[self].Team;
            bool surface = _bodies[self].Surface;
            for (int i = 0; i < _count; i++)
            {
                if (i == self) continue;
                float range = surface || _bodies[i].Surface ? NearSurface : Near;
                if (_bodies[i].Hears && range < Near939) range = Near939;
                if ((_bodies[i].Position - at).sqrMagnitude >= range * range) continue;
                if (_everybody || _friendly || _bodies[i].Wild || Harms(_bodies[i].Team, team)) return true;
            }
            return false;
        }

        private bool Harms(Team attacker, Team victim)
        {
            int i = ((int)attacker & 15) << 4 | (int)victim & 15;
            if (_harms[i] == null) _harms[i] = HitboxIdentity.IsDamageable(attacker, victim);
            return _harms[i].Value;
        }

        /// <summary>A plugin that listens to the players' footsteps gets them all: the game takes them from the animation.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool FootstepsWanted()
        {
            Delegate all = AnimatedCharacterModel.OnFootstepPlayed;
            if (all == null) return false;
            foreach (Delegate one in all.GetInvocationList())
                if (one.Method.DeclaringType != null && one.Method.DeclaringType.Assembly != typeof(AnimatedCharacterModel).Assembly) return true;
            return false;
        }

        private void Wake(Entry e)
        {
            e.Resting = false;
            Resting--;
#if !SL15
            // Its LateUpdate works the animation out in this frame, with all the time that has passed.
            if (e.Culler) e.Culler.enabled = true;
#endif
        }

        private void RemoveAt(int i)
        {
            Entry e = _entries[i];
            if (e.Resting) Resting--;
            // One model that is just being destroyed must not keep the others from getting theirs back.
            try { GiveBack(e); }
            catch (Exception x) { Safe.Report("player animation", x); }
            e.Resting = false;
            _byHub.Remove(e.Hub);
            int last = _entries.Count - 1;
            _entries[i] = _entries[last];
            _entries.RemoveAt(last);
        }

        /// <summary>Leaves the model the way the game has it.</summary>
        private static void GiveBack(Entry e)
        {
#if SL15
            if (!e.Animator) return;
            if (e.Held != Way.None || e.Fast) e.Animator.speed = 1f;
            // A model that is back in the game's pool is off there, and switched on when it is handed out again.
            if (e.Held != Way.Component || Assigned(e) && !e.Culler.AnimCulled) Resume(e);
            e.Held = Way.None;
            e.Fast = false;
#else
            if (e.Resting && e.Culler) e.Culler.enabled = true;
#endif
        }

        private static bool Assigned(Entry e)
        {
            return e.Model && !e.Model.Pooled && ReferenceEquals(e.Model.OwnerHub, e.Hub);
        }

        // ---- what others change ------------------------------------------------------------------------------------------------

        /// <summary>
        /// Damage between players the game calls friends, with friendly fire off: a plugin has rules of its own. From then on
        /// everybody counts as someone who could hurt anybody, until the next round.
        /// </summary>
        private void OnHurt(PlayerHurtEventArgs ev)
        {
            if (!_on || _friendly) return;
            try
            {
                var damage = ev.DamageHandler as AttackerDamageHandler;
                // SCP-018 hurts everybody it hits, also in the game's own rules.
                if (damage == null || damage is Scp018DamageHandler || damage.DealtHealthDamage + damage.AbsorbedAhpDamage <= 0f) return;
                ReferenceHub victim = ev.Player == null ? null : ev.Player.ReferenceHub;
                if ((object)victim == null || damage.Attacker.NetId == victim.netId) return;
                // The role the attacker had then: they may be dead by the time a grenade goes off.
                if (!HitboxIdentity.IsDamageable(damage.Attacker.Role, victim.GetRoleId())) _friendly = true;
            }
            catch (Exception e)
            {
                _friendly = true;
                Safe.Report("unseen players", e);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Listen(bool on)
        {
            if (on == _listening) return;
            _listening = on;
            if (on) PlayerEvents.Hurt += OnHurt;
            else PlayerEvents.Hurt -= OnHurt;
        }

        /// <summary>Other plugins' patches. False when the part is off because of one.</summary>
        private bool CheckOthers()
        {
            GameCode.FindHarmony();
            _everybody = false;
            for (int i = 0; i < _code.Length; i++)
            {
                string owner = GameCode.PatchedBy(_code[i].Found);
                if (owner == null) continue;
                if (i < Rules)
                {
                    // Someone else decides who can hurt whom: everybody could.
                    _everybody = true;
                    continue;
                }
                Fail("another plugin (" + owner + ") changes " + _code[i].Name, null);
                return false;
            }
            return true;
        }

        /// <summary>The first entries of _code are the rules for who can hurt whom.</summary>
        private const int Rules = 3;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool Start()
        {
            if (_code == null)
            {
                _code = new[]
                {
                    new GameCode.Expected(typeof(HitboxIdentity), "IsEnemy", "138a83f7bfde706f", typeof(Team), typeof(Team)),
                    new GameCode.Expected(typeof(HitboxIdentity), "IsDamageable", "62a799aef70ccee1", typeof(Team), typeof(Team)),
                    new GameCode.Expected(typeof(AttackerDamageHandler), "ProcessDamage", "8f39d16f22dc8cbc"),
#if SL15
                    new GameCode.Expected(typeof(CullingSubcontroller), "Update", "b7cc95b687eb9de3"),
                    new GameCode.Expected(typeof(CullingSubcontroller), "LateUpdate", "f2b21cd10b2c07ab"),
                    new GameCode.Expected(typeof(CullingSubcontroller), "OnReassigned", "97ce85ee9e29fabe"),
#else
                    new GameCode.Expected(typeof(CullingSubcontroller), "LateUpdate", "d62efbe73a7faff6"),
                    new GameCode.Expected(typeof(CullingSubcontroller), "UpdateAnimator", "d9e7abe24d5acb2d"),
                    new GameCode.Expected(typeof(CullingSubcontroller), "get_SkipAnimationUpdate", "b526171396b447c4"),
                    new GameCode.Expected(typeof(CullingSubcontroller), "OnReassigned", "0c1e98cca312d016"),
#endif
                };
                string wrong = GameCode.Verify(_code);
                if (wrong != null)
                {
                    Fail(wrong, null);
                    return false;
                }
#if SL15
                _animatorOf = GameCode.Call<Func<AnimatedCharacterModel, Animator>>(typeof(AnimatedCharacterModel), "get_Animator");
#endif
            }
            Listen(true);
            _on = true;
            return true;
        }

        // ---- on and off -----------------------------------------------------------------------------------------------------------

        /// <summary>Everything as the game has it (settings off, plugin disabled, failure).</summary>
        public void Restore()
        {
            _on = false;
            Listen(false);
#if SL15
            Unwatch();
            if (_trial != null) _trial.Again();
#endif
            for (int i = _entries.Count - 1; i >= 0; i--) RemoveAt(i);
            _entries.Clear();
            _byHub.Clear();
            Array.Clear(_bodies, 0, _bodies.Length);
            _count = 0;
            _nextScan = 0;
            Resting = 0;
        }

        /// <summary>A new round: a plugin's rules may be other ones.</summary>
        public void ClearRound()
        {
            _friendly = false;
        }

        /// <summary>
        /// Something threw (a model that is just being destroyed, say): everybody is animated again at once. That alone is no
        /// reason to do without this part until the restart, a third time or a member that is gone is.
        /// </summary>
        private void Stumble(Exception e, double now)
        {
#if SL15
            if (Blame(e))
            {
                Safe.Run("player animation", Restore);
                return;
            }
#endif
            if (now - _errorAt > ForgiveAfter) _errors = 0;
            _errorAt = now;
            if (++_errors >= MaxErrors || Safe.IsMissingMember(e))
            {
                Fail(e.GetType().Name + ": " + e.Message, e);
                return;
            }
            Safe.Report("player animation", e);
            _retryAt = now + RetryAfter;
            Safe.Run("player animation", Restore);
        }

        private void Fail(string why, Exception e)
        {
            _broken = true;
            _why = why;
            if (e != null) Safe.Report("player animation", e);
            Log.Warn("rest_unseen_players and player_animation_every_frames are off until the next restart: " + why + ". The players are animated as without FeatherLab.");
            try
            {
                Restore();
            }
            catch (Exception again)
            {
                Safe.Report("player animation", again);
            }
        }

        /// <summary>It is finding out right now what works on this server and what it is worth: nothing else is measured at the same time.</summary>
        internal bool Learns
        {
#if SL15
            get { return _on && !_broken && (_subject != null || Measuring); }
#else
            get { return false; }
#endif
        }

        /// <summary>It has everything it needs to find that out, and has not yet.</summary>
        internal bool Undecided
        {
#if SL15
            get { return _on && !_broken && _lower && _verdict == null && _awake >= Enough; }
#else
            get { return false; }
#endif
        }

        /// <summary>What FeatherLab is finding out about this server right now, with the players who are there; null: nothing.</summary>
        public string Pending(Settings s)
        {
#if SL15
            if (_on && !_broken && s.PlayerAnimationEvery > 1) return PendingRate(s.PlayerAnimationEvery);
#endif
            return null;
        }

        /// <summary>What is being done to the animators at this moment, in a few words. The freeze log asks, from another thread.</summary>
        public string Doing
        {
            get
            {
                if (!_on) return "every player animated in every frame";
#if SL15
                return Resting.ToString(Fmt.C) + " of " + Fmt.Count(_entries.Count, "human", "humans") + " at rest, the others animated in every " + DoingRate();
#else
                return Resting.ToString(Fmt.C) + " of " + Fmt.Count(_entries.Count, "human", "humans") + " at rest";
#endif
            }
        }

        public Part Tell(Settings s)
        {
            if (_broken) return Part.Broken(_why);
            if (_dedicated == false) return Part.Off("this is not a dedicated server");
            string text = !s.RestUnseenPlayers
                ? "nobody rests (rest_unseen_players is off)"
                : Resting.ToString(Fmt.C) + " of " + Fmt.Count(_entries.Count, "human", "humans") + ", because no enemy is near" + (_everybody || _friendly ? " (everybody counts as one: a plugin decides who can hurt whom)" : "");
#if SL15
            return Part.Works(text + "\n" + TellRate(s.PlayerAnimationEvery));
#else
            return s.RestUnseenPlayers ? Part.Works(text) : Part.Off("rest_unseen_players is off");
#endif
        }
    }
}
