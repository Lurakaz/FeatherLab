using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Mirror;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Mirror's object updates, with the same result for less work. Needs Harmony.
    /// <para>
    /// In every frame Mirror goes through every object of every connected player (NetworkServer.BroadcastToConnection): with
    /// 2,000 objects and 30 players that is 60,000 looks per frame, nearly all of them at objects that did not change. An
    /// object is only sent when one of its parts is dirty (NetworkBehaviour.IsDirty). So FeatherLab has the parts of all objects in
    /// one list, which is read anew in the frame in which an object came or went, looks through that list once per frame, and
    /// then only goes through the objects that changed, for the players who have them. Each of those is written and sent by
    /// Mirror's own code (NetworkServer.SerializeForConnection, once per object and frame, and Send).
    /// </para>
    /// <para>
    /// Once a second (every 60th frame) FeatherLab does not rely on its list: it is read anew in any case, and everything one of
    /// the players has is gone through as well, another player's things each time. What is found that way and was not in the
    /// list is sent to everybody in the same frame. When that has happened a few times, the list is read anew in every frame,
    /// or, if it was something Mirror's own list of objects does not have either, Mirror does all the work again. When an
    /// object of that player was destroyed behind Mirror's back, Mirror goes through that player's things itself and reports
    /// it as it always does. One player at a time, because Mirror's own way through everything for all players in the same
    /// frame is a jolt of several milliseconds on a full server.
    /// </para>
    /// <para>
    /// It is on only while Mirror's methods it relies on are the ones it was written for and no other plugin has patched them.
    /// </para>
    /// </summary>
    internal static class ObjectUpdates
    {
        public const string HarmonyId = "featherlab.objects";

        private const int MaxErrors = 3;

        /// <summary>Every so many frames FeatherLab does not rely on its list.</summary>
        private const int CheckEvery = 60;

        /// <summary>So many times something was missing in the list before FeatherLab stops relying on it.</summary>
        private const int MaxMissing = 3;

        private static GameCode.Expected[] _code;
        private static bool _prepared, _gaveUp, _wanted, _on, _patched, _unpatch, _advised;
        private static string _why;
        private static int _errors;
        private static MethodBase _target;
        private static Func<NetworkIdentity, NetworkConnectionToClient, NetworkWriter> _serialize;

        private static readonly List<NetworkIdentity> Changed = new List<NetworkIdentity>();
        private static readonly HashSet<NetworkIdentity> Known = new HashSet<NetworkIdentity>(RefEq<NetworkIdentity>.Instance);
        private static int _frame = -1, _sinceCheck, _turn;
        private static bool _ownPass;
        private static double _nextCheck;
        private static int _check;

        // The parts of all objects one after another, and whose each of them is.
        private static NetworkBehaviour[] _parts = new NetworkBehaviour[4096];
        private static NetworkIdentity[] _owners = new NetworkIdentity[4096];
        private static int _count, _objects;

        // What NetworkServer.spawned was like when the list was read: its number of objects and its version, which counts every
        // object that is added.
        private static int _spawned = -1, _version;
        private static Func<Dictionary<uint, NetworkIdentity>, int> _versionOf;
        private static int _missing, _foreign;
        private static bool _always;

        /// <summary>The next part from an index on whose dirty bits are not all 0 (the length when there is none).</summary>
        private delegate int Scanner(NetworkBehaviour[] parts, int from, int length);

        private static Scanner _next;

        /// <summary>The player for whom Mirror's own pass runs in this frame, because something it has was destroyed.</summary>
        private static NetworkConnectionToClient _reported;

        private static long _changedSum;
        private static int _frames, _seen;
        private static double _changedAverage = double.NaN;

        public static bool On
        {
            get { return _on; }
        }

        /// <summary>Why it is off although the setting is on, or null.</summary>
        public static string Why
        {
            get { return _why; }
        }

        public static void Apply(bool on)
        {
            _wanted = on;
            if (on && !_gaveUp) Start();
            else Stop();
        }

        /// <summary>Once per frame: other plugins' patches, a pending removal, and the figures for the status.</summary>
        public static void Tick(double now)
        {
            if (_unpatch)
            {
                _unpatch = false;
                LetGo();
                Unpatch();
            }
            if (now < _nextCheck) return;
            _nextCheck = now + 1;
            if (!_on)
            {
                // Harmony can also come with another plugin that is enabled later.
                if (_wanted && !_gaveUp && ShotQueue.HarmonyLoaded()) Start();
                return;
            }
            if (_frames > 0)
            {
                _seen = _objects;
                _changedAverage = _changedSum / (double)_frames;
                _changedSum = 0;
                _frames = 0;
            }
            else
            {
                // Nobody is connected: the objects of an old map must not stay in memory because of the list.
                LetGo();
            }
            if (_check == 0) GameCode.FindHarmony();
            GameCode.Expected e = _code[_check];
            _check = (_check + 1) % _code.Length;
            string owner = GameCode.PatchedBy(e.Found);
            if (owner != null) GiveUp("another plugin (" + owner + ") changes Mirror's " + e.Name);
        }

        private static void Start()
        {
            if (_on) return;
            string missing;
            Assembly harmony = ShotQueue.FindHarmony(out missing);
            if (harmony == null)
            {
                // Not installed is not final (another plugin may bring Harmony later); a 0Harmony that cannot be used is.
                _why = missing;
                _gaveUp = missing != ShotQueue.NotInstalled;
                if (_advised) return;
                _advised = true;
                Log.Warn("fast_object_updates needs Harmony 2, and " + (missing == ShotQueue.NotInstalled ? "this server has not loaded it" : missing) +
                         ". Put 0Harmony.dll (Harmony 2) in LabAPI's dependencies folder (for example .../LabAPI/dependencies/global/) and restart. " +
                         "Everything else FeatherLab does works without it.");
                return;
            }
            try
            {
                if (!_prepared)
                {
                    _prepared = true;
                    string wrong = Prepare();
                    if (wrong != null)
                    {
                        GiveUp(wrong);
                        return;
                    }
                }
                GameCode.FindHarmony();
                foreach (GameCode.Expected e in _code)
                {
                    string owner = GameCode.PatchedBy(e.Found);
                    if (owner == null) continue;
                    GiveUp("another plugin (" + owner + ") changes Mirror's " + e.Name);
                    return;
                }
                if (!_patched)
                {
                    Patches.Prefix(harmony, HarmonyId, _target, typeof(ObjectUpdatesPatch).GetMethod("Prefix", BindingFlags.Static | BindingFlags.Public));
                    _patched = true;
                }
                _unpatch = false;
                _frame = -1;
                _sinceCheck = 0;
                _why = null;
                _on = true;
            }
            catch (Exception e)
            {
                GiveUp("it could not be set up (" + Patches.Message(e) + ")");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Prepare()
        {
            _code = new[]
            {
                new GameCode.Expected(typeof(NetworkServer), "BroadcastToConnection", "f71638277c2f5ee5"),
                new GameCode.Expected(typeof(NetworkServer), "SerializeForConnection", "07ae1388464dacdb"),
                new GameCode.Expected(typeof(NetworkIdentity), "GetServerSerializationAtTick", "b3bcd3538b2b4006"),
                new GameCode.Expected(typeof(NetworkIdentity), "SerializeServer", "43ffad35e66d6a10"),
                new GameCode.Expected(typeof(NetworkIdentity), "ServerDirtyMasks", "66862b4e124932b1"),
                new GameCode.Expected(typeof(NetworkBehaviour), "IsDirty", "d069fa848b1dbb2b"),
            };
            string wrong = GameCode.Verify(_code);
            if (wrong != null) return "Mirror's " + wrong;
            _target = _code[0].Found;
            _serialize = GameCode.Call<Func<NetworkIdentity, NetworkConnectionToClient, NetworkWriter>>(typeof(NetworkServer), "SerializeForConnection");
            _next = BuildScanner();
            _versionOf = VersionReader();
            _always = _versionOf == null;
            return null;
        }

        /// <summary>
        /// The one thing that is done for every part in every frame, so it reads the two fields NetworkBehaviour.IsDirty looks at
        /// first itself:
        /// <code>for (; from &lt; length; from++) if ((parts[from].syncVarDirtyBits | parts[from].syncObjectDirtyBits) != 0) return from; return length;</code>
        /// </summary>
        private static Scanner BuildScanner()
        {
            Type part = typeof(NetworkBehaviour);
            FieldInfo vars = part.GetField("<syncVarDirtyBits>k__BackingField", GameCode.Any), objects = part.GetField("syncObjectDirtyBits", GameCode.Any);
            if (vars == null || objects == null || vars.FieldType != typeof(ulong) || objects.FieldType != typeof(ulong)) throw new MissingFieldException(part.FullName, "its dirty bits");
            var m = new DynamicMethod("FeatherLab_NextDirty", typeof(int), new[] { typeof(NetworkBehaviour[]), typeof(int), typeof(int) }, part, true);
            ILGenerator il = m.GetILGenerator();
            LocalBuilder one = il.DeclareLocal(part);
            Label look = il.DefineLabel(), test = il.DefineLabel(), found = il.DefineLabel();
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(look);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Stloc, one);
            il.Emit(OpCodes.Ldloc, one);
            il.Emit(OpCodes.Ldfld, vars);
            il.Emit(OpCodes.Ldloc, one);
            il.Emit(OpCodes.Ldfld, objects);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Brtrue, found);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Starg_S, (byte)1);
            il.MarkLabel(test);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Blt, look);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(found);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ret);
            return (Scanner)m.CreateDelegate(typeof(Scanner));
        }

        /// <summary>
        /// A dictionary counts its changes, so that nobody goes on with an old enumerator. Null when that number is not there or
        /// does not count what it has to: every object that is added. (One that is removed shows in the number of objects.)
        /// </summary>
        private static Func<Dictionary<uint, NetworkIdentity>, int> VersionReader()
        {
            Type type = typeof(Dictionary<uint, NetworkIdentity>);
            foreach (string name in new[] { "version", "_version" })
            {
                FieldInfo f = type.GetField(name, GameCode.Any);
                if (f == null || f.IsStatic || f.FieldType != typeof(int)) continue;
                try
                {
                    var read = GameCode.Reader<Func<Dictionary<uint, NetworkIdentity>, int>>(type, name);
                    var d = new Dictionary<uint, NetworkIdentity>();
                    int before = read(d);
                    d.Add(1, null);
                    int one = read(d);
                    d.Remove(1);
                    d[2] = null;
                    int other = read(d);
                    if (one != before && other != one && other != before) return read;
                }
                catch (Exception e)
                {
                    Safe.Report("object updates", e);
                }
            }
            return null;
        }

        private static void Stop()
        {
            _on = false;
            _changedAverage = double.NaN;
            LetGo();
            Unpatch();
        }

        private static void LetGo()
        {
            Changed.Clear();
            Known.Clear();
            Forget(0);
            _spawned = -1;
            _reported = null;
        }

        private static void Unpatch()
        {
            if (!_patched) return;
            _patched = false;
            try
            {
                Patches.Remove(ShotQueue.FindHarmony(), HarmonyId, _target, typeof(ObjectUpdatesPatch).GetMethod("Prefix", BindingFlags.Static | BindingFlags.Public));
            }
            catch (Exception e)
            {
                Safe.Report("object updates unpatch", e);
            }
        }

        private static void GiveUp(string why)
        {
            _why = why;
            _gaveUp = true;
            _on = false;
            // Not from inside the patched method: in the next frame.
            _unpatch = _patched;
            Log.Warn("fast_object_updates is off until the next restart: " + why + ". Mirror's own code does the work, as without FeatherLab.");
        }

        /// <summary>In the place of BroadcastToConnection. True: Mirror's own must run.</summary>
        internal static bool Broadcast(NetworkConnectionToClient connection)
        {
            if (!_on) return true;
            int frame = Time.frameCount;
            if (frame != _frame)
            {
                _frame = frame;
                _ownPass = false;
                try
                {
                    Collect();
                }
                catch (Exception e)
                {
                    // Nothing was sent yet, so Mirror can do all of it.
                    _ownPass = true;
                    _spawned = -1;
                    Failed(e);
                }
            }
            if (_ownPass || ReferenceEquals(connection, _reported)) return true;
            HashSet<NetworkIdentity> has = connection.observing;
            for (int i = 0; i < Changed.Count; i++)
            {
                NetworkIdentity id = Changed[i];
                if (!has.Contains(id) || !id) continue;
                try
                {
                    NetworkWriter w = _serialize(id, connection);
                    if (w == null) continue;
                    var message = new EntityStateMessage { netId = id.netId, payload = w.ToArraySegment() };
                    connection.Send(message, 0);
                }
                catch (Exception e)
                {
                    Failed(e);
                }
            }
            return false;
        }

        /// <summary>The objects that changed since the last frame.</summary>
        private static void Collect()
        {
            Changed.Clear();
            _reported = null;
            Dictionary<uint, NetworkIdentity> spawned = NetworkServer.spawned;
            if (_always || spawned.Count != _spawned || _versionOf(spawned) != _version) Read(spawned);
            Look(false);
            if (++_sinceCheck >= CheckEvery)
            {
                _sinceCheck = 0;
                Check(spawned);
            }
            _frames++;
            _changedSum += Changed.Count;
        }

        /// <summary>Reads the parts of all objects into the list.</summary>
        private static void Read(Dictionary<uint, NetworkIdentity> spawned)
        {
            // Not valid until everything is read.
            _spawned = -1;
            int n = 0, objects = 0;
            foreach (KeyValuePair<uint, NetworkIdentity> kv in spawned)
            {
                NetworkIdentity id = kv.Value;
                if ((object)id == null) continue;
                NetworkBehaviour[] parts = id.NetworkBehaviours;
                if (parts == null) continue;
                objects++;
                if (n + parts.Length > _parts.Length)
                {
                    int size = Math.Max(n + parts.Length, 2 * _parts.Length);
                    Array.Resize(ref _parts, size);
                    Array.Resize(ref _owners, size);
                }
                for (int i = 0; i < parts.Length; i++)
                {
                    if ((object)parts[i] == null) continue;
                    _parts[n] = parts[i];
                    _owners[n] = id;
                    n++;
                }
            }
            Forget(n);
            _count = n;
            _objects = objects;
            _version = _versionOf == null ? 0 : _versionOf(spawned);
            _spawned = spawned.Count;
        }

        /// <summary>Lets go of the objects from an index on, so that the list does not keep an old map's in memory.</summary>
        private static void Forget(int from)
        {
            if (from < _count)
            {
                Array.Clear(_parts, from, _count - from);
                Array.Clear(_owners, from, _count - from);
            }
            _count = from;
        }

        /// <summary>Looks through the list. Returns how many objects changed that were not known.</summary>
        private static int Look(bool known)
        {
            int added = 0;
            NetworkIdentity last = null;
            for (int i = _next(_parts, 0, _count); i < _count; i = _next(_parts, i + 1, _count))
            {
                NetworkIdentity id = _owners[i];
                // Dirty bits alone are not enough: a part with a sync interval waits for its time.
                if (ReferenceEquals(id, last) || !_parts[i].IsDirty() || id.observers.Count == 0) continue;
                last = id;
                if (known && !Known.Add(id)) continue;
                Changed.Add(id);
                added++;
            }
            return added;
        }

        /// <summary>Everything once more without relying on the list, and all that one of the players has.</summary>
        private static void Check(Dictionary<uint, NetworkIdentity> spawned)
        {
            Known.Clear();
            for (int i = 0; i < Changed.Count; i++) Known.Add(Changed[i]);
            Read(spawned);
            int missing = Look(true), foreign = Audit();
            Known.Clear();
            if (missing > 0 && !_always && ++_missing >= MaxMissing)
            {
                _always = true;
                Log.Info("fast_object_updates reads its list of the network objects in every frame from now on: something was missing in it " +
                         MaxMissing.ToString(Fmt.C) + " times (it was found and sent within a second).");
            }
            if (foreign > 0 && ++_foreign >= MaxMissing) GiveUp("players have network objects that Mirror's own list of them does not have");
        }

        /// <summary>What one player has, whoever's turn it is. Returns how many objects changed that were not known.</summary>
        private static int Audit()
        {
            Dictionary<int, NetworkConnectionToClient> all = NetworkServer.connections;
            if (all.Count == 0) return 0;
            if (++_turn >= all.Count) _turn = 0;
            int k = 0, added = 0;
            foreach (KeyValuePair<int, NetworkConnectionToClient> kv in all)
            {
                if (k++ != _turn) continue;
                NetworkConnectionToClient connection = kv.Value;
                if (connection == null || !connection.isReady) break;
                foreach (NetworkIdentity id in connection.observing)
                {
                    if (!id)
                    {
                        _reported = connection;
                        continue;
                    }
                    if (!IsDirty(id) || !Known.Add(id)) continue;
                    Changed.Add(id);
                    added++;
                }
                break;
            }
            return added;
        }

        private static bool IsDirty(NetworkIdentity id)
        {
            NetworkBehaviour[] parts = id.NetworkBehaviours;
            for (int i = 0; parts != null && i < parts.Length; i++)
                if ((object)parts[i] != null && parts[i].IsDirty()) return true;
            return false;
        }

        private static void Failed(Exception e)
        {
            Safe.Report("object updates", e);
            if (++_errors == MaxErrors) GiveUp("it failed (" + e.GetType().Name + ": " + e.Message + ")");
        }

        public static Part Tell(Settings s)
        {
            if (!s.FastObjects) return Part.Off("fast_object_updates is off");
            if (!_on) return _why == null ? Part.Waits("not started yet") : Part.Broken(_why);
            return Part.Works("only the changed ones are gone through" + (double.IsNaN(_changedAverage) ? "" : ": " + Fmt.F(_changedAverage, "0.0") + " of " + _seen.ToString("N0", Fmt.C) + " per frame"));
        }
    }

    /// <summary>The Harmony prefix. A class of its own, so that only installing it needs it.</summary>
    internal static class ObjectUpdatesPatch
    {
        // __0: the method's first argument, whatever its name.
        public static bool Prefix(NetworkConnectionToClient __0)
        {
            Core.Own = "object updates";
            bool theirs = ObjectUpdates.Broadcast(__0);
            Core.Own = null;
            return theirs;
        }
    }
}
