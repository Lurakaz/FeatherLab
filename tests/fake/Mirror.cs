// Fake Mirror for the FeatherLab harness (same public members as the game's build). What each player's game would hold is tracked
// per connection (observing), with the spawn and hide messages it would get. The bodies that only say "throw Missing.Body" are
// replaced by the server's own Mirror code when the harness is built (graft/Graft.cs): who observes an object is decided by the
// real NetworkServer.RebuildObservers, InterestManagement.Rebuild, NetworkIdentity.AddObserver and SpawnObserversForConnection.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace Mirror
{
    static class Missing
    {
        public static Exception Body { get { return new NotImplementedException("the harness was built without the game's Mirror (graft)"); } }
    }

    public interface NetworkMessage { }
    public enum SyncDirection { ServerToClient, ClientToServer }
    public enum SyncMode { Observers, Owner }

    public abstract class SyncObject
    {
        public abstract void ClearChanges();
    }

    public abstract class NetworkBehaviour : UnityEngine.MonoBehaviour
    {
#if !NO_SYNCINTERVAL
        public float syncInterval;
#else
        internal float syncInterval;
#endif
        public SyncDirection syncDirection;
        public SyncMode syncMode;
        internal double lastSyncTime;
        internal ulong syncObjectDirtyBits;
        protected readonly List<SyncObject> syncObjects = new List<SyncObject>();
        protected ulong syncVarDirtyBits { get; private set; }
        public NetworkIdentity FakeIdentity;
        public NetworkIdentity netIdentity { get { return FakeIdentity; } }
        public uint FakeNetId;
        public bool FakeLocal;
        public NetworkConnectionToClient FakeConnection;
        public uint netId { get { return (object)FakeIdentity != null ? FakeIdentity.FakeNetId : FakeNetId; } }
        public bool isLocalPlayer { get { return FakeLocal; } }
        public NetworkConnectionToClient connectionToClient { get { return FakeConnection; } }
        public void SetSyncVarDirtyBit(ulong dirtyBit) { syncVarDirtyBits |= dirtyBit; }

        /// <summary>Harness: what OnSerialize writes for this part.</summary>
        public int FakeValue, Serialized;
        public Exception FakeThrowOnSerialize;
        public virtual void OnSerialize(NetworkWriter writer, bool initialState)
        {
            Serialized++;
            if (FakeThrowOnSerialize != null) throw FakeThrowOnSerialize;
            writer.WriteUInt((uint)FakeValue);
        }

#if GRAFTED
        public bool IsDirty() { throw Missing.Body; }
        public void ClearAllDirtyBits() { throw Missing.Body; }
        internal void Serialize(NetworkWriter writer, bool initialState) { throw Missing.Body; }
#endif
    }

    public struct NetworkIdentitySerialization
    {
        public int tick;
        public NetworkWriter ownerWriter;
        public NetworkWriter observersWriter;
    }

    public sealed class NetworkIdentity : UnityEngine.MonoBehaviour
    {
        public readonly Dictionary<int, NetworkConnectionToClient> observers = new Dictionary<int, NetworkConnectionToClient>();
        public Visibility visible;
        public uint FakeNetId;
        public uint netId { get { return FakeNetId; } }
        public ulong sceneId;
        public NetworkConnectionToClient FakeOwner;
        public NetworkConnectionToClient connectionToClient { get { return FakeOwner; } }
        public NetworkBehaviour[] FakeParts = new NetworkBehaviour[0];
        public NetworkBehaviour[] NetworkBehaviours { get { return FakeParts; } }
        private NetworkIdentitySerialization lastSerialization = new NetworkIdentitySerialization { ownerWriter = new NetworkWriter(), observersWriter = new NetworkWriter() };
        private void ValidateComponents() { }
        private static bool IsDirty(ulong mask, int index) { return (mask & (ulong)(uint)(1 << (index & 31))) != 0; }
#if GRAFTED
        internal NetworkIdentitySerialization GetServerSerializationAtTick(int tick) { throw Missing.Body; }
        internal void SerializeServer(bool initialState, NetworkWriter ownerWriter, NetworkWriter observersWriter) { throw Missing.Body; }
        private ValueTuple<ulong, ulong> ServerDirtyMasks(bool initialState) { throw Missing.Body; }
        internal void AddObserver(NetworkConnectionToClient conn) { throw Missing.Body; }
        internal void ClearAllComponentsDirtyBits() { throw Missing.Body; }
#else
        // Mirror: a connection already observing is skipped.
        internal void AddObserver(NetworkConnectionToClient conn)
        {
            if (observers.ContainsKey(conn.connectionId)) return;
            observers[conn.connectionId] = conn;
            conn.AddToObserving(this);
        }
#endif
        public void FakeAddObserver(NetworkConnectionToClient conn) { AddObserver(conn); }
    }

    public enum Visibility
    {
        Default,
        ForceHidden,
        ForceShown,
    }

    public class NetworkWriter
    {
        public int Position;
        internal byte[] buffer = new byte[64];
        void Ensure(int size) { if (buffer.Length < size) Array.Resize(ref buffer, Math.Max(size, buffer.Length * 2)); }
        public void WriteByte(byte value) { Ensure(Position + 1); buffer[Position++] = value; }
        public void WriteBytes(byte[] array, int offset, int count)
        {
            Ensure(Position + count);
            Array.Copy(array, offset, buffer, Position, count);
            Position += count;
        }
        public ArraySegment<byte> ToArraySegment() { return new ArraySegment<byte>(buffer, 0, Position); }
        public byte[] ToArray() { var a = new byte[Position]; Array.Copy(buffer, a, Position); return a; }
        public void Write<T>(T value)
        {
            Action<NetworkWriter, T> write = Writer<T>.write;
            if (write == null) UnityEngine.Debug.LogError("No writer found for " + typeof(T));
            else write(this, value);
        }
    }

    public sealed class NetworkWriterPooled : NetworkWriter, IDisposable
    {
        public void Dispose() { NetworkWriterPool.Return(this); }
    }

    public static class NetworkWriterPool
    {
        static readonly Stack<NetworkWriterPooled> Free = new Stack<NetworkWriterPooled>();
        public static int Out;
        public static NetworkWriterPooled Get()
        {
            Out++;
            NetworkWriterPooled w = Free.Count > 0 ? Free.Pop() : new NetworkWriterPooled();
            w.Position = 0;
            return w;
        }
        public static void Return(NetworkWriterPooled writer)
        {
            Out--;
            if (Free.Contains(writer)) throw new InvalidOperationException("a writer was returned twice");
            Free.Push(writer);
        }
    }

    public static class Writer<T>
    {
        public static Action<NetworkWriter, T> write;
    }

    public static class NetworkWriterExtensions
    {
        public static void WriteShort(this NetworkWriter writer, short value) { WriteUShort(writer, (ushort)value); }
        public static void WriteUShort(this NetworkWriter writer, ushort value) { writer.WriteByte((byte)value); writer.WriteByte((byte)(value >> 8)); }
        public static void WriteUInt(this NetworkWriter writer, uint value) { WriteUShort(writer, (ushort)value); WriteUShort(writer, (ushort)(value >> 16)); }
        public static void WriteULong(this NetworkWriter writer, ulong value) { WriteUInt(writer, (uint)value); WriteUInt(writer, (uint)(value >> 32)); }
    }

    public static class Compression
    {
#if GRAFTED
        public static void CompressVarUInt(NetworkWriter writer, ulong value) { throw Missing.Body; }
#endif
    }

    public static class NetworkTime
    {
        public static double FakeTime;
        public static double localTime { get { return FakeTime; } }
        public static double time { get { return FakeTime; } }
    }

    public struct EntityStateMessage : NetworkMessage
    {
        public uint netId;
        public ArraySegment<byte> payload;
    }

    public struct ObjectSpawnStartedMessage : NetworkMessage { }
    public struct ObjectSpawnFinishedMessage : NetworkMessage { }

    public abstract class NetworkConnection
    {
        public readonly int connectionId;
        public bool isReady;
        /// <summary>Mirror: Time.time when the last message of this player came in.</summary>
        public float lastMessageTime;
        protected NetworkConnection(int id) { connectionId = id; }

        /// <summary>Harness: everything sent to this player, as "type: bytes".</summary>
        public readonly List<string> Sent = new List<string>();
        public static bool RecordSent;

        // Mirror: the message is written by the writer registered for its type, then batched.
        public void Send<T>(T message, int channelId = 0) where T : struct, NetworkMessage
        {
            using (NetworkWriterPooled writer = NetworkWriterPool.Get())
            {
                writer.Write(message);
                if (RecordSent) Sent.Add(typeof(T).Name + "@" + channelId + ": " + BitConverter.ToString(writer.ToArray()));
            }
        }
    }

    public class NetworkConnectionToClient : NetworkConnection
    {
        /// <summary>What this player's game holds (Mirror: observing).</summary>
        public readonly HashSet<NetworkIdentity> observing = new HashSet<NetworkIdentity>();
        public int SpawnMessages, HideMessages, DuplicateSpawns;
        public double FakeRtt = 0.05;
        public double rtt { get { return FakeRtt; } }
        public NetworkConnectionToClient(int id) : base(id) { }

        // Mirror: AddToObserving -> ShowForConnection -> spawn message (also when the game already holds the object).
        public void AddToObserving(NetworkIdentity identity)
        {
            if (!observing.Add(identity)) DuplicateSpawns++;
            SpawnMessages++;
        }

        // Mirror: RemoveFromObserving -> HideForConnection (unless the object is being destroyed).
        public void RemoveFromObserving(NetworkIdentity identity, bool isDestroyed)
        {
            observing.Remove(identity);
            if (!isDestroyed) HideMessages++;
        }
    }

    /// <summary>The host's own connection (SCP:SL's dedicated server is one).</summary>
    public class LocalConnectionToClient : NetworkConnectionToClient
    {
        public LocalConnectionToClient() : base(0) { }
    }

    public abstract class InterestManagementBase : UnityEngine.MonoBehaviour
    {
        /// <summary>Harness: how often the real SetHostVisibility would have switched an object's renderers.</summary>
        public static int HostVisibilityCalls;
        public static int EnableCalls;
        protected virtual void OnEnable() { EnableCalls++; }
        public virtual void Reset() { }
        public abstract bool OnCheckObserver(NetworkIdentity identity, NetworkConnectionToClient newObserver);
        public virtual void SetHostVisibility(NetworkIdentity identity, bool visible) { HostVisibilityCalls++; }
        public virtual void OnSpawned(NetworkIdentity identity) { }
        public virtual void OnDestroyed(NetworkIdentity identity) { }
        public abstract void Rebuild(NetworkIdentity identity, bool initialize);
    }

    public abstract class InterestManagement : InterestManagementBase
    {
        readonly HashSet<NetworkConnectionToClient> newObservers = new HashSet<NetworkConnectionToClient>();
        protected InterestManagement() { }
        public abstract void OnRebuildObservers(NetworkIdentity identity, HashSet<NetworkConnectionToClient> newObservers);

#if GRAFTED
        public override void Rebuild(NetworkIdentity identity, bool initialize) { newObservers.Clear(); throw Missing.Body; }
#else
        // Mirror's InterestManagement.Rebuild.
        public override void Rebuild(NetworkIdentity identity, bool initialize)
        {
            newObservers.Clear();
            if (identity.visible != Visibility.ForceHidden) OnRebuildObservers(identity, newObservers);
            bool changed = false;
            foreach (NetworkConnectionToClient conn in newObservers)
            {
                if (conn != null && conn.isReady && (initialize || !identity.observers.ContainsKey(conn.connectionId)))
                {
                    conn.AddToObserving(identity);
                    changed = true;
                }
            }
            foreach (NetworkConnectionToClient conn in identity.observers.Values)
            {
                if (!newObservers.Contains(conn))
                {
                    conn.RemoveFromObserving(identity, false);
                    changed = true;
                }
            }
            if (changed)
            {
                identity.observers.Clear();
                foreach (NetworkConnectionToClient conn in newObservers)
                    if (conn != null && conn.isReady) identity.observers[conn.connectionId] = conn;
            }
        }
#endif
    }

    public static class NetworkServer
    {
        public static readonly Dictionary<uint, NetworkIdentity> spawned = new Dictionary<uint, NetworkIdentity>();
#if !NO_TIMESAMPLE
        public static TimeSample earlyUpdateDuration;
        public static TimeSample lateUpdateDuration;
        public static TimeSample fullUpdateDuration;
#endif
        public static bool FakeHost;
        public static bool activeHost { get { return FakeHost; } }

        public static bool FakeActive = true;
        public static bool active { get { return FakeActive; } }
#if GRAFTED
        private static void BroadcastToConnection(NetworkConnectionToClient connection) { throw Missing.Body; }
        private static NetworkWriter SerializeForConnection(NetworkIdentity identity, NetworkConnectionToClient connection) { throw Missing.Body; }
#endif

        public static InterestManagementBase aoi;
        public static bool isLoadingScene;
        public static Dictionary<int, NetworkConnectionToClient> connections = new Dictionary<int, NetworkConnectionToClient>();
        public static LocalConnectionToClient localConnection { get; private set; }

        /// <summary>Harness: how often a visibility manager decided about an object (see the managers in AssemblyCSharp.cs).</summary>
        public static int RebuildCalls;

        static NetworkServer()
        {
            Writer<ObjectSpawnStartedMessage>.write = (w, m) => { };
            Writer<ObjectSpawnFinishedMessage>.write = (w, m) => { };
        }

        /// <summary>Harness: the dedicated server's own connection, which gets every object too.</summary>
        public static LocalConnectionToClient FakeLocal() { return localConnection = new LocalConnectionToClient { isReady = true }; }

#if GRAFTED
        public static void RebuildObservers(NetworkIdentity identity, bool initialize) { throw Missing.Body; }
#if NO_TIMESAMPLE
        // Harness: a Mirror that decides in a way FeatherLab does not know (this one is not replaced by the real code).
        private static void RebuildObserversDefault(NetworkIdentity identity, bool initialize)
        {
            if (!initialize || identity.visible == Visibility.ForceHidden) return;
            RebuildCalls++;
            AddAllReadyServerConnectionsToObservers(identity);
        }
#else
        private static void RebuildObserversDefault(NetworkIdentity identity, bool initialize) { throw Missing.Body; }
#endif
        internal static void AddAllReadyServerConnectionsToObservers(NetworkIdentity identity) { throw Missing.Body; }
        private static void SpawnObserversForConnection(NetworkConnectionToClient conn) { throw Missing.Body; }
#else
        // Mirror's NetworkServer.RebuildObservers.
        public static void RebuildObservers(NetworkIdentity identity, bool initialize)
        {
            if (aoi != null && identity.visible != Visibility.ForceShown)
            {
                aoi.Rebuild(identity, initialize);
            }
            else if (initialize && identity.visible != Visibility.ForceHidden)
            {
                foreach (NetworkConnectionToClient conn in connections.Values)
                    if (conn.isReady) identity.AddObserver(conn);
            }
        }

        // Mirror's NetworkServer.SpawnObserversForConnection.
        private static void SpawnObserversForConnection(NetworkConnectionToClient conn)
        {
            foreach (NetworkIdentity identity in spawned.Values)
            {
                if (identity.visible == Visibility.ForceShown) identity.AddObserver(conn);
                else if (identity.visible == Visibility.ForceHidden) continue;
                else if (aoi == null || aoi.OnCheckObserver(identity, conn)) identity.AddObserver(conn);
            }
        }
#endif

        /// <summary>Harness: the network objects (items) that exist, as Mirror's spawned list (kept apart from spawned, which the
        /// monitor counts).</summary>
        public static readonly List<NetworkIdentity> FakeObjects = new List<NetworkIdentity>();
        static uint _nextId = 1;

        // Mirror's NetworkServer.SpawnObject: OnSpawned, then RebuildObservers(initialize: true).
        public static void FakeSpawn(NetworkIdentity identity)
        {
            identity.FakeNetId = _nextId++;
            FakeObjects.Add(identity);
            if (aoi != null) aoi.OnSpawned(identity);
            RebuildObservers(identity, true);
        }

        // Mirror's NetworkServer.DestroyObject: OnDestroyed, then every observer drops the object.
        public static void FakeDestroy(NetworkIdentity identity)
        {
            FakeObjects.Remove(identity);
            if (aoi != null) aoi.OnDestroyed(identity);
            foreach (NetworkConnectionToClient conn in identity.observers.Values) conn.RemoveFromObserving(identity, true);
            identity.observers.Clear();
        }

        // Mirror's NetworkServer.SetClientReady (a player's game becomes ready): SpawnObserversForConnection.
        public static void FakeReady(NetworkConnectionToClient conn)
        {
            conn.isReady = true;
            var counted = new Dictionary<uint, NetworkIdentity>(spawned);
            spawned.Clear();
            foreach (NetworkIdentity identity in FakeObjects) spawned[identity.netId] = identity;
            try { SpawnObserversForConnection(conn); }
            finally
            {
                spawned.Clear();
                foreach (var kv in counted) spawned[kv.Key] = kv.Value;
            }
        }

        // Mirror's NetworkServer.SetClientNotReady (every player's when the server changes scenes): the player's game drops
        // every object (RemoveFromObservingsObservers); the connection stays.
        public static void FakeNotReady(NetworkConnectionToClient conn)
        {
            foreach (NetworkIdentity identity in conn.observing.ToList()) identity.observers.Remove(conn.connectionId);
            conn.observing.Clear();
            conn.isReady = false;
        }

        // Mirror: a player leaves (RemoveFromObservingsObservers, connection removed).
        public static void FakeDisconnect(NetworkConnectionToClient conn)
        {
            foreach (NetworkIdentity identity in conn.observing.ToList()) identity.observers.Remove(conn.connectionId);
            conn.observing.Clear();
            conn.isReady = false;
            connections.Remove(conn.connectionId);
        }

        public static void FakeReset()
        {
            isLoadingScene = false;
            connections.Clear();
            FakeObjects.Clear();
            localConnection = null;
            InterestManagementBase.HostVisibilityCalls = 0;
            RebuildCalls = 0;
            _nextId = 1;
        }
    }

#if !NO_TIMESAMPLE
    public struct TimeSample
    {
        public double average;
    }
#endif
}
