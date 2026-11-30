using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MoBaile.Core.Help;

namespace MoBaile.App.Pages;

/// <summary>Os guias de docs/ajuda, os mesmos da janela Ajuda do Mac.</summary>
public sealed partial class HelpPage : Page
{
    public HelpPage()
    {
        Documents = HelpCatalog.Load(Path.Combine(AppContext.BaseDirectory, "Help"));
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (Documents.Count > 0)
            {
                Topics.SelectedIndex = 0;
            }
        };
    }

    public IReadOnlyList<HelpDocument> Documents { get; }

    private static Style? Lookup(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;

    private void Topics_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Article.Children.Clear();
        if (Topics.SelectedItem is not HelpDocument doc)
        {
            return;
        }

        Article.Children.Add(new TextBlock { Text = doc.Title, Style = Lookup("SubtitleTextBlockStyle") });
        Article.Children.Add(new TextBlock { Text = doc.Summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var section in doc.Sections)
        {
            Article.Children.Add(new TextBlock
            {
                Text = section.Heading,
                Style = Lookup("BodyStrongTextBlockStyle"),
                Margin = new Thickness(0, 12, 0, 2),
            });
            Article.Children.Add(new TextBlock { Text = section.Body, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }
    }
}
