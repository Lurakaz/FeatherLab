// Scenarios for the parts of FeatherLab that take over a piece of the game's own work: player updates, object updates, idle status
// effects, frozen bodies, and "featherlab set". The game's methods they are compared with are the real ones (graft/Graft.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using CustomPlayerEffects;
using InventorySystem.Items.Usables.Scp244;
using InventorySystem.Items.Usables.Scp244.Hypothermia;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using MapGeneration;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.NetworkMessages;
using PlayerRoles.PlayableScps.HumeShield;
using PlayerRoles.Ragdolls;
using PlayerRoles.Subroutines;
using PlayerRoles.Visibility;
using PlayerRoles.Voice;
using RelativePositioning;
using UnityEngine;
using Utils.Networking;
using VoiceChat;
#if SL15
using Effects.Outlines;
using InventorySystem.Items.Radio;
using PlayerRoles.Voice.LandlinePhones;
using VoiceChat.Playbacks;
#endif

public static partial class Harness
{
    static void UpdatesOnly()
    {
        PlayerUpdatesSame();
        PlayerUpdatesSafety();
#if SL15
        HideFarTest();
#endif
        IdleEffectsTest();
        OwnEffectsTest();
        HypothermiaTest();
        BodyFreezeTest();
        BodyVisualsTest();
        IdleDoorsTest();
        PlayerAnimationTest();
        ServerVisualsTest();
        SceneVisualsTest();
        FrameClockTest();
        WorkerThreadsTest();
        RestingToysTest();
        LiveConfigTest();
        // Last: what it loads stays loaded.
        FrameForgeTest();
        InstalledTwice();
    }

    static void ResetPlayers()
    {
        ReferenceHub.AllHubs.Clear();
        FpcServerPositionDistributor.FakeSent.Clear();
        Writer<FpcPositionMessage>.write = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        Writer<RoleSyncInfo>.write = (w, m) =>
        {
            w.WriteUInt(m.Target.netId); w.WriteUInt(m.Receiver.netId); w.WriteByte((byte)m.Role);
            if (m.Spoofed != null) w.WriteBytes(m.Spoofed, 0, m.Spoofed.Length);
        };
        Writer<SubroutineMessage>.write = (w, m) => { w.WriteUInt((uint)m.Subroutine.FakeIndex); w.WriteByte((byte)(m.IsConfirmation ? 1 : 0)); };
        Writer<EntityStateMessage>.write = (w, m) => { w.WriteUInt(m.netId); w.WriteBytes(m.payload.Array, m.payload.Offset, m.payload.Count); };
        Writer<TimeMessage>.write = (w, m) => { };
        Writer<VoiceChat.Networking.VoiceMessage>.write = (w, m) => { w.WriteUInt(m.Speaker.netId); w.WriteByte((byte)m.Channel); };
        VoiceChat.Networking.VoiceTransceiver.FakeLabApi = (m, hub) =>
        {
            var ev = new PlayerReceivingVoiceMessageEventArgs(hub, ref m);
            PlayerEvents.OnReceivingVoiceMessage(ev);
            return ev.IsAllowed;
        };
        Intercom.FakeSpeaker = null;
        NetworkConnection.RecordSent = false;
        PlayerEvents.FakeUpdatingEffect = null;
        WaypointBase.FakeAll.Clear();
        UnityEngine.Debug.Lines.Clear();
#if SL15
        LandlineCallManager.SyncPhoneUsers.Clear();
        RadioMessages.SyncedRangeLevels.Clear();
        PersonalRadioPlayback.FakeReset();
        InventorySystem.InventoryItemLoader.FakeRadio = new RadioItem
        {
            // Made-up ranges (the game's own are in its item templates); every one is used by some player.
            Ranges = new[] { new RadioRangeMode { MaximumRange = 100, VerticalPenetration = 0 }, new RadioRangeMode { MaximumRange = 200, VerticalPenetration = 0 },
                             new RadioRangeMode { MaximumRange = 700, VerticalPenetration = 0 }, new RadioRangeMode { MaximumRange = 1500, VerticalPenetration = 10 } },
        };
#endif
    }

    struct TimeMessage : NetworkMessage { }

    // ---- a server full of players --------------------------------------------------------------------------------------

    enum Kind { Human, Scp, SpecialScp, Obfuscated, PlainBody, Spectator, Overwatch, Host }

    static uint NextNetId = 1;

    static ReferenceHub NewPlayer(Kind kind)
    {
        var hub = new ReferenceHub { FakePlayerId = (int)NextNetId + 1, FakeNetId = NextNetId++, FakeConnection = new NetworkConnectionToClient((int)NextNetId) };
        hub.FakeLocal = kind == Kind.Host;
        hub.playerEffectsController.FakeEffects = new StatusEffectBase[] { new Invisible { FakeHub = hub }, new Scp1344 { FakeHub = hub } };
        SetRole(hub, kind);
        ReferenceHub.AllHubs.Add(hub);
        return hub;
    }

    static void SetRole(ReferenceHub hub, Kind kind)
    {
        PlayerRoleBase role;
        switch (kind)
        {
            case Kind.Host:
            case Kind.Spectator: role = new FakeBodilessRole { FakeId = RoleTypeId.Spectator, FakeTeam = Team.Dead }; break;
            case Kind.Overwatch: role = new FakeBodilessRole { FakeId = RoleTypeId.Overwatch, FakeTeam = Team.Dead }; break;
            case Kind.PlainBody: role = new FakePlainFpcRole { FakeId = RoleTypeId.Tutorial, FakeTeam = Team.OtherAlive }; break;
            case Kind.Scp: role = new FakeScpRole { FakeId = RoleTypeId.Scp173, FakeTeam = Team.SCPs }; break;
            case Kind.SpecialScp: role = new FakeScpRole { FakeId = RoleTypeId.Scp939, FakeTeam = Team.SCPs, FakeVisibility = new FakeSpecialController() }; break;
            case Kind.Obfuscated:
                role = new FakeObfuscatedRole
                {
                    FakeId = RoleTypeId.Scp3114, FakeTeam = Team.SCPs,
                    FakeSeenAs = r => r.roleManager.CurrentRole.Team == Team.SCPs ? RoleTypeId.Scp3114 : RoleTypeId.Scientist,
                };
                break;
            default: role = new FakeFpcRole { FakeId = RoleTypeId.ClassD, FakeTeam = Team.ClassD }; break;
        }
        GiveRole(hub, kind, role);
    }

    static void GiveRole(ReferenceHub hub, Kind kind, PlayerRoleBase role)
    {
        var body = role as FakeFpcRole;
        if (body != null)
        {
            body.FakeVisibility.FakeSpawn(hub, role);
            ((FpcVisibilityController)body.FakeVisibility).FakeEffects((Invisible)hub.playerEffectsController.AllEffects[0], (Scp1344)hub.playerEffectsController.AllEffects[1]);
            var scp = role as FakeScpRole;
            if (scp != null) scp.FakeSubroutines.AllSubroutines = new SubroutineBase[] { new FakeSubroutine { FakeIndex = 1 }, new FakeSubroutine { FakeIndex = 2 } };
#if SL15
            if (kind == Kind.Human || kind == Kind.Obfuscated)
            {
                var radio = new PersonalRadioPlayback();
                radio.FakeSpawn(hub);
                body.FakeVoice = new FakeRadioModule { FakeRadio = radio };
            }
#endif
        }
        PlayerRoleBase before = hub.roleManager.FakeRole;
        hub.roleManager.FakeRole = role;
        if (before != null) FpcServerPositionDistributor.FakeRoleChanged(hub, before, role);
    }

    static FirstPersonMovementModule Module(ReferenceHub hub)
    {
        var body = hub.roleManager.CurrentRole as IFpcRole;
        return body == null ? null : body.FpcModule;
    }

    static void Place(ReferenceHub hub, Vector3 at)
    {
        hub.transform.position = at;
        FirstPersonMovementModule m = Module(hub);
        if (m == null) return;
        m._cachedPosition = at;
        m.FakeRelative = new RelativePosition((byte)(1 + Math.Abs((int)(at.x / 64)) % 200), (short)(at.x * 16), (short)(at.y * 16), (short)(at.z * 16), false);
    }

    static Kind RandomKind(System.Random r)
    {
        int k = r.Next(100);
        return k < 58 ? Kind.Human : k < 70 ? Kind.Scp : k < 76 ? Kind.SpecialScp : k < 81 ? Kind.Obfuscated : k < 85 ? Kind.PlainBody : k < 96 ? Kind.Spectator : Kind.Overwatch;
    }

    static Vector3 RandomPlace(System.Random r)
    {
        // Rooms and corridors in one zone, sometimes the zone above, sometimes the far end.
        float spread = r.Next(4) == 0 ? 400 : 90;
        return V((float)(r.NextDouble() - 0.5) * spread, (r.Next(5) == 0 ? 200 : 0) + (float)(r.NextDouble() - 0.5) * (r.Next(3) == 0 ? 90 : 4), (float)(r.NextDouble() - 0.5) * spread);
    }

    static void Mutate(System.Random r, List<ReferenceHub> hubs, int change)
    {
        foreach (ReferenceHub h in hubs)
        {
            FirstPersonMovementModule m = Module(h);
            if (m != null && r.Next(3) > 0)
            {
                if (r.Next(200) == 0) Place(h, RandomPlace(r));
                else if (r.Next(2) == 0)
                {
                    Vector3 p = m._cachedPosition;
                    Place(h, V(p.x + (float)(r.NextDouble() - 0.5) * 0.4f, p.y, p.z + (float)(r.NextDouble() - 0.5) * 0.4f));
                    // The transform and the position the module keeps can differ for a moment.
                    if (r.Next(20) == 0) h.transform.position = V(p.x + 3, p.y, p.z);
                }
                if (r.Next(2) == 0) { m.FakeLook.FakeH = (float)r.NextDouble() * 360; m.FakeLook.FakeV = (float)r.NextDouble() * 180; }
                if (r.Next(30) == 0) m.FakeGrounded = !m.FakeGrounded;
                if (r.Next(30) == 0) m.FakeState = (PlayerMovementState)r.Next(4);
            }
            if (r.Next(change) == 0) h.FakeZone = r.Next(3) == 0 ? FacilityZone.Surface : FacilityZone.HeavyContainment;
            if (r.Next(change) == 0) h.serverRoles.Permissions = r.Next(6) == 0 ? (ulong)PlayerPermissions.GameplayData | 1 : r.Next(3) == 0 ? 1UL : 0UL;
            if (r.Next(change) == 0) h.playerEffectsController.AllEffects[0].ForceIntensity((byte)(r.Next(6) == 0 ? 1 : 0));
            if (r.Next(change) == 0) h.playerEffectsController.AllEffects[1].ForceIntensity((byte)(r.Next(10) == 0 ? 1 : 0));
            if (r.Next(change * 2) == 0 && !h.isLocalPlayer) { Vector3 at = h.transform.position; SetRole(h, RandomKind(r)); Place(h, at); }
            var body = h.roleManager.CurrentRole as FakeFpcRole;
            if (body != null && r.Next(change) == 0)
            {
                body.FakeVoice.FakeSending = r.Next(2) == 0;
                body.FakeVoice.FakeChannel = r.Next(3) == 0 ? VoiceChatChannel.Radio : VoiceChatChannel.Proximity;
            }
            var special = body == null ? null : body.FakeVisibility as FakeSpecialController;
            if (special != null && r.Next(change) == 0)
            {
                int odd = r.Next(4);
                special.FakeSees = t => (t.netId & 3) != odd;
                special.FakeFlags = t => (t.netId & 7) == odd ? InvisibilityFlags.Scp268 : InvisibilityFlags.None;
            }
#if SL15
            FirstPersonMovementModule mm = Module(h);
            if (mm != null && r.Next(change) == 0)
            {
                mm.FakeModel.FakeOutline.FakeOutlines.Clear();
                if (r.Next(5) == 0) { int odd = r.Next(3); mm.FakeModel.FakeOutline.FakeOutlines.Add(new OutlineEffect { FakeVisible = t => (t.netId % 3) == odd }); }
            }
            if (r.Next(change) == 0) { if (r.Next(12) == 0) LandlineCallManager.SyncPhoneUsers[h] = 1; else LandlineCallManager.SyncPhoneUsers.Remove(h); }
            if (r.Next(change) == 0)
            {
                if (r.Next(3) == 0) RadioMessages.SyncedRangeLevels.Remove(h.netId);
                else RadioMessages.SyncedRangeLevels[h.netId] = new RadioStatusMessage { Range = (RadioMessages.RadioRangeLevel)(r.Next(5) - 1) };
            }
#endif
        }
        if (r.Next(change) == 0) Intercom.FakeSpeaker = r.Next(2) == 0 ? null : hubs[r.Next(hubs.Count)];
    }

    // ---- both ways, side by side ------------------------------------------------------------------------------------------

    sealed class SentState
    {
        public Dictionary<uint, Dictionary<uint, FpcSyncData>> Positions;
        public Dictionary<ReferenceHub, Dictionary<uint, RoleTypeId>> Roles;
    }

    static SentState Save(IEnumerable<ReferenceHub> hubs)
    {
        return new SentState
        {
            Positions = FpcServerPositionDistributor.FakeSent.ToDictionary(kv => kv.Key, kv => new Dictionary<uint, FpcSyncData>(kv.Value)),
            Roles = hubs.ToDictionary(h => h, h => new Dictionary<uint, RoleTypeId>(h.roleManager.PreviouslySentRole)),
        };
    }

    static void Load(SentState s)
    {
        FpcServerPositionDistributor.FakeSent.Clear();
        foreach (var kv in s.Positions) FpcServerPositionDistributor.FakeSent[kv.Key] = new Dictionary<uint, FpcSyncData>(kv.Value);
        foreach (var kv in s.Roles)
        {
            kv.Key.roleManager.PreviouslySentRole.Clear();
            foreach (var r in kv.Value) kv.Key.roleManager.PreviouslySentRole[r.Key] = r.Value;
        }
    }

    static string Text(SentState s)
    {
        return string.Join("\n", s.Positions.OrderBy(kv => kv.Key).Select(kv => kv.Key + ": " + string.Join(" ; ", kv.Value.OrderBy(x => x.Key).Select(x => x.Key + "=" + x.Value.FakeText).ToArray())).ToArray()) + "\n" +
               string.Join("\n", s.Roles.OrderBy(kv => kv.Key.netId).Select(kv => kv.Key.netId + ": " + string.Join(" ", kv.Value.OrderBy(x => x.Key).Select(x => x.Key + "=" + x.Value).ToArray())).ToArray());
    }

    static string TakeSent(IEnumerable<ReferenceHub> hubs)
    {
        var lines = new List<string>();
        foreach (ReferenceHub h in hubs)
        {
            lines.Add("to " + h.netId);
            lines.AddRange(h.FakeConnection.Sent);
            h.FakeConnection.Sent.Clear();
        }
        return string.Join("\n", lines.ToArray());
    }

    static object Updates { get { return T("PlayerUpdates"); } }
    static bool UpdatesOn { get { return (bool)GetF(Updates, "On"); } }

    /// <summary>The game's way first, then, from the same state, FeatherLab's. Null when every byte and the remembered state agree.</summary>
    static string BothWays(List<ReferenceHub> hubs, int seed, out int bytes)
    {
        Action<NetworkWriter, FpcPositionMessage> featherlab = Writer<FpcPositionMessage>.write;
        SentState before = Save(hubs);
        NetworkConnection.RecordSent = true;
        UnityEngine.Random.FakeSeed(seed);
        Writer<FpcPositionMessage>.write = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        FpcServerPositionDistributor.FakeLateUpdate();
        string game = TakeSent(hubs), gameState = Text(Save(hubs));
        Load(before);
        UnityEngine.Random.FakeSeed(seed);
        Writer<FpcPositionMessage>.write = featherlab;
        FpcServerPositionDistributor.FakeLateUpdate();
        string ours = TakeSent(hubs), ourState = Text(Save(hubs));
        NetworkConnection.RecordSent = false;
        bytes = game.Length;
        if (ours != game) return "sent:\n" + FirstDifference(game, ours);
        return ourState == gameState ? null : "remembered:\n" + FirstDifference(gameState, ourState);
    }

