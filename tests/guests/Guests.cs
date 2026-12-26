// CedMod and EXILED next to FeatherLab: their own patches of the game's position updates, compiled from their source and applied with a
// real Harmony, on random servers. Every tick is run twice from the same state: as it is without FeatherLab (their code does it all),
// and with FeatherLab, which leaves them only the pairs of players they have something to say about. Players must get the same.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using CedMod;
using CedMod.Addons.Sentinal;
using CedMod.Addons.Sentinal.Patches;
using CustomPlayerEffects;
using Exiled.API.Features.Roles;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items.Firearms;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Modules.Misc;
using InventorySystem.Items.MicroHID;
using InventorySystem.Items.MicroHID.Modules;
using InventorySystem.Items.Usables.Scp1344;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using MapGeneration;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.NetworkMessages;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerRoles.PlayableScps.Scp096;
using PlayerRoles.PlayableScps.Scp106;
using PlayerRoles.PlayableScps.Scp173;
using PlayerRoles.PlayableScps.Scp939;
using PlayerRoles.Subroutines;
using PlayerRoles.Voice;
using RelativePositioning;
using UnityEngine;
using VoiceChat;
using VoiceChat.Networking;
using ExPlayer = Exiled.API.Features.Player;

public static partial class Harness
{
    const string CedModId = "com.cedmod.patch", ExiledId = "exiled.events.1";
    static readonly MethodInfo WriteAll = typeof(FpcServerPositionDistributor).GetMethod("WriteAll");
    static readonly MethodInfo CedPrefix = typeof(FpcServerPositionDistributorPatch).GetMethod("Prefix");

    static void GuestsTest()
    {
        Console.WriteLine("== with a real Harmony " + HarmonyType.Assembly.GetName().Version);
        RealHarmony();
        CedModSame();
        CedModSafety();
#if SL15
        CedModVoice();
#endif
        ExiledSame();
        BothGuests();
    }

    // ---- Harmony, as the plugins use it ----------------------------------------------------------------------------------

    /// <summary>What every plugin does at its start: new Harmony(id).PatchAll().</summary>
    static void PatchAll(string id, Assembly plugin) { HarmonyType.GetMethod("PatchAll", new[] { typeof(Assembly) }).Invoke(NewHarmony(id), new object[] { plugin }); }
    static void UnpatchAll(string id) { HarmonyType.GetMethod("UnpatchAll", new[] { typeof(string) }).Invoke(NewHarmony(id), new object[] { id }); }

    static string[] OwnersOf(MethodBase m)
    {
        object info = HarmonyType.GetMethod("GetPatchInfo").Invoke(null, new object[] { m });
        return info == null ? new string[0] : ((IEnumerable<string>)info.GetType().GetProperty("Owners").GetValue(info, null)).OrderBy(x => x).ToArray();
    }

    static bool HasOurs(MethodBase m) { return OwnersOf(m).Any(o => o.StartsWith("featherlab")); }

    // ---- a server for CedMod ----------------------------------------------------------------------------------------------

    static readonly Dictionary<int, RoomIdentifier> Grid = new Dictionary<int, RoomIdentifier>();

    static RoomIdentifier RoomAt(Vector3 at)
    {
        int x = (int)Math.Floor(at.x / 15), z = (int)Math.Floor(at.z / 15), level = at.y > 100 ? 1 : 0, key = level * 1000000 + (x + 500) * 1000 + z + 500;
        RoomIdentifier room;
        if (!Grid.TryGetValue(key, out room)) Grid[key] = room = new RoomIdentifier { FakeX = x + level * 1000, FakeZ = z, Zone = level == 1 ? FacilityZone.Surface : FacilityZone.HeavyContainment };
        return room;
    }

    /// <summary>The player's place, for everything that asks: the position module, the transform, the camera, the room.</summary>
    static void Stand(ReferenceHub hub, Vector3 at)
    {
        hub.transform.position = at;
        hub.PlayerCameraReference.position = V(at.x, at.y + 0.6f, at.z);
        FirstPersonMovementModule m = Module(hub);
        hub.FakeRoom = m == null ? null : RoomAt(at);
        if (m == null) return;
        hub.FakeLastRoom = hub.FakeRoom;
        hub.FakeZone = hub.FakeRoom.Zone;
        m._cachedPosition = at;
        m.FakeRelative = new RelativePosition(at);
    }

    static void Dress(System.Random r, ReferenceHub hub, Kind kind)
    {
        Vector3 at = hub.transform.position;
        PlayerRoleBase role = null;
        if (kind == Kind.Scp)
        {
            FakeScpRole scp;
            switch (r.Next(4))
            {
                case 0: scp = new Scp173Role { FakeId = RoleTypeId.Scp173 }; break;
                case 1: scp = new Scp096Role { FakeId = RoleTypeId.Scp096 }; break;
                case 2: scp = new Scp939Role { FakeId = RoleTypeId.Scp939 }; break;
                default: scp = new Scp106Role { FakeId = RoleTypeId.Scp106 }; break;
            }
            scp.FakeTeam = Team.SCPs;
            role = scp;
        }
        if (role == null) SetRole(hub, kind);
        else
        {
            GiveRole(hub, kind, role);
            if (role is Scp106Role)
            {
                int odd = r.Next(3);
                ((FakeScpRole)role).FakeSubroutines.AllSubroutines = new SubroutineBase[] { new Scp106StalkVisibilityController { FakeSees = t => (t.netId % 3) != odd } };
            }
        }
        var body = hub.roleManager.CurrentRole as FakeFpcRole;
        if (body != null)
        {
            body.FakeModule.FakeModel = new AnimatedCharacterModel { FakeRole = body, FakeSteps = r.Next(4) == 0, FakeLoudness = r.Next(5, 20) };
            if (body.FakeId == RoleTypeId.ClassD && r.Next(3) == 0) { body.FakeId = RoleTypeId.ChaosRifleman; body.FakeTeam = Team.ChaosInsurgency; }
        }
        if (hub.authManager == null) hub.authManager = new CentralAuth.PlayerAuthenticationManager { FakeHub = hub };
        Stand(hub, at);
    }

