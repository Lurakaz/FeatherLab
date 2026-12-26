using System;
using InventorySystem.Items.Firearms;
using InventorySystem.Items.Firearms.Modules.Misc;
using Mirror;
using PlayerRoles.PlayableScps;
using RelativePositioning;
using UnityEngine;

namespace FeatherLab.Hits
{
    /// <summary>
    /// The shot the server is working out right now (ShotBacktrackData.ProcessShot), and how far back in time it belongs.
    /// <para>
    /// The game puts the shooter and his target back to where the shooter's game says they were, but only as far as the last
    /// recorded positions allow: 80 ms for the shooter, 320 to 400 ms for the target, counted from now. A shot that waited in the
    /// queue or was held up on the way is older than that, and the shooter's own position is not among his recorded ones when
    /// his messages arrive in bursts. Then the bullet starts in the wrong place, up to half a metre to the side.
    /// </para>
    /// <para>
    /// The other side of it is the one who is hit. He sees himself where he is now, not where the shooter saw him, so a shot
    /// from the past can hit him behind a wall he has already reached. The game allows that for as long as it looks back. Here
    /// it has a limit that does not depend on anyone's ping (<see cref="HitRegistration.Cover"/>): who has been out of the
    /// shooter's sight for longer than that on the server is not hit any more (<see cref="Fair"/>). And nobody shoots from around a corner
    /// the server has not seen him come around, any more than the game itself allows (<see cref="FromThere"/>).
    /// </para>
    /// </summary>
    internal static class Shot
    {
        /// <summary>A body turns to where its player looks this long after the message (22 per second, FpcMouseLook).</summary>
        public const double LookDelay = 0.045;

        /// <summary>The game remembers the shooter for this long, and the target for this long (seconds).</summary>
        private const double GameShooter = 0.1, GameTarget = 0.32;

        /// <summary>... and lets the shooter be this far ahead at the speed he has on the server (seconds).</summary>
        private const float GameAhead = 0.15f;

        /// <summary>A target's place on the shooter's screen trails behind by at most this much more than the ping.</summary>
        private const double Trail = 0.3;

        /// <summary>The server may be this far behind the shooter's own game (seconds at his top speed, then metres).</summary>
        private const float Behind = 0.35f, BehindMetres = 0.3f;

        /// <summary>Test seam: whether the places of shooter and target are corrected. On a server this is never changed.</summary>
        internal static bool Places = true;

        public static bool Active;
        public static Track Shooter, Target;
        public static ReferenceHub Primary;

        /// <summary>Now, how long the shot waited in the queue, and the shooter's ping (seconds).</summary>
        public static double Now, Age, Ping;

        /// <summary>Every shot has another number.</summary>
        public static int Number;

        /// <summary>What came of it, for the data log.</summary>
        public static bool Hit, Head;
        public static Cause? Saved;
        public static float ShooterOff, TargetOff, PictureOff;
        public static double Hidden;
        private static bool _covered, _corner, _refused;

        private static RelativePosition _place, _targetPlace;
        private static MovementTracer _shooterTracer, _targetTracer;
        private static double _seen;
        private static bool _seenKnown;

        /// <summary>Harmony prefix of ShotBacktrackData.ProcessShot.</summary>
        public static void Before(ref ShotBacktrackData __instance, Firearm firearm)
        {
            Active = false;
            if (!HitRegistration.On) return;
            try
            {
                ReferenceHub owner = firearm.Owner;
                // A bot of the server has no screen of its own: what the server has is what it aimed at.
                if (owner == null || owner.isLocalPlayer || owner.IsDummy || owner.connectionToClient == null) return;
                Shooter = Tracks.Get(owner);
                if (Shooter == null || !HitRegistration.Remembering()) return;
                Now = NetworkTime.time;
                Age = Math.Max(0, Now - __instance.CreationTimestamp);
                Ping = Math.Max(0, Math.Min(1, owner.connectionToClient.rtt));
                Primary = __instance.HasPrimaryTarget ? __instance.PrimaryTargetHub : null;
                Target = Tracks.Get(Primary);
                _place = __instance.RelativeOwnerPosition;
                _targetPlace = __instance.PrimaryTargetRelativePosition;
                _shooterTracer = Shooter.Module.Tracer;
                _targetTracer = Target == null ? null : Target.Module.Tracer;
                _seenKnown = Hit = Head = _covered = _corner = _refused = false;
                Saved = null;
                ShooterOff = TargetOff = PictureOff = 0;
                Hidden = 0;
                unchecked { Number++; }
                HitStats.Begin(Ping);
                HitStats.Now.Shots++;
                if (Age >= ShotQueue.GameTimeout) HitStats.Now.Late++;
                Active = true;
            }
            catch (Exception e)
            {
                HitRegistration.Fail(e);
            }
        }