    static string FirstDifference(string a, string b)
    {
        string[] x = a.Split('\n'), y = b.Split('\n');
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            string p = i < x.Length ? x[i] : "<nothing>", q = i < y.Length ? y[i] : "<nothing>";
            if (p != q) return "      the game: " + p + "\n      FeatherLab:   " + q;
        }
        return "?";
    }

    static readonly List<string> FeatherlabListener = new List<string>();

    static void PlayerUpdatesSame()
    {
        Console.WriteLine("== player updates: compared with the game's own code, byte for byte");
        int ticks = 0, servers = 0, roles = 0;
        long size = 0;
        string wrong = null;
        for (int seed = 1; seed <= 60 && wrong == null; seed++)
        {
            Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); SetF(c, "HideFarPlayers", false); }, false);
            if (seed == 1) Check(UpdatesOn && Writer<FpcPositionMessage>.write.Method.DeclaringType == (Type)Updates, "on by default: the game's code is as expected and FeatherLab writes the position messages (" + GetF(Updates, "Why") + ")");
            var r = new System.Random(seed);
            NextNetId = 1;
            var hubs = new List<ReferenceHub> { NewPlayer(Kind.Host) };
            int n = seed % 7 == 0 ? 2 : r.Next(3, 45);
            for (int i = 0; i < n; i++) { ReferenceHub h = NewPlayer(RandomKind(r)); hubs.Add(h); Place(h, RandomPlace(r)); }
            hubs[hubs.Count - 1].FakeMode = CentralAuth.ClientInstanceMode.Unverified;
            // Some servers have a plugin that listens to the visibility event, some one that changes the roles sent.
            LabApi.Events.LabEventHandler<PlayerValidatedVisibilityEventArgs> listener = ev => { if ((ev.FakeObserver.netId * 7 + ev.FakeTarget.netId) % 11 == 0) ev.IsVisible = !ev.IsVisible; };
            Func<ReferenceHub, ReferenceHub, RoleTypeId, NetworkWriter, RoleTypeId> spoof = (h, to, role, w) => { if ((h.netId + to.netId) % 9 != 0) return role; w.WriteByte(7); return RoleTypeId.Tutorial; };
            if (seed % 4 == 1) PlayerEvents.ValidatedVisibility += listener;
            if (seed % 5 == 1) FpcServerPositionDistributor.RoleSyncEvent += spoof;
            int change = seed % 3 == 0 ? 15 : 60;
            for (int t = 0; t < 60 && wrong == null; t++)
            {
                Frame(1.0 / 60);
                Mutate(r, hubs, change);
                if (r.Next(25) == 0 && hubs.Count < 50) { ReferenceHub h = NewPlayer(RandomKind(r)); hubs.Add(h); Place(h, RandomPlace(r)); }
                if (r.Next(25) == 0 && hubs.Count > 4) { ReferenceHub h = hubs[r.Next(1, hubs.Count)]; hubs.Remove(h); ReferenceHub.AllHubs.Remove(h); }
                int bytes;
                wrong = BothWays(hubs, seed * 1000 + t, out bytes);
                if (wrong != null) wrong = "server " + seed + ", tick " + t + ", " + hubs.Count + " players, " + wrong;
                size += bytes;
                ticks++;
            }
            if (seed % 4 == 1) PlayerEvents.ValidatedVisibility -= listener;
            if (seed % 5 == 1) FpcServerPositionDistributor.RoleSyncEvent -= spoof;
            roles += hubs.Sum(h => h.roleManager.PreviouslySentRole.Values.Count(x => x == RoleTypeId.Spectator));
            if (!UpdatesOn || (int)GetF(Updates, "_differences") != 0) wrong = wrong ?? "FeatherLab turned itself off: " + GetF(Updates, "Why");
            servers++;
        }
        Check(wrong == null, wrong ?? servers + " random servers, " + ticks + " ticks, " + (size / 1000000) + " MB of messages as text: every message, its order and what is remembered are the same");
        Check(roles > 1000, "the tested servers had many players hidden from each other (" + roles + ")");
        Check(NetworkWriterPool.Out == 0, "every pooled writer was returned");
        Check((long)GetF(Updates, "Checked") > 10 && Status().Contains("results compared with the game's, 0 differences"), "its own check ran too: " + Line(Status(), "Player updates"));

        // How much work: the same crowd both ways, without recording.
        Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); SetF(c, "HideFarPlayers", false); }, false);
        var rnd = new System.Random(5);
        NextNetId = 1;
        var crowd = new List<ReferenceHub> { NewPlayer(Kind.Host) };
        for (int i = 0; i < 40; i++) { ReferenceHub h = NewPlayer(i < 34 ? Kind.Human : Kind.Scp); crowd.Add(h); Place(h, RandomPlace(rnd)); }
        Action<NetworkWriter, FpcPositionMessage> fast = Writer<FpcPositionMessage>.write, own = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        double slow = 0, quick = 0;
        for (int round = 0; round < 6; round++)
            for (int way = 0; way < 2; way++)
            {
                Writer<FpcPositionMessage>.write = way == 0 ? own : fast;
                long began = Stopwatch.GetTimestamp();
                for (int t = 0; t < 60; t++) { Time.frameCount++; FpcServerPositionDistributor.FakeLateUpdate(); }
                double ms = (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency / 60;
                if (round == 0) continue;
                if (way == 0) slow += ms / 5; else quick += ms / 5;
            }
        Writer<FpcPositionMessage>.write = fast;
        Console.WriteLine("  note  40 players, one tick: the game's way " + slow.ToString("0.000") + " ms, FeatherLab's " + quick.ToString("0.000") + " ms (in this test rig, not on a server)");
        Check(quick < slow, "less work than the game's way");
        int made = PlayerValidatedVisibilityEventArgs.Made;
        Time.frameCount++;
        FpcServerPositionDistributor.FakeLateUpdate();
        Check(PlayerValidatedVisibilityEventArgs.Made == made, "no event objects while no plugin listens");
        LabApi.Events.LabEventHandler<PlayerValidatedVisibilityEventArgs> any = ev => { };
        PlayerEvents.ValidatedVisibility += any;
        Time.frameCount++;
        FpcServerPositionDistributor.FakeLateUpdate();
        Check(PlayerValidatedVisibilityEventArgs.Made == made + 40 * 39, "one for every pair while one does (" + (PlayerValidatedVisibilityEventArgs.Made - made) + ")");
        PlayerEvents.ValidatedVisibility -= any;
        Time.frameCount++;
        FpcServerPositionDistributor.FakeLateUpdate();
        Check(PlayerValidatedVisibilityEventArgs.Made == made + 40 * 39, "none again after it left");
    }

    static void PlayerUpdatesSafety()
    {
        Console.WriteLine("== player updates: safety");
        Start(NoCleanup, false);
        Check(Transparent, "transparent: players get the same as without FeatherLab");
        NextNetId = 1;
        var hubs = new List<ReferenceHub>();
        for (int i = 0; i < 8; i++) { ReferenceHub h = NewPlayer(i < 6 ? Kind.Human : Kind.Scp); hubs.Add(h); Place(h, V(i * 12, 0, 0)); }
        Action<NetworkWriter, FpcPositionMessage> own = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        Check(Writer<FpcPositionMessage>.write != own, "in the writer's place");
        Reload(c => SetF(c, "FastPlayerUpdates", false));
        Check(Writer<FpcPositionMessage>.write == own && !UpdatesOn && Status().Contains("Player updates: the game's own (fast_player_updates is off)."), "turned off by a reload: the game's own writer is back");
        Reload(c => { });
        Check(Writer<FpcPositionMessage>.write != own && UpdatesOn, "and on again");
        Plug.Disable(); Plug = null;
        Check(Writer<FpcPositionMessage>.write == own, "plugin disabled: the game's own writer is back");

        // A wrong answer: FeatherLab's idea of the distances is broken on purpose, so its own check must find it.
        Start(NoCleanup, false);
        hubs.Clear(); NextNetId = 1;
        for (int i = 0; i < 8; i++) { ReferenceHub h = NewPlayer(Kind.Human); hubs.Add(h); Place(h, V(i * 12, 0, 0)); }
        SetF(Updates, "_normalRange", (Func<FpcVisibilityController, int>)(c => 90000));
        int ticks = 0;
        while (UpdatesOn && ticks < 500) { ticks++; Time.frameCount++; FpcServerPositionDistributor.FakeLateUpdate(); }
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own, "a result that differs from the game's: found by its own check and turned off for good (after " + ticks + " ticks)");
        Check(LoggedCount("fast_player_updates is off until the next restart: its own check found results that differ from the game's (visibility)") == 1, "one warning");
        Reload(c => { });
        Check(!UpdatesOn && Status().Contains("Player updates: the game's own (its own check found"), "a reload does not turn it on again; status says why");

        // An exception in the middle of a message: the game writes that message, in full.
        Start(NoCleanup, false);
        hubs.Clear(); NextNetId = 1;
        for (int i = 0; i < 6; i++) { ReferenceHub h = NewPlayer(Kind.Human); hubs.Add(h); Place(h, V(i * 3, 0, 0)); }
        for (int t = 0; t < 5; t++) { Time.frameCount++; FpcServerPositionDistributor.FakeLateUpdate(); }
        var broken = new FakeSpecialController { FakeSees = t => { throw new InvalidOperationException("fake broken controller"); } };
        var good = (FpcVisibilityController)((FakeFpcRole)hubs[2].roleManager.FakeRole).FakeVisibility;
        broken.FakeSpawn(hubs[2], hubs[2].roleManager.FakeRole);
        broken.FakeEffects((Invisible)hubs[2].playerEffectsController.AllEffects[0], (Scp1344)hubs[2].playerEffectsController.AllEffects[1]);
        int asked = 0;
        broken.FakeSees = t => { if (asked++ == 2) throw new InvalidOperationException("fake broken controller"); return true; };
        ((FakeFpcRole)hubs[2].roleManager.FakeRole).FakeVisibility = broken;
        foreach (ReferenceHub h in hubs) h.FakeConnection.Sent.Clear();
        NetworkConnection.RecordSent = true;
        Time.frameCount++;
        FpcServerPositionDistributor.FakeLateUpdate();
        NetworkConnection.RecordSent = false;
        string positions = hubs[2].FakeConnection.Sent.Last(m => m.StartsWith("FpcPositionMessage"));
        Check(positions.Contains(": 05-00-"), "it fails in the middle of a player's message: the game writes all 5 players for that player instead (" + positions.Length + " characters)");
        Check(positions.Split('-').Length >= 5 * (1 + 1 + 7 + 4), "with every position in full, since it cannot know what FeatherLab had only noted as sent");
        Check(UpdatesOn && LoggedCount("player updates failed") == 1, "one failure is reported and does not turn it off");
        asked = 0; Time.frameCount++; FpcServerPositionDistributor.FakeLateUpdate();
        asked = 0; Time.frameCount++; FpcServerPositionDistributor.FakeLateUpdate();
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own && LoggedCount("fast_player_updates is off until the next restart: it failed (InvalidOperationException") == 1, "three do");
        ((FakeFpcRole)hubs[2].roleManager.FakeRole).FakeVisibility = good;

        // Something else already writes the messages.
        if (Plug != null) { Plug.Disable(); Plug = null; }
        ResetWorld(); ResetFeatherLabStatics();
        Action<NetworkWriter, FpcPositionMessage> other = (w, m) => { };
        Writer<FpcPositionMessage>.write = other;
        SetFile(NewConfig());
        Plug = (LabApi.Loader.Features.Plugins.Plugin)Activator.CreateInstance(T("FeatherLabPlugin"));
        Plug.LoadConfigs(); Plug.Enable();
        Check(Writer<FpcPositionMessage>.write == other && !UpdatesOn && Logged("fast_player_updates is off until the next restart: something else already writes the position messages"), "another plugin already writes them: left alone, with a warning");

        // The game sets its writer later than the plugin starts.
        Plug.Disable(); Plug = null;
        ResetWorld(); ResetFeatherLabStatics();
        Writer<FpcPositionMessage>.write = null;
        GameObject.AllBehaviours.Clear();
        SetFile(NewConfig());
        Plug = (LabApi.Loader.Features.Plugins.Plugin)Activator.CreateInstance(T("FeatherLabPlugin"));
        Plug.LoadConfigs(); Plug.Enable();
        Driver = GameObject.AllBehaviours.First(c => c.GetType().FullName == "FeatherLab.Driver");
        Run(2);
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == null, "the game has not set its writer yet: waits");
        Writer<FpcPositionMessage>.write = own;
        Run(1.1);
        Check(UpdatesOn && Writer<FpcPositionMessage>.write != own, "and takes its place once it is there");
        for (int i = 0; i < 3; i++) Place(NewPlayer(Kind.Human), V(i, 0, 0));
        for (int t = 0; t < 130; t++) { FpcServerPositionDistributor.FakeLateUpdate(); Frame(1.0 / 60); }
        Check(System.Text.RegularExpressions.Regex.IsMatch(Status(), @"Player updates: FeatherLab's, [0-9.]+ ms per tick for 2 players; "), Line(Status(), "Player updates"));
    }