    static readonly AudioClip Bang = new AudioClip();

    static Firearm Gun(System.Random r)
    {
        var gun = new Firearm { FakeAudio = new AudioModule { FakeRange = r.Next(20, 90), FakeAds = r.Next(3) == 0 ? 1 : 0 } };
        gun.FakeAudio.FakeClips[Bang] = 3;
        return gun;
    }

    /// <summary>
    /// When someone last wore the SCP-1344 goggles. CedMod remembers whom they showed for a tenth of a second, wherever that player is by
    /// then: in that time nobody is teleported and nobody changes roles here (with FeatherLab such a player is hidden that much sooner).
    /// </summary>
    static float _goggles = -10;
    static int GogglesSeen;

    static void Live(System.Random r, List<ReferenceHub> hubs, int change)
    {
        if (hubs.Any(h => h.playerEffectsController.AllEffects[1].IsEnabled)) _goggles = Time.time;
        bool settled = Time.time - _goggles > 0.12f || Time.time < _goggles;
        foreach (ReferenceHub h in hubs)
        {
            if (h.isLocalPlayer) continue;
            if (settled && r.Next(change * 3) == 0) Dress(r, h, RandomKind(r));
            FirstPersonMovementModule m = Module(h);
            if (m == null) continue;
            if (settled && r.Next(300) == 0) Stand(h, RandomPlace(r));
            else if (r.Next(2) == 0)
            {
                Vector3 p = h.transform.position;
                h.FakeVelocity = V((float)(r.NextDouble() - 0.5) * 8, 0, (float)(r.NextDouble() - 0.5) * 8);
                Stand(h, V(p.x + h.FakeVelocity.x / 60, p.y, p.z + h.FakeVelocity.z / 60));
            }
            else h.FakeVelocity = default(Vector3);
            if (r.Next(2) == 0) { m.FakeLook.FakeH = (float)r.NextDouble() * 360; m.FakeLook.FakeV = (float)r.NextDouble() * 180; }
            if (r.Next(30) == 0) m.FakeState = (PlayerMovementState)r.Next(4);
            var model = m.FakeModel as AnimatedCharacterModel;
            if (model != null && r.Next(30) == 0) model.FakeSteps = r.Next(4) == 0;
            if (r.Next(change) == 0) h.serverRoles.Permissions = r.Next(6) == 0 ? (ulong)PlayerPermissions.GameplayData | 1 : 0UL;
            if (r.Next(change) == 0) h.playerEffectsController.AllEffects[0].ForceIntensity((byte)(r.Next(6) == 0 ? 1 : 0));
            if (r.Next(change) == 0)
            {
                // Only humans can wear them, and not for long here.
                var goggles = (Scp1344)h.playerEffectsController.AllEffects[1];
                Team team = h.GetTeam();
                goggles.ForceIntensity((byte)(r.Next(8) == 0 && (team == Team.ClassD || team == Team.ChaosInsurgency) ? 1 : 0));
                goggles.FakeHumans.FakeOrbs.Clear();
                if (goggles.IsEnabled) GogglesSeen++;
                if (goggles.IsEnabled) foreach (ReferenceHub o in hubs) if (r.Next(2) == 0) goggles.FakeHumans.FakeOrbs.Add(new Scp1344HumanXrayProvider.OrbInstance { Target = o });
            }
            var body = h.roleManager.CurrentRole as FakeFpcRole;
            if (body != null && r.Next(change) == 0)
            {
                body.FakeVoice.FakeSending = r.Next(2) == 0;
                body.FakeVoice.FakeChannel = r.Next(3) == 0 ? VoiceChatChannel.Radio : VoiceChatChannel.Proximity;
                if (body.FakeVoice.FakeSending) VoicePacketPacket.Voice[h.netId] = Time.time + 1.5f;
                body.FakeVoice.FakeHears = r.Next(3) == 0 ? (Func<ReferenceHub, VoiceChatChannel, VoiceChatChannel>)((s, c) => VoiceChatChannel.None) : (s, c) => c;
            }
            var rage = h.roleManager.CurrentRole as Scp096Role;
            if (rage != null && r.Next(change) == 0) rage.FakeState.RageState = (Scp096RageState)r.Next(4);
            if (r.Next(change) == 0)
            {
                int what = r.Next(6);
                h.inventory.CurInstance = what < 3 ? Gun(r) : what == 3 ? new MicroHIDItem { } : null;
                var hid = h.inventory.FakeHeld as MicroHIDItem;
                if (hid != null) hid.FakeCycle.Phase = (MicroHidPhase)r.Next(5);
            }
            if (h.inventory.FakeHeld is Firearm && r.Next(60) == 0) SentinalBehaviour.GunshotSource[h.netId] = (Time.time + 1.5f, Bang, r.Next(20, 90));
        }
        foreach (DoorVariant d in ItemPickupHandler.DoorColliders.Values)
        {
            if (r.Next(90) == 0) { d.TargetState = !d.TargetState; ItemPickupHandler.DoorMovetimes[d] = Time.time; }
            ((FakeCheckpointDoor2)d).FakeMoving = Time.time - (ItemPickupHandler.DoorMovetimes.ContainsKey(d) ? ItemPickupHandler.DoorMovetimes[d] : -10) < 1;
        }
    }

