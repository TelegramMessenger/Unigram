//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Telegram.Navigation;

namespace Telegram.Views
{
    // What the Loom pages of a window share: one engine, updated once a frame, and the way for an item to fly from
    // one page to another. UI thread only.
    internal static class LoomWindows
    {
        private static readonly Dictionary<WindowContext, LoomWindow> _windows = new();

        static LoomWindows()
        {
            LoomView.PageFault += OnPageFault;
        }

        public static LoomWindow Of(WindowContext window)
        {
            if (!_windows.TryGetValue(window, out var shared))
            {
                _windows[window] = shared = new LoomWindow();
                window.Closed += OnClosed;
            }

            return shared;
        }

        private static void OnPageFault(object? sender, LoomPageFaultEventArgs e)
        {
            Logger.Warning($"{e.Page} stopped ({e.Stops}, {e.Kind}) at {e.File}:{e.Line} {e.Component}: {e.Message}");

            // Not in the log, which goes out with crash reports: it can quote what a user wrote.
            Debug.WriteLine(e.Details);
        }

        // The pages still open keep what they share until they close.
        private static void OnClosed(object? sender, EventArgs e)
        {
            if (sender is WindowContext window && _windows.Remove(window, out var shared))
            {
                window.Closed -= OnClosed;
                shared.Dispose();
            }
        }
    }
}
