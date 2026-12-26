using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using CustomPlayerEffects;
#if SL15
using Effects.Outlines;
using InventorySystem.Items;
using InventorySystem.Items.Firearms;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Radio;
#endif
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using MapGeneration;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.NetworkMessages;
#if SL15
using PlayerRoles.FirstPersonControl.Thirdperson;
#endif
using PlayerRoles.Visibility;
#if SL15
using PlayerRoles.Voice.LandlinePhones;
#endif
using RelativePositioning;
using UnityEngine;
#if SL15
using VoiceChat.Networking;
using VoiceChat.Playbacks;
#endif

namespace FeatherLab
{
    /// <summary>
    /// The game's position updates, with the same result for less work.
    /// <para>
    /// On every server tick the game works out, for every player and every other player, whether the one can see the other,
    /// what changed in the other's position and view since it was last sent, and which role the one may know the other has
    /// (FpcServerPositionDistributor: WriteAll, GetVisibleRole, GetNewSyncData). With 40 players that is 1,560 pairs, 60 times
    /// a second, and most of the work is the same for every pair a player is part of: it is done again for each of them,
    /// together with an event object per pair that is built even when no plugin listens. FeatherLab reads what belongs to one
    /// player once per tick, asks the game's own visibility rules once per pair instead of twice, builds the event only while
    /// a plugin listens to it, and stops at the first rule that decides.
    /// </para>
    /// <para>
    /// What is sent stays the same, bit for bit. FeatherLab takes the place of the writer Mirror calls for the position message
    /// (Writer&lt;FpcPositionMessage&gt;.write, a public field; no Harmony), and hands every message it does not write itself
    /// to the game's own. It is on only while the game's methods it stands in for are the ones it was written for and no
    /// other plugin has patched them (GameCode), and it checks itself all the time: once per tick one pair of players, picked
    /// at random, is also worked out by the game's own methods. Three differences turn it off for good. With two plugins that
    /// do patch them it works together, CedMod and EXILED (PlayerUpdates.Others.cs).
    /// </para>
    /// <para>
    /// SCP:SL 15.0 only, hide_far_players: 15.0 keeps the role (and with it the whole player model, with its animation, on
    /// every other player's game) of every human within radio range, radio or not, so that their radio voice has a player to
    /// come from. 14.2 only kept those within 50 m, those that can be seen, and those that are talking on the radio or the
    /// intercom, and lost the first moment of a radio message. FeatherLab goes back to that rule without the loss: when a hidden
    /// player starts to talk, each listener's game gets the player back right before the first piece of voice, in the same
    /// ordered channel (the game's own event, VoiceTransceiver.OnVoiceMessageReceiving). Nor are shots lost: a player who holds
    /// a gun stays on the games of everyone within the distance its shots are sent over (see Heard). Its distance is far_player_distance,
    /// 40 m by default (FrameForge's idea): a player's position is only sent within 36 m in the facility anyway, and the fog
    /// ends at 34 m, so a human between the two distances is a model nobody can see.
    /// </para>
    /// </summary>
    internal static partial class PlayerUpdates
    {
        /// <summary>What one player looks like to the others in this tick. Read once per tick instead of once per pair.</summary>
        private sealed class Row
        {
            public ReferenceHub Hub;
            public uint NetId;
            public int PlayerId;
            public bool Local;
            public Dictionary<uint, RoleTypeId> SentRole;
            public PlayerRoleBase Role;
            public RoleTypeId RoleId;
            public Team Team;
            public IObfuscatedRole Obfuscated;
            /// <summary>The player has a body (IFpcRole): the only ones whose position is sent.</summary>
            public bool Body;
            public FirstPersonMovementModule Module;
            public Vector3 Position;
            public ICustomVisibilityRole VisibilityRole;
            public VisibilityController Visibility;
            /// <summary>The visibility controller is the game's plain one (humans and most SCPs), whose rules FeatherLab knows.</summary>
            public bool Plain;
            /// <summary>As the seen: the Invisible effect (SCP-268) is on. As the one who sees: the reasons it looks through.</summary>
            public bool Invisible;
            public uint Ignores;
            public float RangeSqr, SurfaceRangeSqr;

            // Worked out when first needed in a tick.
            public bool HasZone, OnSurface;
            public bool HasTransform;
            public Vector3 Transform;
            public bool HasSync;
            public FpcSyncData Sync;
            public bool HasGlobal, Global;
#if SL15
            /// <summary>Talking on the radio or intercom, or did a moment ago (hide_far_players then leaves the player alone).</summary>
            public bool Talked;

            /// <summary>How far away the gun in this player's hands (now or a moment ago) is heard, in meters; 0 without one.</summary>
            public float Heard;
#endif
            public bool HasAccess, SeesRoles;
#if SL15
            public bool HasOutlines, Outlines;
            public bool HasRadio, RadioModule;
            public PersonalRadioPlayback Radio;
            public int RadioRange;
            public bool HasUsable, RadioUsable;
            public int Hide, Show;
#endif

            /// <summary>The pass in which this player's own message was written.</summary>
            public int Written;

            public void Read(ReferenceHub hub)
            {
                Hub = hub;
                NetId = hub.netId;
                PlayerId = hub.PlayerId;
                Local = hub.isLocalPlayer;
                PlayerRoleManager manager = hub.roleManager;
                SentRole = manager.PreviouslySentRole;
                PlayerRoleBase role = manager.CurrentRole;
                Role = role;
                RoleId = role.RoleTypeId;
                Team = role.Team;
                Obfuscated = role as IObfuscatedRole;
                var fpc = role as IFpcRole;
                Body = fpc != null;
                Module = fpc == null ? null : fpc.FpcModule;
                VisibilityRole = role as ICustomVisibilityRole;
                Visibility = VisibilityRole == null ? null : VisibilityRole.VisibilityController;
                Plain = false;
                Ignores = 0;
                if ((object)Module != null)
                {
                    Position = Module.Position;
                    var plain = Visibility as FpcVisibilityController;
                    if ((object)plain != null && plain.GetType() == typeof(FpcVisibilityController))
                    {
                        StatusEffectBase invisible = _invisibleEffect(plain);
                        // Set when the role spawns. Without it the controller is asked itself, as the game does.
                        Plain = (object)invisible != null;
                        if (Plain)
                        {
                            Invisible = invisible.IsEnabled;
                            Ignores = (uint)plain.IgnoredFlags;
                            RangeSqr = _normalRange(plain);
                            SurfaceRangeSqr = _surfaceRange(plain);
                        }
                    }
                }
                HasZone = HasTransform = HasSync = HasGlobal = HasAccess = false;
#if SL15
                HasOutlines = HasRadio = HasUsable = false;
                Hide = Show = ChangesPerTick;
#endif
            }