    sealed class FakeCheckpointDoor2 : DoorVariant { public override float GetExactState() { return TargetState ? 1 : 0; } public override bool AnticheatPassageApproved() { return TargetState; } }

    static List<ReferenceHub> GuestServer(System.Random r, int players)
    {
        NextNetId = 1;
        Grid.Clear();
        WaypointBase.FakeAll.Clear();
        WaypointBase.FakeAll.Add(new WaypointBase { FakeId = 9, FakeSize = 100000 });
        CedModForget();
        ExPlayer.Forget();
        Physics.Walls.Clear();
        DoorVariant.DoorsByRoom.Clear();
        ItemPickupHandler.DoorColliders.Clear(); ItemPickupHandler.DoorMovetimes.Clear();
        SentinalBehaviour.GunshotSource.Clear(); VoicePacketPacket.Voice.Clear();
        for (int i = 0; i < 40; i++)
        {
            // Walls along the rooms' edges; every third has a door in it.
            float x = r.Next(-3, 4) * 15, z = r.Next(-3, 4) * 15;
            bool along = r.Next(2) == 0;
            var c = new Collider();
            if (i % 3 == 0)
            {
                var door = new FakeCheckpointDoor2();
                door.transform.position = V(x, 1, z);
                ItemPickupHandler.DoorColliders[c] = door;
                RoomIdentifier room = RoomAt(V(x, 1, z));
                if (!DoorVariant.DoorsByRoom.ContainsKey(room)) DoorVariant.DoorsByRoom[room] = new HashSet<DoorVariant>();
                DoorVariant.DoorsByRoom[room].Add(door);
            }
            Physics.Walls.Add(new Physics.Box(V(x - (along ? 7.5f : 0.1f), -3, z - (along ? 0.1f : 7.5f)), V(x + (along ? 7.5f : 0.1f), 5, z + (along ? 0.1f : 7.5f)), c));
        }
        var hubs = new List<ReferenceHub> { NewPlayer(Kind.Host) };
        hubs[0].authManager = new CentralAuth.PlayerAuthenticationManager { FakeHub = hubs[0] };
        for (int i = 0; i < players; i++) hubs.Add(Join(r));
        return hubs;
    }

    static ReferenceHub Join(System.Random r)
    {
        Kind kind = RandomKind(r);
        ReferenceHub h = NewPlayer(kind);
        h.transform.position = RandomPlace(r);
        Dress(r, h, kind);
        return h;
    }

    // ---- both ways --------------------------------------------------------------------------------------------------------

    static void CedModForget()
    {
        FpcServerPositionDistributorPatch.VisiblePlayers.Clear();
        FpcServerPositionDistributorPatch.VisibilityCache.Clear();
        FpcServerPositionDistributorPatch.LastAudioSent.Clear();
        AudioModule.FakeSent.Clear();
        MEC.Timing.FakeWaiting.Clear();
    }

    /// <summary>What CedMod remembers between ticks.</summary>
    sealed class CedState
    {
        public Dictionary<ReferenceHub, Dictionary<ReferenceHub, float>> Orbs;
        public Dictionary<ReferenceHub, Dictionary<ReferenceHub, (float, bool, bool)>> Sight;
        public Dictionary<uint, float> Audio;
        public List<KeyValuePair<double, Action>> Waiting;

        public static CedState Save()
        {
            return new CedState
            {
                Orbs = FpcServerPositionDistributorPatch.VisiblePlayers.ToDictionary(kv => kv.Key, kv => new Dictionary<ReferenceHub, float>(kv.Value)),
                Sight = FpcServerPositionDistributorPatch.VisibilityCache.ToDictionary(kv => kv.Key, kv => new Dictionary<ReferenceHub, (float, bool, bool)>(kv.Value)),
                Audio = new Dictionary<uint, float>(FpcServerPositionDistributorPatch.LastAudioSent),
                Waiting = new List<KeyValuePair<double, Action>>(MEC.Timing.FakeWaiting),
            };
        }

        public void Load()
        {
            CedModForget();
            foreach (var kv in Orbs) FpcServerPositionDistributorPatch.VisiblePlayers[kv.Key] = new Dictionary<ReferenceHub, float>(kv.Value);
            foreach (var kv in Sight) FpcServerPositionDistributorPatch.VisibilityCache[kv.Key] = new Dictionary<ReferenceHub, (float, bool, bool)>(kv.Value);
            foreach (var kv in Audio) FpcServerPositionDistributorPatch.LastAudioSent[kv.Key] = kv.Value;
            MEC.Timing.FakeWaiting.AddRange(Waiting);
        }

        public string Text()
        {
            return "orbs " + string.Join(" ", Orbs.SelectMany(a => a.Value.Select(b => a.Key.netId + ">" + b.Key.netId + "=" + b.Value)).OrderBy(x => x, StringComparer.Ordinal).ToArray()) + "\n" +
                   "sight " + string.Join(" ", Sight.SelectMany(a => a.Value.Select(b => a.Key.netId + ">" + b.Key.netId + "=" + b.Value)).OrderBy(x => x, StringComparer.Ordinal).ToArray()) + "\n" +
                   "audio " + string.Join(" ", Audio.Select(a => a.Key + "=" + a.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray()) + "\nwaiting " + Waiting.Count;
        }
    }

