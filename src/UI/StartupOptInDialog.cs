using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FocusTray.UI
{
    internal sealed class StartupOptInDialog : Window
    {
        public bool EnableStartup { get; private set; }

        public StartupOptInDialog()
        {
            Title = "Focus Tray";
            Width = 344;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = true;
            Topmost = true;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            var card = new Border
            {
                Background = ThemeTokens.FlyoutOpaqueBrush,
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 16, 18, 16)
            };

            var stack = new StackPanel();

            var title = new TextBlock
            {
                Text = "Start Focus Tray with Windows?",
                FontFamily = ThemeTokens.DisplayFont,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextPrimaryBrush,
                Margin = new Thickness(0, 0, 0, 6)
            };

            var body = new TextBlock
            {
                Text = "Stay ready in your system tray when you sign in. You can change this anytime in Settings.",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Foreground = ThemeTokens.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 14)
            };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var skipBtn = FlyoutStyles.CreatePillButton(
                "Not now",
                ThemeTokens.PillNeutralFillBrush,
                ThemeTokens.BorderSubtleBrush,
                ThemeTokens.TextSecondaryBrush);
            skipBtn.Height = 32;
            skipBtn.MinWidth = 82;
            skipBtn.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetName(skipBtn, "Not now");
            skipBtn.Click += (s, e) => CloseWithChoice(false);

            var enableBtn = FlyoutStyles.CreatePillButton(
                "Turn on",
                ThemeTokens.StatusFocusFillBrush,
                ThemeTokens.StatusFocusBorderBrush,
                ThemeTokens.StatusFocusBrush);
            enableBtn.Height = 32;
            enableBtn.MinWidth = 82;
            AutomationProperties.SetName(enableBtn, "Turn on Start with Windows");
            enableBtn.Click += (s, e) => CloseWithChoice(true);

            buttons.Children.Add(skipBtn);
            buttons.Children.Add(enableBtn);

            stack.Children.Add(title);
            stack.Children.Add(body);
            stack.Children.Add(buttons);
            card.Child = stack;
            Content = card;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    CloseWithChoice(false);
                    e.Handled = true;
                }
            };
        }

        private void CloseWithChoice(bool enable)
        {
            EnableStartup = enable;
            Close();
        }
    }
}
