using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;

namespace MagPlaySid;

/// <summary>
/// The window's threads within the program: the one that handles input and lays out first, so that a
/// button or a slider answers even while a meter is being drawn, and the one that draws a step below it.
/// The sound's own thread stays above both; the work in the background - hearing notes, reading lists -
/// below them. The whole program is put above others by <see cref="ProgramPriority"/>.
/// </summary>
internal static class WindowPriority
{
    /// <summary>The calling thread raised to <paramref name="priority"/> - never lowered, as the system may
    /// have set it higher. Where the system will not, it stays as it is.</summary>
    public static void Raise(ThreadPriority priority)
    {
        try
        {
            if (Thread.CurrentThread.Priority < priority)
                Thread.CurrentThread.Priority = priority;
        }
        catch (Exception ex) when (ex is ThreadStateException or PlatformNotSupportedException or System.Security.SecurityException)
        {
        }
    }

    /// <summary>The thread that draws <paramref name="window"/> raised from within it: a visual of no
    /// size whose handler runs there is sent a word, and raises the thread it is read on.</summary>
    public static void RaiseDrawing(Window window)
    {
        if (ElementComposition.GetElementVisual(window)?.Compositor is not { } compositor)
            return;
        var visual = compositor.CreateCustomVisual(new Raiser());
        visual.Size = default;
        ElementComposition.SetElementChildVisual(window, visual);
        visual.SendHandlerMessage(Word);
    }

    private static readonly object Word = new();

    private sealed class Raiser : CompositionCustomVisualHandler
    {
        public override void OnMessage(object message) => Raise(ThreadPriority.AboveNormal);

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
        }
    }
}
