using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
#if SL15
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Attributes;
using LabApi.Events.Handlers;
using LabApi.Loader.Features.Plugins.Enums;
#endif
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl.NetworkMessages;
#if SL15
using VoiceChat;
#endif

namespace FeatherLab
{
    /// <summary>
    /// fast_player_updates next to the two plugins that change the game's position updates themselves, with a Harmony patch of
    /// FpcServerPositionDistributor.WriteAll. Everything they do keeps working; FeatherLab only does what they have nothing to say
    /// about, and that is most of it:
    /// <para>
    /// CedMod does the whole message itself, in a prefix. Its wallhack protection leaves out players nobody could see: for every
    /// player within range it looks at rooms, noises and lines of sight. A player the game's own rules hide already gets the
    /// game's own result from it, and what SCPs (but for SCP-106), Overwatch and spectators see is not checked at all.
    /// </para>
    /// <para>
    /// EXILED adds its ghost mode, which can only make a player invisible who was visible, and its fake roles for the player
    /// himself and for players without a body (two transpilers).
    /// </para>
    /// <para>
    /// So FeatherLab does the pairs of players the game hides from each other (and with CedMod those it does not check), and has all
    /// the others done by the patched method, CedMod's or EXILED's code and all, with only those players in its loop: a
    /// transpiler of FeatherLab's own puts a list in the place of ReferenceHub.AllHubs there, and nowhere else. Once per tick the
    /// patched method also works out a pair FeatherLab did, picked at random. Three differences, and FeatherLab hands everything back.
    /// </para>
    /// </summary>
    internal static partial class PlayerUpdates
    {
        /// <summary>Plugins whose patches of WriteAll FeatherLab knows.</summary>
        [Flags]
        private enum Guests { None = 0, CedMod = 1, Exiled = 2 }

        private const string CedModId = "com.cedmod.patch";

        /// <summary>The Harmony id of the loops FeatherLab gives a list.</summary>
        public const string LoopId = "featherlab.players";

        private static Guests _guests;
        private static readonly List<MethodBase> Loops = new List<MethodBase>();
        private static Action<ReferenceHub, NetworkWriter> _writeAll;
        private static MethodBase _cedMod;

        /// <summary>The players the patched method decides about for the player whose message is written now, and the one of a check.</summary>
        private static readonly HashSet<ReferenceHub> Left = new HashSet<ReferenceHub>(), One = new HashSet<ReferenceHub>();

        /// <summary>The patched method itself failed, not FeatherLab.</summary>
        private static bool _theirError;

        /// <summary>Pairs of the last pass, and how many of them the patched method decided about.</summary>
        private static int _pairs, _pairsLeft;
        private static int _theirDifferences, _theirAgreed;

        /// <summary>
        /// After so many equal results (three minutes) earlier differences no longer count: other rules than FeatherLab knows show many
        /// times sooner, and one can also come from what the other plugin remembers. (CedMod keeps whom the SCP-1344 goggles showed for
        /// a tenth of a second, wherever that player has got to by then.)
        /// </summary>
        private const int Forget = 10000;

        /// <summary>The other plugins FeatherLab works together with here, for the status; null without any.</summary>
        public static string With
        {
            get
            {
                switch (_guests)
                {
                    case Guests.CedMod: return "CedMod's wallhack protection";
                    case Guests.Exiled: return "EXILED's ghost mode and fake roles";
                    case Guests.CedMod | Guests.Exiled: return "CedMod's wallhack protection, EXILED's ghost mode and fake roles";
                    default: return null;
                }
            }
        }

