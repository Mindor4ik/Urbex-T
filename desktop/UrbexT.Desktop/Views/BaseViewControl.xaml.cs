using System.Windows;
using System.Windows.Controls;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Models;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class BaseViewControl : UserControl
{
    private List<BaseArticle> _articles = [];
    private BaseArticle? _selected;

    public event Action? ArticlesChanged;

    public BaseViewControl()
    {
        InitializeComponent();
        SectionBox.ItemsSource = Catalogs.BaseSectionLabels.Select(kv => new SelectItem(kv.Key, kv.Value)).ToList();
        SectionBox.DisplayMemberPath = nameof(SelectItem.Label);
        SectionBox.SelectedValuePath = nameof(SelectItem.Id);
    }

    public void PlayEnterAnimation()
    {
        TacticalMotion.AnimateTileCascade([BaseTopBar, ArticlesListCard, BaseEditorCard], offsetY: 12);
        TacticalMotion.AnimateListBoxItems(ArticlesList, offsetY: 8);
    }

    public void BindState(List<BaseArticle> articles)
    {
        _articles = articles;
        RefreshList(_selected?.Id);
    }

    private void RefreshList(string? selectedId)
    {
        var q = SearchBox.Text.Trim();
        var filtered = _articles
            .Where(a => string.IsNullOrEmpty(q) ||
                a.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Content.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.Pinned)
            .ThenByDescending(a => a.UpdatedAt)
            .ToList();
        ArticlesList.ItemsSource = filtered;
        var match = selectedId is not null ? filtered.FirstOrDefault(a => a.Id == selectedId) : filtered.FirstOrDefault();
        ArticlesList.SelectedItem = match;
        LoadEditor(match);
    }

    private void LoadEditor(BaseArticle? art)
    {
        _selected = art;
        if (art is null)
        {
            TitleBox.Clear();
            SummaryBox.Clear();
            ContentBox.Clear();
            SectionBox.SelectedValue = "field_note";
            PinnedCheck.IsChecked = false;
            return;
        }
        TitleBox.Text = art.Title;
        SummaryBox.Text = art.Summary;
        ContentBox.Text = art.Content;
        SectionBox.SelectedValue = art.Section;
        PinnedCheck.IsChecked = art.Pinned;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => RefreshList(_selected?.Id);

    private void OnArticleSelected(object sender, SelectionChangedEventArgs e) =>
        LoadEditor(ArticlesList.SelectedItem as BaseArticle);

    private void OnNewArticleClick(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var art = new BaseArticle
        {
            Id = $"base-{now:x}",
            Title = "Новая полевая инструкция",
            Section = "field_note",
            Summary = "Краткое описание",
            Content = "",
            UpdatedAt = now,
        };
        _articles.Add(art);
        ArticlesChanged?.Invoke();
        RefreshList(art.Id);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        _selected.Title = string.IsNullOrWhiteSpace(TitleBox.Text) ? "Без названия" : TitleBox.Text.Trim();
        _selected.Section = SectionBox.SelectedValue as string ?? "field_note";
        _selected.Summary = SummaryBox.Text.Trim();
        _selected.Content = ContentBox.Text;
        _selected.Pinned = PinnedCheck.IsChecked == true;
        _selected.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ArticlesChanged?.Invoke();
        RefreshList(_selected.Id);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        _articles.Remove(_selected);
        _selected = null;
        ArticlesChanged?.Invoke();
        RefreshList(null);
    }
}
