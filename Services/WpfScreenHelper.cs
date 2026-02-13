using System;
using System.Windows;
using System.Windows.Interop;

namespace FlashNote.Services;

public static class WpfScreenHelper
{
    public class Screen
    {
        public Rect WorkingArea { get; set; }
        public Rect Bounds { get; set; }
        public bool IsPrimary { get; set; }

        public static Screen GetScreenFrom(Window window)
        {
            var windowInteropHelper = new WindowInteropHelper(window);
            var screen = System.Windows.Forms.Screen.FromHandle(windowInteropHelper.Handle);
            
            return new Screen
            {
                WorkingArea = new Rect(screen.WorkingArea.X, screen.WorkingArea.Y, screen.WorkingArea.Width, screen.WorkingArea.Height),
                Bounds = new Rect(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height),
                IsPrimary = screen.Primary
            };
        }
    }
}
