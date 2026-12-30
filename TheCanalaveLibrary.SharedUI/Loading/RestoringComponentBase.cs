using Microsoft.AspNetCore.Components;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// The base of this project's components, by <c>_Imports.razor</c>. After a full load .NET 10 supplies what it restored to
/// a <c>[PersistentState]</c> property twice, the second time with the component's next parameters, over what the component
/// has put there since. Here the second supply is taken, and dropped, with the first; every later one is what the property
/// holds.
/// </summary>
public abstract class RestoringComponentBase : ComponentBase
{
    public override Task SetParametersAsync(ParameterView parameters)
    {
        Task set = base.SetParametersAsync(parameters);
        // Walking the parameters asks the framework for each value again. After the base has set them, never before: once
        // the framework supplies a restored value only once, a walk before would take the one the component needs.
        foreach (ParameterValue _ in parameters) { }
        return set;
    }
}
