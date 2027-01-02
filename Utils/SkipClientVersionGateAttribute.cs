namespace GameInventoryApi.Utils;

/// <summary>
/// Marks a controller, action, or endpoint as exempt from the HTTP 426 client version gate middleware.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class SkipClientVersionGateAttribute : Attribute
{
}