    /// <summary>What went out to each player: the roles and everything else, and each position message taken apart into its players, all without their order.</summary>
    static string TakeSorted(IEnumerable<ReferenceHub> hubs)
    {
        var lines = new List<string>();
        foreach (ReferenceHub h in hubs)
        {
            lines.Add("to " + h.netId);
            var got = new List<string>();
            foreach (string m in h.FakeConnection.Sent)
            {
                if (m.StartsWith("FpcPositionMessage")) got.AddRange(Positions(m));
                else got.Add(m.StartsWith("RoleSyncInfo") ? PlainSpectator(m) : m);
            }
            got.Sort(StringComparer.Ordinal);
            lines.AddRange(got);
            h.FakeConnection.Sent.Clear();
        }
        return string.Join("\n", lines.ToArray());
    }

    /// <summary>The game sends a spectator's role as Overwatch's now and then, by chance (IsDistributionActive): the order of the roles decides whose.</summary>
    static string PlainSpectator(string message)
    {
        int at = message.IndexOf(": ") + 2 + 8 * 3;
        return message.Substring(at, 2) == ((int)RoleTypeId.Overwatch).ToString("X2") ? message.Substring(0, at) + ((int)RoleTypeId.Spectator).ToString("X2") + message.Substring(at + 2) : message;
    }

    /// <summary>The players in a position message: their number (as the game writes it) and each one's bytes.</summary>
    static List<string> Positions(string message)
    {
        byte[] b = message.Substring(message.IndexOf(": ") + 2).Split('-').Where(x => x.Length > 0).Select(x => Convert.ToByte(x, 16)).ToArray();
        int count = b[0] | b[1] << 8, at = 2;
        var all = new List<string> { "positions: " + count };
        for (int i = 0; i < count; i++)
        {
            int start = at;
            // The player's number (255 means that more follows), a byte with the state, then what its bits say: the position, the view.
            while (b[at] == 255) at++;
            at++;
            byte state = b[at++];
            if ((state & 64) != 0) at += b[at] == 0 ? 1 : 7;
            if ((state & 32) != 0) at += 4;
            all.Add("position " + BitConverter.ToString(b, start, at - start));
        }
        if (at != b.Length) all.Add("LEFT OVER " + (b.Length - at));
        return all;
    }

    /// <summary>The same tick without FeatherLab and with it. Null when every player gets the same and everyone remembers the same.</summary>
    static string GuestsBothWays(List<ReferenceHub> hubs)
    {
        Action<NetworkWriter, FpcPositionMessage> featherlab = Writer<FpcPositionMessage>.write;
        SentState before = Save(hubs);
        CedState ced = CedState.Save();
        NetworkConnection.RecordSent = true;
        Writer<FpcPositionMessage>.write = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        FpcServerPositionDistributor.FakeLateUpdate();
        string own = TakeSorted(hubs), ownState = Text(Save(hubs)) + "\n" + CedState.Save().Text();
        Load(before);
        ced.Load();
        Writer<FpcPositionMessage>.write = featherlab;
        FpcServerPositionDistributor.FakeLateUpdate();
        string ours = TakeSorted(hubs), ourState = Text(Save(hubs)) + "\n" + CedState.Save().Text();
        NetworkConnection.RecordSent = false;
        if (own.Contains("LEFT OVER") || ours.Contains("LEFT OVER")) return "a message was not read to its end";
        if (ours != own) return "sent:\n" + Differences(own, ours, hubs);
        return ourState == ownState ? null : "remembered:\n" + FirstDifference(ownState, ourState);
    }

    static string Differences(string own, string ours, List<ReferenceHub> hubs)
    {
        var text = new List<string>();
        string to = null;
        Func<string, Dictionary<string, List<string>>> split = s =>
        {
            var all = new Dictionary<string, List<string>>();
            foreach (string line in s.Split('\n')) { if (line.StartsWith("to ")) all[to = line] = new List<string>(); else all[to].Add(line); }
            return all;
        };
        var a = split(own); var b = split(ours);
        foreach (string who in a.Keys)
        {
            var x = new List<string>(a[who]); var y = new List<string>(b[who]);
            foreach (string l in y.ToList()) if (x.Remove(l)) y.Remove(l);
            if (x.Count + y.Count == 0) continue;
            text.Add("      " + who + ": only without FeatherLab: " + string.Join(" ; ", x.ToArray()) + "   only with it: " + string.Join(" ; ", y.ToArray()));
        }
        foreach (ReferenceHub h in hubs) text.Add("        " + h.netId + " " + h.roleManager.CurrentRole.RoleTypeId + " " + h.roleManager.CurrentRole.GetType().Name + " " + h.transform.position + " " + string.Join(",", h.playerEffectsController.AllEffects.Where(e => e.IsEnabled).Select(e => e.GetType().Name).ToArray()));
        return string.Join("\n", text.ToArray());
    }

    static int PairsNow { get { return (int)GetF(Updates, "_pairs"); } }
    static int LeftNow { get { return (int)GetF(Updates, "_pairsLeft"); } }

