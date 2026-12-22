#pragma warning disable BL0006 // Render tree frames: only to find the click handler of an element.
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace VeloTime.Platform.Test;

/// <summary>Renders a component to HTML like <see cref="HtmlRenderer"/> and can click an element of it, for content that
/// only shows after a click.</summary>
internal sealed class ClickableHtmlRenderer(IServiceProvider services, ILoggerFactory loggers) : StaticHtmlRenderer(services, loggers)
{
    private int _root;

    /// <summary>Renders the component, clicks the first element with each test id in turn and returns the HTML.</summary>
    public Task<string> RenderAsync<T>(ParameterView parameters, params string[] clicks) where T : IComponent => Dispatcher.InvokeAsync(async () =>
    {
        var root = BeginRenderingComponent(typeof(T), parameters);
        await root.QuiescenceTask;
        foreach (var testId in clicks)
        {
            var handler = FindClick(_root, testId) ?? throw new InvalidOperationException($"No clickable element with test id '{testId}'.");
            await DispatchEventAsync(handler, null, new MouseEventArgs());
        }
        return root.ToHtmlString();
    });

    protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
    {
        if (_first && renderBatch.UpdatedComponents.Count > 0)
        {
            _root = renderBatch.UpdatedComponents.Array[0].ComponentId;
            _first = false;
        }
        return base.UpdateDisplayAsync(renderBatch);
    }

    private bool _first = true;

    private ulong? FindClick(int component, string testId)
    {
        var frames = GetCurrentRenderTreeFrames(component);
        for (var i = 0; i < frames.Count; i++)
        {
            ref var frame = ref frames.Array[i];
            if (frame.FrameType == RenderTreeFrameType.Component && FindClick(frame.ComponentId, testId) is { } nested) return nested;
            if (frame.FrameType != RenderTreeFrameType.Element) continue;
            var (matches, handler) = (false, 0UL);
            for (var a = i + 1; a < frames.Count && frames.Array[a].FrameType == RenderTreeFrameType.Attribute; a++)
            {
                ref var attribute = ref frames.Array[a];
                if (attribute.AttributeName == "data-testid") matches = attribute.AttributeValue as string == testId;
                if (attribute.AttributeName == "onclick") handler = attribute.AttributeEventHandlerId;
            }
            if (matches && handler != 0) return handler;
        }
        return null;
    }
}