        /// <summary>Harmony finalizer of ShotBacktrackData.ProcessShot: also runs when something failed in between.</summary>
        public static void After(Exception __exception)
        {
            bool active = Active;
            Active = false;
            if (!active) return;
            try
            {
                if (__exception == null)
                {
                    DataLog.Shot();
                    return;
                }
                // The game switches the shooter's own hitboxes off for the shot. After an error it leaves them off, and nobody
                // could hit him until he fires again.
                foreach (HitboxIdentity h in Shooter.Module.CharacterModelInstance.Hitboxes) h.SetColliders(true);
                HitStats.Restored++;
            }
            catch (Exception e)
            {
                HitRegistration.Fail(e);
            }
        }

        /// <summary>
        /// Harmony postfix of MovementTracer.GenerateBounds, the box the game holds a shooter or a target in. It is made larger where
        /// the game's memory is too short, and taken away from a target who has been out of sight for too long.
        /// </summary>
        public static void Box(MovementTracer __instance, ref Bounds __result)
        {
            if (!Active || !Places) return;
            try
            {
                if (ReferenceEquals(__instance, _shooterTracer)) ShooterBox(ref __result);
                else if (ReferenceEquals(__instance, _targetTracer)) TargetBox(ref __result);
            }
            catch (Exception e)
            {
                HitRegistration.Fail(e);
            }
        }

        private static void ShooterBox(ref Bounds box)
        {
            Vector3 place = _place.Position, eye = Shooter.Hub.PlayerCameraReference.position;
            // What the game makes of the box right after this (FpcBacktracker), and where it would put him.
            Bounds own = box;
            if (!Physics.Linecast(eye, place, Walls)) own.Encapsulate(Shooter.Module.Position + Shooter.Module.Motor.Velocity * GameAhead);
            Vector3 game = own.ClosestPoint(place);
            if ((game - place).sqrMagnitude < 1E-6f) return;
            double since = Now - Age - Behind;
            // His own game says where he was with every message, in order: a true place lies on that way. It must also be near where
            // the server had him, with no wall between.
            if (Shooter.Passed(place, Now, since) && Shooter.Nearest(place, since) <= Shooter.Speed * Behind + BehindMetres &&
                !Physics.Linecast(eye, place, Walls, QueryTriggerInteraction.Ignore) && FromThere(place, game))
            {
                box.Encapsulate(place);
                ShooterOff = (place - game).magnitude;
                HitStats.Now.Shooter(ShooterOff);
                return;
            }
            // Otherwise at least every place the server itself had him at in that time.
            if (Age > 0.03) Shooter.Hold(ref box, Math.Max(Now - Age - GameShooter, Now - HitRegistration.Cover), Now);
        }

        private static void TargetBox(ref Bounds box)
        {
            Vector3 place = _targetPlace.Position;
            if (!Fair(Target, place))
            {
                _refused = true;
                // He stays where he is, behind his cover, and the bullet meets that.
                box = new Bounds(Target.Module.Position, Vector3.zero);
                return;
            }
            double back = Math.Min(HitRegistration.MaxRewind, Age + Ping + Trail);
            if (back <= GameTarget) return;
            Vector3 game = box.ClosestPoint(place);
            if ((game - place).sqrMagnitude < 1E-6f || !Target.Hold(ref box, Now - back, Now)) return;
            TargetOff = (box.ClosestPoint(place) - game).magnitude;
            HitStats.Now.Target(TargetOff);
        }

        // ---- fairness ------------------------------------------------------------------------------------------------------

        /// <summary>What nobody can see or shoot through: walls and other solid scenery, and closed doors.</summary>
        private static int Walls
        {
            get { return VisionInformation.VisionLayerMask; }
        }

        /// <summary>
        /// Whether the shooter may be at a place that is further than the game's own box: only if he sees his target from the game's place
        /// for him (<paramref name="game"/>) too, or was at the place on the server a moment ago (a late shot). Otherwise a player whose
        /// connection stutters would shoot from around a corner behind which everybody else still sees him.
        /// </summary>
        private static bool FromThere(Vector3 place, Vector3 game)
        {
            double cover = HitRegistration.Cover;
            if (Shooter.SinceAt(place, Now, cover + 0.001) <= cover) return true;
            if (Target == null) return false;
            Vector3 eye = Shooter.Hub.PlayerCameraReference.position - Shooter.Module.Position;
            if (Sees(game + eye, _targetPlace.Position)) return true;
            _corner = true;
            HitStats.Now.Corners++;
            return false;
        }