    static void GuestsSame(string name, int servers, Action<System.Random, List<ReferenceHub>> more, bool far = false)
    {
        string wrong = null;
        int ticks = 0;
        long pairs = 0, left = 0, sights = 0;
        GogglesSeen = 0;
        for (int seed = 1; seed <= servers && wrong == null; seed++)
        {
            Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); SetF(c, "HideFarPlayers", false); }, false);
            var r = new System.Random(seed);
            List<ReferenceHub> hubs = GuestServer(r, r.Next(3, 40));
            LabApi.Events.LabEventHandler<PlayerValidatedVisibilityEventArgs> listener = ev => { if ((ev.FakeObserver.netId * 7 + ev.FakeTarget.netId) % 11 == 0) ev.IsVisible = !ev.IsVisible; };
            Func<ReferenceHub, ReferenceHub, RoleTypeId, NetworkWriter, RoleTypeId> spoof = (h, to, role, w) => { if ((h.netId + to.netId) % 9 != 0) return role; w.WriteByte(7); return RoleTypeId.Tutorial; };
            if (seed % 4 == 1) PlayerEvents.ValidatedVisibility += listener;
            if (seed % 5 == 1) FpcServerPositionDistributor.RoleSyncEvent += spoof;
            int change = seed % 3 == 0 ? 15 : 60;
            for (int t = 0; t < 70 && wrong == null; t++)
            {
                Frame(1.0 / 60);
                Live(r, hubs, change);
                if (more != null) more(r, hubs);
                if (r.Next(25) == 0 && hubs.Count < 48) hubs.Add(Join(r));
                if (r.Next(25) == 0 && hubs.Count > 4) { ReferenceHub h = hubs[r.Next(1, hubs.Count)]; hubs.Remove(h); ReferenceHub.AllHubs.Remove(h); }
                wrong = GuestsBothWays(hubs);
                if (wrong != null) wrong = "server " + seed + ", tick " + t + ", " + hubs.Count + " players, " + wrong;
                ticks++;
                pairs += PairsNow;
                left += LeftNow;
            }
            sights += FpcServerPositionDistributorPatch.VisibilityCache.Sum(kv => kv.Value.Values.Count(v => v.Item2));
            if (seed % 4 == 1) PlayerEvents.ValidatedVisibility -= listener;
            if (seed % 5 == 1) FpcServerPositionDistributor.RoleSyncEvent -= spoof;
            if (!UpdatesOn || (int)GetF(Updates, "_differences") != 0 || (int)GetF(Updates, "_theirDifferences") != 0) wrong = wrong ?? "FeatherLab turned itself off, or found differences: " + GetF(Updates, "Why");
        }
        Check(wrong == null, wrong ?? name + ": " + servers + " random servers, " + ticks + " ticks: every player gets the same positions and roles as without FeatherLab, and " + name + " remembers the same");
        Check(pairs > 0 && left > 0 && left < pairs * 0.7, "FeatherLab left " + left + " of " + pairs + " pairs to it (" + (100.0 * left / Math.Max(1, pairs)).ToString("0") + "%)" + (sights > 0 ? "; " + sights + " players were behind walls at the end, and " + GogglesSeen + " wore SCP-1344" : ""));
        Check(NetworkWriterPool.Out == 0, "every pooled writer was returned");
        Check(NoWarnings(), "no warning");
    }

    // ---- the tests --------------------------------------------------------------------------------------------------------------

    static void RealHarmony()
    {
        Start(NoCleanup, false);
        Check(UpdatesOn && ObjectsOn, "without other plugins: player and object updates are on");
        Check(!HasOurs(WriteAll) && OwnersOf(BroadcastMethod).SequenceEqual(new[] { "featherlab.objects" }), "nothing is patched for the player updates; the object updates have their prefix");
        Check(NoWarnings(), "no warning");
        Plug.Disable(); Plug = null;
        Check(OwnersOf(BroadcastMethod).Length == 0, "plugin disabled: no patch left");

        var shots = new MethodBase[] { typeof(InventorySystem.Items.Firearms.Modules.HitscanHitregModuleBase).GetMethod("ServerAppendPrescan", All), typeof(MovementTracer).GetMethod("GenerateBounds"), typeof(ShotBacktrackData).GetMethod("ProcessShot") };
        LoopAtStart = BuildLoop;
        Hits = true;
        Start(OnlyHits, false);
        Check((double)GetF(T("ShotQueue"), "Applied") == 0.5 && shots.All(m => OwnersOf(m).SequenceEqual(new[] { "featherlab.hits" })), "hit registration: its patches are in, and late shots wait half a second");
        Check(NoWarnings(), "no warning");
        NewPlayer(Kind.Host); NewPlayer(Kind.Spectator);
        for (int i = 0; i < 6; i++) Place(NewPlayer(i == 0 ? Kind.Scp : Kind.Human), V(i * 3, 0, 0));
        Run(5);
        Check(((System.Collections.ICollection)GetF(T("Hits.Tracks"), "All")).Count == 6 && NoWarnings(), "it remembers the players (" + ((System.Collections.ICollection)GetF(T("Hits.Tracks"), "All")).Count + ")" + string.Join("", Logger.Lines.Where(l => l.Contains("[WARN]")).ToArray()));
        Plug.Disable(); Plug = null;
        Check((double)GetF(T("ShotQueue"), "Applied") == 0 && shots.All(m => OwnersOf(m).Length == 0), "plugin disabled: no patch left");
        Hits = false;
        LoopAtStart = null;
    }

    static void CedModSame()
    {
        Console.WriteLine("== CedMod");
        PatchAll(CedModId, typeof(CedModMain).Assembly);
        Check(OwnersOf(WriteAll).SequenceEqual(new[] { CedModId }), "CedMod's own patch is on the game's position updates");
        Start(c => { NoCleanup(c); }, false);
        Check(UpdatesOn && LoggedCount("fast_player_updates works together with CedMod's wallhack protection.") == 1 && NoWarnings(), "FeatherLab works together with it, and says so once");
        Check(HasOurs(WriteAll) && HasOurs(CedPrefix), "both loops have FeatherLab's list");
        GuestsSame("CedMod", 60, null);
        CedModMain.Singleton.Config.CedMod.DisableFakeSyncing = true;
        GuestsSame("CedMod with DisableFakeSyncing", 15, null);
        CedModMain.Singleton.Config.CedMod.DisableFakeSyncing = false;

        // How much work: the same crowd both ways.
        Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); SetF(c, "HideFarPlayers", false); }, false);
        List<ReferenceHub> crowd = GuestServer(new System.Random(5), 40);
        Action<NetworkWriter, FpcPositionMessage> fast = Writer<FpcPositionMessage>.write, own = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        double slow = 0, quick = 0;
        for (int round = 0; round < 6; round++)
            for (int way = 0; way < 2; way++)
            {
                Writer<FpcPositionMessage>.write = way == 0 ? own : fast;
                long began = Stopwatch.GetTimestamp();
                for (int t = 0; t < 60; t++) { Time.frameCount++; Time.timeAsDouble += 1 / 60.0; FpcServerPositionDistributor.FakeLateUpdate(); }
                double ms = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency / 60;
                if (round == 0) continue;
                if (way == 0) slow += ms / 5; else quick += ms / 5;
            }
        Writer<FpcPositionMessage>.write = fast;
        Console.WriteLine("  note  40 players, one tick: CedMod alone " + slow.ToString("0.000") + " ms, with FeatherLab " + quick.ToString("0.000") + " ms (in this test rig, not on a server)");
        Check(quick < slow, "less work than CedMod alone");
        int made = PlayerValidatedVisibilityEventArgs.Made;
        Time.frameCount++; FpcServerPositionDistributor.FakeLateUpdate();
        int events = PlayerValidatedVisibilityEventArgs.Made - made;
        Check(events >= LeftNow && events <= LeftNow + 1, "event objects only for the pairs left to CedMod (" + LeftNow + " of " + PairsNow + "), and for the check");
        Run(1.2);
        Check(System.Text.RegularExpressions.Regex.IsMatch(Row("Positions"), @"^[0-9.]+ ms per tick for 40 players, together with CedMod's wallhack protection \([0-9,]+ of [0-9,]+ pairs of players are left to it\); all [0-9,]+ checks against the game's own and theirs agree"), Row("Positions"));
        Reload(c => { NoCleanup(c); SetF(c, "FastPlayerUpdates", false); });
        Check(!HasOurs(WriteAll) && !HasOurs(CedPrefix) && OwnersOf(WriteAll).SequenceEqual(new[] { CedModId }), "turned off by a reload: CedMod's code is as it was, its patch stays");
        Reload(NoCleanup);
        Check(UpdatesOn && HasOurs(WriteAll) && HasOurs(CedPrefix), "and on again");
        Plug.Disable(); Plug = null;
        Check(!HasOurs(WriteAll) && !HasOurs(CedPrefix), "plugin disabled: as it was");
        UnpatchAll(CedModId);

