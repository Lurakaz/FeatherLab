// Fake UnityEngine.UIModule for the FeatherLab harness.
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace UnityEngine
{
#if NO_UI
    // An engine in which a canvas cannot be switched off.
    public sealed class Canvas : Component { }
#else
    public sealed class Canvas : Behaviour { }
#endif
}
