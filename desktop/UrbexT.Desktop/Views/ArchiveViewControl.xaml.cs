using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Models;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public sealed class ArchiveListRow
{
    public required ArchiveItem Model { get; init; }
    public required string Title { get; init; }
    public required string TypeLabel { get; init; }
    public required string Subtitle { get; init; }
}

public partial class ArchiveViewControl : UserControl
{
    private List<ArchiveItem> _items = [];
    private ArchiveItem? _selected;
    private string _typeFilter = "all";

    public event Action? ArchiveChanged;

    public ArchiveViewControl()
    {
        InitializeComponent();
    }

    public void PlayEnterAnimation()
    {
        TacticalMotion.AnimateTileCascade([ArchiveTopBar, ArchiveListCard, ArchiveDetailCard], offsetY: 12);
        TacticalMotion.AnimateListBoxItems(ArchiveList, offsetY: 8);
    }

    public void BindState(List<ArchiveItem> items, bool editorEnabled = true)
    {
        _items = items;
        ImportFileBtn.Visibility = editorEnabled ? Visibility.Visible : Visibility.Collapsed;
        NewNoteBtn.Visibility = editorEnabled ? Visibility.Visible : Visibility.Collapsed;
        DeleteArchiveBtn.Visibility = editorEnabled ? Visibility.Visible : Visibility.Collapsed;
        SaveArchiveBtn.Visibility = editorEnabled ? Visibility.Visible : Visibility.Collapsed;
        NotesBox.IsReadOnly = !editorEnabled;
        RefreshList(_selected?.Id);
    }

    private void RefreshList(string? selectedId)
    {
        var filtered = _items
            .Where(i => _typeFilter == "all" || string.Equals(i.Type, _typeFilter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.UpdatedAt)
            .Select(i => new ArchiveListRow
            {
                Model = i,
                Title = i.Title,
                TypeLabel = Catalogs.ArchiveTypeLabels.TryGetValue(i.Type, out var lbl) ? lbl : i.Type,
                Subtitle = $"{i.MimeType} · {Catalogs.FormatBytes(i.SizeBytes)}",
            })
            .ToList();

        ArchiveList.ItemsSource = filtered;
        EmptyListPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var match = selectedId is not null ? filtered.FirstOrDefault(r => r.Model.Id == selectedId) : filtered.FirstOrDefault();
        ArchiveList.SelectedItem = match;
        LoadDetails(match?.Model);
    }

    private void LoadDetails(ArchiveItem? item)
    {
        _selected = item;
        if (item is null)
        {
            EmptyDetailPanel.Visibility = Visibility.Visible;
            DetailHostGrid.Visibility = Visibility.Collapsed;
            ItemImage.Source = null;
            NotesBox.Clear();
            return;
        }

        EmptyDetailPanel.Visibility = Visibility.Collapsed;
        DetailHostGrid.Visibility = Visibility.Visible;
        ItemTypeBadge.Text = Catalogs.ArchiveTypeLabels.TryGetValue(item.Type, out var lbl) ? lbl : item.Type;
        ItemSizeBadge.Text = $"{Catalogs.FormatBytes(item.SizeBytes)} · {item.MimeType}";
        ItemHeader.Text = item.Title;
        NotesBox.Text = item.TextContent ?? item.Notes;

        var bmp = ImageHelper.LoadBitmapSource(item.DataUrl);
        if (bmp is not null)
        {
            ItemImage.Source = bmp;
            ImageContainer.Visibility = Visibility.Visible;
        }
        else
        {
            ItemImage.Source = null;
            ImageContainer.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTypeFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _typeFilter = tag;
        var pillStyle = (Style)FindResource("FilterPillButton");
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        Button[] btns = [ArchAllBtn, ArchPhotoBtn, ArchVideoBtn, ArchAudioBtn, ArchNoteBtn, ArchDocBtn];
        foreach (var b in btns)
        {
            b.Style = string.Equals(b.Tag as string, _typeFilter, StringComparison.Ordinal) ? activeStyle : pillStyle;
        }
        RefreshList(_selected?.Id);
    }

    private void OnItemSelected(object sender, SelectionChangedEventArgs e) =>
        LoadDetails((ArchiveList.SelectedItem as ArchiveListRow)?.Model);

    private void OnImportFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Импорт файла в полевой архив",
            Filter = "Все файлы (*.*)|*.*|Изображения (*.jpg;*.png;*.webp)|*.jpg;*.png;*.webp",
        };
        if (dlg.ShowDialog() != true) return;
        var fi = new FileInfo(dlg.FileName);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ext = fi.Extension.ToLowerInvariant();
        var isImage = ext is ".jpg" or ".jpeg" or ".png" or ".webp";

        var item = new ArchiveItem
        {
            Id = $"arch-{now:x}",
            Title = Path.GetFileNameWithoutExtension(fi.Name),
            Type = isImage ? "photo" : "document",
            MimeType = isImage ? "image/jpeg" : "application/octet-stream",
            SizeBytes = fi.Length,
            DataUrl = isImage ? ImageHelper.FileToDataUri(fi.FullName) : null,
            Notes = $"Импортировано с ПК: {fi.Name}",
            CreatedAt = now,
            UpdatedAt = now,
        };
        _items.Add(item);
        ArchiveChanged?.Invoke();
        RefreshList(item.Id);
    }

    private void OnNewNoteClick(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var item = new ArchiveItem
        {
            Id = $"arch-{now:x}",
            Title = $"Полевая заметка {DateTime.Now:HH:mm}",
            Type = "note",
            MimeType = "text/plain",
            SizeBytes = 0,
            TextContent = "",
            Notes = "",
            CreatedAt = now,
            UpdatedAt = now,
        };
        _items.Add(item);
        ArchiveChanged?.Invoke();
        RefreshList(item.Id);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        _selected.TextContent = NotesBox.Text;
        _selected.Notes = NotesBox.Text;
        _selected.SizeBytes = Math.Max(_selected.SizeBytes, NotesBox.Text.Length);
        _selected.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ArchiveChanged?.Invoke();
        RefreshList(_selected.Id);
    }

    private void OnArchiveImageClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_selected is null || string.IsNullOrWhiteSpace(_selected.DataUrl)) return;
        var viewer = new PhotoViewerDialog([_selected.DataUrl], 0, _selected.Title)
        {
            Owner = Window.GetWindow(this),
        };
        viewer.ShowDialog();
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        _items.Remove(_selected);
        _selected = null;
        ArchiveChanged?.Invoke();
        RefreshList(null);
    }
}