#if SL15
    // ---- hide_far_players ----------------------------------------------------------------------------------------------------

    static void GiveRadio(ReferenceHub hub, bool usable)
    {
        ((FakeRadioModule)((FakeFpcRole)hub.roleManager.FakeRole).FakeVoice).FakeRadio.FakeCarried = usable ? new RadioItem { FakeUsable = true } : null;
    }

    static RoleTypeId KnownRole(ReferenceHub receiver, ReferenceHub target) { return target.roleManager.PreviouslySentRole[receiver.netId]; }

    static void Ticks(int n) { for (int i = 0; i < n; i++) { Time.frameCount++; Now += Freq / 60; FpcServerPositionDistributor.FakeLateUpdate(); } }
    static void Wait(double seconds) { Now += (long)(seconds * Freq); }

    static void HideFarTest()
    {
        FarDistanceTest();
        FarShotsTest();
        Console.WriteLine("== far players hidden (15.0), far_player_distance 50 (14.2's distance)");
        Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); SetF(c, "HideFarPlayersFromRadioUsers", false); SetF(c, "FarPlayerDistance", 50); }, false);
        NextNetId = 1;
        // Me, someone near, one 45 m away (hidden by the visibility rules, but within the game's 50 m), one 70 m away, one 150 m away.
        ReferenceHub me = NewPlayer(Kind.Human), near = NewPlayer(Kind.Human), mid = NewPlayer(Kind.Human), far = NewPlayer(Kind.Human), further = NewPlayer(Kind.Human);
        ReferenceHub scp = NewPlayer(Kind.Scp), dead = NewPlayer(Kind.Spectator);
        Place(me, V(0, 0, 0)); Place(near, V(5, 0, 0)); Place(mid, V(45, 0, 0)); Place(far, V(70, 0, 0)); Place(further, V(150, 0, 0)); Place(scp, V(0, 0, 60)); Place(dead, V(0, 0, 0));
        Check(FpcServerPositionDistributor.GetVisibleRole(me, far) == RoleTypeId.ClassD && FpcServerPositionDistributor.GetVisibleRole(me, further) == RoleTypeId.ClassD, "15.0 itself: humans 70 m and 150 m away stay on a player's game although nobody has a radio");
        Ticks(1);
        Check(KnownRole(me, near) == RoleTypeId.ClassD && KnownRole(me, mid) == RoleTypeId.ClassD, "near players and those within 50 m: as the game");
        Check(KnownRole(me, far) == RoleTypeId.Spectator && KnownRole(me, further) == RoleTypeId.Spectator, "without a radio: the two far ones are sent as spectators at once when nothing was known before");
        Check(KnownRole(scp, further) == FpcServerPositionDistributor.GetVisibleRole(scp, further) && KnownRole(dead, further) == RoleTypeId.ClassD, "SCPs and spectators: as the game");
        Check(KnownRole(me, scp) == RoleTypeId.Scp173, "a far SCP is always sent, as the game does");
        Check(Status().Contains("far players hidden from players without a working radio: "), Line(Status(), "Player updates"));
        Place(far, V(48, 0, 0)); Ticks(1);
        Check(KnownRole(me, far) == RoleTypeId.ClassD, "comes within 50 m: sent at once");
        Place(far, V(70, 0, 0)); Ticks(1);
        Check(KnownRole(me, far) == RoleTypeId.Spectator, "goes away again: hidden");
        ((FakeFpcRole)far.roleManager.FakeRole).FakeVoice.FakeSending = true; ((FakeFpcRole)far.roleManager.FakeRole).FakeVoice.FakeChannel = VoiceChatChannel.Radio;
        Ticks(1);
        Check(KnownRole(me, far) == RoleTypeId.ClassD, "talks on the radio: sent at once");
        ((FakeFpcRole)far.roleManager.FakeRole).FakeVoice.FakeSending = false;
        Ticks(60);
        Wait(18);
        Ticks(1);
        Check(KnownRole(me, far) == RoleTypeId.ClassD && KnownRole(me, further) == RoleTypeId.Spectator, "stops talking: stays for 20 s (the next sentence often follows)");
        Wait(2);
        Ticks(1);
        Check(KnownRole(me, far) == RoleTypeId.Spectator, "then hidden again");
        LandlineCallManager.SyncPhoneUsers[me] = 1; LandlineCallManager.SyncPhoneUsers[far] = 1;
        Ticks(1);
        Check(KnownRole(me, far) == RoleTypeId.ClassD, "on the phone with me: sent");
        LandlineCallManager.SyncPhoneUsers.Clear();
        me.serverRoles.Permissions = (ulong)PlayerPermissions.GameplayData;
        Ticks(2);
        Check(KnownRole(me, far) == RoleTypeId.ClassD && KnownRole(me, further) == RoleTypeId.ClassD, "admins with the GameplayData permission get everyone, as the game does");
        me.serverRoles.Permissions = 0;
        Ticks(3);
        Check(KnownRole(me, far) == RoleTypeId.Spectator && KnownRole(me, further) == RoleTypeId.Spectator, "and not without it");
        GiveRadio(me, true);
        Ticks(3);
        Check(KnownRole(me, far) == RoleTypeId.ClassD && KnownRole(me, further) == RoleTypeId.ClassD, "with a working radio: everyone in range, as the game does");
        GiveRadio(me, false);
        Ticks(3);
        Check(KnownRole(me, far) == RoleTypeId.Spectator, "radio gone: hidden again");
        ((FakeRadioModule)((FakeFpcRole)me.roleManager.FakeRole).FakeVoice).FakeRadio.FakeCarried = new RadioItem { FakeUsable = false };
        Ticks(3);
        Check(KnownRole(me, far) == RoleTypeId.Spectator, "a radio that is off or empty does not count");

        // The first piece of a hidden player's voice: the player comes back before it, on every listener's game that needs it.
        me.serverRoles.Permissions = 0;
        Ticks(30);
        Check(KnownRole(me, far) == RoleTypeId.Spectator, "hidden and silent");
        var everyone = ReferenceHub.AllHubs.ToList();
        foreach (ReferenceHub h in everyone) h.FakeConnection.Sent.Clear();
        NetworkConnection.RecordSent = true;
        VoiceChat.Networking.VoiceTransceiver.FakePassOn(far, VoiceChatChannel.Radio);
        VoiceChat.Networking.VoiceTransceiver.FakePassOn(far, VoiceChatChannel.Radio);
        NetworkConnection.RecordSent = false;
        string[] got = me.FakeConnection.Sent.Select(m => m.Substring(0, m.IndexOf('@'))).ToArray();
        Check(got.SequenceEqual(new[] { "RoleSyncInfo", "VoiceMessage", "VoiceMessage" }) && KnownRole(me, far) == RoleTypeId.ClassD, "a hidden player starts to talk: their role goes out right before the first piece of voice, once (" + string.Join(", ", got) + ")");
        Check(near.FakeConnection.Sent.Count == 3 && mid.FakeConnection.Sent.Count == 2 && dead.FakeConnection.Sent.Count == 0, "others who had them hidden too; those who did not only get the voice");
        ((FakeFpcRole)far.roleManager.FakeRole).FakeVoice.FakeSending = false;
        Ticks(5);
        Check(KnownRole(me, far) == RoleTypeId.ClassD, "one single piece of voice is enough to keep them for a while");
        Check(VoiceChat.Networking.VoiceTransceiver.FakeListeners == 1, "listens to the game's voice event");
        Reload(c => { NoCleanup(c); SetF(c, "HideFarPlayers", false); });
        Check(VoiceChat.Networking.VoiceTransceiver.FakeListeners == 0, "not while hide_far_players is off");
        Reload(NoCleanup);
        Check(VoiceChat.Networking.VoiceTransceiver.FakeListeners == 1, "on again");
        Plug.Disable(); Plug = null;
        Check(VoiceChat.Networking.VoiceTransceiver.FakeListeners == 0, "nor after the plugin is disabled");

        // At most one player hidden and one shown per tick, so that no player's game gets a burst.
        Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); SetF(c, "HideFarPlayersFromRadioUsers", false); }, false);
        NextNetId = 1;
        me = NewPlayer(Kind.Human); Place(me, V(0, 0, 0)); GiveRadio(me, true);
        var others = new List<ReferenceHub>();
        for (int i = 0; i < 20; i++) { ReferenceHub h = NewPlayer(Kind.Human); GiveRadio(h, true); Place(h, V(80 + i, 0, 0)); others.Add(h); }
        Ticks(1);
        Check(others.All(o => KnownRole(me, o) == RoleTypeId.ClassD), "20 far players, a radio: all sent");
        GiveRadio(me, false);
        var hiddenAfter = new List<int>();
        for (int t = 0; t < 21; t++) { Ticks(1); hiddenAfter.Add(others.Count(o => KnownRole(me, o) == RoleTypeId.Spectator)); }
        Check(hiddenAfter.Take(20).SequenceEqual(Enumerable.Range(1, 20)) && hiddenAfter[20] == 20, "the radio is gone: hidden one per tick (" + string.Join(",", hiddenAfter.Take(5).Select(x => x.ToString()).ToArray()) + "...)");
        GiveRadio(me, true);
        hiddenAfter.Clear();
        for (int t = 0; t < 21; t++) { Ticks(1); hiddenAfter.Add(others.Count(o => KnownRole(me, o) == RoleTypeId.Spectator)); }
        Check(hiddenAfter.Take(20).SequenceEqual(Enumerable.Range(0, 20).Select(x => 19 - x)) && hiddenAfter[20] == 0, "it is back: shown one per tick");
        Reload(c => { NoCleanup(c); SetF(c, "HideFarPlayersFromRadioUsers", true); });
        Ticks(25);
        Check(others.All(o => KnownRole(me, o) == RoleTypeId.Spectator) && Status().Contains("; far players hidden: "), "hide_far_players_from_radio_users (the default): hidden from players with a radio too");
        Reload(c => { NoCleanup(c); SetF(c, "HideFarPlayers", false); });
        Ticks(1);
        Check(others.All(o => KnownRole(me, o) == RoleTypeId.ClassD), "hide_far_players off: as the game, at once");

        // Against a model of the rule on random servers.
        string wrong = null;
        int compared = 0, hidden = 0, closer = 0, between = 0, armed = 0;
        for (int seed = 1; seed <= 30 && wrong == null; seed++)
        {
            bool all = seed % 2 == 0;
            int limit = seed % 3 == 0 ? 50 : seed % 3 == 1 ? 40 : 36;
            Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); SetF(c, "HideFarPlayersFromRadioUsers", all); SetF(c, "FarPlayerDistance", limit); }, false);
            var r = new System.Random(seed);
            NextNetId = 1;
            var hubs = new List<ReferenceHub> { NewPlayer(Kind.Host) };
            for (int i = 0; i < 25; i++) { ReferenceHub h = NewPlayer(RandomKind(r)); hubs.Add(h); Place(h, RandomPlace(r)); }
            foreach (ReferenceHub h in hubs) if (h.roleManager.FakeRole is FakeFpcRole && ((FakeFpcRole)h.roleManager.FakeRole).FakeVoice is FakeRadioModule) GiveRadio(h, r.Next(2) == 0);
            foreach (ReferenceHub h in hubs) if (r.Next(3) == 0) h.inventory.CurInstance = FakeGun(r.Next(10, 90));
            for (int t = 0; t < 12 && wrong == null; t++)
            {
                Mutate(r, hubs, 40);
                ReferenceHub changes = hubs[r.Next(hubs.Count)];
                changes.inventory.CurInstance = r.Next(2) == 0 ? FakeGun(r.Next(10, 90)) : null;
                // Long enough for the one-per-tick limit, and for whoever talked before, to have caught up.
                Ticks(2);
                Wait(20);
                Ticks(30);
                foreach (ReferenceHub a in hubs)
                    foreach (ReferenceHub b in hubs)
                    {
                        if (a == b || a.isLocalPlayer || b.isLocalPlayer || !(b.roleManager.CurrentRole is IFpcRole)) continue;
                        RoleTypeId game = FpcServerPositionDistributor.GetVisibleRole(a, b), want = game;
                        float apart = Vector3.Distance(a.transform.position, b.transform.position);
                        bool may = OnlyBecauseOfDistance(a, b) && (all || !HasRadio(a));
                        // Within 4 m beyond the distance it depends on where the player came from.
                        if (may && apart > limit && apart <= limit + 4) { between++; continue; }
                        if (may && apart > limit && GunRange(b) > 0 && apart <= GunRange(b) + 30) { may = false; armed++; }
                        if (may && apart > limit) want = RoleTypeId.Spectator;
                        compared++;
                        if (want != game) { hidden++; if (apart <= 50) closer++; }
                        if (KnownRole(a, b) != want) wrong = "server " + seed + " round " + t + ": " + a.netId + " knows " + b.netId + " as " + KnownRole(a, b) + ", expected " + want + " (the game: " + game + ")";
                    }
            }
            if (!UpdatesOn) wrong = wrong ?? "turned itself off: " + GetF(Updates, "Why");
        }
        Check(wrong == null && closer > 50 && armed > 50, wrong ?? "30 random servers, far_player_distance 36, 40 and 50: only far players nobody can see or hear are hidden, and only from the players it should be (" + compared + " pairs, " + hidden + " hidden, " + closer + " of them within the game's 50 m; " + armed + " kept because their gun would be heard; " + between + " pairs at the limit left out)");
    }

    static bool HasRadio(ReferenceHub h)
    {
        var body = h.roleManager.CurrentRole as FakeFpcRole;
        var voice = body == null ? null : body.FakeVoice as FakeRadioModule;
        return voice != null && voice.FakeRadio.FakeCarried != null && voice.FakeRadio.FakeCarried.IsUsable;
    }

    static void FarDistanceTest()
    {
        Console.WriteLine("== far players hidden (15.0): the distance");
        Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); }, false);
        NextNetId = 1;
        ReferenceHub me = NewPlayer(Kind.Human), other = NewPlayer(Kind.Human), scp = NewPlayer(Kind.Scp);
        GiveRadio(me, true); GiveRadio(other, true);
        Place(me, V(0, 0, 0)); Place(other, V(45, 0, 0)); Place(scp, V(0, 0, 45));
        Ticks(1);
        Check(FpcServerPositionDistributor.GetVisibleRole(me, other) == RoleTypeId.ClassD && KnownRole(me, other) == RoleTypeId.Spectator, "a human 45 m away nobody can see: on every player's game without FeatherLab, on nobody's with it, radio or not");
        Check(KnownRole(scp, other) == RoleTypeId.ClassD && KnownRole(me, scp) == RoleTypeId.Scp173, "SCPs keep them, and SCPs are always sent");
        Place(other, V(41, 0, 0)); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "41 m: still hidden");
        Place(other, V(39, 0, 0)); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "39 m: sent at once, before the game sends the position (36 m)");
        Place(other, V(43, 0, 0)); Ticks(3);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "back to 43 m: stays (hidden only beyond 44 m, so nobody comes and goes at the limit)");
        Place(other, V(45, 0, 0)); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "45 m: hidden again");
        ((FakeFpcRole)other.roleManager.FakeRole).FakeVoice.FakeSending = true; ((FakeFpcRole)other.roleManager.FakeRole).FakeVoice.FakeChannel = VoiceChatChannel.Radio;
        Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "talks on the radio at 45 m: sent at once");
        ((FakeFpcRole)other.roleManager.FakeRole).FakeVoice.FakeSending = false;
        Wait(21); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "and hidden again 20 s after");
        LandlineCallManager.SyncPhoneUsers[me] = 1; LandlineCallManager.SyncPhoneUsers[other] = 1;
        Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "on the phone with me at 45 m: sent");
        LandlineCallManager.SyncPhoneUsers.Clear();
        Ticks(1);
        Reload(c => { NoCleanup(c); SetF(c, "HideFarPlayersFromRadioUsers", false); });
        Ticks(3);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "hide_far_players_from_radio_users off: a player with a working radio keeps them, also within 50 m");
        GiveRadio(me, false);
        Ticks(3);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "one without a radio does not");
        Reload(c => { NoCleanup(c); SetF(c, "FarPlayerDistance", 50); });
        Ticks(3);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "far_player_distance 50: 45 m is not far");
        Reload(c => { NoCleanup(c); SetF(c, "FarPlayerDistance", 20); });
        Check(Logged("config.yml: far_player_distance: 20 is outside 36 to 50; using 36."), "less than the distance the game sends positions over makes no sense: 36 is the least");
        Check(UpdatesOn && (int)GetF(Updates, "_differences") == 0, "the check against the game's own results still finds no difference");
    }

    static InventorySystem.Items.Firearms.Firearm FakeGun(float range) { return new InventorySystem.Items.Firearms.Firearm { FakeAudio = new InventorySystem.Items.Firearms.Modules.AudioModule { FakeRange = range } }; }

    static float GunRange(ReferenceHub h)
    {
        var gun = h.inventory.FakeHeld as InventorySystem.Items.Firearms.Firearm;
        return gun == null || gun.FakeAudio == null ? 0 : gun.FakeAudio.FakeRange;
    }

    static void FarShotsTest()
    {
        Console.WriteLine("== far players hidden (15.0): their shots");
        Start(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); }, false);
        NextNetId = 1;
        ReferenceHub me = NewPlayer(Kind.Human), other = NewPlayer(Kind.Human);
        Place(me, V(0, 0, 0)); Place(other, V(70, 0, 0));
        Ticks(3);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "70 m away with empty hands: hidden");
        // The server sends a shot to everyone within the gun's range and 20 m; a game needs the shooter's role to place it.
        other.inventory.CurInstance = FakeGun(60);
        Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "takes a gun that is heard 60 m away: sent at once, before the first shot");
        Place(other, V(89, 0, 0)); Ticks(3);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "89 m: the server still sends that gun's shots to me within 80 m, and we may both move: stays");
        Place(other, V(92, 0, 0)); Ticks(3);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "92 m: too far to be heard, hidden");
        Place(other, V(70, 0, 0)); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "back within hearing: sent");
        other.inventory.CurInstance = new RadioItem();
        Ticks(60); Wait(18); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD, "puts the gun away: stays for 20 s");
        Wait(2); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "then hidden");
        var quiet = FakeGun(60); other.inventory.CurInstance = quiet; Ticks(1);
        quiet.FakeAudio.FakeRange = 20;
        Wait(1.1); Ticks(2);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "a silencer on it: heard 20 m away, so hidden at 70 m within a second or so");
        int asked = InventorySystem.Items.Firearms.Modules.AudioModule.Asked;
        Ticks(300);
        Check(InventorySystem.Items.Firearms.Modules.AudioModule.Asked - asked <= 6, "a gun's range is only looked up once a second (" + (InventorySystem.Items.Firearms.Modules.AudioModule.Asked - asked) + " times in 5 s)");
        other.inventory.CurInstance = null;
        for (int i = 0; i < 40; i++) { Wait(1); Ticks(1); Frame(1.0 / 60); }
        Check(((System.Collections.IDictionary)GetF(Updates, "Guns")).Count == 0, "and forgotten when nothing is in the hands any more");
        // A gun that cannot be read (its game object is half gone, say).
        var broken = FakeGun(20); broken.FakeAudio.FakeThrow = new InvalidOperationException("fake broken gun");
        other.inventory.CurInstance = broken;
        Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD && !Logged("hide_far_players is off"), "a gun that cannot be read: its owner is sent, everything else goes on");
        broken.FakeAudio.FakeThrow = null;
        Wait(25); Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "it can be read again: hidden at 70 m (heard 20 m away)");
        other.inventory.CurInstance = null;
        Wait(25); Ticks(1);
        // A game update changed what is in players' hands.
        Check(KnownRole(me, other) == RoleTypeId.Spectator, "hidden");
        InventorySystem.Inventory.FakeThrow = new MissingFieldException("Inventory", "_curInstance");
        Ticks(1);
        InventorySystem.Inventory.FakeThrow = null;
        Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD && UpdatesOn && LoggedCount("hide_far_players is off until the next restart: the guns in players' hands could not be read (MissingFieldException).") == 1 &&
              VoiceChat.Networking.VoiceTransceiver.FakeListeners == 0, "it cannot be read: nobody is hidden any more, one warning; the rest of the player updates goes on");
        Reload(NoCleanup);
        Ticks(1);
        Check(KnownRole(me, other) == RoleTypeId.ClassD && Status().Contains("far players sent (see the warning in the console)"), "also after a reload");
    }

    // The rule written down a second time, from what each player can see and do: 14.2's reasons to send a role but the
    // distance, plus the phone.
    static bool OnlyBecauseOfDistance(ReferenceHub a, ReferenceHub b)
    {
        if (b.roleManager.CurrentRole is IObfuscatedRole || b.GetTeam() == Team.SCPs || a.GetTeam() == Team.SCPs) return false;
        if (a.GetRoleId() == RoleTypeId.Spectator || (a.serverRoles.Permissions & (ulong)PlayerPermissions.GameplayData) != 0) return false;
        var rules = a.roleManager.CurrentRole as ICustomVisibilityRole;
        if (rules == null || rules.VisibilityController.ValidateVisibility(b)) return false;
        var body = b.roleManager.CurrentRole as FakeFpcRole;
        if (body != null && body.FakeVoice.FakeSending && (Intercom.FakeSpeaker == b || body.FakeVoice.FakeChannel == VoiceChatChannel.Radio)) return false;
        if (LandlineCallManager.SyncPhoneUsers.ContainsKey(a) && LandlineCallManager.SyncPhoneUsers.ContainsKey(b)) return false;
        return true;
    }