            public void Forget()
            {
                Hub = null;
                SentRole = null;
                Role = null;
                Obfuscated = null;
                Module = null;
                VisibilityRole = null;
                Visibility = null;
#if SL15
                Radio = null;
#endif
            }
        }

        private delegate void Derive(ref FpcSyncData previous, ref FpcSyncData now, out FpcSyncData result);

        /// <summary>The game's distances within which a player's role is always sent (constants in GetVisibleRole).</summary>
        private const float HumanDistance = 50f, ScpDistance = 110f;

        private const uint OutOfRange = 1, Hidden268 = 2;

        /// <summary>What a player with the SCP-1344 goggles looks through.</summary>
        private const uint SeesAll = OutOfRange | Hidden268;

        /// <summary>Differences from the game's own result before FeatherLab turns this off, and errors before it gives up.</summary>
        private const int MaxDifferences = 3, MaxErrors = 3;

#if SL15
        /// <summary>hide_far_players hides and shows at most this many far players per player and tick, so that a picked up or
        /// lost radio does not make a player's game build or drop dozens of player models in one frame.</summary>
        private const int ChangesPerTick = 1;

        /// <summary>A far player who talked on the radio or intercom stays on players' games for this long (seconds), so that a
        /// conversation does not take the player away and bring them back between two sentences.</summary>
        private const double KeepAfterTalking = 20;

        /// <summary>
        /// The server sends the sound of a shot to every player within the gun's range and this much more (meters,
        /// AudioModule.ServerSendToNearbyPlayers), with the shooter's position if they cannot see the shooter. A player's game
        /// uses that position only for a shooter whose role it knows (AudioModule.ClientReceiveThirdperson); with a spectator's
        /// role the shot would sound from wherever that player was last. So whoever holds a gun is not hidden within that
        /// distance; a few meters more, because both may move.
        /// </summary>
        private const float ShotsSentFurther = 20f, ShotsMargin = 10f;

        /// <summary>Guns that could not be read before far players are no longer hidden at all.</summary>
        private const int MaxGunErrors = 20;

        /// <summary>A player who is on a player's game is only taken off this much further out (meters), so that someone who
        /// walks along the limit does not come and go.</summary>
        private const float FarMargin = 4f;
#endif

        private static bool _prepared;
        private static string _cannot;
        private static GameCode.Expected[] _code;

        // The game's private members (GameCode).
        private static Func<FpcPositionMessage, ReferenceHub> _receiverOf;
        private static Func<Func<ReferenceHub, ReferenceHub, RoleTypeId, NetworkWriter, RoleTypeId>> _roleSyncEvent;
        private static Func<FpcVisibilityController, StatusEffectBase> _invisibleEffect;
        private static Func<FpcVisibilityController, int> _normalRange, _surfaceRange;
        private static Func<ReferenceHub, bool> _communicatingGlobally;
        private static Dictionary<uint, Dictionary<uint, FpcSyncData>> _sent;
        private static Derive _derive;
#if SL15
        private static Func<LabApi.Events.LabEvent, SortedDictionary<LabApi.Loader.Features.Plugins.Enums.LoadPriority, List<Delegate>>> _handlersOf;
        private static Func<PersonalRadioPlayback, int> _radioRange;
        private static Func<PersonalRadioPlayback, RadioItem> _radioTemplate;
        private static RadioRangeMode[] _ranges;
#else
        private static Func<LabApi.Events.LabEventHandler<PlayerValidatedVisibilityEventArgs>> _handlers;
#endif

        private static Action<NetworkWriter, FpcPositionMessage> _original;
        private static readonly Action<NetworkWriter, FpcPositionMessage> Hook = Write;

        private static Row[] _rows = new Row[64];
        private static int _count, _cursor, _frame = -1, _pass;
        private static int[] _ids = new int[64];
        private static FpcSyncData[] _data = new FpcSyncData[64];

        // Read once per tick.
        private static bool _listeners;
        private static Func<ReferenceHub, ReferenceHub, RoleTypeId, NetworkWriter, RoleTypeId> _roleSync;

        // The self-check's pair of this tick.
        private static int _checkReceiver, _checkTarget;
        private static uint _random = 2463534242;
        private static int _differences, _errors;
        private static string _difference, _giveUp;

        private static bool _on, _wanted;
        private static bool _gaveUp;
        private static double _nextPatchCheck;
        private static int _patchCheck;
#if SL15
        private static bool _hideFar, _hideFarFromRadio, _listening;
        private static float _farDistance = 40f;
        private static int _farHidden, _farHiddenNow, _voiceErrors;
        private static double _now;
        private static readonly Dictionary<uint, double> LastTalk = new Dictionary<uint, double>();
        private static readonly List<uint> Silent = new List<uint>();

        private sealed class Gun
        {
            public ItemBase Held;
            public float Range, HeldRange;
            public double Until, Next;
        }

        private static readonly Dictionary<uint, Gun> Guns = new Dictionary<uint, Gun>();
        private static bool _gunsBroken;
        private static int _gunErrors;
        private static readonly VoiceTransceiver.VoiceMessageReceiving VoiceHook = BeforeVoice;
#endif

        private static long _ticks;
        private static int _passes;

        /// <summary>FeatherLab writes the position messages.</summary>
        public static bool On
        {
            get { return _on; }
        }

        /// <summary>Pairs of players checked against the game's own result since the server started.</summary>
        public static long Checked;

        /// <summary>Why it is off although the setting is on, or null.</summary>
        public static string Why
        {
            get { return _cannot; }
        }

        /// <summary>Milliseconds per tick for all position messages, over the last second or so; NaN when not measured.</summary>
        public static double LastMs = double.NaN;

