using System.Windows;

namespace ItsCopy;

/// <summary>Det allerførste vindue: vælg sprog. Teksterne skifter med det samme, når man klikker på et sprog.</summary>
public partial class LanguageWindow : Window
{
    public record Choice(string Code, string Name, string English);

    public string? Chosen { get; private set; }

    public LanguageWindow()
    {
        InitializeComponent();
        Fill(Lang.DefaultCode());
    }

    void Fill(string select)
    {
        var items = Lang.Available()
            .Select(l => new Choice(l.Code, l.Name, Lang.EnglishName(l.Code) is { } en && en != l.Name ? en : ""))
            .ToList();
        List.ItemsSource = items;
        List.SelectedItem = items.FirstOrDefault(i => i.Code.Equals(select, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
        List.ScrollIntoView(List.SelectedItem);
    }

    void List_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is Choice c) Lang.Load(c.Code);   // vis vinduet på det valgte sprog
    }

    void List_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => Continue_Click(sender, e);

    void Continue_Click(object sender, RoutedEventArgs e)
    {
        Chosen = (List.SelectedItem as Choice)?.Code ?? Lang.Code;
        DialogResult = true;
    }

    async void Get_Click(object sender, RoutedEventArgs e)
    {
        var current = (List.SelectedItem as Choice)?.Code ?? Lang.Code;
        GetButton.IsEnabled = false;
        try
        {
            var n = await Lang.DownloadFromGitHubAsync();
            Fill(current);
            MessageBox.Show(this, Lang.T("account.languages_downloaded", n), "itscopy");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Lang.T("account.languages_failed", ex.Message), "itscopy");
        }
        finally
        {
            GetButton.IsEnabled = true;
        }
    }
}