#endif

    // ---- idle status effects ------------------------------------------------------------------------------------------------------

    static ReferenceHub EffectPlayer(params StatusEffectBase[] effects)
    {
        var hub = new ReferenceHub { FakeNetId = NextNetId++ };
        foreach (StatusEffectBase e in effects) e.FakeHub = hub;
        hub.playerEffectsController.FakeEffects = effects;
        SetF(hub.roleManager, "FakeRole", new FakeBodilessRole());
        ReferenceHub.AllHubs.Add(hub);
        return hub;
    }

    static void EffectFrames(double seconds)
    {
        int frames = (int)Math.Round(seconds * 60);
        for (int i = 0; i < frames; i++)
        {
            foreach (ReferenceHub h in ReferenceHub.AllHubs)
                foreach (StatusEffectBase e in h.playerEffectsController.AllEffects) e.FakeFrame();
            Frame(1.0 / 60);
        }
    }

    static void IdleEffectsTest()
    {
        Console.WriteLine("== idle status effects");
        Start(NoCleanup, false);
        Check(Transparent, "transparent");
        var fog = new FogControl(); var sneaky = new Invisible(); var busy = new FakeOwnUpdate(); var late = new FakeOwnLateUpdate(); var heir = new FakeInherited(); var off = new FakeOnDisable(); var active = new Scp1344();
        EffectPlayer(fog, sneaky, busy, late, heir, off, active);
        active.ForceIntensity(1);
        EffectFrames(2);
        Check(fog.enabled && sneaky.enabled, "a new player's effects are left alone at first");
        EffectFrames(3);
        Check(!fog.enabled && !sneaky.enabled, "effects that are off are switched off");
        Check(busy.enabled && late.enabled && heir.enabled && off.enabled, "effects with per-frame code of their own, their descendants, and ones that notice being switched off: never");
        Check(active.enabled && Status().Contains("Status effects: 2 effect components of 1 player rest until their effect is given."), Line(Status(), "Status effects"));
        StatusEffectBase.Calls = 0;
        EffectFrames(1);
        Check(StatusEffectBase.Calls == 5 * 60, "Unity calls 5 of the 7 now");
        fog.ForceIntensity(2);
        Check(fog.enabled && fog.EnabledCalls == 1, "the game gives an effect: switched on in the same moment");
        fog.FakeSetTime(0.5f);
        int updates = fog.Updates;
        EffectFrames(0.25);
        Check(fog.Updates - updates == 15 && fog.IsEnabled, "it runs every frame");
        EffectFrames(0.5);
        Check(!fog.IsEnabled && !fog.enabled && fog.DisabledCalls == 1, "its time runs out as usual (the game's own countdown), then it rests again");
        // Another plugin refuses the effect.
        PlayerEvents.FakeUpdatingEffect = ev => ev.IsAllowed = false;
        fog.ForceIntensity(1);
        Check(!fog.IsEnabled && !fog.enabled, "a refused effect stays at rest");
        PlayerEvents.FakeUpdatingEffect = null;
        // The effect's own code fails before the game tells anyone about the change.
        sneaky.FakeOnEnabled = () => { throw new InvalidOperationException("fake effect failure"); };
        try { sneaky.ForceIntensity(1); } catch (InvalidOperationException) { }
        Check(sneaky.IsEnabled && !sneaky.enabled, "an effect whose own code fails while it is given is missed at first");
        EffectFrames(1.1);
        Check(sneaky.enabled, "and found within a second");
        // Another plugin switched a component off itself.
        var foreign = new FogControl(); foreign.enabled = false;
        EffectPlayer(foreign);
        EffectFrames(5);
        Check((int)GetF(GetF(T("Core"), "Effects"), "Off") == 1, "a component another plugin switched off is not FeatherLab's");
        ReferenceHub second = ReferenceHub.AllHubs.Last();
        ReferenceHub.AllHubs.Remove(second);
        foreach (StatusEffectBase e in second.playerEffectsController.AllEffects) e.FakeDestroyed = true;
        EffectFrames(2);
        Check(Status().Contains("1 effect component") || Status().Contains("1 effect components"), "a player who left is forgotten: " + Line(Status(), "Status effects"));
        Reload(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); });
        EffectFrames(1.1);
        Check(fog.enabled && !foreign.enabled && StatusEffectBase.FakeSubscribers == 0, "turned off by a reload: FeatherLab's are on again, the other plugin's not, and it no longer listens");
        Reload(NoCleanup);
        EffectFrames(5);
        Check(!fog.enabled, "on again");
        Plug.Disable(); Plug = null;
        Check(fog.enabled && StatusEffectBase.FakeSubscribers == 0, "plugin disabled: everything on");
    }

    /// <summary>The same player twice: with FeatherLab, and with the game's own code in every frame (FeatherLab does not know that one).</summary>
    sealed class EffectTwin
    {
        public ReferenceHub Ours, Game;
        public StatusEffectBase[] OurEffects, GameEffects;

        public EffectTwin(Func<StatusEffectBase[]> effects, Func<PlayerRoleBase> role)
        {
            OurEffects = effects();
            GameEffects = effects();
            Ours = EffectPlayer(OurEffects);
            Game = EffectPlayer(GameEffects);
            ReferenceHub.AllHubs.Remove(Game);
            Game.FakeNetId = Ours.FakeNetId;
            foreach (ReferenceHub hub in new[] { Ours, Game })
            {
                hub.networkIdentity.FakeNetId = hub.FakeNetId + (hub == Ours ? 0u : 100000u);
                hub.networkIdentity.FakeOwner = new NetworkConnectionToClient(1);
                hub.roleManager.FakeRole = role();
            }
        }

        public void Both(Action<ReferenceHub, StatusEffectBase[]> act) { act(Ours, OurEffects); act(Game, GameEffects); }
        public void Frames() { Both((hub, effects) => { foreach (StatusEffectBase e in effects) e.FakeFrame(); }); }
        public T Our<T>() { return OurEffects.OfType<T>().First(); }
        public T Games<T>() { return GameEffects.OfType<T>().First(); }
    }

    static string TextOf(StatusEffectBase e)
    {
        string s = e.GetType().Name + " " + e.Intensity + "|" + e.Duration + "|" + e.TimeLeft + "|" + e.EnabledCalls + "|" + e.DisabledCalls + "|" + e.Updates;
        if (e is AmnesiaItems) s += "|" + ((AmnesiaItems)e).FakeActiveTime;
        if (e is Fade) s += "|" + ((Fade)e).FakeFades;
        if (e is Scp1344Detected) s += "|" + ((Scp1344Detected)e).FakeRemaining;
        if (e is Hypothermia) s += "|" + ((Hypothermia)e).FakeText;
        return s;
    }

    static void OwnEffectsTest()
    {
        Console.WriteLine("== effects with per-frame code of their own, compared with the game's code");
        Start(NoCleanup, false);
        Check(NoWarnings() && !Logged("rest_idle_effects leaves"), "the game's code is the one FeatherLab knows");
        var twins = new List<EffectTwin>();
        for (int i = 0; i < 12; i++)
            twins.Add(new EffectTwin(() => new StatusEffectBase[] { new AmnesiaItems(), new Fade(), new Flashed(), new Scp1344Detected(), new Scp1853() }, () => new FakeFpcRole()));
        string wrong = null;
        long calls = 0, rested = 0;
        var r = new System.Random(5);
        GameUpdateAfter = () =>
        {
            foreach (EffectTwin t in twins)
            {
                t.Frames();
                for (int i = 0; i < t.OurEffects.Length; i++)
                {
                    calls++;
                    if (!t.OurEffects[i].enabled) rested++;
                    if (wrong == null && TextOf(t.OurEffects[i]) != TextOf(t.GameEffects[i])) wrong = "FeatherLab: " + TextOf(t.OurEffects[i]) + ", the game: " + TextOf(t.GameEffects[i]);
                }
            }
        };
        GameUpdate = () =>
        {
            foreach (EffectTwin t in twins)
            {
                if (r.Next(200) > 0) continue;
                int which = r.Next(5), what = r.Next(6);
                byte intensity = (byte)r.Next(1, 40);
                float seconds = (float)r.NextDouble() * 4;
                t.Both((hub, effects) =>
                {
                    StatusEffectBase e = effects[which];
                    if (what < 3) { e.ForceIntensity(intensity); if (what > 0) e.FakeChangeDuration(seconds); }
                    else if (what == 3) e.ForceIntensity(0);
                    else if (what == 4) foreach (StatusEffectBase x in effects) x.FakeRoleChanged();
                    else if (e is Scp1853) ((Scp1853)e).Dangers[1].FakeActive ^= true;
                });
            }
        };
        Run(120);
        Check(wrong == null, wrong ?? "12 players, 5 effects each, two minutes of flashes, amnesia, fades, SCP-1853 and SCP-1344 given, taken and running out: the same in every frame");
        Check(rested > calls / 4, "and " + 100 * rested / calls + "% of the time they rested");
        GameUpdate = () => { };
        Run(10);
        foreach (EffectTwin t in twins) t.Both((hub, effects) => { foreach (StatusEffectBase e in effects) e.ForceIntensity(0); });
        Run(5);
        Check(twins.All(t => t.OurEffects.All(e => !e.enabled)) && wrong == null, "all are off: every one rests, a flash and SCP-1344's detection too");
        // Another plugin gives a flash that is off a time.
        EffectTwin one = twins[0];
        one.Both((hub, effects) => effects.OfType<Flashed>().First().TimeLeft = 3f);
        Run(1.2);
        Check(one.Our<Flashed>().TimeLeft == 1f && one.Games<Flashed>().TimeLeft == 1f, "a plugin sets the time of a flash that is off: put right within a second, as the game does in the next frame");
        Run(2);
        Check(!one.Our<Flashed>().enabled, "and at rest again");
        GameUpdate = GameUpdateAfter = null;

        var plus = new FakeFlashedPlus();
        EffectPlayer(plus);
        EffectFrames(6);
        Check(plus.enabled, "an effect that a new game version derives from one of them: never");
    }

    /// <summary>A game update changed the code of one effect (the set whose stand-in for the flash has code of its own).</summary>
    static void OneEffectChanged()
    {
        Console.WriteLine("== a game update changed the code of one effect");
        Start(NoCleanup, false);
        var flash = new Flashed(); var amnesia = new AmnesiaItems(); var plain = new FogControl(); Hypothermia cold = Hypothermia.Fake();
        EffectPlayer(flash, amnesia, plain, cold, new Vitality(), new SpawnProtected(), new RainbowTaste()).roleManager.FakeRole = new FakeFpcRole();
        EffectFrames(6);
        Check(flash.enabled && !amnesia.enabled && !plain.enabled && !cold.enabled, "that one keeps running, all others rest");
        Check(LoggedCount("[INFO] [FeatherLab] rest_idle_effects leaves Flashed on: Flashed.Update is not the code this FeatherLab was written for (") == 1 && !Logged("[WARN] [FeatherLab] rest_idle_effects") && !Logged("idle effects failed"), "one line in the console says so");
    }

    static void HypothermiaTest()
    {
        Console.WriteLine("== hypothermia, compared with the game's own code");
        Writer<HumeShieldSubEffect.HumeBlockMsg>.write = (w, m) => { };
        // Where the game's scripts run: after FeatherLab's Update but with the jars before it, all before it, all after it.
        foreach (int order in new[] { 0, 1, 2 })
        {
            LoopAtStart = BuildLoop;
            Start(NoCleanup, false);
            Scp244DeployablePickup.Instances.Clear();
            AttackCooldownSubEffect.FakeReset();
            NetworkUtils.FakeSent.Clear();
            var r = new System.Random(11 + order);
            var twins = new List<EffectTwin>();
            var at = new Dictionary<EffectTwin, Vector3>();
            for (int i = 0; i < 14; i++)
            {
                int k = i;
                Func<PlayerRoleBase> role = () => k % 7 == 3 ? new FakeShieldRole { FakeTeam = Team.SCPs, FakeId = RoleTypeId.Scp939, FakeShield = new DynamicHumeShieldController { FakeHs = 700 } }
#if SL15
                    : k % 7 == 5 ? new PlayerRoles.PlayableScps.Scp106.Scp106Role { FakeTeam = Team.SCPs, FakeId = RoleTypeId.Scp106 }
#endif
                    : (PlayerRoleBase)new FakeFpcRole();
                var t = new EffectTwin(() => new StatusEffectBase[] { Hypothermia.Fake(), new Vitality(), new SpawnProtected(), new RainbowTaste() }, role);
                twins.Add(t);
                at[t] = V((float)r.NextDouble() * 40 - 20, 0, (float)r.NextDouble() * 40 - 20);
            }
            var jars = new List<Scp244DeployablePickup>();
            Action jar = () =>
            {
                var j = new Scp244DeployablePickup();
                j.transform.position = V((float)r.NextDouble() * 20 - 10, 0, (float)r.NextDouble() * 20 - 10);
                Scp244DeployablePickup.Instances.Add(j);
                jars.Add(j);
            };
            jar();
            string wrong = null;
            int frame = 0, opened = 0, late = 0, restFrames = 0, cold = 0, damage = 0;
            float apart = 0;
            bool foggy = false;
            Action world = () =>
            {
                frame++;
                foreach (EffectTwin t in twins)
                {
                    Vector3 p = at[t];
                    p = V(Math.Max(-25, Math.Min(25, p.x + (float)r.NextDouble() * 0.5f - 0.25f)), 0, Math.Max(-25, Math.Min(25, p.z + (float)r.NextDouble() * 0.5f - 0.25f)));
                    at[t] = p;
                    t.Both((hub, effects) => hub.PlayerCameraReference.position = p);
                    int what = r.Next(4000);
                    byte much = (byte)r.Next(1, 60);
                    float seconds = (float)r.NextDouble() * 5;
                    if (what == 0) t.Both((hub, effects) => { effects[1].ForceIntensity(1); effects[1].FakeChangeDuration(seconds); });
                    if (what == 1) t.Both((hub, effects) => { effects[3].ForceIntensity((byte)(much % 4)); effects[3].FakeChangeDuration(seconds); });
                    if (what == 2) t.Both((hub, effects) => { effects[0].ForceIntensity(much); effects[0].FakeChangeDuration(seconds); });
                    if (what == 3) t.Both((hub, effects) => { effects[2].ForceIntensity(1); effects[2].FakeChangeDuration(seconds); });
                    if (what == 4)
                    {
                        PlayerRoleBase before = t.Ours.roleManager.FakeRole;
                        bool dead = before is FakeBodilessRole;
                        t.Both((hub, effects) =>
                        {
                            hub.roleManager.FakeRole = dead ? (PlayerRoleBase)new FakeFpcRole() : new FakeBodilessRole { FakeTeam = Team.Dead, FakeId = RoleTypeId.Spectator };
                            foreach (StatusEffectBase e in effects) e.FakeRoleChanged();
                        });
                    }
#if SL15
                    if (what == 5) t.Both((hub, effects) => { var s = hub.roleManager.FakeRole as PlayerRoles.PlayableScps.Scp106.Scp106Role; if (s != null) s.FakeStalking ^= true; });
#endif
                }
                // A jar is opened, and broken or picked up some time later; the next one appears.
                if (frame % 1800 == 600) { jars.Last().State = Scp244State.Active; opened++; }
                if (frame % 1800 == 1100) jars.Last().State = frame % 3600 < 1800 ? Scp244State.Destroyed : Scp244State.PickedUp;
                if (frame % 1800 == 1500) jar();
                foreach (Scp244DeployablePickup j in jars) if (Scp244DeployablePickup.Instances.Contains(j)) j.FakeFrame();
            };
            Action effectsRun = () =>
            {
                bool any = jars.Any(j => Scp244DeployablePickup.Instances.Contains(j) && j.State != Scp244State.Idle);
                foreach (EffectTwin t in twins)
                {
                    t.Frames();
                    var ours = t.Our<Hypothermia>(); var games = t.Games<Hypothermia>();
                    if (!ours.enabled) restFrames++;
                    if (games.IsEnabled) cold++;
                    if (order == 0)
                    {
                        for (int i = 0; i < t.OurEffects.Length && wrong == null; i++)
                            if (TextOf(t.OurEffects[i]) != TextOf(t.GameEffects[i])) wrong = "frame " + frame + ", player " + t.Ours.netId + ":\n FeatherLab   " + TextOf(t.OurEffects[i]) + "\n the game " + TextOf(t.GameEffects[i]);
                        continue;
                    }
                    if (ours.Intensity != games.Intensity) late++;
                    apart = Math.Max(apart, Math.Abs(((TemperatureSubEffect)ours.SubEffects[0]).CurTemperature - ((TemperatureSubEffect)games.SubEffects[0]).CurTemperature));
                }
                // With fog, every player's runs from the next frame on.
                if (any && foggy && wrong == null && twins.Any(t => !t.Our<Hypothermia>().enabled)) wrong = "frame " + frame + ": a player's hypothermia rests although there is fog";
                foggy = any;
            };
            if (order == 0) { GameUpdate = world; GameUpdateAfter = effectsRun; }
            else if (order == 1) GameUpdate = () => { world(); effectsRun(); };
            else GameUpdateAfter = () => { world(); effectsRun(); };
            Run(150);
            damage = twins.Sum(t => t.Game.playerStats.FakeHits.Count);
            bool hits = twins.All(t => t.Ours.playerStats.FakeHits.Count == t.Game.playerStats.FakeHits.Count);
            int messages = NetworkUtils.FakeSent.Count;
            string text = "14 players, " + frame + " frames, " + opened + " SCP-244 opened, " + cold + " times a player was cold in a frame, " + damage + " times it hurt, " + messages / 2 + " messages for admins' hypothermia: ";
            if (order == 0) Check(wrong == null && hits && messages > 10 && messages % 2 == 0 && cold > 2000 && damage > 20, wrong ?? text + "the same in every frame");
            else Check(wrong == null && hits && late <= twins.Count * opened && apart < 0.01f, wrong ?? text + "at most one frame later when a jar is opened (" + late + " times, never more than " + apart.ToString("0.0000", CultureInfo.InvariantCulture) + " apart in temperature), and the same damage");
            Check(restFrames > 14 * frame / 4, "it rested " + 100 * restFrames / (14 * frame) + "% of the time");
            Check(NoWarnings(), "no warnings");
        }

        GameUpdate = GameUpdateAfter = null;
        Start(NoCleanup, false);
        Scp244DeployablePickup.Instances.Clear();
        Scp244DeployablePickup.Instances.Add(new Scp244DeployablePickup());
        var player = new EffectTwin(() => new StatusEffectBase[] { Hypothermia.Fake(), new Vitality(), new SpawnProtected(), new RainbowTaste() }, () => new FakeFpcRole());
        Hypothermia mine = player.Our<Hypothermia>();
        GameUpdateAfter = player.Frames;
        Run(6);
        Check(!mine.enabled, "an SCP-244 that nobody has opened gives off no fog: at rest");
        NetworkUtils.FakeSent.Clear();
        player.Both((hub, effects) => effects[0].FakeChangeDuration(5));
        Run(1.2);
        Check(mine.enabled && NetworkUtils.FakeSent.Count == 2, "a plugin gives hypothermia that is off a time: its code runs again within a second and does what the game's does");
        player.Both((hub, effects) => effects[0].FakeRoleChanged());
        player.Both((hub, effects) => effects[0].TimeLeft = 0f);
        Run(1.2);
        Check(!mine.enabled && NetworkUtils.FakeSent.Count == 4, "without it: at rest again");
        Scp244DeployablePickup.Instances.First().State = Scp244State.Active;
        Run(0.05);
        Check(mine.enabled, "it is opened: on");
        Reload(c => { NoCleanup(c); SetF(c, "RestIdleEffects", false); });
        Scp244DeployablePickup.Instances.Clear();
        Run(3);
        Check(mine.enabled, "the setting off: it stays on");
        Reload(NoCleanup);
        Hypothermia future = Hypothermia.Fake();
        future.FakeParts(future.SubEffects.Concat(new HypothermiaSubEffectBase[] { new FakeNewSubEffect() }).ToArray());
        EffectPlayer(future, new Vitality(), new SpawnProtected(), new RainbowTaste()).roleManager.FakeRole = new FakeFpcRole();
        Run(6);
        Check(!mine.enabled && future.enabled, "hypothermia with a part FeatherLab does not know (a game update): never at rest");
        GameUpdateAfter = null;
        Scp244DeployablePickup.Instances.Clear();
        LoopAtStart = null;
    }

    // ---- bodies ----------------------------------------------------------------------------------------------------------------------

    static Ragdoll Body(Vector3 at, BasicRagdoll body = null, float speed = 0)
    {
        var r = new Ragdoll(at, body);
        var dynamic = r.Base as DynamicRagdoll;
        if (dynamic != null) dynamic.LinkedRigidbodies = new[] { new Rigidbody { FakeVelocity = V(0, speed, 0) }, new Rigidbody { FakeSleeping = true, FakeVelocity = V(9, 9, 9) } };
        return r;
    }

    static Renderer Visual(Ragdoll body, bool skin, bool on = true)
    {
        Renderer r = skin ? new SkinnedMeshRenderer { updateWhenOffscreen = true } : (Renderer)new MeshRenderer();
        r.enabled = on;
        body.Base.FakeChildren.Add(r);
        return r;
    }

    static bool Always(Renderer r) { return ((SkinnedMeshRenderer)r).updateWhenOffscreen; }

    static void BodyVisualsTest()
    {
        Console.WriteLine("== the visible parts of the server's own copies of bodies");
        Start(NoCleanup);
        Check(Transparent, "transparent: players' games have their own copies");
        Human(V(0, 300, 0));
        Ragdoll body = Body(V(0, 0, 0));
        body.Base.FakeChildren.Add(new FakeOwnUpdate());
        Renderer skin = Visual(body, true), helmet = Visual(body, false), hidden = Visual(body, false, false);
        Run(1.2);
        Check(!skin.enabled && !Always(skin) && !helmet.enabled, "a new body: its skins and parts are switched off, and no skin is worked out in every frame any more");
        Check(((FakeOwnUpdate)body.Base.FakeChildren[0]).enabled, "nothing else on the body is touched");
        Check(Status().Contains("  Visible parts of the server's own copies: off for 1 body (1 skin the server would otherwise work out in every frame)."), Line(Status(), "  Visible parts"));
        Renderer second = Visual(body, true);
        helmet.enabled = true;
        Run(2.2);
        Check(!second.enabled && !Always(second) && !helmet.enabled, "a second model that appears a moment later (SCP-3114's victims), or a part the game switches on again: found at the next look");
        Run(5);
        int searches = Component.ChildSearches;
        Run(30);
        Check(Component.ChildSearches == searches && searches == 3, "looked at three times in its life, never again (" + searches + ")");
        body.Freeze(); Check(body.Base.FakeServerFreezes <= 1, "freezing works as before");
        Reload(c => { NoCleanup(c); SetF(c, "SkipServerVisuals", false); });
        Frame(1.0 / 60);
        Check(skin.enabled && Always(skin) && second.enabled && helmet.enabled && !hidden.enabled, "turned off by a reload: everything as it was, and a part that was off before stays off");
        Check(Status().Contains("  Visible parts of the server's own copies: left on (skip_server_visuals is off)."), "status: off");
        Reload(NoCleanup);
        Run(1.2);
        Check(!skin.enabled && !helmet.enabled, "on again");
        Plug.Disable(); Plug = null;
        Check(skin.enabled && Always(skin) && helmet.enabled, "plugin disabled: everything as it was");

        Start(NoCleanup);
        Human(V(0, 300, 0));
        var many = new List<Ragdoll>();
        for (int i = 0; i < 23; i++) { Ragdoll b = Body(V(i, 0, 0)); Visual(b, true); many.Add(b); }
        int most = 0, before = Component.ChildSearches;
        for (int f = 0; f < 90; f++) { Frame(1.0 / 60); most = Math.Max(most, Component.ChildSearches - before); before = Component.ChildSearches; }
        Check(many.All(b => !((Renderer)b.Base.FakeChildren[0]).enabled) && most == 5, "many at once: at most 5 bodies per frame");
        many[0].Destroy(); many[1].Destroy();
        foreach (var c in many[0].Base.FakeChildren) c.FakeDestroyed = true;
        Run(1.1);
        Check(Status().Contains("off for 21 bodies (21 skins") && SafeCount() == 0, "bodies that are gone are forgotten");
        ServerEvents.RaiseRoundRestarted();
        Ragdoll.All.Clear();
        Run(1.1);
        Check(Status().Contains("  Visible parts of the server's own copies: off for 0 bodies."), "a new round: none");

        LoopAtStart = () => ServerStatic.FakeDedicated = false;
        Start(NoCleanup);
        LoopAtStart = null;
        Human(V(0, 300, 0));
        Ragdoll seen = Body(V(0, 0, 0)); Renderer seenSkin = Visual(seen, true);
        Run(3);
        Check(seenSkin.enabled && Always(seenSkin) && Status().Contains("left on (this is not a dedicated server)"), "not a dedicated server (the host plays too): nothing is switched off");

        Start(NoCleanup);
        Human(V(0, 300, 0));
        Ragdoll one = Body(V(0, 0, 0)); Renderer oneSkin = Visual(one, true);
        Run(1.2);
        Ragdoll two = Body(V(1, 0, 0)); Visual(two, true);
        Renderer.Throw = new InvalidOperationException("fake broken renderer");
        Run(1.2);
        Renderer.Throw = null;
        Check(oneSkin.enabled && Always(oneSkin) && LoggedCount("skip_server_visuals is off until the next restart: InvalidOperationException: fake broken renderer.") == 1, "a failure: everything on again, one warning");
        Run(3);
        Check(oneSkin.enabled && Status().Contains("left on (see the warning in the console)"), "and it stays off");
    }

    static void FrameClockTest()
    {
        Console.WriteLine("== how long the server works on a frame");
        Type early = typeof(UnityEngine.PlayerLoop.EarlyUpdate), physics = typeof(UnityEngine.PlayerLoop.FixedUpdate), pre = typeof(UnityEngine.PlayerLoop.PreUpdate),
             update = typeof(UnityEngine.PlayerLoop.Update), late = typeof(UnityEngine.PlayerLoop.PreLateUpdate), post = typeof(UnityEngine.PlayerLoop.PostLateUpdate);
        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        LoopAtStart = null;
        Check(UnityEngine.LowLevel.PlayerLoop.FakeSets == 1 && (bool)GetF(T("FrameClock"), "Installed"), "the marks are put into the server's frame, in one go");
        var phases = UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList;
        Check(phases.Length == 8 && phases[0].subSystemList.Length == 1 && phases[1].subSystemList.Length == 1 && phases[5].subSystemList.Length == 1, "nothing added to the phases with Unity's wait, nor to Update (one part with PreUpdate)");
        Check(phases[3].loopConditionFunction == new IntPtr(7) && phases[3].subSystemList[1].updateFunction == new IntPtr(5) && phases[2].subSystemList[2].type == typeof(FakeMirror), "everything that was there stays as it was, in its order");
        Human(V(0, 300, 0));
        // Mirror's own measurement ends before the last part of the frame.
        SetMirror(0.0002, 0.0005, 0.0049);
        PhaseTime[early] = 0.0002; PhaseTime[physics] = 0.0008; PhaseTime[pre] = 0.0002; PhaseTime[update] = 0.0018; PhaseTime[late] = 0.0019; PhaseTime[post] = 0.0076;
        MirrorRuns = 0;
        Run(10);
        Check(MirrorRuns == 1200, "Mirror's own systems still run in every frame");
        string st = Status();
        Check(st.Contains("Load: busy 12.5 ms per frame (75% of the 16.7 ms a frame may take at 60 TPS), network receive 0.20 ms, network send 0.50 ms"), "the whole frame counts: 12.5 ms, where Mirror's own figure says 4.9: " + Line(st, "Load"));
        Check(st.Contains("\n  Each frame: receiving 0.2 ms, physics 0.8 ms, scripts 2.0 ms, animation and sending 1.9 ms, the end of the frame 7.6 ms.\n"), Line(st, "  Each frame"));
        PhysicsSteps = 2; Run(3);
        Check(Status().Contains("physics 1.6 ms") && Status().Contains("busy 13.3 ms"), "physics twice in a frame: counted twice");
        PhysicsSteps = 0; Run(3);
        Check(Status().Contains("physics 0.0 ms") && Status().Contains("busy 11.7 ms"), "and not at all");
        PhysicsSteps = 1;
        Run(5, 40);
        Check(Status().Contains("busy 12.5 ms"), "the time between frames has nothing to do with it");
        // One long frame: what it was spent on.
        Run(61);
        Check(Line(Status(), "Last ").EndsWith("slowest frame 17 ms (the end of the frame 8 ms, waiting 4 ms, scripts 2 ms, animation and sending 2 ms)."), Line(Status(), "Last "));
        Action<double, double, bool> slow = (seconds, scripts, gc) =>
        {
            double usual = PhaseTime[update];
            PhaseTime[update] = scripts - PhaseTime[pre];
            if (gc) FakeGcs++;
            Frame(seconds);
            PhaseTime[update] = usual;
            Run(2);
        };
        slow(0.055, 0.042, true);
        Check(Line(Status(), "Last ").EndsWith("slowest frame 55 ms (scripts 42 ms, the end of the frame 8 ms, with a garbage collection)."), Line(Status(), "Last "));
        slow(0.1, 0.002, false);
        Check(Line(Status(), "Last ").EndsWith("slowest frame 100 ms (waiting 88 ms)."), "a frame in which the server did nothing (Windows gave its processor to someone else): " + Line(Status(), "Last "));
        slow(0.3, 0.28, true);
        Check(Logged("A server frame took 300 ms (scripts 280 ms); a garbage collection ran during it. 1 player"), Logger.Lines.LastOrDefault(l => l.Contains("A server frame took")) ?? "no warning");
        Run(11);
        slow(0.4, 0.002, false);
        Check(Logged("A server frame took 400 ms (waiting 388 ms). 1 player"), Logger.Lines.LastOrDefault(l => l.Contains("A server frame took")) ?? "no warning");
        // Something replaces the frame's systems: the marks are put back.
        BuildLoop();
        Run(2.1);
        Check(UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList.Sum(p => p.subSystemList.Length) == 16, "something replaces Unity's frame: FeatherLab's marks are back within two seconds");
        Run(14);
        Check(Status().Contains("busy 12.5 ms") && SafeCount() == 0, "and measure as before: " + Line(Status(), "Load"));
        slow(0.5, 0.3, false);
        Check(Logged("A server frame took 500 ms (scripts 300 ms, waiting 190 ms). 1 player"), Logger.Lines.LastOrDefault(l => l.Contains("A server frame took")) ?? "no warning");
        // Something that does so all the time is left alone after a few times.
        for (int i = 0; i < 6; i++) { BuildLoop(); Run(2.5); }
        Check(UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList.Sum(p => p.subSystemList.Length) == 10 && Status().Contains("\n  Each frame: not measured part by part (another plugin replaces Unity's frame again and again).\n"), "after the fifth time they stay out, and the status says why");
        Run(3);
        Check(Status().Contains("busy at least 4.9 ms per frame (29% of the 16.7 ms a frame may take at 60 TPS; the end of the frame is not measured)"), "the marks are gone: back to Mirror's own figure, which says so");
        Plug.Disable(); Plug = null;
        Check(UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList.Sum(p => p.subSystemList.Length) == 10, "plugin disabled: only what was there");

        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        LoopAtStart = null;
        Plug.Disable(); Plug = null;
        phases = UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList;
        Check(phases.Sum(p => p.subSystemList.Length) == 10 && phases[3].loopConditionFunction == new IntPtr(7) && phases[2].subSystemList[1].type == typeof(FakeMirror), "plugin disabled: its marks are taken out again, nothing else");

        // Another Unity whose frame has other phases.
        LoopAtStart = () =>
        {
            BuildLoop();
            UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList = UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList.Where(p => p.type != post).ToArray();
        };
        Start(NoCleanup);
        Human(V(0, 300, 0));
        SetMirror(0.0002, 0.0005, 0.0049);
        Run(5);
        Check(UnityEngine.LowLevel.PlayerLoop.FakeSets == 0 && Status().Contains("busy at least 4.9 ms per frame") && Status().Contains("\n  Each frame: not measured part by part (this Unity's frame has no PostLateUpdate where FeatherLab expects it).\n"),
              "a Unity whose frame has no PostLateUpdate: nothing is changed, the status says why");

        // Another Unity that keeps its wait where FeatherLab measures.
        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        LoopAtStart = null;
        Human(V(0, 300, 0));
        SetMirror(0.0002, 0.0005, 0.0049);
        PhaseTime[post] = 1.0 / 60;
        Run(10);
        Check(Status().Contains("busy at least 4.9 ms per frame"), "a frame that never shows any free time proves nothing: Mirror's own figure is used");
        PhaseTime[post] = 0.003;
        Run(2);
        Check(Status().Contains("busy 3.0 ms per frame"), "until it does");
        PhaseTime[post] = 1.0 / 60;
        Run(2);
        Check(Status().Contains("busy 16.7 ms per frame (100% of"), "from then on a full frame is a full frame");
        PhaseTime[update] = 0.15;
        Frame(0.2);
        PhaseTime.Clear();
        Run(1);
        Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        string round = Logger.Lines.Last(l => l.Contains("Round report"));
        Check(round.Contains("; the end of the frame is not measured) on average"), "the round report says when a part of it is missing");
        Check(round.Contains("slowest frame 200 ms (scripts 150 ms, waiting 33 ms), "), "and what the slowest frame was spent on: " + round.Substring(round.IndexOf("slowest frame"), 60));
    }

    static void FrameForgeTest()
    {
        Console.WriteLine("== FrameForge installed too");
        Start(NoCleanup);
        Check(!Logged("FrameForge"), "not installed: not a word");
        AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName("FrameForge"), System.Reflection.Emit.AssemblyBuilderAccess.Run);
        Start(NoCleanup);
        Check(LoggedCount("[WARN] [FeatherLab] FrameForge is installed too. FeatherLab has everything of FrameForge that helped in the tests, and both change the same code of the game: remove FrameForge.dll and restart the server.") == 1, "installed: one warning");
    }

    static void InstalledTwice()
    {
        Console.WriteLine("== installed twice");
        // The other copy: an assembly of the same name with FeatherLab's own switch in it.
        var name = new AssemblyName("FeatherLab") { Version = new Version(1, 0, 3, 0) };
        var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(name, System.Reflection.Emit.AssemblyBuilderAccess.Run);
        var type = assembly.DefineDynamicModule("FeatherLab").DefineType("FeatherLab.Core", TypeAttributes.Class | TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed);
        type.DefineField("Enabled", typeof(bool), FieldAttributes.Public | FieldAttributes.Static);
        FieldInfo enabled = type.CreateType().GetField("Enabled");
        Start(NoCleanup);
        Check(UpdatesOn && Driver != null && !Logged("installed twice"), "the other copy is not running (LabAPI only read it): this one works");
        enabled.SetValue(null, true);
        Action<NetworkWriter, FpcPositionMessage> own = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        Start(NoCleanup);
        Run(3);
        Check(!UpdatesOn && Driver == null && Writer<FpcPositionMessage>.write == own && Transparent && ServerEvents.Subscribers == 0 && PlayerEvents.Subscribers == 0, "it is: this one touches nothing");
        Check(LoggedCount("[ERROR] [FeatherLab] FeatherLab is installed twice. FeatherLab 1.0.3 is running already, so this one (" + Version + ") does nothing. Keep one FeatherLab.dll in LabAPI's plugins folders and restart the server.") == 1, "and says so once");
        Check(Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab").Length > 0 && Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "ready") == "Ready.", "its command still answers");
        enabled.SetValue(null, false);
        Start(NoCleanup);
        Check(UpdatesOn && Driver != null, "without it: as always");
    }

    static void BodyFreezeTest()
    {
        Console.WriteLine("== frozen bodies");
        Start(NoCleanup);
        Check(Transparent, "transparent");
        Human(V(0, 300, 0));
        Ragdoll still = Body(V(0, 0, 0)), sliding = Body(V(5, 0, 0), null, 1), shaking = Body(V(9, 0, 0), null, 1), flamingo = Body(V(1, 0, 0), new PlayerRoles.PlayableScps.Scp1507.Scp1507Ragdoll());
        Ragdoll skeleton = Body(V(2, 0, 0), new PlayerRoles.PlayableScps.Scp3114.Scp3114Ragdoll()), plain = Body(V(3, 0, 0), new BasicRagdoll());
        WaypointBase.FakeAll.Add(new FakeMovingWaypoint { FakeId = 9, FakeCenter = V(100, 0, 0), FakeSize = 3 });
        WaypointBase.FakeAll.Add(new WaypointBase { FakeId = 1, FakeCenter = V(0, 0, 0), FakeSize = 60 });
        Ragdoll lift = Body(V(100, 0, 0));
        Run(4);
        Check(still.Freezes == 0 && !still.Base.Frozen, "not before 5 s");
        Run(2.5);
        Check(still.Freezes == 1, "a body that lies still is frozen after 5 s, once");
        Check(still.Base.FakeServerFreezes == 1, "and so is the server's own copy");
        Check(sliding.Freezes == 0 && shaking.Freezes == 0, "one that still moves is not");
        ((DynamicRagdoll)sliding.Base).LinkedRigidbodies[0].FakeVelocity = V(0, 0.1f, 0);
        Run(0.9);
        Check(sliding.Freezes == 0, "comes to rest: not at the first look");
        Run(2.2);
        Check(sliding.Freezes == 1, "but once it has been still for two looks, a second apart");
        Check(shaking.Freezes == 0 && !shaking.Base.Frozen, "one that never comes to rest: not yet");
        Run(2.5);
        Check(shaking.Freezes == 1 && shaking.Base.FakeServerFreezes == 1, "but after twice as long");
        Check(flamingo.Freezes == 0 && skeleton.Freezes == 0 && plain.Freezes == 0, "flamingos', SCP-3114's and unusual bodies never");
        Check(lift.Freezes == 0, "one in an elevator is not frozen (it would not ride along)");
        lift.Pos = V(50, 0, 0);
        Run(2.5);
        Check(lift.Freezes == 1, "but once it is out of it");
        Check(still.Freezes == 1 && Status().Contains("Bodies: 4 bodies frozen this round, once at rest for players."), Line(Status(), "Bodies"));
        PlayerEvents.RaiseJoined(new PlayerJoinedEventArgs(null));
        Run(19);
        Check(still.Freezes == 1, "a player joins (their game gets every body unfrozen)");
        Run(3);
        Check(still.Freezes == 2 && sliding.Freezes == 2 && lift.Freezes == 2 && shaking.Freezes == 2, "20 s later the frozen ones are frozen again, once");
        Check(still.Base.FakeServerFreezes == 1, "(on players' games: the server's copy still is)");
        Run(30);
        Check(still.Freezes == 2, "and not again after that");
        var gone = still; gone.Destroy();
        Run(2);
        Check(SafeCount() == 0, "a body that is removed: no errors");
        // Many at once: a few messages per frame.
        var many = Enumerable.Range(0, 40).Select(i => Body(V(i, 0, 5))).ToList();
        int most = 0;
        for (int i = 0; i < 60 * 8; i++)
        {
            int before = many.Sum(b => b.Freezes);
            Frame(1.0 / 60);
            most = Math.Max(most, many.Sum(b => b.Freezes) - before);
        }
        Check(many.All(b => b.Freezes == 1) && most <= 3, "40 bodies: at most 3 frozen in one frame (saw " + most + ")");
        // The server idles without players: its time, and so every fall, runs at 1% of the normal speed.
        Ragdoll falling = Body(V(7, 20, 0), null, 3);
        Run(1);
        TimeScale = 0.01;
        Run(120, 1);
        Check(falling.Freezes == 0, "a body is falling when the server starts to idle: it is not frozen in mid-air");
        TimeScale = 1;
        ((DynamicRagdoll)falling.Base).LinkedRigidbodies[0].FakeVelocity = V(0, 0, 0);
        Run(5);
        Check(falling.Freezes == 1, "but once it lies on the ground");
        ServerEvents.RaiseRoundRestarted();
        Check(Status().Contains("Bodies: 0 bodies frozen this round"), "a new round starts at 0");

        Start(NoCleanup);
        Human(V(0, 300, 0));
        // SCP-953 carries a victim: the game moves the body itself, so its parts are kinematic; its velocity says nothing.
        Ragdoll carried = Body(V(0, 0, 0)), first = Body(V(9, 0, 0));
        ((DynamicRagdoll)carried.Base).LinkedRigidbodies[1].isKinematic = true;
        Run(20);
        Check(carried.Freezes == 0 && !carried.Base.Frozen && first.Freezes == 1, "a body that something holds (SCP-953 its victim) is not frozen, however still it lies");
        ((DynamicRagdoll)carried.Base).LinkedRigidbodies[1].isKinematic = false;
        Run(4);
        Check(carried.Freezes == 0, "let go: not at once, it has to land");
        Run(3);
        Check(carried.Freezes == 1, "but once it has lain still for 5 s");

        Start(c => { NoCleanup(c); SetF(c, "FreezeBodiesAfterSeconds", 0); });
        still = Body(V(0, 0, 0));
        Run(60);
        Check(still.Freezes == 0 && Status().Contains("Bodies: not frozen (freeze_bodies_after_seconds is 0)."), "0: off");
        Start(c => { NoCleanup(c); SetF(c, "FreezeBodiesAfterSeconds", 2); });
        Check(Logged("config.yml: freeze_bodies_after_seconds: 2 is outside 5 to 3600; using 5."), "at least 5 s (the body has to land first)");
        still = Body(V(0, 0, 0));
        still.FakeOnFreeze = () => { throw new MissingMethodException("Ragdoll", "Freeze"); };
        Run(8);
        Check(LoggedCount("freeze_bodies_after_seconds is turned off until the next restart") == 1, "a game update removed the call: off, one warning");
        Start(NoCleanup);
        still = Body(V(0, 0, 0));
        Ragdoll other = Body(V(3, 0, 0));
        BasicRagdoll.FakeFreezeThrows = true;
        Run(8);
        BasicRagdoll.FakeFreezeThrows = false;
        Check(still.Freezes == 1 && other.Freezes == 1 && !still.Base.Frozen && SafeCount() == 1, "the server's copy cannot be frozen: players' games are all the same, one report");
    }

    // ---- static toys at rest on the server ----------------------------------------------------------------------------------------------

    static void ToyFrames(double seconds)
    {
        for (int i = 0; i < (int)Math.Round(seconds * 60); i++)
        {
            foreach (AdminToy t in AdminToy.All.ToList()) ((AdminToys.AdminToyBase)t.Base).FakeFrame();
            Frame(1.0 / 60);
        }
    }

    static void RestingToysTest()
    {
        Console.WriteLine("== static toys are switched off on the server");
        Start(NoCleanup);
        var toys = Enumerable.Range(0, 50).Select(i => new AdminToy()).ToList();
        var own = new AdminToy(); own.FakeBase.IsStatic = true;
        var waypoint = new WaypointToy();
        ToyFrames(1.3);
        Check(!own.FakeBase.enabled, "a toy its own plugin made static: its component is switched off on the server");
        Check(toys.All(t => t.FakeBase.enabled) && waypoint.FakeBase.enabled, "others are on");
        ToyFrames(11);
        Check(toys.All(t => t.IsStatic && !t.FakeBase.enabled), "toys that stand still: static after 10 s, and switched off");
        Check(waypoint.FakeBase.enabled, "a toy with per-frame code of its own never is");
        AdminToys.AdminToyBase.Calls = 0;
        ToyFrames(1);
        Check(AdminToys.AdminToyBase.Calls == 60, "Unity calls one toy of 52 per frame now");
        toys[3].FakeTransform.FakePos = V(1, 0, 0);
        double took = RunUntil(() => !toys[3].IsStatic && toys[3].FakeBase.enabled, 1);
        Check(took >= 0 && took <= 0.12, "it moves: non-static and on again within 0.1 s");
        ToyFrames(0.1);
        Check(toys[3].FakeBase.Position.x == 1, "and the game sends its new place (the game's own LateUpdate)");
        own.FakeBase.IsStatic = false;
        ToyFrames(0.2);
        Check(own.FakeBase.enabled, "its plugin makes it non-static: on again");
        toys[4].FakeDestroy();
        ToyFrames(2);
        Check(SafeCount() == 0 && Status().Contains("static ones switched off on the server"), Line(Status(), "Admin toys"));
        Plug.Disable(); Plug = null;
        Check(toys.Where(t => !t.Destroyed).All(t => t.FakeBase.enabled && !t.IsStatic), "plugin disabled: every toy on and as its plugin made it");
    }

    // ---- featherlab set --------------------------------------------------------------------------------------------------------------------------

    static void LiveConfigTest()
    {
        Console.WriteLine("== featherlab set");
        Start(NoCleanup);
        var admin = new FakeSender { Perms = PlayerPermissions.ServerConfigs };
        string r = Command(new FakeSender(), "featherlab", "set");
        Check(LastCommandOk && r.Contains("\n  fast_player_updates: true\n") && r.Contains("\n  far_player_distance: 40\n") && r.Contains("\n  skip_server_visuals: true\n") && r.Contains("\n  body_cleanup.max_count: 30\n") && r.Contains("\n  never_hide_items: MicroHID,SCP244a,SCP244b\n") &&
              r.Contains("\n  hit_registration.behind_cover_ms: 200\n"), "lists every setting with its value");
        r = Command(new FakeSender(), "featherlab", "set", "fast_player_updates", "false");
        Check(!LastCommandOk && r.Contains("Required permission: ServerConfigs") && UpdatesOn, "changing one needs the ServerConfigs permission");
        r = Command(admin, "featherlab", "set", "fast_player_updates", "false");
        Check(LastCommandOk && r == "fast_player_updates is now false, until the next restart or config reload (config.yml is unchanged)." && !UpdatesOn, r);
        r = Command(admin, "featherlab", "set", "FAST_PLAYER_UPDATES", "on");
        Check(LastCommandOk && UpdatesOn, "names and values in any case; on/off work too");
        var toy = new AdminToy();
        Command(admin, "featherlab", "set", "static_toys_after_seconds", "0");
        Run(30);
        Check(!toy.IsStatic, "a number: static_toys_after_seconds 0");
        r = Command(admin, "featherlab", "set", "static_toys_after_seconds", "2");
        Check(LastCommandOk && r.Contains("static_toys_after_seconds: 2 is outside 5 to 3600; using 5."), "a value outside its range is corrected and said so");
        r = Command(admin, "featherlab", "set", "never_hide_items", "Medkit,Coin");
        Check(LastCommandOk && Command(new FakeSender(), "featherlab", "set").Contains("\n  never_hide_items: Medkit,Coin\n"), "a list");
        r = Command(admin, "featherlab", "set", "body_cleanup.max_count", "12");
        Check(LastCommandOk && ((int)GetF(GetF(GetF(T("Core"), "Settings"), "Bodies"), "MaxCount")) == 12, "a setting in a section");
        r = Command(admin, "featherlab", "set", "body_cleanup.enabled", "true");
        Check(LastCommandOk && !(bool)GetF(T("Core"), "GameplayChangesAllowed") && Logged("stay off until the next restart"), "gameplay changes still cannot be turned on after the start");
        r = Command(admin, "featherlab", "set", "fast_player_updates", "maybe");
        Check(!LastCommandOk && r == "fast_player_updates takes true or false, not \"maybe\"." && UpdatesOn, r);
        r = Command(admin, "featherlab", "set", "bogus", "1");
        Check(!LastCommandOk && r == "There is no setting \"bogus\". \"featherlab set\" lists them.", r);
        r = Command(admin, "featherlab", "set", "body_cleanup", "1");
        Check(!LastCommandOk, "a section is not a setting");
        r = Command(admin, "featherlab", "set", "fast_player_updates", "false", "rest_idle_effects", "false", "body_cleanup.max_count", "13");
        Check(LastCommandOk && r.StartsWith("fast_player_updates is now false, rest_idle_effects is now false, body_cleanup.max_count is now 13, until the next restart or config reload (config.yml is unchanged).") &&
              !UpdatesOn && !(bool)GetF(GetF(T("Core"), "Settings"), "RestIdleEffects") && (int)GetF(GetF(GetF(T("Core"), "Settings"), "Bodies"), "MaxCount") == 13, "several at once");
        r = Command(admin, "featherlab", "set", "fast_player_updates", "true", "rest_idle_effects", "perhaps");
        Check(!LastCommandOk && r == "rest_idle_effects takes true or false, not \"perhaps\". Nothing was changed." && !UpdatesOn, "one of them wrong: none is changed");
        r = Command(admin, "featherlab", "set", "fast_player_updates", "true", "rest_idle_effects");
        Check(!LastCommandOk && r.StartsWith("Usage: featherlab set <setting> <value>") && !UpdatesOn, "one without a value: none is changed");
        r = Command(admin, "featherlab", "set", "fast_player_updates", "true", "rest_idle_effects", "true");
        Check(LastCommandOk && UpdatesOn, "and back");
        r = Command(admin, "featherlab", "set", "fast_player_updates");
        Check(!LastCommandOk && r.StartsWith("Usage: featherlab set <setting> <value>"), "without a value: how to use it");
        Plug.LoadConfigs();
        Check((int)GetF(GetF(GetF(T("Core"), "Settings"), "Bodies"), "MaxCount") == 30 && (double)GetF(GetF(T("Core"), "Settings"), "StaticToysAfter") == 10, "a config reload brings config.yml's values back");
    }

    // ---- a game update changed the code (the set whose stand-ins have code of their own) ------------------------------------------------------------

    static void OtherCode()
    {
        Console.WriteLine("== a game update changed the methods FeatherLab takes the place of");
        Start(NoCleanup, false);
        Action<NetworkWriter, FpcPositionMessage> own = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own, "player updates: the game's own code keeps running");
        Check(LoggedCount("fast_player_updates is off: FpcServerPositionDistributor.WriteAll is not the code this FeatherLab was written for (") == 1, "one warning that says which method");
        var fog = new FogControl();
        EffectPlayer(fog);
        Run(5);
        Check(fog.enabled && LoggedCount("rest_idle_effects is off until the next restart: StatusEffectBase.Update is not the code this FeatherLab was written for (") == 1, "idle effects: left as they are, with a warning");
        var toy = new AdminToy();
        Run(80);
        Check(toy.IsStatic && toy.FakeBase.enabled && LoggedCount("Static toys stay switched on on the server: AdminToyBase.LateUpdate is not the code") == 1, "static toys: still made static, but not switched off");
        Check(Status().Contains("Player updates: the game's own (FpcServerPositionDistributor.WriteAll is not the code"), Line(Status(), "Player updates"));
        Check(LoggedCount("[WARN] [FeatherLab] rest_idle_doors is off until the next restart: BasicDoor.TargetStateChanged is not the code this FeatherLab was written for (") == 1 && Status().Contains("Doors and lockers: animated in every frame (BasicDoor.TargetStateChanged is not the code"),
              Line(Status(), "Doors and lockers"));
        Check(LoggedCount("[WARN] [FeatherLab] rest_unseen_players and player_animation_every_frames are off until the next restart: HitboxIdentity.IsEnemy is not the code this FeatherLab was written for (") == 1, Line(Status(), "Players' animation"));
        Check(LoggedCount("[INFO] [FeatherLab] skip_server_visuals leaves something on: ") == 4 && LoggedCount("skip_server_visuals leaves something on: UnityEngine.Canvas was not found.") == 1 && !Logged("on the server failed"),
              "what the server does for looks: left on, one line for each thing");
        Check(Status().Contains("  Also off: 0 screens and 0 turning parts on the map, 0 gun skins, 0 screen effects."), Line(Status(), "  Also off"));
    }
}

