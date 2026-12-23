// Mirror for the tests: identity, ping and time.
using System;
using System.Reflection;
using UnityEngine;
[assembly: AssemblyVersion("0.0.0.0")]
namespace Mirror
{
    public static class NetworkTime { public static double FakeTime; public static double time { get { return FakeTime; } } }
    public static class NetworkServer { public static bool FakeActive = true; public static bool active { get { return FakeActive; } } }
    public class NetworkConnection { public float lastMessageTime; }
    public class NetworkConnectionToClient : NetworkConnection { public double FakeRtt; public double rtt { get { return FakeRtt; } } }
    public class NetworkBehaviour : MonoBehaviour
    {
        public uint FakeNetId; public bool FakeLocal; public NetworkConnectionToClient FakeConnection;
        public uint netId { get { return FakeNetId; } }
        public bool isLocalPlayer { get { return FakeLocal; } }
        public NetworkConnectionToClient connectionToClient { get { return FakeConnection; } }
    }
}
