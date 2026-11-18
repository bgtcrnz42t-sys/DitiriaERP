using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MahApps.Metro.IconPacks;
using Nexus.Resources;
using Nexus.Services;

namespace Nexus.Views
{
    public partial class WhatsNewDialog : Window
    {
        public static readonly string CurrentWhatsNewVersion =
            typeof(WhatsNewDialog).Assembly.GetName().Version?.ToString(3) ?? "26.11.27";
        private static readonly string MarkerFilePath = Path.Combine(DatabaseService.DataDir, "whats_new_seen.txt");

        private class WhatsNewCard
        {
            public PackIconFontAwesomeKind Icon { get; set; }
            public string IconColor { get; set; } = "#2563EB";
            public string IconBg { get; set; } = "#EFF6FF";
            public string TagText { get; set; } = "";
            public string TagColor { get; set; } = "#2563EB";
            public string TagBg { get; set; } = "#EFF6FF";
            public string Title { get; set; } = "";
            public string Description { get; set; } = "";
            public string Highlight { get; set; } = "";
        }

        private readonly WhatsNewCard[] _cards;
        private int _currentIndex = 0;
        private readonly Border[] _dots;

        public WhatsNewDialog()
        {
            InitializeComponent();

            if (Enum.TryParse<FlowDirection>(Strings.app_flow_direction, out var dir))
            {
                FlowDirection = dir;
            }

            Title = string.Format(Strings.whats_new_title, CurrentWhatsNewVersion);
            txtVersionBadge.Text = string.Format(Strings.whats_new_badge, CurrentWhatsNewVersion);
            btnPrev.Content = Strings.whats_new_btn_prev;

            _cards = new[]
            {
                new WhatsNewCard
                {
                    Icon = PackIconFontAwesomeKind.MobileScreenButtonSolid,
                    IconColor = "#2563EB",
                    IconBg = "#EFF6FF",
                    TagText = Strings.whats_new_card1_tag,
                    TagColor = "#2563EB",
                    TagBg = "#EFF6FF",
                    Title = Strings.whats_new_card1_title,
                    Description = Strings.whats_new_card1_desc,
                    Highlight = Strings.whats_new_card1_highlight
                },
                new WhatsNewCard
                {
                    Icon = PackIconFontAwesomeKind.QrcodeSolid,
                    IconColor = "#16A34A",
                    IconBg = "#F0FDF4",
                    TagText = Strings.whats_new_card2_tag,
                    TagColor = "#16A34A",
                    TagBg = "#F0FDF4",
                    Title = Strings.whats_new_card2_title,
                    Description = Strings.whats_new_card2_desc,
                    Highlight = Strings.whats_new_card2_highlight
                },
                new WhatsNewCard
                {
                    Icon = PackIconFontAwesomeKind.BoltSolid,
                    IconColor = "#D97706",
                    IconBg = "#FEF3C7",
                    TagText = Strings.whats_new_card3_tag,
                    TagColor = "#D97706",
                    TagBg = "#FEF3C7",
                    Title = Strings.whats_new_card3_title,
                    Description = Strings.whats_new_card3_desc,
                    Highlight = Strings.whats_new_card3_highlight
                },
                new WhatsNewCard
                {
                    Icon = PackIconFontAwesomeKind.ShieldHalvedSolid,
                    IconColor = "#4F46E5",
                    IconBg = "#EEF2FF",
                    TagText = Strings.whats_new_card4_tag,
                    TagColor = "#4F46E5",
                    TagBg = "#EEF2FF",
                    Title = Strings.whats_new_card4_title,
                    Description = Strings.whats_new_card4_desc,
                    Highlight = Strings.whats_new_card4_highlight
                }
            };

            _dots = new[] { dot0, dot1, dot2, dot3 };
            UpdateCardUI();
        }

        public static void ShowIfNewVersion(Window? owner = null)
        {
            try
            {
                Directory.CreateDirectory(DatabaseService.DataDir);
                if (File.Exists(MarkerFilePath))
                {
                    string seenVersion = File.ReadAllText(MarkerFilePath).Trim();
                    if (string.Equals(seenVersion, CurrentWhatsNewVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        return; // Already seen for this version
                    }
                }

                var dlg = new WhatsNewDialog();
                if (owner != null && owner.IsVisible)
                {
                    dlg.Owner = owner;
                }
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("WhatsNew", $"Could not check/show What's New dialog: {ex.Message}");
            }
        }

        public static void MarkAsSeen()
        {
            try
            {
                Directory.CreateDirectory(DatabaseService.DataDir);
                File.WriteAllText(MarkerFilePath, CurrentWhatsNewVersion);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("WhatsNew", $"Could not write marker file: {ex.Message}");
            }
        }

        private void UpdateCardUI()
        {
            var card = _cards[_currentIndex];

            // Counter
            txtCardCounter.Text = string.Format(Strings.whats_new_step_counter, _currentIndex + 1, _cards.Length);

            // Icon
            iconCard.Kind = card.Icon;
            iconCard.Foreground = (Brush)new BrushConverter().ConvertFromString(card.IconColor)!;
            borderIconCircle.Background = (Brush)new BrushConverter().ConvertFromString(card.IconBg)!;

            // Tag
            txtTag.Text = card.TagText;
            txtTag.Foreground = (Brush)new BrushConverter().ConvertFromString(card.TagColor)!;
            borderTag.Background = (Brush)new BrushConverter().ConvertFromString(card.TagBg)!;

            // Title & Description
            txtTitle.Text = card.Title;
            txtDescription.Text = card.Description;
            txtHighlight.Text = card.Highlight;

            // Update Dots
            for (int i = 0; i < _dots.Length; i++)
            {
                if (i == _currentIndex)
                {
                    _dots[i].Width = 22;
                    _dots[i].Background = (Brush)new BrushConverter().ConvertFromString("#2563EB")!;
                }
                else
                {
                    _dots[i].Width = 8;
                    _dots[i].Background = (Brush)new BrushConverter().ConvertFromString("#CBD5E1")!;
                }
            }

            // Buttons
            btnPrev.IsEnabled = _currentIndex > 0;

            if (_currentIndex == _cards.Length - 1)
            {
                btnNext.Content = Strings.whats_new_btn_finish;
                btnNext.Background = (Brush)new BrushConverter().ConvertFromString("#16A34A")!;
            }
            else
            {
                btnNext.Content = Strings.whats_new_btn_next;
                btnNext.Background = (Brush)new BrushConverter().ConvertFromString("#2563EB")!;
            }
        }

        private void BtnPrev_Click(object sender, RoutedEventArgs e)
        {
            if (_currentIndex > 0)
            {
                _currentIndex--;
                UpdateCardUI();
            }
        }

        private void BtnNext_Click(object sender, RoutedEventArgs e)
        {
            if (_currentIndex < _cards.Length - 1)
            {
                _currentIndex++;
                UpdateCardUI();
            }
            else
            {
                MarkAsSeen();
                Close();
            }
        }

        private void Dot_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Border b && b.Tag != null && int.TryParse(b.Tag.ToString(), out int targetIndex))
            {
                if (targetIndex >= 0 && targetIndex < _cards.Length)
                {
                    _currentIndex = targetIndex;
                    UpdateCardUI();
                }
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            MarkAsSeen();
            Close();
        }
    }
}