// ---- with Harmony: object updates, other plugins' patches ---------------------------------------------------------------------------------------------
public static partial class Harness
{
    sealed class Part : NetworkBehaviour { }

    /// <summary>One of two copies of the same network world: one is sent by Mirror's own code, the other by FeatherLab's.</summary>
    sealed class NetWorld
    {
        public readonly List<NetworkIdentity> Objects = new List<NetworkIdentity>();
        public readonly List<NetworkConnectionToClient> Players = new List<NetworkConnectionToClient>();
        uint _next = 1;
        bool _server;

        public NetworkIdentity Spawn(System.Random r)
        {
            var id = new NetworkIdentity { FakeNetId = _next++ };
            if (_server) NetworkServer.spawned.Add(id.netId, id);
            id.FakeParts = Enumerable.Range(0, r.Next(1, 5)).Select(i => (NetworkBehaviour)new Part
            {
                FakeIdentity = id,
                syncMode = r.Next(4) == 0 ? SyncMode.Owner : SyncMode.Observers,
                syncDirection = r.Next(6) == 0 ? SyncDirection.ClientToServer : SyncDirection.ServerToClient,
                syncInterval = r.Next(3) == 0 ? 0.1f : 0f,
            }).ToArray();
            if (r.Next(3) == 0 && Players.Count > 0) id.FakeOwner = Players[r.Next(Players.Count)];
            foreach (NetworkConnectionToClient c in Players) if (r.Next(5) > 0) id.FakeAddObserver(c);
            Objects.Add(id);
            return id;
        }