        /// <summary>
        /// Looks at who patched WriteAll and gets ready to work with them. Null when all is well, else why FeatherLab has to leave the
        /// position updates alone.
        /// </summary>
        private static string Meet()
        {
            Guests found = Guests.None;
            MethodInfo cedMod = null;
            foreach (GameCode.OtherPatch p in GameCode.PatchesOf(_code[0].Found))
            {
                if (p.Owner == CedModId && p.Kind == "Prefixes" && p.Method != null && cedMod == null)
                {
                    found |= Guests.CedMod;
                    cedMod = p.Method;
                }
                else if (p.Owner.StartsWith(GameCode.Exiled, StringComparison.Ordinal) && p.Kind == "Transpilers")
                {
                    found |= Guests.Exiled;
                }
                else
                {
                    return "another plugin (" + p.Owner + ") changes " + _code[0].Name;
                }
            }
            if (found == _guests && Same(cedMod, _cedMod)) return null;
            PartWays();
            if (found == Guests.None) return null;
            string problem = Join(cedMod);
            if (problem != null)
            {
                PartWays();
                return "another plugin (" + ((found & Guests.CedMod) != 0 ? "CedMod" : "EXILED") + ") changes " + _code[0].Name + ", and " + problem;
            }
            _guests = found;
            _cedMod = cedMod;
            Log.Info("fast_player_updates works together with " + With + ".");
            return null;
        }

        private static bool Same(MethodBase a, MethodBase b)
        {
            return (object)a == null || (object)b == null ? ReferenceEquals(a, b) : a.MethodHandle == b.MethodHandle;
        }

        /// <summary>Gives WriteAll's loop, and CedMod's, FeatherLab's list.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Join(MethodInfo cedMod)
        {
            string missing;
            Assembly harmony = ShotQueue.FindHarmony(out missing);
            if (harmony == null) return missing;
            try
            {
                if (_writeAll == null) _writeAll = (Action<ReferenceHub, NetworkWriter>)Delegate.CreateDelegate(typeof(Action<ReferenceHub, NetworkWriter>), (MethodInfo)_code[0].Found);
                foreach (MethodBase loop in new[] { _code[0].Found, cedMod })
                {
                    if (loop == null) continue;
                    PlayerLoopTranspiler.Found = -1;
                    Patches.Transpiler(harmony, LoopId, loop, PlayerLoopTranspiler.Method);
                    Loops.Add(loop);
                    if (PlayerLoopTranspiler.Found != 1) return "its loop over the players is not as expected";
                }
                return null;
            }
            catch (Exception e)
            {
                return "its loop over the players could not be given a list (" + Patches.Message(e) + ")";
            }
        }

        /// <summary>Takes FeatherLab's transpilers off again. The other plugins' patches stay.</summary>
        private static void PartWays()
        {
            _guests = Guests.None;
            _cedMod = null;
            _pairs = _pairsLeft = 0;
            PlayerLoop.Only = null;
            for (int i = Loops.Count - 1; i >= 0; i--)
            {
                try
                {
                    Patches.Remove(ShotQueue.FindHarmony(), LoopId, Loops[i], PlayerLoopTranspiler.Method);
                }
                catch (Exception e)
                {
                    Safe.Report("player updates unpatch", e);
                }
            }
            Loops.Clear();
        }

        /// <summary>
        /// Whether the patched method decides about the players this one can see by the game's rules. CedMod's rules begin where
        /// the game's end, and let SCPs, Overwatch and spectators see everything; SCP-106 does not see everyone while it stalks.
        /// </summary>
        private static bool TheyDecide(Row r)
        {
            if (_guests == Guests.None) return false;
            if (_guests != Guests.CedMod || r.RoleId == RoleTypeId.Scp106) return true;
            return r.Team != Team.SCPs && r.RoleId != RoleTypeId.Overwatch && r.RoleId != RoleTypeId.Spectator;
        }

        /// <summary>
        /// The patched method writes the players in the list for this receiver, and sends their roles, as always. Returns how many
        /// positions it wrote; the writer then stands behind them.
        /// </summary>
        private static int WriteTheirs(NetworkWriter writer, ReferenceHub receiver, HashSet<ReferenceHub> only)
        {
            int at = writer.Position;
            _theirError = true;
            PlayerLoop.Only = only;
            try
            {
                _writeAll(receiver, writer);
                _theirError = false;
            }
            finally
            {
                PlayerLoop.Only = null;
            }
            if (writer.Position < at + 2)
            {
                // It wrote nothing at all: nobody.
                writer.Position = at;
                writer.WriteUShort(0);
                return 0;
            }
            ArraySegment<byte> all = writer.ToArraySegment();
            return all.Array[all.Offset + at] | all.Array[all.Offset + at + 1] << 8;
        }

