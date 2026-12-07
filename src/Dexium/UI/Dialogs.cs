using Dexium.Wireless;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Dexium.UI;

/// <summary>Modal dialogs. UWP allows one ContentDialog at a time, so they are serialized.</summary>
internal static class Dialogs
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<ApprovalAnswer> AskApprovalAsync(IncomingConnection connection)
    {
        await Gate.WaitAsync();
        try
        {
            var remember = new CheckBox { Content = "Remember my choice for this phone", IsChecked = true };
            var body = Ui.Stack(12, Orientation.Vertical,
                Ui.Secondary($"\"{connection.PhoneName}\" wants to start Samsung DeX on this PC." +
                             (string.IsNullOrEmpty(connection.MacAddress) ? "" : $"\nDevice address: {connection.MacAddress}")),
                remember);

            var dialog = new ContentDialog
            {
                Title = "Allow this phone?",
                Content = body,
                PrimaryButtonText = "Allow",
                SecondaryButtonText = "Deny",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark,
            };
            var result = await dialog.ShowAsync();
            bool always = remember.IsChecked == true;
            return result == ContentDialogResult.Primary
                ? (always ? ApprovalAnswer.AllowAlways : ApprovalAnswer.AllowOnce)
                : (always && result == ContentDialogResult.Secondary ? ApprovalAnswer.DenyAlways : ApprovalAnswer.Deny);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task ShowMessageAsync(string title, string message, string? actionLabel = null, Action? action = null)
    {
        await Gate.WaitAsync();
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = Ui.Secondary(message, 14),
                CloseButtonText = "OK",
                RequestedTheme = ElementTheme.Dark,
            };
            if (actionLabel is not null)
            {
                dialog.PrimaryButtonText = actionLabel;
                dialog.DefaultButton = ContentDialogButton.Primary;
            }
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) action?.Invoke();
        }
        finally
        {
            Gate.Release();
        }
    }
}