        /// <summary>
        /// Whether a player may be hit at a place where the shooter saw him: the server had him there within the last
        /// <see cref="HitRegistration.Cover"/> seconds, or he was still to be seen from the shooter's eyes at some moment since then.
        /// </summary>
        internal static bool Fair(Track who, Vector3 place)
        {
            if (who.FairShot == Number) return who.IsFair;
            who.FairShot = Number;
            return who.IsFair = InSight(who, place);
        }

        private static bool InSight(Track who, Vector3 place)
        {
            const int looks = 4;
            double cover = HitRegistration.Cover;
            if (who.SinceAt(place, Now, cover + 0.001) <= cover) return true;
            Vector3 eye = Shooter.Hub.PlayerCameraReference.position;
            // The earliest first: whoever has just run behind a wall was to be seen then.
            for (int i = looks; i >= 0; i--)
            {
                Vector3 at;
                if (who.PlaceAt(Now - cover * i / looks, out at) && Sees(eye, at)) return true;
            }
            return false;
        }

        /// <summary>
        /// The target was out of sight for too long, and where the shooter's game drew him: only a bullet that would have hit him there has
        /// lost anything by that. (A game names the player nearest to the crosshair, whether he can be seen or not, so most shots at
        /// somebody behind a wall are none of these.)
        /// </summary>
        public static bool Refuses(out Vector3 place)
        {
            place = _targetPlace.Position;
            return _refused && !_covered && !Hit;
        }

        /// <summary>Counts a shot that the limit took a hit from.</summary>
        public static void Cover()
        {
            if (_covered) return;
            _covered = true;
            HitStats.Now.Covered++;
        }

        // Head, chest, both sides, legs: seen from his middle, to the side and up (metres).
        private static readonly Vector2[] Points = { new Vector2(0, 0.6f), new Vector2(0, 0.2f), new Vector2(0.26f, 0.2f), new Vector2(-0.26f, 0.2f), new Vector2(0, -0.5f) };

        /// <summary>Whether any part of a body at a place can be seen from an eye.</summary>
        internal static bool Sees(Vector3 eye, Vector3 body)
        {
            Vector3 side = new Vector3(body.z - eye.z, 0, eye.x - body.x).normalized;
            for (int i = 0; i < Points.Length; i++)
            {
                Vector2 p = Points[i];
                if (!Physics.Linecast(eye, new Vector3(body.x + side.x * p.x, body.y + p.y, body.z + side.z * p.x), Walls, QueryTriggerInteraction.Ignore)) return true;
            }
            return false;
        }

        /// <summary>Counts a hit, and how long the one who was hit had been out of the shooter's sight by then: what the limit is about.</summary>
        internal static void Count(Track who)
        {
            if (Hit) return;
            Hit = true;
            HitStats.Now.Hits++;
            if (who == null) return;
            const double step = 0.05, most = 0.5;
            Vector3 eye = Shooter.Hub.PlayerCameraReference.position, at;
            double ago = 0;
            while (ago < most && who.PlaceAt(Now - ago, out at) && !Sees(eye, at)) ago += step;
            Hidden = ago;
            if (ago > 0) HitStats.Now.HiddenHit(ago);
        }

        /// <summary>Why the shot did not count although the shooter saw his enemy, for the data log; null when that is not so.</summary>
        internal static string Refused
        {
            get { return _covered ? "cover" : _corner ? "corner" : null; }
        }

        // ---- the shooter's picture -------------------------------------------------------------------------------------------

        /// <summary>
        /// How old the shooter's picture was: the server's time whose state he had on his screen when he fired. His game says where
        /// it drew his target, which tells the time when the target moves; the ping tells it otherwise.
        /// </summary>
        public static double Seen
        {
            get
            {
                if (_seenKnown) return _seen;
                _seenKnown = true;
                double expected = _seen = Now - Age - Ping;
                if (Target == null) return _seen;
                _seen = Target.WhenShown(_targetPlace.Position, expected, 0.35, Math.Min(0.1, Age + Ping), out PictureOff);
                if (Target.Moved(_seen, 0.3) > 0.5f) HitStats.Now.Picture(_seen - expected, PictureOff);
                return _seen;
            }
        }

        /// <summary>How far the target was from the shooter (metres), for the data log.</summary>
        internal static float Distance
        {
            get { return Target == null ? 0 : (_targetPlace.Position - _place.Position).magnitude; }
        }
    }
}