        /// <summary>Turns it on or off for the given settings. Safe to call any time on the main thread.</summary>
        public static void Apply(bool on, bool hideFar, bool hideFarFromRadio, float farDistance)
        {
#if SL15
            _hideFar = hideFar && !_gunsBroken;
            _hideFarFromRadio = hideFarFromRadio;
            _farDistance = Math.Min(farDistance, HumanDistance);
#endif
            _wanted = on;
            if (on && !_gaveUp) Start();
            else Stop();
#if SL15
            Listen(_on && _hideFar);
#endif
        }

        /// <summary>Once per frame: other plugins' patches, and the measured time.</summary>
        public static void Tick(double now)
        {
            if (now < _nextPatchCheck) return;
            _nextPatchCheck = now + 1;
            if (!_on)
            {
                if (_wanted && !_gaveUp) Start();
#if SL15
                Listen(_on && _hideFar);
#endif
                return;
            }
#if SL15
            ForgetSilent();
            ForgetGuns();
#endif
            if (_passes > 0)
            {
                LastMs = Clock.Seconds(_ticks) * 1000.0 / _passes;
                _ticks = 0;
                _passes = 0;
#if SL15
                _farHidden = _farHiddenNow;
#endif
            }
            // WriteAll, which other plugins do change, every second; of the others one a second, all of them within half a minute.
            // The first round is done in Start.
            GameCode.FindHarmony();
            string changed = Meet();
            if (changed == null)
            {
                _patchCheck = _patchCheck % (_code.Length - 1) + 1;
                changed = ChangedBy(_code[_patchCheck]);
            }
            if (changed != null)
            {
                GiveUp(changed);
                return;
            }
#if SL15
            ListenEarly(_listening && (_guests & Guests.CedMod) != 0);
#endif
        }

        private static string ChangedBy(GameCode.Expected e)
        {
            string owner = GameCode.PatchedBy(e.Found);
            return owner == null ? null : "another plugin (" + owner + ") changes " + e.Name;
        }

        private static void Start()
        {
            if (_on) return;
            if (!_prepared)
            {
                _prepared = true;
                try
                {
                    _cannot = Prepare();
                }
                catch (Exception e)
                {
                    _cannot = "the game's code could not be read (" + e.GetType().Name + ": " + e.Message + ")";
                }
                if (_cannot != null)
                {
                    _gaveUp = true;
                    Log.Warn("fast_player_updates is off: " + _cannot + ". The game's own code keeps running.");
                    return;
                }
            }
            GameCode.FindHarmony();
            string changed = null;
            for (int i = 1; i < _code.Length && changed == null; i++) changed = ChangedBy(_code[i]);
            if (changed == null) changed = Meet();
            if (changed != null)
            {
                GiveUp(changed);
                return;
            }
            Action<NetworkWriter, FpcPositionMessage> current = Writer<FpcPositionMessage>.write;
            if (current == null)
            {
                // Mirror sets it when the server starts; tried again in a second.
                _cannot = "the game has not set its position writer yet";
                return;
            }
            if (current.Method.DeclaringType != typeof(FpcMessagesReadersWriters))
            {
                GiveUp("something else already writes the position messages (" + current.Method.DeclaringType + ")");
                return;
            }
            _cannot = null;
            _original = current;
            Writer<FpcPositionMessage>.write = Hook;
            _frame = -1;
            _on = true;
        }

        private static void Stop()
        {
#if SL15
            Listen(false);
            LastTalk.Clear();
            Guns.Clear();
#endif
            if (_on && Writer<FpcPositionMessage>.write == Hook) Writer<FpcPositionMessage>.write = _original;
            // If something else took FeatherLab's place in the meantime it may still call Hook, which then only passes on.
            _on = false;
            PartWays();
            LastMs = double.NaN;
            for (int i = 0; i < _count; i++) _rows[i].Forget();
            _count = 0;
            _frame = -1;
        }

        private static void GiveUp(string why)
        {
            _cannot = why;
            _gaveUp = true;
            Stop();
            Log.Warn("fast_player_updates is off until the next restart: " + why + ". The game's own code does the work, as without FeatherLab.");
        }

