using System;
using System.Runtime.CompilerServices;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using LightContainmentZoneDecontamination;
using MapGeneration;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Turns the Light Containment decontamination gas off once decontamination has done its job.
    ///
    /// When decontamination finishes, the game sets its status to Forced. From then on every player's game runs the gas
    /// (smoke particle systems in the Light Containment rooms) for the rest of the round (the dedicated server has no copy of
    /// it: its DecontaminationGas class is empty). The zone's elevators are locked, its doors closed and locked,
    /// and every second the Decontaminating effect is given to each living player whose last known zone is Light
    /// Containment.
    ///
    /// The only switch for the gas is the status: once decontamination has run for the configured time
    /// and no living player is in the zone, FeatherLab sets it to Disabled, the game's own "decontamination disabled" state,
    /// which turns the gas off on every player's game. On the server that state also unlocks the elevators and the zone's
    /// doors, so in the same frame FeatherLab restores all of that with the game's own calls: DisableElevators (the lock
    /// decontamination itself uses) and the DeconFinish door event (which closes and locks the Light Containment doors).
    /// The wall displays of those elevators on the Heavy Containment side would show their normal text while the status is
    /// Disabled; FeatherLab sets them to the text they show while decontamination is forced. The game keeps treating the zone as
    /// decontaminated throughout (IsDecontaminating stays true, nothing else in the game reads the status).
    ///
    /// If a living player with a body is ever in the zone again, by the game's own test or by position (an admin teleport,
    /// another plugin), FeatherLab sets the status back to Forced at once (checked four times a second), which runs the game's
    /// own decontamination finish again: the effect is given again, and the gas comes back. SCP-079 looking through a Light
    /// Containment camera only holds the gas on until it looks away: the effect would do nothing to it (it has no health).
    /// When the Alpha Warhead detonates, the game itself sets the status to Disabled and unlocks the elevators; if FeatherLab has
    /// the gas off at that moment the status already is Disabled, so FeatherLab completes what the game does (unlocks the
    /// elevators and doors, restores the displays) and stops managing decontamination for the round.
    /// </summary>
    internal sealed class GasControl
    {
        private enum State
        {
            /// <summary>Decontamination has not finished, the round is over, or something else changed the status.</summary>
            Idle,
            /// <summary>Decontamination has finished (Forced); waiting for the delay and an empty zone.</summary>
            Watching,
            /// <summary>FeatherLab set the status to Disabled: the gas is off for everyone.</summary>
            Off,
        }

        private enum Presence
        {
            None,
            /// <summary>Only SCP-079, looking through a Light Containment camera (decontamination cannot hurt it).</summary>
            Watched,
            /// <summary>A living player whom decontamination would hurt.</summary>
            Inside,
        }

        private const double CheckInterval = 1;

        /// <summary>While the gas is off, the zone is checked four times a second.</summary>
        private const double OffCheckInterval = 0.25;

        private State _state;
        private double _since;
        private double _offAt;
        private double _nextCheck;
        private bool _broken;
        private bool _namesTried, _namesOk;
        private DecontaminationController.DecontaminationStatus _disabled, _forced;
        private DoorEventOpenerExtension.OpenerEventType _deconFinish, _deconReset;

        /// <summary>The elevator display text FeatherLab set, or null.</summary>
        private string _textSet;

        /// <summary>This round: how often FeatherLab turned the gas off, and how often it had to switch decontamination back on.</summary>
        public int OffCount, BackOnCount;

        /// <summary>For the status command: what FeatherLab is waiting for.</summary>
        public string Note;

        public void Reset()
        {
            _state = State.Idle;
            _nextCheck = 0;
            _textSet = null;
            OffCount = BackOnCount = 0;
            Note = null;
        }

        /// <summary>Called once per frame on the main thread; does its work once a second (four times while the gas is off).</summary>
        public void Tick(Settings s, double now)
        {
            if (now < _nextCheck) return;
            _nextCheck = now + CheckInterval;
            if (_broken) return;
            // After the round has ended the map stays loaded until the restart (Core resets this then). While the gas is off,
            // FeatherLab keeps watching the zone until then; otherwise it has nothing to do outside a round.
            bool inRound = World.RoundInProgress();
            if (!inRound && _state != State.Off)
            {
                _state = State.Idle;
                Note = null;
                return;
            }
            if (!ResolveNames()) return;

            DecontaminationController.DecontaminationStatus status;
            bool decontaminating, detonated;
            try
            {
                status = Decontamination.Status;
                decontaminating = Decontamination.IsDecontaminating;
                detonated = Warhead.IsDetonated;
            }
            catch (Exception e)
            {
                if (Safe.IsMissingMember(e)) Disable("the decontamination state can no longer be read", e);
                else if (inRound) Safe.Report("decontamination state", e);
                else
                {
                    // The map is being unloaded: there is nothing left to manage.
                    _state = State.Idle;
                    _textSet = null;
                }
                return;
            }
            bool enabled = s.GasOffAfter > 0;

            if (detonated)
            {
                if (_state == State.Off) AfterDetonation(status);
                _state = State.Idle;
                Note = "the Alpha Warhead has detonated";
                return;
            }

            switch (_state)
            {
                case State.Off:
                    _nextCheck = now + OffCheckInterval;
                    if (status != _disabled)
                    {
                        // An admin command, another plugin or the game changed it: FeatherLab leaves it as it is now.
                        _state = State.Idle;
                        Note = null;
                        RestoreText();
                        Log.Info("The decontamination status was changed by something else while FeatherLab had the gas off; FeatherLab leaves it as it is now.");
                        return;
                    }
                    if (!enabled)
                    {
                        BackOn("decontamination_gas_off_after_seconds was set to 0", now);
                        return;
                    }
                    if (Check() == Presence.Inside)
                    {
                        BackOnCount++;
                        BackOn("a living player is in Light Containment", now);
                    }
                    return;

                case State.Watching:
                    if (status != _forced || !decontaminating)
                    {
                        _state = State.Idle;
                        Note = null;
                        return;
                    }
                    if (!enabled)
                    {
                        Note = null;
                        return;
                    }
                    double left = s.GasOffAfter - (now - _since);
                    if (left > 0)
                    {
                        Note = "on, turns off in " + Fmt.Duration(left) + " if nobody living is in Light Containment";
                        return;
                    }
                    Presence p = Check();
                    if (p != Presence.None)
                    {
                        Note = p == Presence.Inside
                            ? "on, waiting (a living player is in Light Containment)"
                            : "on, waiting (SCP-079 is looking through a Light Containment camera)";
                        return;
                    }
                    TurnOff(now);
                    return;

                default:
                    if (status == _forced && decontaminating)
                    {
                        _state = State.Watching;
                        _since = now;
                        Note = null;
                        if (enabled) Note = "on, turns off in " + Fmt.Duration(s.GasOffAfter) + " if nobody living is in Light Containment";
                    }
                    return;
            }
        }

        /// <summary>Plugin disabled: everything FeatherLab changed goes back to the game's own state.</summary>
        public void Restore()
        {
            if (!_broken && _state == State.Off) BackOn("FeatherLab was disabled", Clock.Now);
            _state = State.Idle;
            Note = null;
        }

        /// <summary>For the status command.</summary>
        public Part Tell(Settings s)
        {
            if (_broken) return Part.Broken("see the warning in the console");
            if (_state == State.Off) return Part.Works("off for " + Fmt.Duration(Clock.Now - _offAt) + "; Light Containment is empty and stays sealed");
            if (!(s.GasOffAfter > 0)) return Part.Off("decontamination_gas_off_after_seconds is 0");
            return Part.Waits(Note ?? "decontamination has not finished");
        }

        private void TurnOff(double now)
        {
            try
            {
                SetText();
            }
            catch (Exception e)
            {
                Disable("the elevator displays could not be set", e);
                return;
            }
            try
            {
                Decontamination.Status = _disabled;
            }
            catch (Exception e)
            {
                Safe.Report("decontamination status", e);
                // Whatever part of the change happened, Forced runs the game's own decontamination finish again.
                BackOn("setting it to Disabled failed", now);
                Disable("the decontamination status could not be set", null);
                return;
            }
            string problem = Reseal();
            if (problem != null)
            {
                // Forced runs the game's own decontamination finish, which locks the elevators and doors again.
                BackOn("the zone could not be sealed again (" + problem + ")", now);
                Disable("Light Containment could not be sealed again", null);
                return;
            }
            _state = State.Off;
            _offAt = now;
            _nextCheck = now + OffCheckInterval;
            OffCount++;
            Note = null;
            Log.Info("Light Containment decontamination gas turned off for everyone: decontamination ran for " + Fmt.Duration(now - _since) +
                     " and nobody living is inside. The zone stays sealed; decontamination comes back on if a living player gets in.");
        }

        private void BackOn(string why, double now)
        {
            try
            {
                Decontamination.Status = _forced;
            }
            catch (Exception e)
            {
                Log.Error("Light Containment decontamination could not be switched back on (" + why + "): " + e.Message +
                          ". Use the Remote Admin command \"decontamination force\".");
                Disable("decontamination could not be switched back on", e);
                return;
            }
            RestoreText();
            _state = State.Watching;
            _since = now;
            Note = null;
            Log.Warn("Light Containment decontamination switched back on: " + why + ".");
        }

        // What the game's own Forced-to-Disabled change at detonation does that FeatherLab's earlier change to Disabled kept
        // undone: the elevators and the zone's doors are unlocked. The displays go back to the game's own text.
        private void AfterDetonation(DecontaminationController.DecontaminationStatus status)
        {
            RestoreText();
            if (status != _disabled) return;
            try
            {
                Unseal();
                Log.Info("The Alpha Warhead detonated while FeatherLab had the decontamination gas off: decontamination stays disabled, as the game does at every detonation.");
            }
            catch (Exception e)
            {
                Safe.Report("decontamination after detonation", e);
            }
        }

        private void Disable(string why, Exception e)
        {
            _broken = true;
            _state = State.Idle;
            if (e != null) Safe.Report("decontamination gas", e);
            Log.Warn("decontamination_gas_off is turned off until the next restart: " + why + ".");
        }

        private bool ResolveNames()
        {
            if (_namesTried) return _namesOk;
            _namesTried = true;
            try
            {
                _namesOk = ResolveGameNames();
            }
            catch (Exception e)
            {
                _namesOk = false;
                Safe.Report("decontamination states", e);
            }
            if (!_namesOk) Disable("the game's decontamination states changed", null);
            return _namesOk;
        }

        // Separate method: it touches the game's enums.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool ResolveGameNames()
        {
            return EnumName.TryParse("Disabled", out _disabled) && EnumName.TryParse("Forced", out _forced) &&
                   EnumName.TryParse("DeconFinish", out _deconFinish) && EnumName.TryParse("DeconReset", out _deconReset);
        }

        /// <summary>Seals the zone again after the change to Disabled. Null when done, otherwise what failed.</summary>
        private string Reseal()
        {
            try
            {
                return ResealZone() ? null : "the decontamination controller does not exist";
            }
            catch (Exception e)
            {
                Safe.Report("decontamination reseal", e);
                return e.GetType().Name;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool ResealZone()
        {
            DecontaminationController controller = DecontaminationController.Singleton;
            if (controller == null) return false;
            controller.DisableElevators();
            DoorEventOpenerExtension.TriggerAction(_deconFinish);
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Unseal()
        {
            DecontaminationController controller = DecontaminationController.Singleton;
            if (controller == null) return;
            controller.EnableElevators();
            DoorEventOpenerExtension.TriggerAction(_deconReset);
        }

        // The Heavy Containment displays of the zone's elevators show this text while the status is Forced and their normal
        // text otherwise, unless a custom text is set. FeatherLab sets that same text as the custom text while the gas is off,
        // and only if no custom text is set already. It is DecontaminationElevatorScreen.LockedText of the game's client
        // (a constant there); the dedicated server's copy of that class is empty.
        private const string LockedText = "ELEVATOR SYSTEM <color=#e00>DISABLED</color>";

        private void SetText()
        {
            _textSet = null;
            string current = Decontamination.ElevatorsText;
            if (!string.IsNullOrEmpty(current)) return;
            Decontamination.ElevatorsText = LockedText;
            _textSet = LockedText;
        }

        private void RestoreText()
        {
            if (_textSet == null) return;
            string mine = _textSet;
            _textSet = null;
            try
            {
                // Only if nobody changed it since.
                if (Decontamination.ElevatorsText == mine) Decontamination.ElevatorsText = string.Empty;
            }
            catch (Exception e)
            {
                Safe.Report("elevator display text", e);
            }
        }

        /// <summary>
        /// Who is in Light Containment. Inside: a living player with a body whose last known zone is Light Containment (the
        /// test the game's decontamination itself uses to give the effect) or who stands in a Light Containment room, or a
        /// living role FeatherLab does not know with that last known zone. Watched: only SCP-079 through a Light Containment
        /// camera; decontamination gives it the effect too, but the effect only damages roles with health, which SCP-079 has
        /// not, so for SCP-079 it is only a matter of what it sees. A player that cannot be read counts as inside, so that an
        /// error always errs on the side of decontamination.
        /// </summary>
        private static Presence Check()
        {
            Presence result = Presence.None;
            foreach (Player p in Player.List)
            {
                try
                {
                    if (p == null || p.IsHost || p.IsDestroyed || !p.IsAlive) continue;
                    Vector3 view;
                    bool body;
                    bool placed = World.TryViewpoint(p, out view, out body);
                    bool lcz = LastKnownZone(p) == Zone.Lcz || (placed && World.ZoneAt(view) == Zone.Lcz);
                    if (!lcz) continue;
                    if (body || !placed) return Presence.Inside;
                    result = Presence.Watched;
                }
                catch (Exception e)
                {
                    Safe.Report("decontamination player check", e);
                    return Presence.Inside;
                }
            }
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Zone LastKnownZone(Player p)
        {
            return World.ZoneOf(RoomUtils.GetLastKnownZone(p.ReferenceHub));
        }
    }
}
