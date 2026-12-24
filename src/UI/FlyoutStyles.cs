using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using FocusTray.Contracts;

namespace FocusTray.UI
{
    internal static class FlyoutStyles
    {
        public static TextBlock BuildSectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = ThemeTokens.TextFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextMutedBrush,
                Margin = new Thickness(4, 6, 4, 4)
            };
        }

        public static Button CreateHeaderIconButton(string glyph, string tooltip, string accessibleName)
        {
            var btn = new Button
            {
                Content = new TextBlock
                {
                    Text = glyph,
                    FontFamily = ThemeTokens.IconFont,
                    FontSize = 14,
                    Foreground = ThemeTokens.TextPrimaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                },
                Width = 36,
                Height = 36,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = tooltip,
                Cursor = Cursors.Hand
            };
            AutomationProperties.SetName(btn, accessibleName);
            btn.Template = BuildRoundedButtonTemplate(8);
            btn.MouseEnter += (s, e) => btn.Background = ThemeTokens.CardHoverBrush;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
            return btn;
        }

        public static Style BuildDarkScrollBarStyle()
        {
            const string xaml = @"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='{x:Type ScrollBar}'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Width' Value='6'/>
    <Setter Property='MinWidth' Value='6'/>
    <Setter Property='Margin' Value='2,4,2,4'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='{x:Type ScrollBar}'>
                <Grid Background='Transparent'>
                    <Track x:Name='PART_Track' IsDirectionReversed='True'>
                        <Track.DecreaseRepeatButton>
                            <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' IsTabStop='False'/>
                        </Track.DecreaseRepeatButton>
                        <Track.Thumb>
                            <Thumb>
                                <Thumb.Template>
                                    <ControlTemplate TargetType='{x:Type Thumb}'>
                                        <Border x:Name='ThumbBd' CornerRadius='3' Background='#3C3C4A'/>
                                        <ControlTemplate.Triggers>
                                            <Trigger Property='IsMouseOver' Value='True'>
                                                <Setter TargetName='ThumbBd' Property='Background' Value='#58586C'/>
                                            </Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </Thumb.Template>
                            </Thumb>
                        </Track.Thumb>
                        <Track.IncreaseRepeatButton>
                            <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' IsTabStop='False'/>
                        </Track.IncreaseRepeatButton>
                    </Track>
                </Grid>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>";
            return (Style)XamlReader.Parse(xaml);
        }

        public static Button CreatePillButton(string label, Brush bg, Brush border, Brush fg)
        {
            var btn = new Button
            {
                Content = label,
                FontFamily = ThemeTokens.TextFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            btn.Template = BuildRoundedButtonTemplate(7);
            return btn;
        }

        public static Button CreateDrawerPolicyButton(string label, bool isSelected, Action onClick)
        {
            Brush bg = isSelected ? ThemeTokens.StatusNormalFillBrush : ThemeTokens.PillNeutralFillBrush;
            Brush border = isSelected ? ThemeTokens.StatusNormalBorderBrush : ThemeTokens.BorderSubtleBrush;
            Brush fg = isSelected ? ThemeTokens.StatusNormalBrush : ThemeTokens.TextSecondaryBrush;

            var btn = CreatePillButton(label, bg, border, fg);
            btn.Height = 32;
            btn.FontSize = 11;
            btn.Padding = new Thickness(6, 0, 6, 0);
            btn.Click += (s, e) => onClick();
            return btn;
        }

        public static void SetPillColors(Button btn, Brush bg, Brush border, Brush fg)
        {
            btn.Background = bg;
            btn.BorderBrush = border;
            btn.Foreground = fg;
        }

        public static ControlTemplate BuildRoundedButtonTemplate(double radius)
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            template.VisualTree = border;
            return template;
        }

        public static ControlTemplate BuildFlatButtonTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetBinding(ContentPresenter.HorizontalAlignmentProperty, new Binding("HorizontalContentAlignment") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            cp.SetBinding(ContentPresenter.VerticalAlignmentProperty, new Binding("VerticalContentAlignment") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.AppendChild(cp);
            template.VisualTree = border;
            return template;
        }

        public static Brush GetRuntimeBrush(AppRuntimeState state)
        {
            switch (state)
            {
                case AppRuntimeState.Focused:
                case AppRuntimeState.AudioProtected:
                    return ThemeTokens.StatusFocusBrush;
                case AppRuntimeState.ECore:
                case AppRuntimeState.Eco:
                    return ThemeTokens.StatusECoreBrush;
                case AppRuntimeState.SystemProtected:
                    return ThemeTokens.TextMutedBrush;
                default:
                    return ThemeTokens.StatusNormalBrush;
            }
        }

        public static string FormatRuntimeLabel(AppGroupSnapshot g, bool isHybrid)
        {
            switch (g.RuntimeState)
            {
                case AppRuntimeState.Focused:
                    return "Focused";
                case AppRuntimeState.ECore:
                    return isHybrid ? "Background (E-Cores)" : "Background (Low Priority)";
                case AppRuntimeState.Eco:
                    return "Eco Mode";
                case AppRuntimeState.AudioProtected:
                    return "Audio Protected";
                case AppRuntimeState.SystemProtected:
                    return "System Protected";
                default:
                    return g.OverridePolicy == AppOverridePolicy.AlwaysNormal ? "Always Normal" : "Normal";
            }
        }

        public static string FormatPolicyPill(AppGroupSnapshot g)
        {
            if (!g.CanModifyThrottle)
            {
                return g.HasAudioProtection ? "Audio Safe" : "Protected";
            }

            switch (g.OverridePolicy)
            {
                case AppOverridePolicy.AlwaysNormal:
                    return "Pinned \u25BE";
                case AppOverridePolicy.ForceECore:
                    return "E-Core \u25BE";
                case AppOverridePolicy.ForceEco:
                    return "Eco \u25BE";
                default:
                    return "Auto \u25BE";
            }
        }

        public static string FormatMemory(long bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            if (mb >= 1024.0)
            {
                return string.Format("{0:F1} GB", mb / 1024.0);
            }
            return string.Format("{0:F0} MB", mb);
        }
    }
}
