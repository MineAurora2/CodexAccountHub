using System.Windows.Automation;

namespace CodexAccountSwitcher.Core;

internal static class DesktopInterfaceReadiness
{
    internal static bool IsLoaded(IntPtr window)
    {
        try {
            var root = AutomationElement.FromHandle(window);
            if (root == null) return false;
            var document = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            // Chromium can expose its native window before the renderer accessibility tree is ready.
            if (document == null && root.Current.ClassName.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal))
                return false;
            var content = document ?? root;
            var controls = content.FindAll(TreeScope.Descendants, new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
            var hasEditor = false;
            var hasAction = false;
            foreach (AutomationElement control in controls) {
                var state = control.Current;
                if (!state.IsEnabled || state.IsOffscreen || state.BoundingRectangle.IsEmpty
                    || state.BoundingRectangle.Width <= 0 || state.BoundingRectangle.Height <= 0) continue;
                if (state.ControlType == ControlType.Edit) hasEditor = true;
                if (state.ControlType == ControlType.Button && !string.IsNullOrWhiteSpace(state.Name))
                    hasAction = true;
                if (hasEditor && hasAction) return true;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException
            or InvalidOperationException or ArgumentException or NotSupportedException
            or System.ComponentModel.Win32Exception) { }
        return false;
    }
}