#if SL15
        // Far players stay hidden, which they do not when FeatherLab leaves the updates alone.
        PatchAll(CedModId, typeof(CedModMain).Assembly);
        string wrong = null;
        int hidden = 0, compared = 0;
        for (int seed = 1; seed <= 20 && wrong == null; seed++)
        {
            Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); }, false);
            var r = new System.Random(seed);
            List<ReferenceHub> hubs = GuestServer(r, 30);
            for (int t = 0; t < 10 && wrong == null; t++)
            {
                Live(r, hubs, 40);
                Ticks(2); Wait(20); Time.timeAsDouble += 20; Ticks(40);
                foreach (ReferenceHub a in hubs)
                    foreach (ReferenceHub b in hubs)
                    {
                        if (a == b || a.isLocalPlayer || b.isLocalPlayer || !(b.roleManager.CurrentRole is IFpcRole)) continue;
                        RoleTypeId game = FpcServerPositionDistributor.GetVisibleRole(a, b), known = KnownRole(a, b);
                        compared++;
                        if (known == game) continue;
                        float apart = Vector3.Distance(a.transform.position, b.transform.position);
                        if (known == RoleTypeId.Spectator && OnlyBecauseOfDistance(a, b) && apart > 40) hidden++;
                        else wrong = "server " + seed + ": " + a.netId + " knows " + b.netId + ", " + apart + " m away, as " + known + ", the game: " + game;
                    }
            }
            if (!UpdatesOn) wrong = wrong ?? "turned itself off: " + GetF(Updates, "Why");
        }
        Check(wrong == null && hidden > 500, wrong ?? "hide_far_players works with CedMod too: " + hidden + " of " + compared + " pairs hidden, all of them beyond 40 m and for no other reason");
        UnpatchAll(CedModId);