        /// <summary>
        /// The patched method's answer for a pair FeatherLab did, after FeatherLab did it: the same number of positions, and no other role.
        /// If it does come to another role it has sent that by then, so the player's game has what the other plugin wants.
        /// </summary>
        private static void CheckTheirs(Row r, Row t, bool invisible, Dictionary<uint, FpcSyncData> sent)
        {
            Checked++;
            RoleTypeId before, after;
            t.SentRole.TryGetValue(r.NetId, out before);
            FpcSyncData data = sent[t.NetId];
            NetworkWriterPooled w = NetworkWriterPool.Get();
            int count;
            try
            {
                One.Clear();
                One.Add(t.Hub);
                count = WriteTheirs(w, r.Hub, One);
            }
            finally
            {
                NetworkWriterPool.Return(w);
                sent[t.NetId] = data;
            }
            t.SentRole.TryGetValue(r.NetId, out after);
            if (count == (invisible ? 0 : 1) && after == before)
            {
                if (++_theirAgreed < Forget) return;
                _theirAgreed = 0;
                _theirDifferences = 0;
                return;
            }
            if (++_theirDifferences >= MaxDifferences)
                _giveUp = "its own check found results that differ from those of " + With;
        }

#if SL15
        private static readonly LabApi.Events.LabEventHandler<PlayerReceivingVoiceMessageEventArgs> VoiceCheckHook = BeforeVoiceCheck;
        private static bool _listeningEarly;

        /// <summary>
        /// CedMod drops the voice of a living player whose role the listener's game does not know, before the game raises the
        /// event BeforeVoice hears. So with CedMod a hidden player who starts to talk is brought back one step earlier.
        /// </summary>
        private static void ListenEarly(bool on)
        {
            if (on == _listeningEarly) return;
            _listeningEarly = on;
            if (on) PlayerEvents.ReceivingVoiceMessage += VoiceCheckHook;
            else PlayerEvents.ReceivingVoiceMessage -= VoiceCheckHook;
        }

        [EventPriority(LoadPriority.Highest)]
        private static void BeforeVoiceCheck(PlayerReceivingVoiceMessageEventArgs ev)
        {
            if (!_on || !_hideFar || !ev.IsAllowed || ev.Player == null || ev.Message.Channel == VoiceChatChannel.None) return;
            BeforeVoice(ev.Message, ev.Player.ReferenceHub);
        }
#endif
    }

    /// <summary>The list of players in the loops of WriteAll and of CedMod's prefix (see PlayerUpdates). The patched code calls it.</summary>
    public static class PlayerLoop
    {
        internal static HashSet<ReferenceHub> Only;

        /// <summary>Everybody, or only the players FeatherLab leaves to the method that asks.</summary>
        public static HashSet<ReferenceHub> Players()
        {
            return Only ?? ReferenceHub.AllHubs;
        }
    }

    /// <summary>
    /// The Harmony transpiler for those loops: ReferenceHub.AllHubs becomes PlayerLoop.Players(). If there is not exactly one, it
    /// changes nothing and says how many it found. A class of its own, so that only installing it needs Harmony.
    /// </summary>
    internal static class PlayerLoopTranspiler
    {
        /// <summary>How many loops it found the last time Harmony ran it (-1: not run).</summary>
        internal static int Found = -1;

        internal static MethodInfo Method
        {
            get { return typeof(PlayerLoopTranspiler).GetMethod("Transpiler", BindingFlags.Static | BindingFlags.Public); }
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            PropertyInfo all = typeof(ReferenceHub).GetProperty("AllHubs", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo get = all == null ? null : all.GetGetMethod(true);
            Found = 0;
            if (get == null || get.ReturnType != typeof(HashSet<ReferenceHub>)) return codes;
            int at = -1;
            for (int i = 0; i < codes.Count; i++)
            {
                if ((codes[i].opcode != OpCodes.Call && codes[i].opcode != OpCodes.Callvirt) || !Equals(codes[i].operand, get)) continue;
                at = i;
                Found++;
            }
            if (Found == 1) codes[at].operand = typeof(PlayerLoop).GetMethod("Players");
            return codes;
        }
    }
}