        public void Mutate(System.Random r)
        {
            foreach (NetworkIdentity id in Objects)
                foreach (NetworkBehaviour p in id.FakeParts)
                {
                    if (r.Next(20) > 0) continue;
                    p.FakeValue = r.Next();
                    p.SetSyncVarDirtyBit(1);
                }
            // Often in the same frame: then the number of objects stays what it was.
            bool both = r.Next(12) == 0;
            if (r.Next(12) == 0 || both) Spawn(r);
            if ((r.Next(12) == 0 || both) && Objects.Count > 3)
            {
                NetworkIdentity gone = Objects[r.Next(Objects.Count)];
                Objects.Remove(gone);
                // A clean destroy, or (rarely) an object destroyed behind Mirror's back: it stays in the players' lists.
                bool clean = r.Next(4) > 0;
                if (clean) foreach (NetworkConnectionToClient c in Players) c.observing.Remove(gone);
                if (_server && (clean || r.Next(2) == 0)) NetworkServer.spawned.Remove(gone.netId);
                else if (!_server && !clean) r.Next(2);
                gone.FakeDestroyed = true;
            }
        }

        /// <summary>This world is the server's: Mirror's lists of objects and of players are its own from now on, and change only when it does.</summary>
        public void Enter()
        {
            _server = true;
            NetworkServer.spawned.Clear();
            foreach (NetworkIdentity id in Objects) NetworkServer.spawned.Add(id.netId, id);
            NetworkServer.connections.Clear();
            foreach (NetworkConnectionToClient c in Players)
            {
                c.isReady = true;
                NetworkServer.connections[c.connectionId] = c;
            }
        }