#endif
    }

    /// <summary>A CedMod of some later version, with other rules.</summary>
    public static bool LaterCedMod(ReferenceHub receiver, NetworkWriter writer)
    {
        ushort n = 0;
        foreach (ReferenceHub hub in ReferenceHub.AllHubs)
        {
            if (hub.netId == receiver.netId || !(hub.roleManager.CurrentRole is IFpcRole)) continue;
            n++;
        }
        // Shows everybody, also who is hidden by the game's rules (without a position).
        writer.WriteUShort(n);
        return false;
    }

    public static bool NoLoop(ReferenceHub receiver, NetworkWriter writer) { writer.WriteUShort(0); return false; }

    static int _failAt;
    public static bool FailingCedMod(ReferenceHub receiver, NetworkWriter writer)
    {
        int n = 0;
        foreach (ReferenceHub hub in ReferenceHub.AllHubs) n++;
        if (receiver.netId == _failAt) throw new InvalidOperationException("fake broken CedMod " + n);
        writer.WriteUShort(0);
        return false;
    }

    static void CedModSafety()
    {
        Console.WriteLine("== CedMod: safety");
        Action<NetworkWriter, FpcPositionMessage> own = FpcMessagesReadersWriters.WriteFpcPositionMessage;

        PatchAs(CedModId, WriteAll, typeof(Harness).GetMethod("LaterCedMod"));
        Start(NoCleanup, false);
        List<ReferenceHub> hubs = GuestServer(new System.Random(3), 20);
        Check(UpdatesOn, "a CedMod with other rules than FeatherLab knows: at first together");
        int ticks = 0;
        while (UpdatesOn && ticks < 500) { ticks++; Time.frameCount++; FpcServerPositionDistributor.FakeLateUpdate(); }
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own && !HasOurs(WriteAll) && !HasOurs(typeof(Harness).GetMethod("LaterCedMod")), "its own check finds that after " + ticks + " ticks, and everything is CedMod's again");
        Check(LoggedCount("fast_player_updates is off until the next restart: its own check found results that differ from those of CedMod's wallhack protection. The game's own code does the work, as without FeatherLab.") == 1 && LoggedCount("[WARN]") == 1, "one warning");
        UnpatchAll(CedModId);

        PatchAs(CedModId, WriteAll, typeof(Harness).GetMethod("NoLoop"));
        Start(NoCleanup, false);
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own && !HasOurs(WriteAll) && LoggedCount("fast_player_updates is off until the next restart: another plugin (CedMod) changes FpcServerPositionDistributor.WriteAll, and its loop over the players is not as expected.") == 1,
              "a CedMod without the loop FeatherLab knows: left alone, with a warning");
        UnpatchAll(CedModId);

        PatchAs("some.plugin", WriteAll, typeof(Harness).GetMethod("NoLoop"));
        Start(NoCleanup, false);
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own && !HasOurs(WriteAll) && LoggedCount("another plugin (some.plugin) changes FpcServerPositionDistributor.WriteAll.") == 1, "a plugin FeatherLab does not know: left alone, with a warning");
        UnpatchAll("some.plugin");

        // CedMod fails for one player.
        PatchAs(CedModId, WriteAll, typeof(Harness).GetMethod("FailingCedMod"));
        Start(NoCleanup, false);
        hubs = GuestServer(new System.Random(4), 0);
        for (int i = 0; i < 5; i++) { ReferenceHub h = NewPlayer(Kind.Human); hubs.Add(h); Dress(new System.Random(1), h, Kind.Human); Stand(h, V(i, 0, 0)); }
        _failAt = 4;
        int thrown = 0;
        for (int t = 0; t < 10; t++)
        {
            Time.frameCount++;
            foreach (ReferenceHub h in hubs.Skip(1))
                try { h.FakeConnection.Send(new FpcPositionMessage(h)); }
                catch (Exception e) { if (e.ToString().Contains("fake broken CedMod " + hubs.Count)) thrown++; }
        }
        Check(thrown == 10 && UpdatesOn && LoggedCount("player updates failed") == 0 && NoWarnings(), "CedMod's code fails for one player: the game gets its error as without FeatherLab (" + thrown + " times), and FeatherLab goes on");
        Check(GetF(T("PlayerLoop"), "Only") == null, "nobody's list is left behind");
        UnpatchAll(CedModId);

        // CedMod starts after FeatherLab, and is taken off again.
        Start(NoCleanup, false);
        hubs = GuestServer(new System.Random(6), 12);
        Check(UpdatesOn && !Logged("works together"), "FeatherLab alone");
        PatchAll(CedModId, typeof(CedModMain).Assembly);
        Run(1.1);
        Check(UpdatesOn && LoggedCount("fast_player_updates works together with CedMod's wallhack protection.") == 1 && HasOurs(CedPrefix), "CedMod comes later: together within a second");
        string wrong = null;
        var r = new System.Random(7);
        for (int t = 0; t < 40 && wrong == null; t++) { Frame(1.0 / 60); Live(r, hubs, 30); wrong = GuestsBothWaysNear(hubs); }
        Check(wrong == null, wrong ?? "and right");
        UnpatchAll(CedModId);
        Run(1.1);
        Check(UpdatesOn && !HasOurs(WriteAll) && !HasOurs(CedPrefix) && !Status().Contains("together with"), "CedMod is gone: alone again");
        Check(NoWarnings(), "no warning");
        Run(3);
        Check(LoggedCount("works together") == 1, "said once");
    }

    /// <summary>With far players hidden (15.0) the roles differ on purpose: only the positions are compared.</summary>
    static string GuestsBothWaysNear(List<ReferenceHub> hubs)
    {
#if SL15
        Reload(c => { NoCleanup(c); SetF(c, "HideFarPlayers", false); });
#endif
        return GuestsBothWays(hubs);
    }

