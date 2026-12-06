using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PdfEditor
{
    /// <summary>A one-off surprise shown right after updating to <see cref="ForVersion"/>.</summary>
    public static class LoveNote
    {
        /// <summary>Only the update to this exact version shows the note; later versions don't.</summary>
        public static readonly string ForVersion = "1.4.3";

        public static void ShowIfDue(Window owner)
        {
            if (InstallInfo.Version != ForVersion) return;

            var heart = new TextBlock
            {
                Text = "❤",
                FontFamily = new FontFamily("Segoe UI Symbol"),
                FontSize = 96,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE1, 0x1D, 0x48)),
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.55),
                RenderTransform = new ScaleTransform(1, 1),
            };
            var text = new TextBlock
            {
                Text = "Miluji tě",
                FontSize = 38,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9F, 0x12, 0x39)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 22),
            };
            var close = new Button
            {
                Content = "❤  Zavřít",
                Padding = new Thickness(22, 7, 22, 7),
                HorizontalAlignment = HorizontalAlignment.Center,
                IsDefault = true,
                IsCancel = true,
            };
            if (Application.Current.TryFindResource("PrimaryButton") is Style s) close.Style = s;

            var panel = new StackPanel { Margin = new Thickness(48, 30, 48, 30) };
            panel.Children.Add(heart);
            panel.Children.Add(text);
            panel.Children.Add(close);

            var w = new Window
            {
                Title = "PDF Editor",
                Owner = owner,
                Content = panel,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = new LinearGradientBrush(Color.FromRgb(0xFF, 0xF1, 0xF4), Color.FromRgb(0xFF, 0xE4, 0xEA), 90),
            };
            close.Click += (_, _) => w.Close();

            // gentle heartbeat
            var beat = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(1.2) };
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.15))));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.3))));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.12, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.45))));
            beat.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.65))));
            var st = (ScaleTransform)heart.RenderTransform;
            w.Loaded += (_, _) =>
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, beat);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, beat);
            };

            w.ShowDialog();
        }
    }
}