        // ---- preparation -------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Prepare()
        {
            Type distributor = typeof(FpcServerPositionDistributor);
            _code = new[]
            {
                new GameCode.Expected(distributor, "WriteAll", "57445278d05ac5e6"),
                new GameCode.Expected(distributor, "GetNewSyncData", "4f124a9b129d58f4"),
                new GameCode.Expected(distributor, "GetPrevSyncData", "9c343a01a682a2bd"),
                new GameCode.Expected(typeof(FpcPositionMessage), "Write", "af007222de0d4cc1"),
                new GameCode.Expected(typeof(FpcSyncData), ".ctor", "cc3a0725a9fa2bca", typeof(FpcSyncData), typeof(PlayerMovementState), typeof(bool), typeof(RelativePosition), typeof(FpcMouseLook)),
                new GameCode.Expected(typeof(VisibilityController), "ValidateVisibility", "ca48a32d07e6e0bf"),
                new GameCode.Expected(typeof(VisibilityController), "GetActiveFlags", "fab314a9d263bfc8"),
                new GameCode.Expected(typeof(FirstPersonMovementModule), "get_Position", "042e1678ec88e959"),
                new GameCode.Expected(typeof(PlayerRolesUtils), "GetRoleId", "59b2dd782cd139b0"),
                new GameCode.Expected(typeof(PlayerRolesUtils), "GetTeam", "ab8b1635bc3d22ac", typeof(ReferenceHub)),
#if SL15
                new GameCode.Expected(distributor, "GetVisibleRole", "29315a2b048f2aae"),
                new GameCode.Expected(typeof(FpcVisibilityController), "GetActiveFlags", "03ee459cd54ac645"),
                new GameCode.Expected(typeof(FpcVisibilityController), "IsInRange", "bd0a2a203ab86a96"),
                new GameCode.Expected(typeof(OutlineEffectExtensions), "CanSeeAnyOutline", "cc105338a9d8ed04"),
                new GameCode.Expected(typeof(LandlineCallManager), "GetConnectionBetweenPlayers", "855778356c788b5a"),
                new GameCode.Expected(typeof(PersonalRadioPlayback), "CanReceive", "a5bf01c8e81ca5be"),
                new GameCode.Expected(typeof(PersonalRadioPlayback), "TryGetPlayback", "c324a57af2e18fd8"),
                new GameCode.Expected(typeof(FpcExtensionMethods), "GetPosition", "be1a519be10380ce"),
#else
                new GameCode.Expected(distributor, "GetVisibleRole", "2d763fba1cccbab2"),
                new GameCode.Expected(typeof(FpcVisibilityController), "GetActiveFlags", "d0ff755f1b7dc436"),
#endif
            };
            string wrong = GameCode.Verify(_code);
            if (wrong != null) return wrong;

            _receiverOf = GameCode.Reader<Func<FpcPositionMessage, ReferenceHub>>(typeof(FpcPositionMessage), "_receiver");
            _roleSyncEvent = GameCode.Reader<Func<Func<ReferenceHub, ReferenceHub, RoleTypeId, NetworkWriter, RoleTypeId>>>(distributor, "_roleSyncEvent");
            _sent = GameCode.Reader<Func<Dictionary<uint, Dictionary<uint, FpcSyncData>>>>(distributor, "PreviouslySent")();
            _communicatingGlobally = GameCode.Call<Func<ReferenceHub, bool>>(distributor, "IsCommunicatingGlobally");
            _invisibleEffect = GameCode.Reader<Func<FpcVisibilityController, StatusEffectBase>>(typeof(FpcVisibilityController), "_invisibleEffect");
            _normalRange = GameCode.Call<Func<FpcVisibilityController, int>>(typeof(FpcVisibilityController), "get_NormalMaxRangeSqr");
            _surfaceRange = GameCode.Call<Func<FpcVisibilityController, int>>(typeof(FpcVisibilityController), "get_SurfaceMaxRangeSqr");
            _derive = BuildDerive();
#if SL15
            _handlersOf = GameCode.Call<Func<LabApi.Events.LabEvent, SortedDictionary<LabApi.Loader.Features.Plugins.Enums.LoadPriority, List<Delegate>>>>(typeof(LabApi.Events.LabEvent), "get_SortedHandlers");
            _radioRange = GameCode.Call<Func<PersonalRadioPlayback, int>>(typeof(PersonalRadioPlayback), "get_RangeId");
            _radioTemplate = GameCode.Call<Func<PersonalRadioPlayback, RadioItem>>(typeof(PersonalRadioPlayback), "get_RadioTemplate");
#else
            _handlers = GameCode.Reader<Func<LabApi.Events.LabEventHandler<PlayerValidatedVisibilityEventArgs>>>(typeof(PlayerEvents), "ValidatedVisibility");
#endif
            return _sent == null ? "the game's list of sent positions is not there" : null;
        }

