using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>빠른 메모 하나.</summary>
public sealed class QuickNote
{
    public string Text { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public bool Pinned { get; set; }
}

/// <summary>빠른 메모를 이 PC에만 저장한다 (notes.json).</summary>
public static class NotesStore
{
    static string FilePath => Path.Combine(ThemeStore.Root, "notes.json");
    public static List<QuickNote> Notes { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Notes = JsonSerializer.Deserialize<List<QuickNote>>(File.ReadAllText(FilePath), Json.Options) ?? new();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(ThemeStore.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Notes, Json.Options));
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public static QuickNote? Pinned => Notes.FirstOrDefault(n => n.Pinned);
}

/// <summary>빠른 메모 화면: 떠오른 것을 바로 적고, 눌러서 복사하고, 하나를 접힌 섬에 고정한다.</summary>
public partial class IslandWindow
{
    bool notesOpen;
    double notesHeight = 220;

    void NotesTile_Click(object sender, RoutedEventArgs e) => OpenTool("notes");

    void NotesInput_MouseDown(object sender, MouseButtonEventArgs e) => SetInputMode(true, NotesInput);

    void NotesInput_Changed(object sender, TextChangedEventArgs e) =>
        NotesPlaceholder.Visibility = NotesInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void NotesInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                // Shift+Enter: 줄 바꿈
                int at = NotesInput.CaretIndex;
                NotesInput.Text = NotesInput.Text.Insert(at, "\n");
                NotesInput.CaretIndex = at + 1;
            }
            else AddNote();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            NotesInput.Clear();
            SetInputMode(false);
            e.Handled = true;
        }
    }

    void NotesAdd_Click(object sender, RoutedEventArgs e) => AddNote();

    void AddNote()
    {
        string text = NotesInput.Text.Trim();
        if (text.Length == 0) { SetInputMode(true, NotesInput); return; }
        NotesStore.Notes.Insert(0, new QuickNote { Text = text });
        if (NotesStore.Notes.Count > 100) NotesStore.Notes.RemoveRange(100, NotesStore.Notes.Count - 100);
        NotesStore.Save();
        NotesInput.Clear();
        RenderNotes();
        Stage.React("hello");
    }

    void RenderNotes()
    {
        var notes = NotesStore.Notes;
        NotesItems.Children.Clear();
        foreach (var note in notes) NotesItems.Children.Add(NoteRow(note));
        NotesEmpty.Visibility = notes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NotesScroll.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NotesSub.Text = notes.Count > 0 ? $"{notes.Count}개" : "";
        NotesTileText.Text = notes.Count > 0 ? $"메모 {notes.Count}" : "메모";
        RenderNoteChip();
    }

    static string NoteWhen(DateTime t) =>
        t.Date == DateTime.Today ? t.ToString("tt h:mm", Korean)
        : t.Date == DateTime.Today.AddDays(-1) ? "어제 " + t.ToString("tt h:mm", Korean)
        : t.Year == DateTime.Today.Year ? t.ToString("M월 d일", Korean) : t.ToString("yyyy. M. d.", Korean);

    FrameworkElement NoteRow(QuickNote note)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bg = new Border { CornerRadius = new CornerRadius(11) };
        bg.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
        Grid.SetColumnSpan(bg, 2);
        row.Children.Add(bg);

        var body = new StackPanel { Margin = new Thickness(11, 7, 4, 7) };
        var text = new TextBlock { Text = note.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxHeight = 52, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var meta = new TextBlock { Text = (note.Pinned ? "섬에 고정됨 · " : "") + NoteWhen(note.Created), FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0) };
        meta.SetResourceReference(TextBlock.ForegroundProperty, note.Pinned ? "AccentBrush" : "SubBrush");
        body.Children.Add(text);
        body.Children.Add(meta);
        row.Children.Add(body);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0) };
        Button Small(string glyph, string name, Action click)
        {
            var b = new Button { Style = (Style)FindResource("IconBtn"), Content = glyph, FontSize = 11, Width = 26, Height = 26, Margin = new Thickness(0), ToolTip = name };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            b.Click += (_, _) => click();
            return b;
        }
        var pin = Small(note.Pinned ? "" : "", note.Pinned ? "섬에서 고정 풀기" : "접힌 섬에 고정", () =>
        {
            bool on = !note.Pinned;
            foreach (var n in NotesStore.Notes) n.Pinned = false; // 고정은 하나만
            note.Pinned = on;
            NotesStore.Save();
            RenderNotes();
        });
        if (note.Pinned) pin.SetResourceReference(ForegroundProperty, "AccentBrush");
        buttons.Children.Add(pin);
        buttons.Children.Add(Small("", "메모 지우기", () =>
        {
            NotesStore.Notes.Remove(note);
            NotesStore.Save();
            RenderNotes();
        }));
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);

        // 누르면 복사
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, buttons)) return;
            try { Clipboard.SetText(note.Text); } catch (Exception ex) { App.Log(ex); return; }
            NotesSub.Text = "복사했어요";
        };
        System.Windows.Automation.AutomationProperties.SetName(row, "메모: " + note.Text);
        return row;
    }

    /// <summary>고정한 메모의 첫 줄을 접힌 섬에 보여 준다.</summary>
    void RenderNoteChip()
    {
        var pinned = NotesStore.Pinned;
        string line = pinned?.Text.Split('\n')[0].Trim() ?? "";
        NoteChip.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteChipText.Text = line;
        NoteChip.ToolTip = pinned?.Text;
        layoutDirty = true;
    }
}
