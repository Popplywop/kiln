using ConsoleForge.Core;
using ConsoleForge.Layout;

namespace Kiln.Tests.Views;

/// <summary>
/// Plays the part of the framework's frame loop for a model: lays the view out and delivers the
/// <see cref="RegionChangedMsg"/> every keyed widget would get, so a test sees the viewports a real
/// frame would have set instead of re-deriving them.
/// </summary>
internal static class Frame
{
    /// <summary>The model after the frames it takes for its regions to settle.</summary>
    public static KilnModel Settle(KilnModel m)
    {
        for (var frame = 0; frame < 4; frame++)
        {
            var view = m.View();
            var layout = LayoutEngine.Resolve(view, m.Width, m.Height);
            var next = m;
            var seen = new HashSet<string>();
            foreach (var focusable in FocusManager.CollectFocusable(view))
            {
                if (focusable.FocusKey is not { } key || !seen.Add(key)) continue;
                if (layout.TryGetRegion(focusable, out var region))
                    next = (KilnModel)next.Update(new RegionChangedMsg(key, region)).Model;
            }
            if (next == m) return m;
            m = next;
        }
        return m;
    }

    /// <summary>The focusable widgets of type <typeparamref name="T"/> in <paramref name="view"/>, as the framework finds them.</summary>
    public static IEnumerable<T> Focusable<T>(IWidget view) => FocusManager.CollectFocusable(view).OfType<T>();
}