        /// <summary>
        /// The one part of FpcSyncData's constructor that differs between the players a position is sent to: which of its
        /// parts changed since the last message to that player (_bitPosition, _bitMouseLook). Everything else is copied.
        /// </summary>
        private static Derive BuildDerive()
        {
            Type t = typeof(FpcSyncData);
            var position = t.GetField("_position", GameCode.Any);
            var bitPosition = t.GetField("_bitPosition", GameCode.Any);
            var bitLook = t.GetField("_bitMouseLook", GameCode.Any);
            var h = t.GetField("_rotH", GameCode.Any);
            var v = t.GetField("_rotV", GameCode.Any);
            var differs = typeof(RelativePosition).GetMethod("op_Inequality", new[] { typeof(RelativePosition), typeof(RelativePosition) });
            if (position == null || bitPosition == null || bitLook == null || h == null || v == null || differs == null)
                throw new MissingFieldException(t.FullName, "its fields");
            Type byRef = t.MakeByRefType();
            var m = new DynamicMethod("FeatherLab_Derive", typeof(void), new[] { byRef, byRef, byRef }, t, true);
            ILGenerator il = m.GetILGenerator();
            // result = now
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldobj, t);
            il.Emit(OpCodes.Stobj, t);
            // result._bitPosition = previous._position != now._position
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, position);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, position);
            il.Emit(OpCodes.Call, differs);
            il.Emit(OpCodes.Stfld, bitPosition);
            // result._bitMouseLook = !(previous._rotH == now._rotH && previous._rotV == now._rotV)
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, h);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, h);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, v);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldfld, v);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
            il.Emit(OpCodes.Stfld, bitLook);
            il.Emit(OpCodes.Ret);
            return (Derive)m.CreateDelegate(typeof(Derive));
        }

        // ---- the position message -----------------------------------------------------------------------------------------

        private static void Write(NetworkWriter writer, FpcPositionMessage message)
        {
            if (_on)
            {
                int start = writer.Position;
                uint receiver = 0;
                try
                {
                    ReferenceHub hub = _receiverOf(message);
                    if ((object)hub != null)
                    {
                        receiver = hub.netId;
                        long began = Clock.Ticks;
                        Core.Own = "player updates";
                        bool done = WriteFast(writer, hub);
                        Core.Own = null;
                        _ticks += Clock.Ticks - began;
                        if (_giveUp != null)
                        {
                            string why = _giveUp;
                            _giveUp = null;
                            GiveUp(why);
                        }
                        if (done) return;
                    }
                }
                catch (Exception e)
                {
                    Core.Own = null;
                    // The game writes this message instead, in full: it must not leave out what FeatherLab only noted as sent.
                    writer.Position = start;
                    _sent.Remove(receiver);
                    if (_theirError)
                    {
                        // Another plugin's code failed. It does so again right below, for the game to deal with, as without FeatherLab.
                        _theirError = false;
                    }
                    else
                    {
                        Safe.Report("player updates", e);
                        if (++_errors >= MaxErrors) GiveUp("it failed (" + e.GetType().Name + ": " + e.Message + ")");
                    }
                }
            }
            _original(writer, message);
        }

        /// <summary>FpcServerPositionDistributor.WriteAll. False: not written, the game's own must.</summary>
        private static bool WriteFast(NetworkWriter writer, ReferenceHub receiver)
        {
            Row r = FindRow(receiver);
            // The host itself: the game never sends it positions.
            if (r == null || r.Local) return false;
            r.Written = _pass;
            uint to = r.NetId;
            Dictionary<uint, FpcSyncData> sent = null;
            bool check = r == _rows[_checkReceiver];
            // Whom this player can see may be another plugin's business, and with EXILED also the role of players without a body.
            bool theirs = TheyDecide(r), bodiless = (_guests & Guests.Exiled) != 0;
            if (theirs) Left.Clear();
            int n = 0;
            for (int i = 0; i < _count; i++)
            {
                Row t = _rows[i];
                if (t.Local) continue;
                if (!t.Body || t.NetId == to)
                {
                    if (bodiless) Left.Add(t.Hub);
                    continue;
                }
                _pairs++;

                // What the game's visibility rules say, asked once: the game asks again for the role.
                bool hidden = r.VisibilityRole != null && !Sees(r, t);
                if (theirs && !hidden)
                {
                    _pairsLeft++;
                    Left.Add(t.Hub);
                    continue;
                }
                if (sent == null && !_sent.TryGetValue(to, out sent))
                {
                    sent = new Dictionary<uint, FpcSyncData>();
                    _sent.Add(to, sent);
                }
                bool invisible = hidden;
                if (_listeners)
                {
                    var ev = new PlayerValidatedVisibilityEventArgs(r.Hub, t.Hub, !invisible);
                    PlayerEvents.OnValidatedVisibility(ev);
                    invisible = !ev.IsVisible;
                }

                FpcSyncData previous, now;
                if (invisible)
                {
                    previous = default(FpcSyncData);
                    now = previous;
                    sent[t.NetId] = now;
                }
                else
                {
                    sent.TryGetValue(t.NetId, out previous);
                    if (!t.HasSync) ReadSync(t);
                    _derive(ref previous, ref t.Sync, out now);
                    sent[t.NetId] = now;
                    _ids[n] = t.PlayerId;
                    _data[n] = now;
                    n++;
                }

                RoleTypeId role = hidden
                    ? RoleOfHidden(r, t)
                    : t.Obfuscated == null ? t.RoleId : t.Obfuscated.GetRoleForUser(r.Hub);
                bool checking = check && i == _checkTarget, far = false;
                if (checking) Check(r, t, hidden, invisible, role, previous, now);

                RoleTypeId before;
                bool known = t.SentRole.TryGetValue(to, out before);
#if SL15
                if (hidden && _hideFar)
                {
                    RoleTypeId shown = HideFar(r, t, role, known, before);
                    far = shown != role;
                    role = shown;
                }
#endif
                NetworkWriterPooled spoofed = null;
                if (_roleSync != null)
                {
                    spoofed = NetworkWriterPool.Get();
                    role = _roleSync(t.Hub, r.Hub, role, spoofed);
                }
                if (!known || before != role)
                {
                    if (spoofed == null) spoofed = NetworkWriterPool.Get();
                    FpcServerPositionDistributor.SendRole(r.Hub, t.Hub, role, spoofed);
                }
                if (spoofed != null) NetworkWriterPool.Return(spoofed);
                if (checking && !far && _guests != Guests.None) CheckTheirs(r, t, invisible, sent);
            }

            int at = writer.Position, others = -1;
            // CedMod also keeps track of whom the SCP-1344 goggles show, for every player who wears them.
            if (theirs && (Left.Count > 0 || (r.Ignores & SeesAll) == SeesAll)) others = WriteTheirs(writer, r.Hub, Left);
            if (others < 0)
            {
                writer.WriteUShort((ushort)n);
            }
            else if (n > 0)
            {
                // FeatherLab's come after theirs, and the number in front of them all counts both.
                int end = writer.Position;
                writer.Position = at;
                writer.WriteUShort((ushort)(others + n));
                writer.Position = end;
            }
            for (int i = 0; i < n; i++)
            {
                writer.WriteRecyclablePlayerId(new RecyclablePlayerId(_ids[i]));
                _data[i].Write(writer);
            }
            return true;
        }

        /// <summary>The receiver's row, with every player read anew when a new pass begins.</summary>
        private static Row FindRow(ReferenceHub hub)
        {
            int frame = Time.frameCount;
            Row row = frame == _frame && ReferenceHub.AllHubs.Count == _count ? Search(hub) : null;
            // A pass writes each player's message once: a second one in the same frame is a new pass.
            if (row != null && row.Written != _pass) return row;
            ReadAll(frame);
            return Search(hub);
        }

        private static Row Search(ReferenceHub hub)
        {
            // The game writes the messages in the order of the same list the rows were read from.
            for (int k = 0; k < _count; k++)
            {
                int i = _cursor + k;
                if (i >= _count) i -= _count;
                if (!ReferenceEquals(_rows[i].Hub, hub)) continue;
                _cursor = i + 1 < _count ? i + 1 : 0;
                return _rows[i];
            }
            return null;
        }

        private static void ReadAll(int frame)
        {
            // Not valid until everything is read.
            _frame = -1;
            HashSet<ReferenceHub> hubs = ReferenceHub.AllHubs;
            if (hubs.Count > _rows.Length)
            {
                int size = hubs.Count + 16;
                Array.Resize(ref _rows, size);
                _ids = new int[size];
                _data = new FpcSyncData[size];
            }
            int n = 0;
            foreach (ReferenceHub hub in hubs)
            {
                Row row = _rows[n];
                if (row == null) _rows[n] = row = new Row();
                n++;
                row.Read(hub);
            }
            for (int i = n; i < _count; i++) _rows[i].Forget();
            _count = n;
            _cursor = 0;
            _pass++;
            _passes++;
            _pairs = _pairsLeft = 0;
            _listeners = HasListeners();
            _roleSync = _roleSyncEvent();
            _checkReceiver = Random(n);
            _checkTarget = Random(n);
#if SL15
            _farHiddenNow = 0;
            if (_hideFar) ReadTalkers();
#endif
            _frame = frame;
        }

