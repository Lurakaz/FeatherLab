// Fake Pooling for the FeatherLab harness.
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace GameObjectPools
{
    public class PoolObject : UnityEngine.MonoBehaviour
    {
        public bool FakePooled;
        public bool Pooled { get { return FakePooled; } }
    }
}
