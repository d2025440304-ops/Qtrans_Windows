using System.Windows;
using System.Windows.Controls;
using QuickTranslate.App.Core.Models;
using QuickTranslate.Core.Models;

namespace QuickTranslate.App.Controls;

/// <summary>
/// 单词词典卡片：格式化音标 + 朗读译文按钮 + 最多 14 个本地化词性行（每行最多 5 条释义，'；'连接）。
/// </summary>
public partial class WordCard : UserControl
{
    public static readonly DependencyProperty EntryProperty =
        DependencyProperty.Register(
            nameof(Entry),
            typeof(DictionaryEntry),
            typeof(WordCard),
            new PropertyMetadata(null, OnEntryChanged));

    public WordCard()
    {
        InitializeComponent();
    }

    public DictionaryEntry? Entry
    {
        get => (DictionaryEntry?)GetValue(EntryProperty);
        set => SetValue(EntryProperty, value);
    }

    public event Action? SpeakRequested;

    private static void OnEntryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is WordCard card)
        {
            card.RenderEntry(e.NewValue as DictionaryEntry);
        }
    }

    private void RenderEntry(DictionaryEntry? entry)
    {
        SensesPanel.Children.Clear();

        if (entry is null || entry.IsEmpty)
        {
            PhoneticBox.Visibility = Visibility.Collapsed;
            FallbackHeaderLabel.Visibility = Visibility.Visible;
            SensesDivider.Visibility = Visibility.Collapsed;
            return;
        }

        var formattedPhonetic = PaneLayoutMath.FormatPhonetic(entry.Phonetic);
        if (!string.IsNullOrEmpty(formattedPhonetic))
        {
            PhoneticBox.Text = formattedPhonetic;
            PhoneticBox.Visibility = Visibility.Visible;
            FallbackHeaderLabel.Visibility = Visibility.Collapsed;
        }
        else
        {
            PhoneticBox.Text = string.Empty;
            PhoneticBox.Visibility = Visibility.Collapsed;
            FallbackHeaderLabel.Visibility = Visibility.Visible;
        }

        if (entry.Senses.Count == 0)
        {
            SensesDivider.Visibility = Visibility.Collapsed;
            return;
        }

        SensesDivider.Visibility = Visibility.Visible;

        foreach (var sense in entry.Senses.Take(14))
        {
            var joinedMeanings = string.Join('；', sense.Meanings.Take(5));
            if (string.IsNullOrWhiteSpace(joinedMeanings))
            {
                continue;
            }

            var rowGrid = new Grid
            {
                Margin = new Thickness(0, 0, 0, 7),
            };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var posBadge = new Border
            {
                MinWidth = 44,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 1, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            posBadge.SetResourceReference(Border.BackgroundProperty, "PosBadgeBrush");

            var posText = new TextBlock
            {
                Text = sense.PartOfSpeech,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            posText.SetResourceReference(TextBlock.FontFamilyProperty, "AppFontFamily");
            posText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            posBadge.Child = posText;
            Grid.SetColumn(posBadge, 0);

            var meaningsBox = new TextBox
            {
                Text = joinedMeanings,
                IsReadOnly = true,
                IsReadOnlyCaretVisible = false,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Padding = new Thickness(0),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Top,
                Opacity = 0.92,
            };
            meaningsBox.SetResourceReference(TextBox.FontFamilyProperty, "AppFontFamily");
            meaningsBox.SetResourceReference(TextBox.ForegroundProperty, "PrimaryTextBrush");
            Grid.SetColumn(meaningsBox, 1);

            rowGrid.Children.Add(posBadge);
            rowGrid.Children.Add(meaningsBox);
            SensesPanel.Children.Add(rowGrid);
        }
    }

    private void OnSpeakButtonClick(object sender, RoutedEventArgs e) => SpeakRequested?.Invoke();
}