#if SL15
    static void CedModVoice()
    {
        Console.WriteLine("== CedMod: voice of far players (15.0)");
        // What CedMod does with voice: a living player whose role the listener was last told is a dead one is not heard.
        LabApi.Events.LabEventHandler<PlayerReceivingVoiceMessageEventArgs> cedmod = ev =>
        {
            RoleTypeId told;
            ReferenceHub speaker = ev.Message.Speaker, listener = ev.Player.ReferenceHub;
            if (speaker.roleManager.PreviouslySentRole.TryGetValue(listener.netId, out told) && told.GetTeam() == Team.Dead && speaker.GetTeam() != Team.Dead && listener.GetTeam() != Team.Dead) ev.IsAllowed = false;
        };
        for (int with = 0; with < 2; with++)
        {
            if (with == 1) PatchAll(CedModId, typeof(CedModMain).Assembly);
            Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); }, false);
            PlayerEvents.ReceivingVoiceMessage += cedmod;
            GuestServer(new System.Random(1), 0);
            ReferenceHub me = NewPlayer(Kind.Human), far = NewPlayer(Kind.Human);
            foreach (ReferenceHub h in new[] { me, far }) Dress(new System.Random(1), h, Kind.Human);
            Stand(me, V(0, 0, 0)); Stand(far, V(70, 0, 0));
            Ticks(3);
            Check(KnownRole(me, far) == RoleTypeId.Spectator, "a player 70 m away is hidden");
            me.FakeConnection.Sent.Clear();
            NetworkConnection.RecordSent = true;
            VoiceTransceiver.FakePassOn(far, VoiceChatChannel.Radio);
            NetworkConnection.RecordSent = false;
            string got = string.Join(", ", me.FakeConnection.Sent.Select(m => m.Substring(0, m.IndexOf('@'))).ToArray());
            if (with == 1) Check(got == "RoleSyncInfo, VoiceMessage" && PlayerEvents.VoiceListeners == 2, "starts to talk on the radio: heard from the first piece of voice on (" + got + ")");
            else Check(got == "" && PlayerEvents.VoiceListeners == 1, "(a plugin with CedMod's rule but not CedMod's name would drop the first piece: FeatherLab listens early only with CedMod)");
            Reload(c => { NoCleanup(c); SetF(c, "HideFarPlayers", false); });
            Check(PlayerEvents.VoiceListeners == 1, "hide_far_players off: FeatherLab does not listen");
            Reload(NoCleanup);
            Check(PlayerEvents.VoiceListeners == 1 + with, "on again");
            Plug.Disable(); Plug = null;
            Check(PlayerEvents.VoiceListeners == 1, "nor when it is disabled");
            PlayerEvents.ReceivingVoiceMessage -= cedmod;
            if (with == 1) UnpatchAll(CedModId);
        }
    }
#endif

    static void Ghosts(System.Random r, List<ReferenceHub> hubs)
    {
        foreach (ReferenceHub h in hubs)
        {
            if (r.Next(40) > 0) continue;
            ExPlayer p = ExPlayer.Get(h), other = ExPlayer.Get(hubs[r.Next(hubs.Count)]);
            var role = (FpcRole)p.Role;
            role.IsInvisible = r.Next(5) == 0;
            if (r.Next(2) == 0) role.IsInvisibleFor.Add(other); else role.IsInvisibleFor.Clear();
            if (r.Next(3) == 0) p.FakeRoles[other] = (RoleTypeId)r.Next(0, 20); else p.FakeRoles.Clear();
        }
    }

    static void ExiledSame()
    {
        Console.WriteLine("== EXILED");
        PatchAll(ExiledId, typeof(ExPlayer).Assembly);
        Check(OwnersOf(WriteAll).SequenceEqual(new[] { ExiledId }), "EXILED's own patches are on the game's position updates");
        Start(NoCleanup, false);
        Check(UpdatesOn && LoggedCount("fast_player_updates works together with EXILED's ghost mode and fake roles.") == 1 && NoWarnings(), "FeatherLab works together with them, and says so once");
        FpcServerPositionDistributor.RoleSyncEvent += Exiled.Events.Handlers.Internal.Round.OnRoleSyncEvent;
        GuestsSame("EXILED", 60, Ghosts);
        FpcServerPositionDistributor.RoleSyncEvent -= Exiled.Events.Handlers.Internal.Round.OnRoleSyncEvent;
        Plug.Disable(); Plug = null;
        Check(OwnersOf(WriteAll).SequenceEqual(new[] { ExiledId }), "plugin disabled: only EXILED's patches are left");
        UnpatchAll(ExiledId);
    }

    static void BothGuests()
    {
        Console.WriteLine("== CedMod and EXILED together");
        PatchAll(ExiledId, typeof(ExPlayer).Assembly);
        PatchAll(CedModId, typeof(CedModMain).Assembly);
        FpcServerPositionDistributor.RoleSyncEvent += Exiled.Events.Handlers.Internal.Round.OnRoleSyncEvent;
        GuestsSame("CedMod and EXILED", 25, Ghosts);
        CedModMain.Singleton.Config.CedMod.DisableFakeSyncing = true;
        GuestsSame("EXILED and CedMod with DisableFakeSyncing", 15, Ghosts);
        CedModMain.Singleton.Config.CedMod.DisableFakeSyncing = false;
        FpcServerPositionDistributor.RoleSyncEvent -= Exiled.Events.Handlers.Internal.Round.OnRoleSyncEvent;
        Plug.Disable(); Plug = null;
        UnpatchAll(CedModId); UnpatchAll(ExiledId);
        Check(OwnersOf(WriteAll).Length == 0 && OwnersOf(CedPrefix).Length == 0, "nothing is left patched");
    }
}
