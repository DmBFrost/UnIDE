using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace UnIDE.Documents;

static class UnsavedChangesDialog
{
    public static async Task<bool> ShowAsync(Window owner, Func<Task<bool>> saveAsync)
    {
        var dialog = new Window
        {
            Title = "Unsaved Changes",
            Width = 380,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };

        var result = false;
        var saveBtn = new Button { Content = "Save" };
        var discardBtn = new Button { Content = "Discard" };
        var cancelBtn = new Button { Content = "Cancel" };

        saveBtn.Click += async (_, _) =>
        {
            result = await saveAsync();
            dialog.Close();
        };
        discardBtn.Click += (_, _) =>
        {
            result = true;
            dialog.Close();
        };
        cancelBtn.Click += (_, _) =>
        {
            result = false;
            dialog.Close();
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = "You have unsaved changes. Save before continuing?" },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelBtn, discardBtn, saveBtn }
                }
            }
        };

        await dialog.ShowDialog(owner);
        return result;
    }
}