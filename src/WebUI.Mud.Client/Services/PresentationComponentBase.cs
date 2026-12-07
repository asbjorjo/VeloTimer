using Microsoft.AspNetCore.Components;
namespace VeloTime.WebUI.Mud.Client.Services;
public abstract class PresentationComponentBase : ComponentBase
{
    [CascadingParameter] public EffectiveDisplaySettings Display { get; set; } = EffectiveDisplaySettings.Unresolved;
    /// <summary>The sport public pages show first (host default or the visitor's pick).</summary>
    [CascadingParameter] public SiteSport Site { get; set; } = SiteSport.Default;
}
