using System.Windows;

namespace SotfServerManager.Infrastructure;

public static class Dialogs
{
    const string Title = "SOTF Server Manager";

    static Window? Owner => Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;

    static MessageBoxResult Show(string message, MessageBoxButton buttons, MessageBoxImage image) =>
        Owner is { } owner
            ? MessageBox.Show(owner, message, Title, buttons, image)
            : MessageBox.Show(message, Title, buttons, image);

    public static bool Confirm(string message) =>
        Show(message, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public static bool ConfirmWarning(string message) =>
        Show(message, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    public static void Info(string message) => Show(message, MessageBoxButton.OK, MessageBoxImage.Information);
    public static void Warn(string message) => Show(message, MessageBoxButton.OK, MessageBoxImage.Warning);
    public static void Error(string message) => Show(message, MessageBoxButton.OK, MessageBoxImage.Error);
}
