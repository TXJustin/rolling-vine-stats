using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RollingVineStats.App;

/// <summary>
/// Right-click menu for text boxes with spelling suggestions, "Ignore all", "Add to dictionary" and the usual
/// Cut/Copy/Paste. (The Windows 11 style doesn't show WPF's built-in spelling menu.) Added words are kept in
/// dictionary.lex in the data folder.
/// </summary>
internal static class SpellingMenu
{
    private static readonly List<WeakReference<TextBox>> Attached = [];
    private static string? _dictionaryPath;

    public static void Attach(string dataFolder, params TextBox[] boxes)
    {
        _dictionaryPath ??= Path.Combine(dataFolder, "dictionary.lex");
        if (!File.Exists(_dictionaryPath)) File.WriteAllText(_dictionaryPath, "");
        foreach (var tb in boxes)
        {
            SpellCheck.SetIsEnabled(tb, true);
            LoadDictionary(tb);
            tb.ContextMenu = new ContextMenu();
            tb.ContextMenuOpening += (_, e) => Build(tb, e);
            Attached.Add(new WeakReference<TextBox>(tb));
        }
    }

    private static void LoadDictionary(TextBox tb)
    {
        var dictionaries = SpellCheck.GetCustomDictionaries(tb);
        dictionaries.Clear();
        dictionaries.Add(new Uri(_dictionaryPath!, UriKind.Absolute));
    }

    private static void Build(TextBox tb, ContextMenuEventArgs e)
    {
        var menu = tb.ContextMenu!;
        menu.Items.Clear();

        // Right-clicking a word moves the caret there (unless clicking inside a selection).
        if (e.CursorLeft >= 0)
        {
            var idx = tb.GetCharacterIndexFromPoint(new Point(e.CursorLeft, e.CursorTop), true);
            var inSelection = tb.SelectionLength > 0 && idx >= tb.SelectionStart && idx <= tb.SelectionStart + tb.SelectionLength;
            if (idx >= 0 && !inSelection) tb.CaretIndex = idx;
        }

        var caret = tb.CaretIndex;
        var error = tb.GetSpellingError(caret) ?? (caret > 0 ? tb.GetSpellingError(caret - 1) : null);
        if (error is not null)
        {
            var at = tb.GetSpellingError(caret) is not null ? caret : caret - 1;
            var start = tb.GetSpellingErrorStart(at);
            var word = start >= 0 ? tb.Text.Substring(start, tb.GetSpellingErrorLength(at)) : null;

            var suggestions = error.Suggestions.Take(8).ToList();
            foreach (var s in suggestions)
            {
                var item = new MenuItem { Header = s, FontWeight = FontWeights.SemiBold };
                item.Click += (_, _) => error.Correct(s);
                menu.Items.Add(item);
            }
            if (suggestions.Count == 0) menu.Items.Add(new MenuItem { Header = "(no suggestions)", IsEnabled = false });

            var ignore = new MenuItem { Header = "Ignore all" };
            ignore.Click += (_, _) => error.IgnoreAll();
            menu.Items.Add(ignore);
            if (word is not null)
            {
                var add = new MenuItem { Header = $"Add \"{word}\" to dictionary" };
                add.Click += (_, _) => AddWord(word);
                menu.Items.Add(add);
            }
            menu.Items.Add(new Separator());
        }

        foreach (var cmd in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste })
            menu.Items.Add(new MenuItem { Command = cmd, CommandTarget = tb });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Command = ApplicationCommands.SelectAll, CommandTarget = tb });
    }

    private static void AddWord(string word)
    {
        try { File.AppendAllText(_dictionaryPath!, word + Environment.NewLine); }
        catch (IOException) { return; }
        // Reload the dictionary everywhere so the word stops being underlined.
        foreach (var weak in Attached.ToList())
        {
            if (weak.TryGetTarget(out var tb)) LoadDictionary(tb);
            else Attached.Remove(weak);
        }
    }
}
