#if NETFRAMEWORK
// Lets records compile for net48; the type ships in the runtime from .NET 5 on.
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit { }
#endif