#if SL15
        /// <summary>Who is talking on the radio or intercom now, or was a moment ago.</summary>
        private static void ReadTalkers()
        {
            _now = Clock.Now;
            for (int i = 0; i < _count; i++)
            {
                Row row = _rows[i];
                if (!row.Body) continue;
                row.Global = _communicatingGlobally(row.Hub);
                row.HasGlobal = true;
                double last;
                if (row.Global) LastTalk[row.NetId] = _now;
                row.Talked = row.Global || (LastTalk.Count > 0 && LastTalk.TryGetValue(row.NetId, out last) && _now - last < KeepAfterTalking);
            }
            if (_gunsBroken) return;
            try
            {
                ReadGuns();
            }
            catch (Exception e)
            {
                // Without it a hidden player's shots could sound from the wrong place, so nobody is hidden any more.
                _gunsBroken = true;
                _hideFar = false;
                Listen(false);
                Safe.Report("far players' guns", e);
                Log.Warn("hide_far_players is off until the next restart: the guns in players' hands could not be read (" + e.GetType().Name + "). Far players are sent as the game does it.");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadGuns()
        {
            for (int i = 0; i < _count; i++)
            {
                Row row = _rows[i];
                if (!row.Body) continue;
                try
                {
                    row.Heard = HeardFrom(row);
                }
                catch (Exception e)
                {
                    if (Safe.IsMissingMember(e) || ++_gunErrors >= MaxGunErrors) throw;
                    // One gun that cannot be read: its owner stays on everyone's game.
                    Safe.Report("a far player's gun", e);
                    row.Heard = float.PositiveInfinity;
                }
            }
        }

        /// <summary>
        /// How far away the shots of the gun in the player's hands are sent, 0 without one. Looked up when the item in their
        /// hands changes and once a second (attachments and effects change it), and kept for a while after the gun is put
        /// away, so that switching items does not take the player away and bring them back.
        /// </summary>
        private static float HeardFrom(Row row)
        {
            ItemBase held = row.Hub.inventory.CurInstance;
            Gun gun;
            if (!Guns.TryGetValue(row.NetId, out gun))
            {
                if ((object)held == null) return 0;
                gun = new Gun();
                Guns[row.NetId] = gun;
            }
            if (!ReferenceEquals(held, gun.Held) || _now >= gun.Next)
            {
                gun.Held = held;
                gun.Next = _now + 1;
                gun.HeldRange = ShotRange(held as Firearm);
            }
            if (gun.HeldRange > 0)
            {
                gun.Range = gun.HeldRange;
                gun.Until = _now + KeepAfterTalking;
            }
            return _now < gun.Until ? gun.Range : 0;
        }

        private static float ShotRange(Firearm gun)
        {
            AudioModule audio;
            if ((object)gun == null || !gun.TryGetModule(out audio, true)) return 0;
            return audio.FinalGunshotRange + ShotsSentFurther + ShotsMargin;
        }

        private static void ForgetSilent()
        {
            if (LastTalk.Count == 0) return;
            Silent.Clear();
            double now = Clock.Now;
            foreach (KeyValuePair<uint, double> kv in LastTalk)
                if (now - kv.Value >= KeepAfterTalking) Silent.Add(kv.Key);
            for (int i = 0; i < Silent.Count; i++) LastTalk.Remove(Silent[i]);
        }

        private static void ForgetGuns()
        {
            if (Guns.Count == 0) return;
            Silent.Clear();
            double now = Clock.Now;
            // Players who left, and those with nothing in their hands for a while: nobody asked about them in the last seconds,
            // or there is nothing to remember.
            foreach (KeyValuePair<uint, Gun> kv in Guns)
                if (now >= kv.Value.Until && ((object)kv.Value.Held == null || now >= kv.Value.Next + 5)) Silent.Add(kv.Key);
            for (int i = 0; i < Silent.Count; i++) Guns.Remove(Silent[i]);
        }

        private static void Listen(bool on)
        {
            ListenEarly(on && (_guests & Guests.CedMod) != 0);
            if (on == _listening) return;
            _listening = on;
            if (on) VoiceTransceiver.OnVoiceMessageReceiving += VoiceHook;
            else VoiceTransceiver.OnVoiceMessageReceiving -= VoiceHook;
        }

        /// <summary>
        /// The server is about to pass a piece of someone's voice on to one listener. If the listener's game was told that the
        /// speaker is a spectator, it could not play it: the speaker's role goes out first. The game itself would send it in the
        /// next position update, after the voice.
        /// </summary>
        private static void BeforeVoice(VoiceMessage message, ReferenceHub listener)
        {
            if (!_on || !_hideFar) return;
            try
            {
                ShowSpeaker(message.Speaker, listener);
            }
            catch (Exception e)
            {
                // Only the first moment of a far player's message is at stake, as in 14.2.
                Safe.Report("far speaker", e);
                if (++_voiceErrors >= MaxErrors) Listen(false);
            }
        }

        private static void ShowSpeaker(ReferenceHub speaker, ReferenceHub listener)
        {
            RoleTypeId known;
            PlayerRoleManager manager = speaker.roleManager;
            if (!manager.PreviouslySentRole.TryGetValue(listener.netId, out known) || known != RoleTypeId.Spectator || !(manager.CurrentRole is IFpcRole)) return;
            RoleTypeId role = FpcServerPositionDistributor.GetVisibleRole(listener, speaker);
            if (role == known) return;
            LastTalk[speaker.netId] = Clock.Now;
            NetworkWriterPooled spoofed = NetworkWriterPool.Get();
            RoleTypeId? changed = FpcServerPositionDistributor.InvokeRoleSyncEvent(speaker, listener, role, spoofed);
            if (changed.HasValue) role = changed.Value;
            if (role != known) FpcServerPositionDistributor.SendRole(listener, speaker, role, spoofed);
            NetworkWriterPool.Return(spoofed);
        }
#endif

        /// <summary>Whether any plugin listens to PlayerValidatedVisibility, the event the game raises for every pair.</summary>
        private static bool HasListeners()
        {
#if SL15
            LabApi.Events.LabEvent ev = PlayerEvents.ValidatedVisibility;
            if (ev == null) return false;
            SortedDictionary<LabApi.Loader.Features.Plugins.Enums.LoadPriority, List<Delegate>> all = _handlersOf(ev);
            if (all == null || all.Count == 0) return false;
            foreach (KeyValuePair<LabApi.Loader.Features.Plugins.Enums.LoadPriority, List<Delegate>> kv in all)
                if (kv.Value != null && kv.Value.Count > 0) return true;
            return false;
#else
            return _handlers() != null;
#endif
        }

        private static int Random(int n)
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            return n > 0 ? (int)(_random % (uint)n) : 0;
        }

        private static void ReadSync(Row t)
        {
            FirstPersonMovementModule m = t.Module;
            t.Sync = new FpcSyncData(default(FpcSyncData), m.SyncMovementState, m.IsGrounded, m.RelativePosition, m.MouseLook);
            t.HasSync = true;
        }

        // ---- who sees whom ------------------------------------------------------------------------------------------------

        /// <summary>
        /// VisibilityController.ValidateVisibility(target) of the player <paramref name="r"/>. Roles with rules of their own
        /// (SCP-939, SCP-096, ...) are asked directly, also about being seen.
        /// </summary>
        private static bool Sees(Row r, Row t)
        {
            if (!r.Plain) return r.Visibility.ValidateVisibility(t.Hub);
            if (t.VisibilityRole == null) return true;
            uint reasons;
            if (t.Plain)
            {
                // Everything a plain controller can answer is looked through (SCP-1344).
                if ((r.Ignores & SeesAll) == SeesAll) return true;
                reasons = t.Invisible ? Hidden268 : 0;
                if ((reasons & ~r.Ignores) != 0) return false;
                if (!InRange(r, t)) reasons |= OutOfRange;
            }
            else
            {
                reasons = (uint)t.Visibility.GetActiveFlags(r.Hub);
            }
            return (reasons & ~r.Ignores) == 0;
        }

        /// <summary>
        /// The distance rule of FpcVisibilityController.GetActiveFlags. Both players have a body here (Plain), and the numbers
        /// are the seen player's own.
        /// </summary>
        private static bool InRange(Row r, Row t)
        {
#if SL15
            if (!t.HasOutlines) ReadOutlines(t);
            if (t.Outlines && r.Hub.CanSeeAnyOutline(t.Hub)) return true;
            Vector3 d = t.Position - r.Position;
            float sqr = d.sqrMagnitude;
            if (sqr < t.RangeSqr) return true;
            if (!OnSurface(r)) return false;
            float up = d.y * d.y;
            return sqr < t.SurfaceRangeSqr && up < t.RangeSqr;
#else
            Vector3 d = r.Position - t.Position;
            float sqr = d.sqrMagnitude;
            float range = OnSurface(r) ? t.SurfaceRangeSqr : t.RangeSqr;
            return !(sqr > range);
#endif
        }

        private static bool OnSurface(Row r)
        {
            if (!r.HasZone)
            {
                r.OnSurface = r.Hub.GetCurrentZone() == FacilityZone.Surface;
                r.HasZone = true;
            }
            return r.OnSurface;
        }

#if SL15
        /// <summary>Whether the player's model shows any outline at all (hardly ever): only then can anyone see one.</summary>
        private static void ReadOutlines(Row t)
        {
            CharacterModel model = t.Module.CharacterModelInstance;
            OutlineEffectController outlines = (object)model == null ? null : model.OutlineController;
            var active = (object)outlines == null ? null : outlines.AllActiveOutlines as ICollection<OutlineEffect>;
            t.Outlines = active == null || active.Count > 0;
            t.HasOutlines = true;
        }
#endif

        // ---- which role a player may know ---------------------------------------------------------------------------------

        /// <summary>
        /// FpcServerPositionDistributor.GetVisibleRole for a player the visibility rules hide. (For one they do not hide, the
        /// game's answer is always the player's own role: every rule ends there, except for the last one, which asks for
        /// hidden players only.) The rules only read, so they are asked in the order that decides soonest.
        /// </summary>
        private static RoleTypeId RoleOfHidden(Row r, Row t)
        {
#if SL15
            if (t.Obfuscated != null) return t.Obfuscated.GetRoleForUser(r.Hub);
            RoleTypeId role = t.RoleId;
#else
            RoleTypeId role = t.Obfuscated == null ? t.RoleId : t.Obfuscated.GetRoleForUser(r.Hub);
#endif
            if (t.Team == Team.SCPs) return role;
            if (!r.HasAccess)
            {
                r.SeesRoles = r.RoleId == RoleTypeId.Spectator || PermissionsHandler.IsPermitted(r.Hub.serverRoles.Permissions, PlayerPermissions.GameplayData);
                r.HasAccess = true;
            }
            if (r.SeesRoles) return role;
            if (!r.HasTransform) ReadTransform(r);
            if (!t.HasTransform) ReadTransform(t);
            if (Vector3.Distance(r.Transform, t.Transform) <= (r.Team == Team.SCPs ? ScpDistance : HumanDistance)) return role;
            if (!t.HasGlobal)
            {
                t.Global = _communicatingGlobally(t.Hub);
                t.HasGlobal = true;
            }
            if (t.Global) return role;
#if SL15
            if (LandlineCallManager.SyncPhoneUsers.Count > 0 && LandlineCallManager.GetConnectionBetweenPlayers(r.Hub, t.Hub)) return role;
            if (InRadioRange(r, t)) return role;
#endif
            return RoleTypeId.Spectator;
        }

        private static void ReadTransform(Row r)
        {
            r.Transform = r.Hub.transform.position;
            r.HasTransform = true;
        }

#if SL15
        /// <summary>PersonalRadioPlayback.CanReceive(t, r): both are humans, within the longer of their radios' ranges.</summary>
        private static bool InRadioRange(Row r, Row t)
        {
            if (!t.HasRadio) ReadRadio(t);
            if (!t.RadioModule) return false;
            if (!r.HasRadio) ReadRadio(r);
            if (!r.RadioModule) return false;
            if (_ranges == null) _ranges = _radioTemplate(t.Radio).Ranges;
            float sqr;
            return _ranges[Mathf.Max(t.RadioRange, r.RadioRange)].CheckRange(t.Position, r.Position, out sqr);
        }

        private static void ReadRadio(Row r)
        {
            r.RadioModule = PersonalRadioPlayback.TryGetPlayback(r.Hub, out r.Radio);
            if (r.RadioModule) r.RadioRange = _radioRange(r.Radio);
            r.HasRadio = true;
        }

        /// <summary>
        /// hide_far_players: a hidden human beyond far_player_distance whose role only the game's distance rule (50 m) or the
        /// radio range rule still sends gets the role 14.2 sends, Spectator (the game's own way to hide a far player), until
        /// they are close, visible, on the intercom or a phone with this player, or talking on the radio. One player per tick at
        /// most disappears and one appears this way, so no player's game gets many at once.
        /// </summary>
        private static RoleTypeId HideFar(Row r, Row t, RoleTypeId role, bool known, RoleTypeId before)
        {
            if (role == RoleTypeId.Spectator || !OnlyFar(r, t, known && before == role)) return role;
            if (!_hideFarFromRadio)
            {
                if (!r.HasRadio) ReadRadio(r);
                if (!r.HasUsable)
                {
                    r.RadioUsable = r.RadioModule && r.Radio.RadioUsable;
                    r.HasUsable = true;
                }
                if (r.RadioUsable)
                {
                    // Hidden before the player got a working radio: shown again, one per tick.
                    if (known && before == RoleTypeId.Spectator && r.Show-- <= 0) return RoleTypeId.Spectator;
                    return role;
                }
            }
            if (known && before == role && (t.Talked || r.Hide-- <= 0)) return role;
            _farHiddenNow++;
            return RoleTypeId.Spectator;
        }

        /// <summary>
        /// Whether distance is all there is to this pair: no rule of RoleOfHidden but the 50 m and the radio range speaks for
        /// sending the role, and the player is beyond far_player_distance and could not be heard shooting from there.
        /// </summary>
        private static bool OnlyFar(Row r, Row t, bool shown)
        {
            if (t.Obfuscated != null || t.Team == Team.SCPs || r.Team == Team.SCPs || r.SeesRoles || t.Global) return false;
            float apart = Vector3.Distance(r.Transform, t.Transform);
            if (apart <= (shown ? _farDistance + FarMargin : _farDistance) || apart <= t.Heard) return false;
            return LandlineCallManager.SyncPhoneUsers.Count == 0 || !LandlineCallManager.GetConnectionBetweenPlayers(r.Hub, t.Hub);
        }
#endif

        // ---- the self-check ------------------------------------------------------------------------------------------------

        /// <summary>Works one pair out with the game's own methods and compares.</summary>
        private static void Check(Row r, Row t, bool hidden, bool invisible, RoleTypeId role, FpcSyncData previous, FpcSyncData now)
        {
            Checked++;
            string what = null;
            // Only plain controllers: the others were asked directly, and SCP-939's notes when it saw someone.
            if (r.Plain && r.Visibility.ValidateVisibility(t.Hub) == hidden) what = "visibility";
            if (what == null && FpcServerPositionDistributor.GetVisibleRole(r.Hub, t.Hub) != role) what = "role";
            if (what == null && !invisible)
            {
                FirstPersonMovementModule m = t.Module;
                var own = new FpcSyncData(previous, m.SyncMovementState, m.IsGrounded, m.RelativePosition, m.MouseLook);
                if (!SameBytes(own, now)) what = "position";
            }
            if (what == null) return;
            // A distance within a hair of a limit may round either way.
            if (what != "position" && Borderline(r, t)) return;
            _difference = what;
            // Not in the middle of a message.
            if (++_differences >= MaxDifferences)
                _giveUp = "its own check found results that differ from the game's (" + _difference + ")";
        }

        private static bool Borderline(Row r, Row t)
        {
            float d = Vector3.Distance(r.Position, t.Position), e = Vector3.Distance(r.Hub.transform.position, t.Hub.transform.position);
            return Near(d * d, t.RangeSqr) || Near(d * d, t.SurfaceRangeSqr) || Math.Abs(e - HumanDistance) < 0.01f || Math.Abs(e - ScpDistance) < 0.01f;
        }

        private static bool Near(float a, float b)
        {
            return Math.Abs(a - b) < 0.05f;
        }

        private static bool SameBytes(FpcSyncData a, FpcSyncData b)
        {
            NetworkWriterPooled x = NetworkWriterPool.Get(), y = NetworkWriterPool.Get();
            a.Write(x);
            b.Write(y);
            ArraySegment<byte> p = x.ToArraySegment(), q = y.ToArraySegment();
            bool same = p.Count == q.Count;
            for (int i = 0; same && i < p.Count; i++) same = p.Array[p.Offset + i] == q.Array[q.Offset + i];
            NetworkWriterPool.Return(x);
            NetworkWriterPool.Return(y);
            return same;
        }

        // ---- status ---------------------------------------------------------------------------------------------------------

        public static Part Tell(Settings s)
        {
            if (!s.FastPlayers) return Part.Off("fast_player_updates is off");
            if (!_on) return _cannot == null ? Part.Waits("not started yet") : Part.Broken(_cannot);
            string text = double.IsNaN(LastMs) ? "worked out FeatherLab's way" : Fmt.F(LastMs, "0.00") + " ms per tick for " + Fmt.Count(Math.Max(0, _count - 1), "player", "players");
            if (_guests != Guests.None) text += ", together with " + With + " (" + _pairsLeft.ToString("N0", Fmt.C) + " of " + _pairs.ToString("N0", Fmt.C) + " pairs of players are left to it)";
            int differences = _differences + _theirDifferences;
            if (Checked > 0)
                text += "; " + (differences == 0 ? "all" : Fmt.Count(differences, "difference", "differences") + " in") + " " + Fmt.Count((int)Math.Min(Checked, int.MaxValue), "check", "checks") + " against the game's own" + (_guests == Guests.None ? "" : " and theirs") + (differences == 0 ? " agree" : "");
            return Part.Works(text);
        }

#if SL15
        /// <summary>Players who are too far away to be seen.</summary>
        public static Part TellFar(Settings s)
        {
            if (!s.HideFar) return Part.Off("hide_far_players is off");
            if (!s.FastPlayers) return Part.Off("it needs fast_player_updates");
            if (!_on) return _cannot == null ? Part.Waits("not started yet") : Part.Broken("it needs FeatherLab's player updates");
            if (_gunsBroken) return Part.Broken("see the warning in the console");
            return Part.Works(Fmt.Count(_farHidden, "view", "views") + " of players beyond " + s.FarDistance.ToString(Fmt.C) + " m left out" + (s.HideFarFromRadio ? "" : ", but not for players with a working radio"));
        }

        /// <summary>How many views of far players are left out now.</summary>
        public static int FarHidden
        {
            get { return _on && Core.Settings.HideFar && !_gunsBroken ? _farHidden : 0; }
        }
#endif
    }
}
