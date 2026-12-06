using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Models;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class ArchiveViewControl : UserControl
{
    private List<ArchiveItem> _items = [];
    private ArchiveItem? _selected;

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

    public void BindState(List<ArchiveItem> items)
    {
        _items = items;
        RefreshList(_selected?.Id);
    }

    private void RefreshList(string? selectedId)
    {
        ArchiveList.ItemsSource = _items.OrderByDescending(i => i.UpdatedAt).ToList();
        var match = selectedId is not null ? _items.FirstOrDefault(i => i.Id == selectedId) : _items.FirstOrDefault();
        ArchiveList.SelectedItem = match;
        LoadDetails(match);
    }

    private void LoadDetails(ArchiveItem? item)
    {
        _selected = item;
        if (item is null)
        {
            ItemHeader.Text = "Выберите файл или заметку архива";
            ItemImage.Visibility = Visibility.Collapsed;
            NotesBox.Clear();
            return;
        }
        ItemHeader.Text = $"{item.Title}  ({Catalogs.FormatBytes(item.SizeBytes)})";
        NotesBox.Text = item.TextContent ?? item.Notes;

        var bmp = ImageHelper.LoadBitmapSource(item.DataUrl);
        if (bmp is not null)
        {
            ItemImage.Source = bmp;
            ItemImage.Visibility = Visibility.Visible;
        }
        else
        {
            ItemImage.Source = null;
            ItemImage.Visibility = Visibility.Collapsed;
        }
    }

    private void OnItemSelected(object sender, SelectionChangedEventArgs e) =>
        LoadDetails(ArchiveList.SelectedItem as ArchiveItem);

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

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        _items.Remove(_selected);
        _selected = null;
        ArchiveChanged?.Invoke();
        RefreshList(null);
    }
}
