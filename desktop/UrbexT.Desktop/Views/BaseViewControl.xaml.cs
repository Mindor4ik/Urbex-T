using System.Windows;
using System.Windows.Controls;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Models;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public sealed class BaseArticleRow
{
    public required BaseArticle Model { get; init; }
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public required string SectionLabel { get; init; }
    public required Visibility PinnedVisibility { get; init; }
}

public partial class BaseViewControl : UserControl
{
    private List<BaseArticle> _articles = [];
    private BaseArticle? _selected;
    private string _sectionFilter = "all";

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

    public void BindState(List<BaseArticle> articles, bool editorEnabled = true)
    {
        _articles = articles;
        NewArticleBtn.Visibility = editorEnabled ? Visibility.Visible : Visibility.Collapsed;
        DeleteArticleBtn.Visibility = editorEnabled ? Visibility.Visible : Visibility.Collapsed;
        SaveArticleBtn.Visibility = editorEnabled ? Visibility.Visible : Visibility.Collapsed;
        TitleBox.IsReadOnly = !editorEnabled;
        SummaryBox.IsReadOnly = !editorEnabled;
        ContentBox.IsReadOnly = !editorEnabled;
        SectionBox.IsEnabled = editorEnabled;
        PinnedCheck.IsEnabled = editorEnabled;
        RefreshList(_selected?.Id);
    }

    private void RefreshList(string? selectedId)
    {
        var q = SearchBox.Text.Trim();
        var filtered = _articles
            .Where(a =>
                (_sectionFilter == "all" || string.Equals(a.Section, _sectionFilter, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(q) ||
                 a.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 a.Summary.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 a.Content.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(a => a.Pinned)
            .ThenByDescending(a => a.UpdatedAt)
            .Select(a => new BaseArticleRow
            {
                Model = a,
                Title = a.Title,
                Summary = string.IsNullOrWhiteSpace(a.Summary) ? "Без анонса" : a.Summary,
                SectionLabel = Catalogs.BaseSectionLabels.TryGetValue(a.Section, out var lbl) ? lbl : a.Section,
                PinnedVisibility = a.Pinned ? Visibility.Visible : Visibility.Collapsed,
            })
            .ToList();

        ArticlesList.ItemsSource = filtered;
        EmptyArticlesText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var match = selectedId is not null ? filtered.FirstOrDefault(r => r.Model.Id == selectedId) : filtered.FirstOrDefault();
        ArticlesList.SelectedItem = match;
        LoadEditor(match?.Model);
    }

    private void LoadEditor(BaseArticle? art)
    {
        _selected = art;
        if (art is null)
        {
            EmptyEditorText.Visibility = Visibility.Visible;
            EditorHostGrid.Visibility = Visibility.Collapsed;
            return;
        }
        EmptyEditorText.Visibility = Visibility.Collapsed;
        EditorHostGrid.Visibility = Visibility.Visible;
        TitleBox.Text = art.Title;
        SummaryBox.Text = art.Summary;
        ContentBox.Text = art.Content;
        SectionBox.SelectedValue = art.Section;
        PinnedCheck.IsChecked = art.Pinned;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => RefreshList(_selected?.Id);

    private void OnSectionFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _sectionFilter = tag;
        var pillStyle = (Style)FindResource("FilterPillButton");
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        Button[] btns = [SecAllBtn, SecSafetyBtn, SecNavBtn, SecCommsBtn, SecArchBtn, SecNoteBtn];
        foreach (var b in btns)
        {
            b.Style = string.Equals(b.Tag as string, _sectionFilter, StringComparison.Ordinal) ? activeStyle : pillStyle;
        }
        RefreshList(_selected?.Id);
    }

    private void OnArticleSelected(object sender, SelectionChangedEventArgs e) =>
        LoadEditor((ArticlesList.SelectedItem as BaseArticleRow)?.Model);

    private void OnNewArticleClick(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var art = new BaseArticle
        {
            Id = $"base-{now:x}",
            Title = "Новая полевая инструкция",
            Section = _sectionFilter == "all" ? "field_note" : _sectionFilter,
            Summary = "",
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