        /// <summary>One frame, as FeatherLab does it. The number of players Mirror's own code was run for.</summary>
        public int Frames(int count, Action before = null)
        {
            int own = 0;
            for (int f = 0; f < count; f++)
            {
                if (before != null) before();
                Frame(1.0 / 60);
                foreach (NetworkConnectionToClient c in Players)
                {
                    var prefix = (Func<NetworkConnectionToClient, bool>)Delegate.CreateDelegate(typeof(Func<NetworkConnectionToClient, bool>), ((Type)Harness.Objects).GetMethod("Broadcast", All));
                    if (!prefix(c)) continue;
                    own++;
                    BroadcastMethod.Invoke(null, new object[] { c });
                }
            }
            return own;
        }

        public string Sent()
        {
            string s = string.Join("\n", Players.Select(c => c.connectionId + ": " + string.Join(" ", c.Sent.OrderBy(x => x, StringComparer.Ordinal).ToArray())).ToArray());
            foreach (NetworkConnectionToClient c in Players) c.Sent.Clear();
            return s;
        }
    }

    static MethodInfo BroadcastMethod { get { return typeof(NetworkServer).GetMethod("BroadcastToConnection", All); } }
    static void Broadcast(NetworkConnectionToClient c) { HarmonyType.GetMethod("FakeRun").Invoke(null, new object[] { BroadcastMethod, new object[] { c } }); }
    static object Objects { get { return T("ObjectUpdates"); } }
    static bool ObjectsOn { get { return (bool)GetF(Objects, "On"); } }
    static System.Collections.IList PrefixesOn(MethodBase m)
    {
        var state = (System.Collections.IDictionary)HarmonyType.GetField("State").GetValue(null);
        return state.Contains(m) ? (System.Collections.IList)GetF(state[m], "Prefixes") : new object[0];
    }

    static object NewHarmony(string id) { return Activator.CreateInstance(HarmonyType, id); }
    static void PatchAs(string id, MethodBase target, MethodInfo prefix)
    {
        object method = Activator.CreateInstance(HarmonyType.Assembly.GetType("HarmonyLib.HarmonyMethod"), prefix);
        HarmonyType.GetMethod("Patch").Invoke(NewHarmony(id), new object[] { target, method, null, null, null });
    }
    static void UnpatchAs(string id, MethodBase target, MethodInfo prefix) { HarmonyType.GetMethod("Unpatch").Invoke(NewHarmony(id), new object[] { target, prefix }); }
    public static bool OtherPrefix() { return true; }
    static MethodInfo Other { get { return typeof(Harness).GetMethod("OtherPrefix"); } }

    static void ObjectUpdatesTest()
    {
        Console.WriteLine("== object updates: compared with Mirror's own code");
        Start(NoCleanup, false);
        Check(Transparent && ObjectsOn && PrefixesOn(BroadcastMethod).Count == 1, "on by default with Harmony, and transparent (" + GetF(Objects, "Why") + ")");
        string wrong = null;
        int frames = 0, messages = 0, spared = 0;
        object versionOf = GetF(Objects, "_versionOf");
        Check(versionOf != null && !(bool)GetF(Objects, "_always"), "it can tell from Mirror's list of objects whether one came or went");
        for (int seed = 1; seed <= 40 && wrong == null; seed++)
        {
            var a = new NetWorld(); var b = new NetWorld();
            var ra = new System.Random(seed); var rb = new System.Random(seed);
            foreach (var kv in new[] { Tuple.Create(a, ra), Tuple.Create(b, rb) })
            {
                for (int i = 0; i < 1 + seed % 12; i++) kv.Item1.Players.Add(new NetworkConnectionToClient(i));
                for (int i = 0; i < 60; i++) kv.Item1.Spawn(kv.Item2);
            }
            NetworkConnection.RecordSent = true;
            b.Enter();
            // Some servers without the number that tells that an object was added: the list is read in every frame.
            if (seed % 8 == 0) { SetF(Objects, "_versionOf", null); SetF(Objects, "_always", true); }
            for (int f = 0; f < 150 && wrong == null; f++)
            {
                Frame(1.0 / 60);
                a.Mutate(ra); b.Mutate(rb);
                foreach (NetworkConnectionToClient c in a.Players) BroadcastMethod.Invoke(null, new object[] { c });
                string mirror = a.Sent();
                foreach (NetworkConnectionToClient c in b.Players) Broadcast(c);
                string ours = b.Sent();
                if (ours != mirror) wrong = "server " + seed + ", frame " + f + ":\n" + FirstDifference(mirror, ours);
                messages += mirror.Split('@').Length - 1;
                frames++;
            }
            NetworkConnection.RecordSent = false;
            if (seed % 8 == 0) { SetF(Objects, "_versionOf", versionOf); SetF(Objects, "_always", false); }
            if (!ObjectsOn) wrong = wrong ?? "turned itself off: " + GetF(Objects, "Why");
            if ((bool)GetF(Objects, "_always") || (int)GetF(Objects, "_missing") + (int)GetF(Objects, "_foreign") > 0) wrong = wrong ?? "something was missing in the list";
            spared = a.Objects.Sum(o => o.FakeParts.Sum(p => p.Serialized)) - b.Objects.Sum(o => o.FakeParts.Sum(p => p.Serialized));
            if (spared != 0) wrong = wrong ?? "objects were written a different number of times";
        }
        Check(wrong == null, wrong ?? "40 random servers, " + frames + " frames, " + messages + " object updates: every player receives the same");
        Check(NetworkWriterPool.Out == 0, "every pooled writer was returned");

        // An object destroyed behind Mirror's back: Mirror reports it for one player after the other, a second apart.
        var quiet = new NetWorld();
        var rq = new System.Random(3);
        for (int i = 0; i < 30; i++) quiet.Players.Add(new NetworkConnectionToClient(i));
        for (int i = 0; i < 500; i++) quiet.Spawn(rq);
        quiet.Enter();
        quiet.Objects[7].FakeDestroyed = true;
        UnityEngine.Debug.Lines.Clear();
        int held = quiet.Players.Count(c => c.observing.Contains(quiet.Objects[7]));
        int ownPasses = quiet.Frames(30 * 60);
        Check(held > 10 && ownPasses == held && UnityEngine.Debug.Lines.Count == held, "an object destroyed behind Mirror's back: in 30 seconds Mirror's own code ran once for each of the " + held + " of 30 players who have it and reported it (" +
              ownPasses + " times, " + UnityEngine.Debug.Lines.Count + " lines), and for nobody else");
        quiet.Objects[7].FakeDestroyed = false;
        string status = Line(Status(), "Object updates");
        Check(status == "Object updates: FeatherLab's, 0.0 of 500 objects changed per frame.", status);

        for (int i = 0; i < 1000; i++) quiet.Spawn(rq);
        foreach (NetworkIdentity id in quiet.Objects) foreach (NetworkConnectionToClient c in quiet.Players) id.FakeAddObserver(c);
        var mirrors = (Action<NetworkConnectionToClient>)Delegate.CreateDelegate(typeof(Action<NetworkConnectionToClient>), BroadcastMethod);
        var featherlabs = (Func<NetworkConnectionToClient, bool>)Delegate.CreateDelegate(typeof(Func<NetworkConnectionToClient, bool>), ((Type)Objects).GetMethod("Broadcast", All));
        var watch = new Stopwatch();
        double slow = 0;
        var quick = new List<double>();
        int own = 0;
        for (int f = 0; f < 480; f++)
        {
            Frame(1.0 / 60);
            watch.Restart(); foreach (NetworkConnectionToClient c in quiet.Players) mirrors(c); if (f >= 240) slow += watch.Elapsed.TotalMilliseconds / 240;
            watch.Restart(); foreach (NetworkConnectionToClient c in quiet.Players) if (featherlabs(c)) { own++; mirrors(c); } if (f >= 240) quick.Add(watch.Elapsed.TotalMilliseconds);
        }
        quick.Sort();
        Check(own == 0, "Mirror's own way through everything for everybody never runs");
        Console.WriteLine("  note  30 players, 1,500 objects, one frame: Mirror's way " + slow.ToString("0.000") + " ms, FeatherLab's " + quick[120].ToString("0.000") + " ms, and " + quick[quick.Count - 4].ToString("0.000") +
                          " ms in the frame a second in which it looks at everything (in this test rig, not on a server)");
        Check(quick[120] < slow / 20 && quick[quick.Count - 4] < slow, "far less work than Mirror's way, in every frame");

        // Something the list cannot know: an object's parts are replaced (Mirror does that only before an object is spawned).
        NetworkConnection.RecordSent = true;
        NetworkIdentity odd = quiet.Objects[11];
        Action replace = () =>
        {
            odd.FakeParts = new NetworkBehaviour[] { new Part { FakeIdentity = odd, FakeValue = 5 } };
            odd.FakeParts[0].SetSyncVarDirtyBit(1);
        };
        var late = new List<int>();
        for (int time = 0; time < 5; time++)
        {
            quiet.Frames(7);
            quiet.Sent();
            replace();
            int f = 0;
            while (quiet.Players.All(c => c.Sent.Count == 0) && f < 1000) { quiet.Frames(1); f++; }
            late.Add(quiet.Players.All(c => c.Sent.Count == 1) ? f : 9999);
        }
        Check(late.Take(3).All(f => f <= 60) && late.Take(3).Max() > 1 && late[3] == 1 && late[4] == 1 &&
              LoggedCount("[INFO] [FeatherLab] fast_object_updates reads its list of the network objects in every frame from now on: something was missing in it 3 times (it was found and sent within a second).") == 1 && NoWarnings(),
              "parts replaced behind its back: sent to everybody within a second (after " + string.Join(", ", late.Take(3).Select(f => f.ToString()).ToArray()) + " frames), and at once from the third time on");
        quiet.Sent();

        // Nobody is connected any more: the list lets go of the objects.
        Check((int)GetF(Objects, "_count") > 1500, "the list holds the parts of all objects");
        Run(2.5);
        Check((int)GetF(Objects, "_count") == 0 && ((NetworkBehaviour[])GetF(Objects, "_parts")).All(x => (object)x == null) && ((NetworkIdentity[])GetF(Objects, "_owners")).All(x => (object)x == null), "nobody connected: the list is empty, an old map does not stay in memory");
        quiet.Objects[3].FakeParts[0].FakeValue = 9;
        quiet.Objects[3].FakeParts[0].syncMode = SyncMode.Observers;
        quiet.Objects[3].FakeParts[0].syncDirection = SyncDirection.ServerToClient;
        quiet.Objects[3].FakeParts[0].SetSyncVarDirtyBit(1);
        quiet.Frames(1);
        Check(quiet.Players.All(c => c.Sent.Count == 1), "and it works at once when somebody is");
        quiet.Sent();

        // Objects the players have that Mirror's own list does not: nothing FeatherLab can know at once, so Mirror does the work again.
        NetworkIdentity lost = quiet.Objects[12];
        lost.FakeParts = new NetworkBehaviour[] { new Part { FakeIdentity = lost, FakeValue = 6 } };
        NetworkServer.spawned.Remove(lost.netId);
        var waits = new List<int>();
        for (int time = 0; time < 5; time++)
        {
            quiet.Sent();
            lost.FakeParts[0].SetSyncVarDirtyBit(1);
            int f = 0;
            while (quiet.Players.All(c => c.Sent.Count == 0) && f < 1000) { quiet.Frames(1); f++; }
            waits.Add(quiet.Players.All(c => c.Sent.Count == 1) ? f : 9999);
        }
        Check(waits.Take(3).All(f => f <= 60) && waits[3] == 1 && waits[4] == 1 && !ObjectsOn &&
              LoggedCount("[WARN] [FeatherLab] fast_object_updates is off until the next restart: players have network objects that Mirror's own list of them does not have. Mirror's own code does the work, as without FeatherLab.") == 1,
              "an object that is missing in Mirror's own list: sent to everybody within a second (after " + string.Join(", ", waits.Take(3).Select(f => f.ToString()).ToArray()) + " frames), and after the third time Mirror does all of it itself");
        quiet.Sent();
        NetworkConnection.RecordSent = false;
        Frame(1.0 / 60);
        Check(PrefixesOn(BroadcastMethod).Count == 0 && ((NetworkIdentity[])GetF(Objects, "_owners")).All(x => (object)x == null), "the patch is removed, and the list is empty");

        Start(NoCleanup, false);
        // A failure while looking for changes: Mirror does the whole frame.
        var bad = new NetWorld();
        for (int i = 0; i < 3; i++) bad.Players.Add(new NetworkConnectionToClient(i));
        NetworkIdentity one = bad.Spawn(new System.Random(1));
        foreach (NetworkConnectionToClient c in bad.Players) one.FakeAddObserver(c);
        bad.Enter();
        one.FakeParts = new NetworkBehaviour[] { new Part { FakeIdentity = one, FakeValue = 5 } };
        one.FakeParts[0].SetSyncVarDirtyBit(1);
        NetworkServer.spawned[999] = one;
        SetF(Objects, "Changed", GetF(Objects, "Changed"));
        NetworkConnection.RecordSent = true;
        SetF(Objects, "_serialize", (Func<NetworkIdentity, NetworkConnectionToClient, NetworkWriter>)((i, c) => { throw new InvalidOperationException("fake Mirror failure"); }));
        for (int f = 0; f < 3; f++) { Frame(1.0 / 60); foreach (NetworkConnectionToClient c in bad.Players) Broadcast(c); one.FakeParts[0].SetSyncVarDirtyBit(1); }
        Check(!ObjectsOn && LoggedCount("fast_object_updates is off until the next restart: it failed (InvalidOperationException") == 1, "Mirror's code fails three times when FeatherLab calls it: off until the next restart, one warning");
        bad.Sent();
        Frame(1.0 / 60);
        Check(PrefixesOn(BroadcastMethod).Count == 0, "and its patch is removed in the next frame");
        foreach (NetworkConnectionToClient c in bad.Players) Broadcast(c);
        Check(bad.Players.All(c => c.Sent.Count == 1), "from then on Mirror sends everything itself");
        NetworkConnection.RecordSent = false;

        Start(NoCleanup, false);
        Check(ObjectsOn, "a fresh start");
        Reload(c => SetF(c, "FastObjectUpdates", false));
        Check(!ObjectsOn && PrefixesOn(BroadcastMethod).Count == 0 && Status().Contains("Object updates: the game's own (fast_object_updates is off)."), "turned off by a reload: patch removed");
        Reload(c => { });
        Check(ObjectsOn && PrefixesOn(BroadcastMethod).Count == 1, "and on again");
        Plug.Disable(); Plug = null;
        Check(PrefixesOn(BroadcastMethod).Count == 0, "plugin disabled: patch removed");
        Check(!HarmonyCalls.Any(c => c.StartsWith("UnpatchAll")), "never UnpatchAll");
    }

    static void PatchedByOthers()
    {
        Console.WriteLine("== other plugins that patch the same methods with Harmony");
        MethodInfo visible = typeof(FpcServerPositionDistributor).GetMethod("GetVisibleRole"), dirty = typeof(NetworkBehaviour).GetMethod("IsDirty"), update = typeof(StatusEffectBase).GetMethod("Update", All);
        Action<NetworkWriter, FpcPositionMessage> own = FpcMessagesReadersWriters.WriteFpcPositionMessage;
        PatchAs("some.plugin", visible, Other);
        Start(NoCleanup, false);
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own && LoggedCount("fast_player_updates is off until the next restart: another plugin (some.plugin) changes FpcServerPositionDistributor.GetVisibleRole") == 1,
            "a plugin that changes the game's visible-role rule before FeatherLab starts: FeatherLab leaves the player updates to the game, whose code the plugin changed");
        Check(ObjectsOn, "the object updates are another matter: on");
        UnpatchAs("some.plugin", visible, Other);
        Start(NoCleanup, false);
        Check(UpdatesOn && ObjectsOn, "without it: both on");
        Run(5);
        Check(UpdatesOn && ObjectsOn, "FeatherLab's own patches do not count as another plugin's");
        PatchAs("late.plugin", visible, Other);
        Run(40);
        Check(!UpdatesOn && Writer<FpcPositionMessage>.write == own && LoggedCount("another plugin (late.plugin) changes FpcServerPositionDistributor.GetVisibleRole") == 1, "a plugin that patches it later: noticed within half a minute");
        PatchAs("late.plugin", dirty, Other);
        Run(10);
        Check(!ObjectsOn && PrefixesOn(BroadcastMethod).Count == 0 && LoggedCount("fast_object_updates is off until the next restart: another plugin (late.plugin) changes Mirror's NetworkBehaviour.IsDirty") == 1, "the same for Mirror's code");
        UnpatchAs("late.plugin", visible, Other);
        UnpatchAs("late.plugin", dirty, Other);
        Start(NoCleanup, false);
        var fog = new FogControl();
        EffectPlayer(fog);
        EffectFrames(5);
        Check(!fog.enabled, "idle effects at rest");
        PatchAs("late.plugin", update, Other);
        EffectFrames(12);
        Check(fog.enabled && LoggedCount("rest_idle_effects is off until the next restart: another plugin (late.plugin) changes StatusEffectBase.Update") == 1, "a plugin patches the effects' Update: every component is on again");
        UnpatchAs("late.plugin", update, Other);
        // EXILED's own event for effects sits in ForceIntensity (its Harmony name counts up with every reload).
        MethodInfo force = typeof(StatusEffectBase).GetMethod("ForceIntensity", All);
        PatchAs("exiled.events.3", force, Other);
        Start(NoCleanup, false);
        fog = new FogControl();
        EffectPlayer(fog);
        EffectFrames(5);
        bool rested = !fog.enabled;
        fog.ForceIntensity(2);
        bool woke = fog.enabled;
        fog.ForceIntensity(0);
        EffectFrames(20);
        Check(rested && woke && !fog.enabled && NoWarnings(), "EXILED's patch of how an effect is given does not bother it: at rest, on when it is given, and at rest again");
        UnpatchAs("exiled.events.3", force, Other);
        PatchAs("exiled.eventsmaybe", force, Other);
        EffectFrames(12);
        Check(LoggedCount("rest_idle_effects is off until the next restart: another plugin (exiled.eventsmaybe) changes StatusEffectBase.ForceIntensity") == 1, "a plugin whose name only begins like EXILED's is another plugin");
        UnpatchAs("exiled.eventsmaybe", force, Other);
        // Hypothermia: EXILED's fix for SCP-106 on 14.2 is known, any other change is not.
        MethodInfo cold = typeof(Hypothermia).GetMethod("Update", All), exposure = typeof(Hypothermia).GetMethod("UpdateExposure", All);
        PatchAs("exiled.events.4", cold, Other);
        Start(NoCleanup, false);
        fog = new FogControl();
        Hypothermia chill = Hypothermia.Fake();
        EffectPlayer(fog, chill, new Vitality(), new SpawnProtected(), new RainbowTaste()).roleManager.FakeRole = new FakeFpcRole();
        EffectFrames(20);
#if SL15
        Check(chill.enabled && !fog.enabled && NoWarnings() && LoggedCount("[INFO] [FeatherLab] rest_idle_effects leaves Hypothermia on: another plugin (exiled.events.4) changes Hypothermia.Update.") == 1, "a patch of hypothermia that is not known (EXILED has none for 15.0): that effect runs in every frame, the others rest");
        UnpatchAs("exiled.events.4", cold, Other);
        Start(NoCleanup, false);
        fog = new FogControl();
        chill = Hypothermia.Fake();
        EffectPlayer(fog, chill, new Vitality(), new SpawnProtected(), new RainbowTaste()).roleManager.FakeRole = new FakeFpcRole();
        EffectFrames(20);
        Check(!chill.enabled, "without it: at rest");
#else
        Check(!chill.enabled && !fog.enabled && NoWarnings() && !Logged("leaves Hypothermia on"), "EXILED's patch of hypothermia: at rest all the same");
#endif
        PatchAs("cold.plugin", exposure, Other);
        EffectFrames(12);
        Check(chill.enabled && !fog.enabled && NoWarnings() && LoggedCount("[INFO] [FeatherLab] rest_idle_effects leaves Hypothermia on: another plugin (cold.plugin) changes Hypothermia.UpdateExposure.") == 1, "another plugin's patch: that effect runs in every frame again, the others rest");
        UnpatchAs("cold.plugin", exposure, Other);
#if !SL15
        UnpatchAs("exiled.events.4", cold, Other);
#endif

        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        List<Twin> twins = Map(6, 0, 0, 0);
        RunDoors();
        Run(20);
        MethodInfo changed = typeof(Interactables.Interobjects.BasicDoor).GetMethod("TargetStateChanged", All);
        int resting = DoorsAtRest;
        PatchAs("door.plugin", changed, Other);
        Run(12);
        Check(resting > 0 && twins.All(t => t.Watched.Animator.enabled) && LoggedCount("rest_idle_doors is off until the next restart: another plugin (door.plugin) changes BasicDoor.TargetStateChanged. Every door is animated in every frame again, as without FeatherLab.") == 1,
              "a plugin patches how doors open: every door is animated again");
        UnpatchAs("door.plugin", changed, Other);

        MethodInfo rules = typeof(HitboxIdentity).GetMethod("IsDamageable", new[] { typeof(Team), typeof(Team) }), culling = typeof(PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers.CullingSubcontroller).GetMethod("LateUpdate", All);
        Start(NoCleanup);
        NewPlayer(Kind.Host);
        Walker one = Walk(RoleTypeId.ClassD, Team.ClassD, V(0, 0, 0)), two = Walk(RoleTypeId.ClassD, Team.ClassD, V(5, 0, 0)), three = Walk(RoleTypeId.ClassD, Team.ClassD, V(300, 0, 0));
        RunWalkers();
        // On 15.0 one of them at a time is kept awake at first, to see whether its animation goes on properly at a lower rate.
        Run(16);
        for (int i = 0; i < 40 && PlayersAtRest < 3; i++) Run(0.1);
        Check(PlayersAtRest == 3, "three Class-D rest");
        PatchAs("rules.plugin", rules, Other);
        Run(14);
        Check(PlayersAtRest == 1 && Animated(one, two) && AtRest(three) && NoWarnings(), "a plugin has its own rules for who can hurt whom: everybody near counts, whoever is alone rests");
        UnpatchAs("rules.plugin", rules, Other);
        Run(14);
        Check(PlayersAtRest == 3, "without it: as before");
        PatchAs("model.plugin", culling, Other);
        Run(12);
        Check(PlayersAtRest == 0 && LoggedCount("rest_unseen_players and player_animation_every_frames are off until the next restart: another plugin (model.plugin) changes CullingSubcontroller.LateUpdate. The players are animated as without FeatherLab.") == 1 && Animated(one, two, three),
              "a plugin patches the models' animation: FeatherLab leaves it alone");
        UnpatchAs("model.plugin", culling, Other);

        MethodInfo bones = typeof(PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers.SecondaryRigsSubcontroller).GetMethod("MatchAll");
        PatchAs("skin.plugin", bones, Other);
        Start(NoCleanup);
        NewPlayer(Kind.Host);
        var rigs = Rigs(Walk(RoleTypeId.ClassD, Team.ClassD, V(0, 0, 0)), 49, 3);
        var glow = new PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers.GlowInTheDarkSubcontroller();
        Walkers[0].Model.FakeChildren.Add(glow);
        ServerEvents.RaiseWaitingForPlayers();
        RunWalkers();
        Run(3);
        Check(rigs.FakeBones.Length == 49 && !glow.enabled && NoWarnings(), "a plugin patches the copied bones: they are left alone, the rest is switched off");
        UnpatchAs("skin.plugin", bones, Other);
        LoopAtStart = null;
        Plug.Disable(); Plug = null;
    }
}
